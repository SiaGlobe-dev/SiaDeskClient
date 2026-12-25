/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;

namespace SiaDeskClient.Services;

/// Одна копия на ПК: второй запуск не плодит процессы, а просит первую показать окно.
public interface ISingleInstanceGuard : IDisposable
{
    bool TryAcquire();
    void ShowRunningInstance();
}

public sealed class MutexSingleInstanceGuard : ISingleInstanceGuard
{
    private const string MutexName = @"Local\SiaDeskClient_SingleInstance";

    private readonly IConfigService _config;
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;

    private Mutex? _mutex;
    private bool _owned;

    public MutexSingleInstanceGuard(IConfigService config, IHttpClientFactory http, ILogger log)
    {
        _config = config;
        _http = http;
        _log = log;
    }

    public bool TryAcquire()
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out var first);
            _owned = first;
            return first;
        }
        catch (Exception ex)
        {
            // Мьютекс мог остаться от копии, запущенной другим пользователем
            // или с другими правами. Не падаем: пробуем поднять окно через API.
            _log.Error("мьютекс одной копии: " + ex.Message, ex);
            _owned = false;
            return false;
        }
    }

    /// Просьба к уже запущенной копии: поднять окно из трея. Порт и токен
    /// перечитываем на каждой попытке: первая копия могла ещё не записать
    /// runtime.json/api.token, а ярлык — указывать на другую папку.
    public void ShowRunningInstance()
    {
        try
        {
            var client = _http.CreateClient("local");
            client.Timeout = TimeSpan.FromSeconds(1);

            var last = "нет ответа";

            for (var attempt = 1; attempt <= 20; attempt++)
            {
                var endpoints = new List<(int Port, string Token)>();

                // Сначала адрес живой копии из общего runtime.json — он главнее
                // своего config.json: программа могла быть запущена из другой папки.
                if (InstanceRuntime.TryRead(out var runtimePort, out var runtimeToken))
                    endpoints.Add((runtimePort, runtimeToken));

                var ownPort = _config.Port;
                var ownToken = _config.ReadToken();

                var samePort = false;
                foreach (var endpoint in endpoints)
                    if (endpoint.Port == ownPort) samePort = true;

                if (!samePort)
                    endpoints.Add((ownPort, ownToken));

                foreach (var endpoint in endpoints)
                {
                    var url = "http://127.0.0.1:" + endpoint.Port + "/api/show" +
                              (endpoint.Token.Length > 0
                                  ? "?token=" + Uri.EscapeDataString(endpoint.Token)
                                  : "");

                    try
                    {
                        using var answer = client.GetAsync(url).GetAwaiter().GetResult();
                        if (answer.IsSuccessStatusCode)
                        {
                            _log.Info("показать окно: просьба отправлена на " + endpoint.Port +
                                      " (попытка " + attempt + ")");
                            return;
                        }

                        last = "HTTP " + (int)answer.StatusCode + " на " + endpoint.Port;
                    }
                    catch (Exception ex)
                    {
                        last = ex.GetBaseException().Message + " на " + endpoint.Port;
                    }
                }

                if (attempt % 5 == 0)
                    _log.Info("показать окно: попытка " + attempt + " — " + last);

                Thread.Sleep(300);
            }

            _log.Info("показать окно: первая копия не ответила — окно не поднято (" + last + ")");
        }
        catch (Exception ex)
        {
            _log.Error("показать окно: " + ex.Message, ex);
        }
    }

    public void Dispose()
    {
        try
        {
            if (_owned) _mutex?.ReleaseMutex();
        }
        catch (Exception ex)
        {
            _log.Error("мьютекс одной копии: " + ex.Message, ex);
        }
        finally
        {
            _mutex?.Dispose();
            _mutex = null;
            _owned = false;
        }
    }
}