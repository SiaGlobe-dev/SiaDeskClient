/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Text;

namespace SiaDeskClient.Services;

/// Отдельный журнал сетевого сканера: видно, какие этапы шли и что ответило.
/// Лежит рядом с exe (имя с «сканер»), чтобы не мешать основному журналу программы.
public static class ScanLog
{
    private const string FileName = "SiaDeskClient-scanner.log";
    private static readonly object Gate = new();

    public static string PathFile { get; } = Resolve();

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                File.AppendAllText(PathFile, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + text + Environment.NewLine,
                    new UTF8Encoding(false));
            }
        }
        catch
        {
            // Журнал не должен ронять скан.
        }
    }

    private static string Resolve()
    {
        try
        {
            var nextToExe = Path.Combine(AppContext.BaseDirectory, FileName);
            var probe = nextToExe + ".probe";
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return nextToExe;
        }
        catch
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SiaGlobe", "SiaDeskClient");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, FileName);
        }
    }
}
