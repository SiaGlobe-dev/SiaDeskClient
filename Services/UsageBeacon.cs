/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Необязательная редкая отметка: пользователь открыл настройки SiaDeskClient.
/// На сайт уходят только код адресной книги и IP этой машины — без подключений,
/// логинов, паролей и содержимого книги. Сбой отметки никогда не мешает окну.
public interface IUsageBeacon
{
    void SettingsOpened();
}

public sealed class UsageBeacon : IUsageBeacon
{
    private const string Endpoint = "https://siaplc.ru/click";
    // Тот же сайт по публичному IP: только резерв для крошечной отметки, если
    // с домашней сети не устанавливается TLS. Домен по HTTP отвечает 301 на HTTPS.
    private const string FallbackEndpoint = "http://77.34.2.184/click";
    private const string ConfigFile = "config.json";
    private readonly IHttpClientFactory _http;
    private readonly IIpService _ip;
    private readonly ILogger _log;
    private int _sending;

    public UsageBeacon(IHttpClientFactory http, IIpService ip, ILogger log)
    {
        _http = http;
        _ip = ip;
        _log = log;
    }

    public void SettingsOpened()
    {
        // Один запрос за раз: быстрые повторные открытия настроек не плодят очередь.
        if (Interlocked.Exchange(ref _sending, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await SendAsync(); }
            catch (Exception ex) { _log.Info("визит настроек: не отправлен — " + ex.Message); }
            finally { Interlocked.Exchange(ref _sending, 0); }
        });
    }

    private async Task SendAsync()
    {
        var code = ReadBookNumber();
        if (code.Length == 0)
        {
            _log.Info("визит настроек: номер книги не найден");
            return;
        }

        // В поле code уходит config.book_number — постоянный номер ЭТОЙ установки.
        // Код адресной книги не подходит: он одинаков на скопированных книгах.
        var payload = new Dictionary<string, string> { ["code"] = code };
        var local = _ip.LocalIp();
        if (local.Length > 0) payload["ip"] = local;

        // Внешний IP — только необязательное уточнение. Жёстко ограничиваем
        // ожидание: медленный сторонний сервис не должен задерживать отметку.
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
            var ipTask = _ip.ExternalIpAsync(cts.Token);
            var winner = await Task.WhenAny(ipTask, Task.Delay(950));
            if (winner == ipTask && ipTask.IsCompletedSuccessfully)
            {
                var publicIp = (await ipTask).Trim();
                if (publicIp.Length > 0) payload["ip_public"] = publicIp;
            }
            else
            {
                cts.Cancel();
                _ = ipTask.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
            }
        }
        catch
        {
            // Без внешнего IP отметка всё равно уходит: сайт видит адрес по TCP.
        }

        var json = JsonSerializer.Serialize(payload);
        int status;
        string text;
        try
        {
            (status, text) = await PostAsync(Endpoint, json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.Info("визит настроек: HTTPS недоступен — пробую HTTP-резерв");
            (status, text) = await PostAsync(FallbackEndpoint, json);
        }
        var stored = false;
        string total = "";
        try
        {
            using var doc = JsonDocument.Parse(text);
            stored = doc.RootElement.TryGetProperty("stored", out var st) && st.ValueKind == JsonValueKind.True;
            if (doc.RootElement.TryGetProperty("total", out var tt)) total = tt.ToString();
        }
        catch { }
        if (status is >= 200 and < 300 && stored)
            _log.Info("визит настроек: отмечен" + (total.Length > 0 ? ", всего " + total : ""));
        else
            _log.Info("визит настроек: не сохранён — HTTP " + status + " " +
                      text.Substring(0, Math.Min(text.Length, 180)).Replace('\n', ' ').Replace('\r', ' '));
    }

    private async Task<(int Status, string Text)> PostAsync(string url, string json)
    {
        using var client = _http.CreateClient("usage");
        client.Timeout = TimeSpan.FromSeconds(4);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.UserAgent.ParseAdd("SiaDeskClient/" + AppInfo.Version);
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// Номер этой установки лежит в config.json → book_number. Формат — UNIX-время и GUID.
    private static string ReadBookNumber()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, ConfigFile);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("book_number", out var element) || element.ValueKind != JsonValueKind.String)
                return "";
            var code = (element.GetString() ?? "").Trim();
            return LooksLikeBookCode(code) ? code : "";
        }
        catch
        {
            return "";
        }
    }

    private static bool LooksLikeBookCode(string code)
    {
        if (code.Length < 12 || code.Length > 80) return false;
        var segments = code.Split('-');
        if (segments.Length < 2) return false;
        foreach (var segment in segments)
        {
            if (segment.Length == 0) return false;
            foreach (var ch in segment)
                if (!char.IsAsciiHexDigit(ch)) return false;
        }
        return true;
    }
}
