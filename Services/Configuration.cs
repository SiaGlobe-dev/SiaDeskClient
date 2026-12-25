/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace SiaDeskClient.Services;

/// Настройки, которые лежат в config.json рядом с EXE: свой порт и номер книги.
/// Читаем через System.Text.Json, а не поиском подстроки.
public interface IConfigService
{
    int Port { get; }
    string BookNumber { get; }
    string EnsureBookNumber();

    /// Токен локального API: сначала папка пользователя, потом старое место рядом с exe.
    string ReadToken();
}

public sealed class JsonConfigService : IConfigService
{
    private readonly ILogger _log;
    private JsonObject? _root;

    public JsonConfigService(ILogger log)
    {
        _log = log;
    }

    private string PathToConfig => Path.Combine(AppContext.BaseDirectory, "config.json");

    private JsonObject? Root
    {
        get
        {
            if (_root is not null) return _root;

            try
            {
                if (File.Exists(PathToConfig))
                    _root = JsonNode.Parse(File.ReadAllText(PathToConfig)) as JsonObject;
            }
            catch (Exception ex)
            {
                _log.Error("config.json: " + ex.Message, ex);
            }

            return _root;
        }
    }

    public int Port => Int("port", 48951);

    public string BookNumber => ClientConfig.BookNumber;

    public string EnsureBookNumber() => ClientConfig.EnsureBookNumber();

    /// Токен работающей копии. Файл может лежать в двух местах (профиль и папка программы),
    /// и старый файл в профиле не должен перебивать свежий: берём самый новый по времени записи,
    /// иначе вторая копия стучится с протухшим токеном и получает 403 — окно не поднимается.
    public string ReadToken()
    {
        var files = new List<string>();

        foreach (var file in new[] { ApiServer.TokenPath(), ApiServer.LegacyTokenPath })
        {
            try
            {
                if (File.Exists(file)) files.Add(file);
            }
            catch (Exception ex)
            {
                _log.Error("api.token: " + ex.Message, ex);
            }
        }

        foreach (var file in files.OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                var text = File.ReadAllText(file).Trim();
                if (text.Length > 0) return text;
            }
            catch (Exception ex)
            {
                _log.Error("api.token: " + ex.Message, ex);
            }
        }

        return "";
    }

    private int Int(string key, int fallback)
    {
        try
        {
            var node = Root?[key];
            return node is null ? fallback : node.GetValue<int>();
        }
        catch { return fallback; }
    }

    private string Str(string key)
    {
        try { return Root?[key]?.ToString() ?? ""; }
        catch { return ""; }
    }
}