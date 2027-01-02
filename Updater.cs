/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Diagnostics;
using System.IO;

namespace SiaDeskClient;

/// <summary>Результат попытки открыть универсальный установщик SiaSetup.</summary>
internal sealed record UpdaterLaunchResult(bool Started, bool Missing, string? Error, string SetupPath);

/// Кнопка обновления открывает единственный SiaSetup.exe — поиск идёт от папки
/// комплекта вверх по родительским папкам до корня диска. Установщик сам проверяет GitHub и
/// Sia Store, показывает установленные и доступные версии и обновляет выбранные программы.
/// Своего апдейтера и фоновой проверки внутри клиента нет.
internal static class Updater
{
    public const string SetupFileName = "SiaSetup.exe";

    /// Найденный путь к единственному универсальному установщику: для штатного
    /// C:\SiaGlobe\CORE-SIADESK\SiaDeskClient\ это C:\SiaGlobe\SiaSetup.exe.
    public static string SetupPath
    {
        get
        {
            var appDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            var package = Directory.GetParent(appDir);
            for (var folder = package; folder is not null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, SetupFileName);
                if (File.Exists(candidate)) return candidate;
            }
            return Path.Combine(package?.FullName ?? appDir, SetupFileName);
        }
    }

    /// <summary>Открыть универсальный SiaSetup и вернуть результат попытки.</summary>
    public static UpdaterLaunchResult TryStart()
    {
        string setupPath = SetupPath;
        try
        {
            if (!File.Exists(setupPath))
            {
                Program.Log("обновление: не найден универсальный установщик " + setupPath);
                return new UpdaterLaunchResult(false, true, null, setupPath);
            }

            string dir = Path.GetDirectoryName(setupPath) ?? AppContext.BaseDirectory;
            Program.Log("обновление: запускаю универсальный SiaSetup " + setupPath);
            Process? process = Process.Start(new ProcessStartInfo(setupPath)
            {
                WorkingDirectory = dir,
                UseShellExecute = true
            });
            if (process is null)
            {
                Program.Log("обновление: Process.Start(SiaSetup) вернул null");
                return new UpdaterLaunchResult(false, false, "Process.Start returned null", setupPath);
            }
            return new UpdaterLaunchResult(true, false, null, setupPath);
        }
        catch (Exception ex)
        {
            Program.Log("обновление: ошибка запуска SiaSetup " + setupPath + ": " + ex.Message);
            return new UpdaterLaunchResult(false, false, ex.Message, setupPath);
        }
    }
}
