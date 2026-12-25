/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Адреса этого ПК: локальный (для диктовки «подключайся ко мне») и внешний.
public interface IIpService
{
    string LocalIp();
    Task<string> ExternalIpAsync(CancellationToken token = default);
}

public sealed class IpService : IIpService
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;

    public IpService(IHttpClientFactory http, ILogger log)
    {
        _http = http;
        _log = log;
    }

    /// Локальный адрес узнаём сокетом «наружу»: пакет никуда не уходит, нужен только интерфейс.
    public string LocalIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        }
        catch (Exception ex)
        {
            _log.Error("локальный IP: " + ex.Message, ex);
            return "";
        }
    }

    /// Внешний адрес — у сервисов, которые отдают просто строку.
    public async Task<string> ExternalIpAsync(CancellationToken token = default)
    {
        var client = _http.CreateClient("ip");
        client.Timeout = TimeSpan.FromSeconds(4);

        foreach (var url in new[] { "http://api.ipify.org", "http://ifconfig.me/ip" })
        {
            try
            {
                var text = (await client.GetStringAsync(url, token)).Trim();
                if (text.Length > 0 && text.Length < 40) return text;
            }
            catch
            {
                // Сервис не ответил — пробуем следующий, это не ошибка программы.
            }
        }

        return "";
    }
}