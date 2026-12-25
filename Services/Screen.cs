/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using SiaDeskClient.Models;

namespace SiaDeskClient.Services;

/// Вход на удалённый ПК и снимок его экрана. Только сеть и файлы — ни одного контрола.
public interface IScreenService
{
    /// Вход владельцем: токен и роль (admin — можно управлять, иначе только просмотр).
    /// deviceKey — ключ доверенного устройства; пустой допустим в доверенной локалке.
    Task<(string Token, string Role)> LoginAsync(string host, int port, string login, string password,
        string deviceKey = "", CancellationToken token = default);

    /// Мониторы удалённого ПК (номер, имя, размер). Пусто — узнать не удалось.
    Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(string host, int port, string key,
        CancellationToken token = default);

    /// Имя удалённого ПК из ответа службы (пусто — не ответила).
    Task<string> GetPcNameAsync(string host, int port, CancellationToken token = default);

    /// Кадр экрана в JPEG (или null, если сервер не отдал).
    Task<byte[]?> CaptureAsync(string host, int port, string key, CancellationToken token = default);

    /// Снимок в папку snapshots рядом с программой: «ИМЯ_ид.jpg». Возвращает путь.
    string SaveSnapshot(string deviceId, string deviceName, byte[] bytes);

    /// Ранее сохранённый снимок этого ПК (null — снимка нет).
    byte[]? LoadSnapshot(string deviceId, string deviceName);
}

public sealed class HttpScreenService : IScreenService
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;

    public HttpScreenService(IHttpClientFactory http, ILogger log)
    {
        _http = http;
        _log = log;
    }

    private static string SnapshotsDir => Path.Combine(AppContext.BaseDirectory, "snapshots");

    public async Task<(string Token, string Role)> LoginAsync(string host, int port, string login,
        string password, string deviceKey = "", CancellationToken token = default)
    {
        try
        {
            var client = _http.CreateClient("screen");
            client.Timeout = TimeSpan.FromSeconds(6);

            // Версию клиента отправляем при входе: служба пишет её в журнал.
            var clientVersion = AppInfo.Version + "+" + AppInfo.Build;

            using var reply = await client.PostAsJsonAsync(
                "http://" + host + ":" + port + "/api/auth/login",
                new { login, password, device_key = deviceKey, mode = "owner", client = clientVersion }, token);

            if (!reply.IsSuccessStatusCode)
            {
                _log.Info("вход " + host + ":" + port + " — не пустили (" + (int)reply.StatusCode + ")");
                return ("", "");
            }

            var doc = JsonNode.Parse(await reply.Content.ReadAsStringAsync(token));
            return (doc?["token"]?.ToString() ?? "", doc?["role"]?.ToString() ?? "");
        }
        catch (Exception ex)
        {
            _log.Error("вход " + host + ":" + port + ": " + ex.Message, ex);
            return ("", "");
        }
    }

    public async Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(string host, int port, string key,
        CancellationToken token = default)
    {
        var list = new List<MonitorInfo>();

        try
        {
            var client = _http.CreateClient("screen");
            client.Timeout = TimeSpan.FromSeconds(6);

            var text = await client.GetStringAsync(
                "http://" + host + ":" + port + "/api/monitors?key=" + Uri.EscapeDataString(key), token);

            var doc = JsonNode.Parse(text);
            if (doc?["monitors"] is not JsonArray monitors) return list;

            foreach (var item in monitors)
            {
                var index = item?["index"]?.GetValue<int>() ?? 0;
                if (index <= 0) continue;

                list.Add(new MonitorInfo
                {
                    Index = index,
                    Name = item?["name"]?.ToString() ?? "Монитор",
                    Width = item?["w"]?.GetValue<int>() ?? 0,
                    Height = item?["h"]?.GetValue<int>() ?? 0,
                    IsPrimary = item?["primary"]?.GetValue<bool>() ?? false
                });
            }
        }
        catch (Exception ex)
        {
            _log.Error("мониторы " + host + ":" + port + ": " + ex.Message, ex);
        }

        return list;
    }

    public async Task<string> GetPcNameAsync(string host, int port, CancellationToken token = default)
    {
        try
        {
            var client = _http.CreateClient("screen");
            client.Timeout = TimeSpan.FromSeconds(4);

            var text = await client.GetStringAsync("http://" + host + ":" + port + "/", token);
            var doc = JsonNode.Parse(text);

            return doc?["pc"]?.ToString() ?? "";
        }
        catch (Exception ex)
        {
            _log.Info("имя ПК " + host + ":" + port + " — " + ex.Message);
            return "";
        }
    }

    public async Task<byte[]?> CaptureAsync(string host, int port, string key,
        CancellationToken token = default)
    {
        try
        {
            var client = _http.CreateClient("screen");
            client.Timeout = TimeSpan.FromSeconds(15);

            return await client.GetByteArrayAsync(
                "http://" + host + ":" + port + "/api/screen.jpg?key=" + Uri.EscapeDataString(key), token);
        }
        catch (Exception ex)
        {
            _log.Error("снимок " + host + ":" + port + ": " + ex.Message, ex);
            return null;
        }
    }

    public string SaveSnapshot(string deviceId, string deviceName, byte[] bytes)
    {
        var path = SnapshotPath(deviceId, deviceName);

        try
        {
            Directory.CreateDirectory(SnapshotsDir);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception ex)
        {
            _log.Error("снимок в файл: " + ex.Message, ex);
        }

        return path;
    }

    public byte[]? LoadSnapshot(string deviceId, string deviceName)
    {
        try
        {
            var path = SnapshotPath(deviceId, deviceName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch { return null; }
    }

    /// Имя файла снимка: «ИМЯ_ид.jpg» — понятно, чей экран. Формат имени не меняем.
    private static string SnapshotPath(string deviceId, string deviceName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(deviceName.Where(ch => Array.IndexOf(invalid, ch) < 0).ToArray()).Trim();
        if (safe.Length == 0) safe = "pc";

        var id = deviceId.Length >= 8 ? deviceId[..8] : "node";
        return Path.Combine(SnapshotsDir, safe + "_" + id + ".jpg");
    }
}