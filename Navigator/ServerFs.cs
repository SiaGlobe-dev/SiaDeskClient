/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;

namespace SiaDeskClient;

/// Файловая система сервера: список папки, чтение, запись и создание папки
/// через службу SiaDeskService (/api/files/*). Нужна левой панели навигатора.
///
/// Запись и чтение — ПОТОКОМ: файл не поднимается в память целиком, поэтому
/// 5 МБ, 500 МБ и 2 ГБ идут одинаково. Ответ службы разбирается, и причина
/// отказа возвращается вызывающему: молча пропускать файлы запрещено —
/// именно из-за этого «копировалось много, а легло одно».
public sealed class ServerFs
{
    // Долгий таймаут: большой файл по слабой сети идёт минутами.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    public string Base { get; }
    public string Token { get; }

    public ServerFs(string baseUrl, string token)
    {
        Base = (baseUrl ?? "").TrimEnd('/');
        Token = token ?? "";
    }

    public bool Connected => Base.Length > 0;

    public sealed record Item(string Name, string Path, bool Dir, long Size, long Modified);

    public sealed record Listing(string Path, string Parent, List<Item> Dirs, List<Item> Files);

    /// Итог записи/чтения одного файла: получилось ли, сколько байт и почему нет.
    public readonly record struct FileResult(bool Ok, long Size, string Error)
    {
        public static FileResult Good(long size) => new(true, size, "");
        public static FileResult Bad(string error) => new(false, 0, error);
    }

    private string Url(string path, string query) =>
        Base + path + "?key=" + Uri.EscapeDataString(Token) + (query.Length > 0 ? "&" + query : "");

    /// Номер этого сервера в обмене (его book_number) — «кто кому копирует».
    public string Node()
    {
        try
        {
            var text = Http.GetStringAsync(Url("/api/info", "")).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(text);

            return doc.RootElement.TryGetProperty("node", out var node) ? node.GetString() ?? "" : "";
        }
        catch
        {
            return "";
        }
    }

    /// Список папки. Пустой путь — диски сервера.
    public Listing? List(string folder)
    {
        try
        {
            var query = folder.Length > 0 ? "path=" + Uri.EscapeDataString(folder) : "";
            var text = Http.GetStringAsync(Url("/api/files/list", query)).GetAwaiter().GetResult();

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;

            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return null;

            var dirs = new List<Item>();
            var files = new List<Item>();

            if (root.TryGetProperty("roots", out var roots)) Read(dirs, roots);
            if (root.TryGetProperty("dirs", out var d)) Read(dirs, d);
            if (root.TryGetProperty("files", out var f)) Read(files, f);

            var path = root.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            var parent = root.TryGetProperty("parent", out var pr) ? pr.GetString() ?? "" : "";

            return new Listing(path, parent, dirs, files);
        }
        catch (Exception ex)
        {
            Program.Log("сервер: список " + folder + " — " + ex.Message);
            return null;
        }
    }

    private static void Read(List<Item> into, JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return;

        foreach (var item in array.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            var dir = item.TryGetProperty("dir", out var d) && d.ValueKind == JsonValueKind.True;
            var size = item.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            var modified = item.TryGetProperty("modified", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt64() : 0;

            if (name.Length == 0 || path.Length == 0) continue;

            into.Add(new Item(name, path, dir, size, modified));
        }
    }

    /// Прочитать файл с сервера в память (небольшие файлы: картинки, текст).
    public byte[]? Download(string path, CancellationToken token = default)
    {
        try
        {
            return Http.GetByteArrayAsync(Url("/api/files/get", "path=" + Uri.EscapeDataString(path)), token)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Program.Log("сервер: чтение " + path + " — " + ex.Message);
            return null;
        }
    }

    /// Скачать файл на этот ПК потоком: файл не держится в памяти целиком.
    public FileResult DownloadToFile(string remotePath, string localPath, CancellationToken token = default)
    {
        try
        {
            var folder = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            using var reply = Http.GetAsync(
                    Url("/api/files/get", "path=" + Uri.EscapeDataString(remotePath)),
                    HttpCompletionOption.ResponseHeadersRead, token)
                .GetAwaiter().GetResult();

            if (!reply.IsSuccessStatusCode)
                return FileResult.Bad(((int)reply.StatusCode) + " сервер не отдал файл");

            using (var from = reply.Content.ReadAsStream(token))
            using (var to = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, false))
            {
                from.CopyTo(to, 262144);
                return FileResult.Good(to.Length);
            }
        }
        catch (Exception ex)
        {
            Program.Log("сервер: сохранить " + remotePath + " — " + ex.Message);
            return FileResult.Bad(ex.Message);
        }
    }

    /// Записать файл на сервер потоком.
    public FileResult PutFile(string remotePath, string localPath, CancellationToken token = default)
    {
        try
        {
            var info = new FileInfo(localPath);

            using var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 262144, false);
            using var content = new StreamContent(stream);

            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentLength = stream.Length;

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                Url("/api/files/put", "path=" + Uri.EscapeDataString(remotePath)))
            {
                Content = content
            };

            using var reply = Http.Send(request, token);
            var body = reply.Content.ReadAsStringAsync(token).GetAwaiter().GetResult();

            if (!reply.IsSuccessStatusCode)
                return FileResult.Bad(((int)reply.StatusCode) + " · " + Short(body));

            return FileResult.Good(info.Length);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Program.Log("сервер: запись " + remotePath + " — " + ex.Message);
            return FileResult.Bad(ex.Message);
        }
    }

    /// Записать пачку байт (текст, картинка буфера) — мелкие данные.
    public bool Upload(string remotePath, byte[] data)
    {
        try
        {
            using var content = new ByteArrayContent(data);

            using var reply = Http.PostAsync(Url("/api/files/put", "path=" + Uri.EscapeDataString(remotePath)), content)
                .GetAwaiter().GetResult();

            return reply.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Program.Log("сервер: запись " + remotePath + " — " + ex.Message);
            return false;
        }
    }

    /// Создать папку на сервере.
    public bool MakeDir(string remotePath)
    {
        try
        {
            using var content = new ByteArrayContent(Array.Empty<byte>());

            using var reply = Http.PostAsync(Url("/api/files/mkdir", "path=" + Uri.EscapeDataString(remotePath)), content)
                .GetAwaiter().GetResult();

            return reply.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Program.Log("сервер: папка " + remotePath + " — " + ex.Message);
            return false;
        }
    }

    /// Ответ службы в журнал не тащим целиком: первая строка и обрезка.
    private static string Short(string text)
    {
        var clean = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= 160 ? clean : clean[..160];
    }
}
