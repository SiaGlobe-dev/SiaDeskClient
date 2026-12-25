/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Этап 2: после вставки JSON-паспорта в конкретную папку получатель запрашивает
/// реальные данные у отправителя. Отправитель читает СВОИ исходники и льёт куски
/// по 256 КБ в службу; получатель забирает проверенные ресурсы и раскладывает их
/// в точную целевую папку. Сам <passport_id>.json в цели не удаляется.
public sealed partial class ClipboardService
{
    private sealed class Stage2Owned
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]> Payloads { get; } = new(StringComparer.Ordinal);
        public long CreatedMs { get; } = Environment.TickCount64;
    }

    private sealed class Stage2WriteState
    {
        public string Target = "";
        public int FilesTotal;
        public int FilesDone;
        public int FoldersPrepared;
        public int Renamed;
        public int Reused;
        public long BytesTotal;
        public long BytesDone;
        public long CurrentSent;
        public int LastPercent = -1;
        public long LastReportMs;
    }

    private readonly object _stage2Sync = new();
    private readonly Dictionary<string, Stage2Owned> _stage2Owned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stage2Receiving = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _stage2SeenTargets = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _stage2Timer;
    private int _stage2Polling;
    private const int Stage2Chunk = 262144;

    private void RememberStage2Sources(string id, ClipboardSnapshot snapshot, JsonObject passport)
    {
        if (id.Length == 0) return;
        var owned = new Stage2Owned();
        try
        {
            var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in snapshot.Files)
            {
                try
                {
                    if (File.Exists(root))
                    {
                        actual[Path.GetFileName(root)] = root;
                    }
                    else if (Directory.Exists(root))
                    {
                        var rootName = Path.GetFileName(root.TrimEnd('\\', '/'));
                        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                        {
                            var rel = Path.GetRelativePath(root, file).Replace('/', '\\');
                            actual[rootName + "\\" + rel] = file;
                        }
                    }
                }
                catch { }
            }

            void Walk(JsonObject item)
            {
                var type = item["type"]?.ToString() ?? "";
                if (type == "file")
                {
                    var rel = item["path"]?.ToString() ?? "";
                    var res = item["res_id"]?.ToString() ?? "";
                    if (res.Length > 0 && actual.TryGetValue(rel, out var absolute))
                        owned.Files[res] = absolute;
                }
                else if (type == "folder" && item["children"] is JsonArray children)
                {
                    foreach (var node in children) if (node is JsonObject child) Walk(child);
                }
            }

            if (passport["items"] is JsonArray roots)
                foreach (var node in roots) if (node is JsonObject item) Walk(item);

            if (!string.IsNullOrEmpty(snapshot.Text))
                owned.Payloads["text"] = Encoding.UTF8.GetBytes(snapshot.Text);
            if (snapshot.Png is { Length: > 0 } png)
                owned.Payloads["image"] = (byte[])png.Clone();
        }
        catch { }

        lock (_stage2Sync)
        {
            _stage2Owned[id] = owned;
            while (_stage2Owned.Count > 8)
            {
                var oldest = _stage2Owned.OrderBy(p => p.Value.CreatedMs).Select(p => p.Key).FirstOrDefault();
                if (oldest is null) break;
                _stage2Owned.Remove(oldest);
            }
        }
    }

    private void Stage2SenderTick()
    {
        if (_endpoint is null) return;
        if (Interlocked.CompareExchange(ref _stage2Polling, 1, 0) != 0) return;
        try { Stage2PollRequestsAsync().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log("этап2 отправитель — " + ex.Message); }
        finally { Interlocked.Exchange(ref _stage2Polling, 0); }
    }

    private async Task Stage2PollRequestsAsync()
    {
        var endpoint = _endpoint;
        if (endpoint is null) return;
        using var reply = await Client().GetAsync(Url(endpoint,
            "/api/stage2/requests?role=client&instance=" + Uri.EscapeDataString(AppInfo.InstanceId)));
        if (!reply.IsSuccessStatusCode) return;
        var answer = JsonNode.Parse(await reply.Content.ReadAsStringAsync()) as JsonObject;
        if (answer?["requests"] is not JsonArray requests) return;

        foreach (var node in requests)
        {
            if (node is not JsonObject request) continue;
            var id = request["passport_id"]?.ToString() ?? "";
            var manifest = request["manifest"] as JsonObject;
            if (id.Length == 0 || manifest is null) continue;

            Stage2Owned? owned;
            lock (_stage2Sync) _stage2Owned.TryGetValue(id, out owned);
            if (owned is null)
            {
                const string gone = "отправитель больше не хранит исходники этого паспорта — скопируйте файл или папку заново";
                RaisePassportActivity("stage2-error", "Ошибка передачи по паспорту " + id + ": " + gone, id, "", false, 0, 0, 0);
                await Stage2FailAsync(endpoint, id, gone);
                continue;
            }
            await Stage2UploadOwnedAsync(endpoint, id, manifest, owned);
        }
    }

    private static void Stage2CollectResources(JsonArray? items, List<JsonObject> result, List<JsonObject> folders)
    {
        if (items is null) return;
        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            var type = item["type"]?.ToString() ?? "";
            if (type == "folder")
            {
                folders.Add(item);
                Stage2CollectResources(item["children"] as JsonArray, result, folders);
            }
            else if (type is "file" or "text" or "image") result.Add(item);
        }
    }

    private static long Stage2Long(JsonNode? node)
    {
        try { return node?.GetValue<long>() ?? 0; } catch { try { return node?.GetValue<int>() ?? 0; } catch { return 0; } }
    }

    private static bool Stage2HasFilePayload(JsonObject passport)
    {
        var totals = passport["totals"] as JsonObject;
        return Stage2Long(totals?["files"]) > 0 || Stage2Long(totals?["folders"]) > 0;
    }

    private async Task Stage2UploadOwnedAsync(ClipboardEndpoint endpoint, string id, JsonObject manifest, Stage2Owned owned)
    {
        var all = new List<JsonObject>();
        var folders = new List<JsonObject>();
        Stage2CollectResources(manifest["items"] as JsonArray, all, folders);
        var totalFiles = all.Count(r => r["type"]?.ToString() == "file");
        var totalBytes = all.Sum(r => Stage2Long(r["size"]));
        var doneFiles = 0;
        var doneResources = 0;
        long sentTotal = 0;
        var lastPercent = -1;

        RaisePassportActivity("stage2-progress",
            totalFiles > 0
                ? $"Отправка файлов по паспорту: 0 / {totalFiles} (0%) · источник читает исходники"
                : "Отправка текста/картинки по паспорту: 0% · источник читает исходники",
            id, "", true, 0, totalFiles > 0 ? totalFiles : all.Count, 0);

        try
        {
            var buffer = new byte[Stage2Chunk];
            foreach (var item in all)
            {
                var resId = item["res_id"]?.ToString() ?? "";
                var kind = item["type"]?.ToString() ?? "file";
                var name = item["name"]?.ToString() ?? resId;
                var size = Stage2Long(item["size"]);
                if (resId.Length == 0) throw new InvalidOperationException("в паспорте нет res_id у " + name);

                Stream source;
                if (owned.Payloads.TryGetValue(resId, out var payload))
                    source = new MemoryStream(payload, false);
                else if (owned.Files.TryGetValue(resId, out var path) && File.Exists(path))
                    source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Stage2Chunk, true);
                else
                    throw new IOException("исходный файл больше недоступен: " + name);

                using (source)
                {
                    long sent = 0;
                    long index = 0;
                    // Нулевой файл тоже должен дать службе один (пустой) кусок: так
                    // создаётся .part, проверяется SHA-256 пустого содержимого и
                    // получатель может скачать ресурс.
                    while (true)
                    {
                        var read = await source.ReadAsync(buffer.AsMemory(0, Stage2Chunk));
                        if (read == 0 && !(size == 0 && index == 0)) break;
                        var slice = new byte[read];
                        if (read > 0) Array.Copy(buffer, slice, read);
                        using var content = new ByteArrayContent(slice);
                        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                        var url = Url(endpoint, "/api/stage2/chunk?passport_id=" + Uri.EscapeDataString(id) +
                                              "&res_id=" + Uri.EscapeDataString(resId) + "&index=" + index);
                        using var reply = await Client().PostAsync(url, content);
                        if (!reply.IsSuccessStatusCode)
                            throw new InvalidOperationException("кусок " + name + " не принят: " + await reply.Content.ReadAsStringAsync());
                        sent += read;
                        sentTotal += read;
                        index++;
                        if (read == 0) break;

                        var percent = totalBytes > 0 ? (int)Math.Clamp(sentTotal * 100 / totalBytes, 0, 100) : 100;
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            RaisePassportActivity("stage2-progress",
                                totalFiles > 0
                                    ? $"Отправка файлов по паспорту: {doneFiles} / {totalFiles} ({percent}%) · {name}"
                                    : $"Отправка текста/картинки по паспорту: {percent}% · {name}",
                                id, "", true, doneFiles, totalFiles > 0 ? totalFiles : all.Count, percent);
                        }
                    }
                    if (sent != size) throw new InvalidOperationException($"исходник изменился: {name} — {sent} из {size} байт");
                }

                doneResources++;
                if (kind == "file") doneFiles++;
                var nowPercent = totalBytes > 0 ? (int)Math.Clamp(sentTotal * 100 / totalBytes, 0, 100) : 100;
                lastPercent = nowPercent;
                RaisePassportActivity("stage2-progress",
                    totalFiles > 0
                        ? $"Отправка файлов по паспорту: {doneFiles} / {totalFiles} ({nowPercent}%) · {name} передан"
                        : $"Отправка текста/картинки по паспорту: {nowPercent}% · {name} передан",
                    id, "", true, doneFiles, totalFiles > 0 ? totalFiles : all.Count, nowPercent);
            }

            using var done = await Client().PostAsync(Url(endpoint, "/api/stage2/done"),
                JsonBody(new JsonObject { ["passport_id"] = id }));
            var doneBody = await done.Content.ReadAsStringAsync();
            if (!done.IsSuccessStatusCode) throw new InvalidOperationException("служба не подтвердила отправку: " + doneBody);
            var text = $"Готово: SHA-256 OK · отправлено получателю {doneFiles} / {totalFiles} файл., {sentTotal} байт · паспорт {id}";
            Log("этап2: " + text);
            RaisePassportActivity("stage2-sent", text, id, "", false, doneFiles, totalFiles, 100);
        }
        catch (Exception ex)
        {
            Log("этап2: отправка не удалась — " + ex.Message);
            RaisePassportActivity("stage2-error", "Ошибка передачи по паспорту " + id + ": " + ex.Message, id, "", false, doneFiles, totalFiles, lastPercent < 0 ? 0 : lastPercent);
            await Stage2FailAsync(endpoint, id, ex.Message);
        }
    }

    private async Task Stage2FailAsync(ClipboardEndpoint endpoint, string id, string error)
    {
        try
        {
            using var reply = await Client().PostAsync(Url(endpoint, "/api/stage2/done"),
                JsonBody(new JsonObject { ["passport_id"] = id, ["error"] = error }));
        }
        catch { }
    }

    /// Получатель: начать передачу после вставки. autoContent=true — текст/картинка:
    /// их не пишем файлами, а восстанавливаем прямо в системный буфер Windows.
    private async Task Stage2ReceiveAsync(string id, string passportJson, string target, bool autoContent)
    {
        var key = id + "|" + (autoContent ? "content" : target);
        lock (_stage2Sync)
        {
            if (!_stage2Receiving.Add(key)) return;
        }
        try
        {
            var endpoint = _endpoint;
            if (endpoint is null) throw new InvalidOperationException("нет подключения к службе");
            if (JsonNode.Parse(passportJson) is not JsonObject passport) throw new InvalidOperationException("JSON-паспорт повреждён");

            if (autoContent)
            {
                var kinds = (passport["items"] as JsonArray)?.OfType<JsonObject>()
                    .Select(i => i["type"]?.ToString() ?? "").Where(t => t is "text" or "image").ToList() ?? new List<string>();
                var what = kinds.Contains("image") && kinds.Contains("text") ? "текста и картинки" : kinds.Contains("image") ? "картинки" : "текста";
                RaisePassportActivity("stage2-target", $"Восстановление {what} из JSON-паспорта {id} в буфер Windows…", id, passportJson, true, 0, 1, 0);
            }
            else
            {
                RaisePassportActivity("stage2-target", $"Целевая папка определена: {target} · JSON-паспорт {id}.json остаётся в цели", id, passportJson, true, 0, 0, 0, external: true);
            }

            var request = new JsonObject
            {
                ["passport_id"] = id,
                ["passport"] = passport.DeepClone(),
                ["requester_role"] = "client",
                ["target"] = target
            };
            using (var reply = await Client().PostAsync(Url(endpoint, "/api/stage2/request"), JsonBody(request)))
            {
                var body = await reply.Content.ReadAsStringAsync();
                if (!reply.IsSuccessStatusCode) throw new InvalidOperationException("служба не приняла запрос: " + body);
            }

            var clock = Stopwatch.StartNew();
            int lastPercent = -1, lastDone = -1;
            string lastStatus = "";
            while (true)
            {
                if (clock.Elapsed > TimeSpan.FromMinutes(20)) throw new TimeoutException("источник не отдал данные за 20 минут");
                using var reply = await Client().GetAsync(Url(endpoint, "/api/stage2/status?passport_id=" + Uri.EscapeDataString(id)));
                var body = await reply.Content.ReadAsStringAsync();
                if (!reply.IsSuccessStatusCode) throw new InvalidOperationException("сессия передачи потеряна: " + body);
                if (JsonNode.Parse(body) is not JsonObject status) throw new InvalidOperationException("пустой статус передачи");
                var state = status["status"]?.ToString() ?? "";
                if (state == "failed") throw new InvalidOperationException(status["error"]?.ToString() ?? "отправитель сообщил ошибку");
                var totalFiles = (int)Stage2Long(status["total_files"]);
                var doneFiles = (int)Stage2Long(status["done_files"]);
                var totalResources = (int)Stage2Long(status["total_resources"]);
                var doneResources = (int)Stage2Long(status["done_resources"]);
                var totalBytes = Stage2Long(status["total_bytes"]);
                var received = Stage2Long(status["received_bytes"]);
                var percent = totalBytes > 0 ? (int)Math.Clamp(received * 100 / totalBytes, 0, 100)
                    : totalFiles > 0 ? doneFiles * 100 / Math.Max(1, totalFiles) : doneResources * 100 / Math.Max(1, totalResources);

                if (state == "ready") break;
                if (state != lastStatus || percent != lastPercent || doneFiles != lastDone)
                {
                    lastStatus = state; lastPercent = percent; lastDone = doneFiles;
                    var prefix = state == "requested" ? "Ожидание отправителя по паспорту" : "Передача файлов по паспорту";
                    var message = totalFiles > 0
                        ? $"{prefix}: {doneFiles} / {totalFiles} ({percent}%) · {received} / {totalBytes} байт"
                        : $"{prefix}: {percent}% · {received} / {totalBytes} байт";
                    RaisePassportActivity("stage2-progress", message, id, passportJson, true,
                        totalFiles > 0 ? doneFiles : doneResources, totalFiles > 0 ? totalFiles : totalResources, percent,
                        external: !autoContent);
                }
                await Task.Delay(200);
            }

            if (autoContent) await Stage2RestoreContentAsync(endpoint, id, passport, passportJson);
            else await Stage2MaterializeAsync(endpoint, id, passport, passportJson, target);
        }
        catch (Exception ex)
        {
            Log("этап2: получение не удалось — " + ex.Message);
            RaisePassportActivity("stage2-error", "Ошибка передачи по паспорту " + id + ": " + ex.Message, id, passportJson, false, 0, 0, 0, external: !autoContent);
        }
        finally
        {
            lock (_stage2Sync) _stage2Receiving.Remove(key);
        }
    }

    private async Task<byte[]> Stage2DownloadBytesAsync(ClipboardEndpoint endpoint, string id, string resId, long expected, string sha)
    {
        using var reply = await Client().GetAsync(Url(endpoint, "/api/stage2/res?passport_id=" + Uri.EscapeDataString(id) +
                                                                    "&res_id=" + Uri.EscapeDataString(resId)), HttpCompletionOption.ResponseHeadersRead);
        if (!reply.IsSuccessStatusCode) throw new InvalidOperationException("ресурс не получен: " + await reply.Content.ReadAsStringAsync());
        using var output = new MemoryStream();
        await using var source = await reply.Content.ReadAsStreamAsync();
        var buffer = new byte[Stage2Chunk];
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (read == 0) break;
            output.Write(buffer, 0, read);
            hasher.AppendData(buffer, 0, read);
        }
        var bytes = output.ToArray();
        if (bytes.LongLength != expected) throw new InvalidOperationException($"размер не совпал: {bytes.LongLength} из {expected}");
        var actual = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        if (actual != sha) throw new InvalidOperationException("SHA-256 не совпал");
        return bytes;
    }

    private async Task Stage2RestoreContentAsync(ClipboardEndpoint endpoint, string id, JsonObject passport, string passportJson)
    {
        var items = passport["items"] as JsonArray;
        if (items is null) throw new InvalidOperationException("в паспорте нет items");
        var content = items.OfType<JsonObject>().Where(i => i["type"]?.ToString() is "text" or "image").ToList();
        if (content.Count == 0) throw new InvalidOperationException("в паспорте нет текста или картинки");
        string? text = null;
        byte[]? png = null;
        var done = 0;
        foreach (var item in content)
        {
            var type = item["type"]?.ToString() ?? "";
            var resId = item["res_id"]?.ToString() ?? "";
            var size = Stage2Long(item["size"]);
            var sha = (item["sha256"]?.ToString() ?? "").ToLowerInvariant();
            var bytes = await Stage2DownloadBytesAsync(endpoint, id, resId, size, sha);
            if (type == "text") text = Encoding.UTF8.GetString(bytes);
            else if (type == "image") png = bytes;
            done++;
            var percent = (int)Math.Clamp(done * 100L / content.Count, 0, 100);
            RaisePassportActivity("stage2-progress", $"Восстановление содержимого по паспорту: {done} / {content.Count} ({percent}%) · SHA-256 OK", id, passportJson, true, done, content.Count, percent);
        }
        if (!_device.Write(Array.Empty<string>(), text ?? "", png))
            throw new InvalidOperationException("Windows не дал положить восстановленное содержимое в буфер");
        var what = png is not null && text is not null ? "текст и картинка" : png is not null ? "картинка PNG" : "текст";
        var final = $"Готово: SHA-256 OK · {what} восстановлен(ы) в системном буфере Windows · паспорт {id}";
        Log("этап2: " + final);
        RaisePassportActivity("stage2-done", final, id, passportJson, false, content.Count, content.Count, 100);
    }

    private static bool Stage2SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") return false;
        if (name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0) return false;
        return Path.GetFileName(name) == name;
    }

    private static string Stage2AlternativeFile(string directory, string name)
    {
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        for (var n = 2; n < 100000; n++)
        {
            var candidate = Path.Combine(directory, stem + " (" + n + ")" + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new IOException("не удалось подобрать свободное имя для " + name);
    }

    private static string Stage2AlternativeDir(string parent, string name)
    {
        for (var n = 2; n < 100000; n++)
        {
            var candidate = Path.Combine(parent, name + " (" + n + ")");
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        throw new IOException("не удалось подобрать свободное имя папки для " + name);
    }

    private static bool Stage2FileMatches(string path, long size, string sha)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != size) return false;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() == sha;
        }
        catch { return false; }
    }

    private void Stage2ReportWrite(Stage2WriteState s, string id, string json, string currentName, bool force = false)
    {
        var percent = s.BytesTotal > 0
            ? (int)Math.Clamp(s.BytesDone * 100 / s.BytesTotal, 0, 100)
            : s.FilesTotal > 0 ? s.FilesDone * 100 / s.FilesTotal : 100;
        var now = Environment.TickCount64;
        if (!force && percent == s.LastPercent && now - s.LastReportMs < 180) return;
        s.LastPercent = percent;
        s.LastReportMs = now;
        var suffix = s.Renamed > 0 ? $" · конфликтов имён: {s.Renamed}" : "";
        RaisePassportActivity("stage2-progress",
            $"Передача файлов по паспорту: {s.FilesDone} / {s.FilesTotal} ({percent}%) · {s.BytesDone} / {s.BytesTotal} байт{(currentName.Length > 0 ? " · " + currentName : "")}{suffix}",
            id, json, true, s.FilesDone, s.FilesTotal, percent, external: true);
    }

    private async Task Stage2MaterializeAsync(ClipboardEndpoint endpoint, string id, JsonObject passport, string passportJson, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new InvalidOperationException("не определена целевая папка");
        target = Path.GetFullPath(target);
        Directory.CreateDirectory(target);

        var resources = new List<JsonObject>();
        var folders = new List<JsonObject>();
        Stage2CollectResources(passport["items"] as JsonArray, resources, folders);
        var state = new Stage2WriteState
        {
            Target = target,
            FilesTotal = resources.Count(r => r["type"]?.ToString() == "file"),
            BytesTotal = resources.Where(r => r["type"]?.ToString() == "file").Sum(r => Stage2Long(r["size"]))
        };
        Stage2ReportWrite(state, id, passportJson, "начало раскладки", true);

        async Task ProcessItem(JsonObject item, string parentDir)
        {
            var name = item["name"]?.ToString() ?? "";
            if (!Stage2SafeName(name)) throw new InvalidOperationException("недопустимое имя в паспорте: " + name);
            var type = item["type"]?.ToString() ?? "";
            if (type == "folder")
            {
                var dir = Path.Combine(parentDir, name);
                if (File.Exists(dir))
                {
                    dir = Stage2AlternativeDir(parentDir, name);
                    state.Renamed++;
                    Log("этап2: конфликт имени папки «" + name + "» — раскладываю в «" + Path.GetFileName(dir) + "»");
                }
                Directory.CreateDirectory(dir);
                state.FoldersPrepared++;
                if (item["children"] is JsonArray children)
                    foreach (var child in children.OfType<JsonObject>()) await ProcessItem(child, dir);
                return;
            }
            if (type != "file") return;

            var resId = item["res_id"]?.ToString() ?? "";
            var size = Stage2Long(item["size"]);
            var sha = (item["sha256"]?.ToString() ?? "").ToLowerInvariant();
            if (resId.Length == 0 || sha.Length != 64) throw new InvalidOperationException("в паспорте нет ресурса для файла " + name);
            var dest = Path.Combine(parentDir, name);
            if (File.Exists(dest) && Stage2FileMatches(dest, size, sha))
            {
                state.Reused++;
                state.FilesDone++;
                state.BytesDone += size;
                Stage2ReportWrite(state, id, passportJson, name + " уже на месте, SHA-256 OK", true);
                Log("этап2: файл «" + name + "» уже в цели с тем же SHA-256 — повторно не качаю");
                return;
            }
            if (File.Exists(dest) || Directory.Exists(dest))
            {
                var alt = Stage2AlternativeFile(parentDir, name);
                Log("этап2: конфликт имени файла «" + name + "» с другим содержимым — сохраняю как «" + Path.GetFileName(alt) + "»");
                dest = alt;
                state.Renamed++;
            }

            var temp = dest + ".siadesk-part-" + Guid.NewGuid().ToString("N");
            try
            {
                using var reply = await Client().GetAsync(Url(endpoint, "/api/stage2/res?passport_id=" + Uri.EscapeDataString(id) +
                                                                            "&res_id=" + Uri.EscapeDataString(resId)), HttpCompletionOption.ResponseHeadersRead);
                if (!reply.IsSuccessStatusCode) throw new InvalidOperationException("файл " + name + " не получен: " + await reply.Content.ReadAsStringAsync());
                state.CurrentSent = 0;
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long sent = 0;
                await using (var source = await reply.Content.ReadAsStreamAsync())
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, Stage2Chunk, true))
                {
                    var buffer = new byte[Stage2Chunk];
                    while (true)
                    {
                        var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length));
                        if (read == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, read));
                        hasher.AppendData(buffer, 0, read);
                        sent += read;
                        state.CurrentSent = sent;
                        var livePercent = state.BytesTotal > 0
                            ? (int)Math.Clamp((state.BytesDone + sent) * 100 / state.BytesTotal, 0, 100)
                            : state.FilesTotal > 0 ? state.FilesDone * 100 / state.FilesTotal : 0;
                        if (livePercent != state.LastPercent && Environment.TickCount64 - state.LastReportMs >= 100)
                        {
                            state.LastPercent = livePercent;
                            state.LastReportMs = Environment.TickCount64;
                            RaisePassportActivity("stage2-progress",
                                $"Передача файлов по паспорту: {state.FilesDone} / {state.FilesTotal} ({livePercent}%) · {state.BytesDone + sent} / {state.BytesTotal} байт · {name}",
                                id, passportJson, true, state.FilesDone, state.FilesTotal, livePercent, external: true);
                        }
                    }
                }
                if (sent != size) throw new InvalidOperationException("размер не совпал у " + name + ": " + sent + " из " + size);
                var actual = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                if (actual != sha) throw new InvalidOperationException("SHA-256 не совпал у " + name);
                if (File.Exists(dest) || Directory.Exists(dest))
                {
                    // Гонка с пользователем/другим процессом: не перезаписываем чужое.
                    var alt = Stage2AlternativeFile(parentDir, name);
                    state.Renamed++;
                    dest = alt;
                }
                File.Move(temp, dest);
                state.FilesDone++;
                state.BytesDone += size;
                Stage2ReportWrite(state, id, passportJson, name, true);
                Log("этап2: файл «" + name + "» записан в цель (" + size + " байт), SHA-256 OK");
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        if (passport["items"] is JsonArray roots)
        {
            // Сначала папки/файлы в исходном порядке манифеста; пустые папки тоже создаются.
            foreach (var item in roots.OfType<JsonObject>()) await ProcessItem(item, target);
        }

        var text = $"Готово: SHA-256 OK · файлов {state.FilesDone} / {state.FilesTotal}, папок {state.FoldersPrepared}, {state.BytesDone} байт" +
                   (state.Reused > 0 ? $", уже было {state.Reused}" : "") +
                   (state.Renamed > 0 ? $", конфликтов имён {state.Renamed}" : "") +
                   $" · цель: {target} · JSON-паспорт {id}.json оставлен рядом";
        Log("этап2: " + text);
        RaisePassportActivity("stage2-done", text, id, passportJson, false, state.FilesDone, state.FilesTotal, 100, external: true);
    }
}
