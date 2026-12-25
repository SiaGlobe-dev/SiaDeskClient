/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Один файл копирования: откуда взять и куда положить (путь внутри копирования).
public readonly record struct CopyItem(string Source, string Relative, long Size);

/// План копирования — что именно поедет, известно ДО первого байта:
/// направление, обе папки, файлы, папки (в том числе пустые) и общий объём.
public sealed record CopyPlan(
    string Direction,
    string Source,
    string Target,
    IReadOnlyList<CopyItem> Files,
    IReadOnlyList<string> Folders,
    long Bytes)
{
    public bool IsUpload => Direction.StartsWith("client", StringComparison.OrdinalIgnoreCase);

    public int Count => Files.Count;

    /// «Клиент → Сервер · D:\Док → C:\Обмен · файлов 12, 8,4 МБ» — одной строкой.
    public string Head => FileCopy.Label(Direction) + " · " + Source + " → " + Target +
                          " · файлов " + Files.Count +
                          (Folders.Count > 0 ? ", папок " + Folders.Count : "") +
                          ", " + FileCopy.Human(Bytes);
}

/// Ход копирования: какой файл, который по счёту и сколько уже прошло.
public readonly record struct CopyProgress(int Index, int Count, string Name, long Done, long Total);

/// Итог копирования. Failures — причины, по которым файлы не поехали:
/// молча пропускать нельзя, иначе «скопировалось много, а легло одно».
public sealed record CopyReport(
    string Direction,
    string Target,
    int Copied,
    int Total,
    long Bytes,
    IReadOnlyList<string> Failures,
    bool Cancelled)
{
    public bool Ok => !Cancelled && Failures.Count == 0 && Copied == Total;

    public string Text
    {
        get
        {
            var text = Cancelled
                ? "остановлено: " + Copied + " из " + Total
                : "готово: " + Copied + " из " + Total + " файлов, " + FileCopy.Human(Bytes);

            return Failures.Count > 0 ? text + " · не удалось " + Failures.Count : text;
        }
    }
}

/// Один движок копирования на всю программу: и проводник, и проверки без мышки.
/// Направление, цель и список файлов заданы планом; здесь только перенос,
/// честный счёт и причины отказов. Никакой статики в UI: файлы — в сервисе.
public static class FileCopy
{
    /// План «этот ПК → сервер»: обходим выбранное на диске.
    public static CopyPlan PlanLocal(string direction, string source, string target)
    {
        var files = new List<CopyItem>();
        var folders = new List<string>();

        var rootName = NameOf(source);

        if (Directory.Exists(source))
        {
            WalkLocal(source, rootName, files, folders, rootName);
        }
        else if (File.Exists(source))
        {
            files.Add(new CopyItem(source, rootName, LengthOf(source)));
        }

        return new CopyPlan(direction, source, target, files, folders, files.Sum(file => file.Size));
    }

    /// План «сервер → этот ПК»: обходим выбранное по списку службы.
    public static CopyPlan PlanRemote(ServerFs server, string direction, string source, string target)
    {
        var files = new List<CopyItem>();
        var folders = new List<string>();

        var rootName = NameOf(source);
        var listing = server.List(source);

        if (listing is null)
        {
            // Одиночный файл: список папки не нужен, берём сам путь.
            files.Add(new CopyItem(source, rootName, 0));
            return new CopyPlan(direction, source, target, files, folders, 0);
        }

        WalkRemote(server, source, rootName, files, folders, rootName);
        return new CopyPlan(direction, source, target, files, folders, files.Sum(file => file.Size));
    }

    /// Перенос по плану. Идём до конца даже при отказах: каждый файл отдельно,
    /// причины собираем и возвращаем — человек видит, что именно не поехало.
    public static async Task<CopyReport> RunAsync(ServerFs? server, CopyPlan plan,
        IProgress<CopyProgress>? progress = null, CancellationToken token = default)
    {
        var failures = new List<string>();
        var copied = 0;
        long bytes = 0;

        if (plan.IsUpload && server is null)
            return new CopyReport(plan.Direction, plan.Target, 0, plan.Files.Count, 0,
                new[] { "сервер не подключён" }, false);

        await Task.Run(() =>
        {
            // Папки — до файлов: пустые папки тоже должны приехать.
            foreach (var folder in plan.Folders)
            {
                if (token.IsCancellationRequested) return;

                var local = Path.Combine(plan.Target, folder);

                try
                {
                    if (plan.IsUpload) server!.MakeDir(Combine(plan.Target, folder));
                    else Directory.CreateDirectory(local);
                }
                catch (Exception ex)
                {
                    failures.Add(folder + " — " + ex.Message);
                }
            }

            var index = 0;

            foreach (var file in plan.Files)
            {
                if (token.IsCancellationRequested) return;
                index++;

                progress?.Report(new CopyProgress(index, plan.Files.Count, file.Relative, bytes, plan.Bytes));

                try
                {
                    var result = plan.IsUpload
                        ? server!.PutFile(Combine(plan.Target, file.Relative), file.Source, token)
                        : server!.DownloadToFile(file.Source, Path.Combine(plan.Target, file.Relative), token);

                    if (result.Ok)
                    {
                        copied++;
                        bytes += result.Size;
                    }
                    else
                    {
                        failures.Add(file.Relative + " — " + result.Error);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    failures.Add(file.Relative + " — " + ex.Message);
                }

                progress?.Report(new CopyProgress(index, plan.Files.Count, file.Relative, bytes, plan.Bytes));
            }
        }, token).ConfigureAwait(false);

        return new CopyReport(plan.Direction, plan.Target, copied, plan.Files.Count, bytes,
            failures, token.IsCancellationRequested);
    }

    /// Размер по-человечески: «84,2 МБ», «512 КБ».
    public static string Human(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024 / 1024).ToString("0.0") + " ГБ";
        if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " МБ";
        if (bytes >= 1024) return (bytes / 1024).ToString("0") + " КБ";

        return bytes + " Б";
    }

    /// Направление словами: без английского в интерфейсе (директива 32).
    public static string Label(string direction)
        => direction.StartsWith("client", StringComparison.OrdinalIgnoreCase)
            ? "Клиент → Сервер"
            : "Сервер → Клиент";

    /// Направление машинное — по нему решаем, откуда берём файлы.
    public static string Machine(bool upload) => upload ? "client-to-server" : "server-to-client";

    // ------------------------------------------------------------ обход

    private static void WalkLocal(string folder, string relative, List<CopyItem> files,
        List<string> folders, string root)
    {
        string[] dirs;
        string[] here;

        try
        {
            dirs = Directory.GetDirectories(folder);
            here = Directory.GetFiles(folder);
        }
        catch
        {
            return;
        }

        if (relative.Length > 0 && dirs.Length == 0 && here.Length == 0) folders.Add(relative);

        foreach (var file in here)
            files.Add(new CopyItem(file, relative + "\\" + Path.GetFileName(file), LengthOf(file)));

        foreach (var dir in dirs)
            WalkLocal(dir, relative + "\\" + Path.GetFileName(dir), files, folders, root);
    }

    private static void WalkRemote(ServerFs server, string folder, string relative, List<CopyItem> files,
        List<string> folders, string root)
    {
        var listing = server.List(folder);
        if (listing is null) return;

        if (relative.Length > 0 && listing.Dirs.Count == 0 && listing.Files.Count == 0)
            folders.Add(relative);

        foreach (var file in listing.Files)
            files.Add(new CopyItem(file.Path, relative + "\\" + file.Name, file.Size));

        foreach (var dir in listing.Dirs)
            WalkRemote(server, dir.Path, relative + "\\" + dir.Name, files, folders, root);
    }

    private static string NameOf(string path)
    {
        var trimmed = (path ?? "").TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);

        return name.Length > 0 ? name : trimmed;
    }

    private static string Combine(string folder, string name) => folder.TrimEnd('\\') + "\\" + name;

    private static long LengthOf(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }
}
