/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace SiaDeskClient.Services;

/// Общий адрес работающей копии: порт и токен в одном файле.
/// Вторая копия не гадает по своему config.json и не ищет токен по чужим папкам —
/// она читает то, что записала первая копия. Это важно, когда ярлык и программа
/// живут в разных папках или запущенная копия осталась от прежнего места.
public static class InstanceRuntime
{
    private const string FileName = "runtime.json";

    /// Основное место — профиль пользователя (как api.token), запасное — папка exe.
    public static string DescriptorPath()
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SiaGlobe",
                "SiaDeskClient");

            Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, FileName);
        }
        catch
        {
            return System.IO.Path.Combine(AppContext.BaseDirectory, FileName);
        }
    }

    /// Записать порт, токен и pid работающей копии. false — не удалось.
    public static bool Write(int port, string token)
    {
        try
        {
            var json = new JsonObject
            {
                ["port"] = port,
                ["token"] = token,
                ["pid"] = Environment.ProcessId,
                ["exe"] = Environment.ProcessPath ?? "",
                ["started"] = DateTime.UtcNow.ToString("O")
            };

            File.WriteAllText(DescriptorPath(), json.ToJsonString());
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// Прочитать адрес живой копии. Мёртвый pid (старый файл после падения)
    /// не считается: вторая копия продолжит искать и не будет стучаться в пустоту.
    public static bool TryRead(out int port, out string token)
    {
        port = 0;
        token = "";

        foreach (var file in Candidates())
        {
            try
            {
                if (!File.Exists(file)) continue;

                var root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
                if (root is null) continue;

                var pid = root["pid"]?.GetValue<int>() ?? 0;
                if (pid <= 0 || !IsRunning(pid)) continue;

                var foundPort = root["port"]?.GetValue<int>() ?? 0;
                var foundToken = root["token"]?.ToString() ?? "";
                if (foundPort <= 0 || foundToken.Length == 0) continue;

                port = foundPort;
                token = foundToken;
                return true;
            }
            catch
            {
                // файл ещё пишется или испорчен — попробуем в следующий раз
            }
        }

        return false;
    }

    public static void Delete()
    {
        try { File.Delete(DescriptorPath()); } catch { }
    }

    private static IEnumerable<string> Candidates()
    {
        yield return DescriptorPath();
        yield return System.IO.Path.Combine(AppContext.BaseDirectory, FileName);

        // Ярлык мог остаться на другую папку, а работающая копия живёт в своей.
        // Ищем runtime.json рядом с каждой живой копией SiaDeskClient.
        foreach (var process in Process.GetProcessesByName("SiaDeskClient"))
        {
            string? dir = null;
            try { dir = System.IO.Path.GetDirectoryName(process.MainModule?.FileName ?? ""); }
            catch { }
            finally { process.Dispose(); }

            if (!string.IsNullOrWhiteSpace(dir))
                yield return System.IO.Path.Combine(dir, FileName);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited &&
                   string.Equals(process.ProcessName, "SiaDeskClient", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
