/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;

namespace SiaDeskClient;

/// Паспорт программы: имя, режим, версия и адрес магазина — в одном месте.
public static class AppInfo
{
    public const string Name = "SiaDeskClient";

    /// Уникальный ID ЭТОГО запущенного экземпляра: <UnixTime>-<GUID>.
    /// Генерируется в памяти при старте процесса и не сохраняется между запусками.
    public static string InstanceId { get; } = NewId();

    /// Новый уникальный ID в едином формате этапа 1.
    public static string NewId() =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() + "-" +
        Guid.NewGuid().ToString("D").ToLowerInvariant();

    /// Тип сборки: решает компилятор, а не config.json.
    public static string Build =>
#if DEBUG
        "debug";
#else
        "release";
#endif

    /// Когда собран exe — по времени файла рядом с программой.
    public static string BuildTime
    {
        get
        {
            try
            {
                var exe = Path.Combine(AppContext.BaseDirectory, "SiaDeskClient.exe");
                if (File.Exists(exe))
                    return File.GetLastWriteTime(exe).ToString("dd.MM.yyyy HH:mm");
            }
            catch { }
            return "—";
        }
    }

    public static string Version
    {
        get
        {
            try
            {
                var exe = Path.Combine(AppContext.BaseDirectory, "SiaDeskClient.exe");
                if (File.Exists(exe))
                {
                    // «0.1.90+Debug» → «0.1.90»: хвост с режимом сборки человеку не нужен.
                    var text = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "0.0.0";
                    var plus = text.IndexOf('+');
                    return plus > 0 ? text.Substring(0, plus) : text;
                }
            }
            catch { }
            return "0.0.0";
        }
    }
}
