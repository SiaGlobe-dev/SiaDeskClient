/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace SiaDeskClient;

/// Проверка обновлений через SiaUpdater.exe рядом с программой.
/// Адрес магазина программа НЕ знает и не передаёт: SiaUpdater ищет его сам
/// (свой адрес в поле «Локальный магазин» → кэш → этот ПК → имя ПК → подсеть),
/// а не нашёл — берёт с сайта. Свой адрес в программе держать нельзя: смена сети его ломает.
internal static class Updater
{
    /// Проверить обновление в фоне (окно SiaUpdater появится, только если есть новее).
    public static void CheckAtStartup()
    {
        _ = Task.Run(async () =>
        {
            // Дать программе спокойно стартовать.
            await Task.Delay(TimeSpan.FromSeconds(6));
            Start(silent: true);
        });
    }

    /// Запустить проверку (silent = не показывать окно, если обновления нет).
    public static void Start(bool silent)
    {
        try
        {
            var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            var updater = Path.Combine(dir, "SiaUpdater.exe");
            if (!File.Exists(updater))
            {
                Program.Log("обновление: рядом нет SiaUpdater.exe");
                return;
            }

            var exe = Path.GetFileName(Environment.ProcessPath ?? "SiaDeskClient.exe");
            var args = "--check --id " + AppInfo.Name +
                       " --dir \"" + dir + "\"" +
                       " --exe \"" + exe + "\"" +
                       " --pid " + Environment.ProcessId +
                       " --version " + AppInfo.Version +
                       " --mode " + AppInfo.Build +
                       " --name \"" + AppInfo.Name + "\"" +
                       " --kill \"" + exe + "\" --log";

            // При старте ставим обновление без лишних щелчков (окно покажет прогресс),
            // при ручной проверке — показываем окно с кнопкой.
            args += silent ? " --auto" : " --show";

            Program.Log("обновление: SiaUpdater " + args);

            Process.Start(new ProcessStartInfo(updater, args)
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch (Exception ex)
        {
            Program.Log("обновление: " + ex.Message);
        }
    }
}