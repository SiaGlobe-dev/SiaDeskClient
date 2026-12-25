/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SiaDeskClient.Models;

namespace SiaDeskClient.Services;

/// Проверка связи с ПК: только «ответил / не ответил», без UI.
public interface IHealthService
{
    Task<IReadOnlyList<DeviceHealth>> PingAllAsync(IEnumerable<Device> devices, CancellationToken token = default);

    /// Один адрес: ответила ли служба (форма подключения проверяет связь).
    Task<bool> PingAsync(string host, int port, CancellationToken token = default);
}

/// Пинг через /api/health, как в старой программе. Один HttpClient на приложение
/// (из фабрики), свой короткий таймаут — чтобы список не ждал мёртвые адреса.
public sealed class HttpHealthService : IHealthService
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;

    public HttpHealthService(IHttpClientFactory http, ILogger log)
    {
        _http = http;
        _log = log;
    }

    public async Task<IReadOnlyList<DeviceHealth>> PingAllAsync(IEnumerable<Device> devices,
        CancellationToken token = default)
    {
        var list = new List<DeviceHealth>();
        var client = _http.CreateClient("ping");
        client.Timeout = TimeSpan.FromMilliseconds(1500);

        var tasks = new List<Task>();

        foreach (var device in devices)
        {
            if (device.Host.Length == 0) continue;

            tasks.Add(Task.Run(async () =>
            {
                // Два независимых состояния: сам ПК и служба на нём.
                var reachableTask = IsHostReachableAsync(device.Host, token);
                var serviceTask = IsServiceOnlineAsync(device.Host, device.Port, client, token);

                await Task.WhenAll(reachableTask, serviceTask);

                lock (list)
                {
                    list.Add(new DeviceHealth
                    {
                        DeviceId = device.Id,
                        IsReachable = reachableTask.Result,
                        IsOnline = serviceTask.Result
                    });
                }
            }, token));
        }

        try { await Task.WhenAll(tasks); }
        catch (Exception ex) { _log.Error("пинг: " + ex.Message, ex); }

        return list;
    }

    /// ПК отвечает: сначала ICMP, затем быстрый TCP-порт 445.
    /// ICMP может быть выключен политикой, поэтому одного ping недостаточно.
    private static async Task<bool> IsHostReachableAsync(string host, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;

        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 1000).WaitAsync(token);
            if (reply.Status == IPStatus.Success) return true;
        }
        catch
        {
            // ICMP закрыт или имя не разрешилось — пробуем TCP.
        }

        try
        {
            using var tcp = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(700);
            await tcp.ConnectAsync(host, 445, timeout.Token);
            return tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsServiceOnlineAsync(string host, int port,
        HttpClient client, CancellationToken token)
    {
        try
        {
            using var reply = await client.GetAsync(
                "http://" + host + ":" + port + "/api/health", token);
            return reply.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PingAsync(string host, int port, CancellationToken token = default)
    {
        if (host.Length == 0) return false;

        try
        {
            var client = _http.CreateClient("ping");
            client.Timeout = TimeSpan.FromSeconds(4);

            using var reply = await client.GetAsync("http://" + host + ":" + port + "/api/health", token);
            return reply.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _log.Info("проверка связи " + host + ":" + port + " — " + ex.Message);
            return false;
        }
    }
}