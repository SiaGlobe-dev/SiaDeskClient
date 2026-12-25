/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Команда командной строки: проверки без мышки (паспорт буфера, отправка на сервер).
/// Каждая команда сама решает, её ли это ключ, и возвращает код выхода.
public interface ICliCommand
{
    bool CanRun(string[] args);
    int Run(string[] args);
}

/// --clip-passport [--send]: прочитать буфер Windows и создать PASSPORT.JSON.
public sealed class ClipPassportCommand : ICliCommand
{
    private readonly ILogger _log;
    private readonly IClipboardService _clipboard;

    public ClipPassportCommand(ILogger log, IClipboardService clipboard)
    {
        _log = log;
        _clipboard = clipboard;
    }

    public bool CanRun(string[] args) => args.Length >= 1 && args[0] == "--clip-passport";

    public int Run(string[] args)
    {
        try
        {
            var send = Array.IndexOf(args, "--send") >= 0;
            var result = _clipboard.CopyClipboardAsync(send).GetAwaiter().GetResult();

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "passport_done.txt"), result.Text);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            _log.Error("--clip-passport: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --passport <путь;путь>: собрать PASSPORT.JSON из указанных путей.
public sealed class PassportCommand : ICliCommand
{
    private readonly ILogger _log;
    private readonly IClipboardService _clipboard;

    public PassportCommand(ILogger log, IClipboardService clipboard)
    {
        _log = log;
        _clipboard = clipboard;
    }

    public bool CanRun(string[] args) => args.Length >= 2 && args[0] == "--passport";

    public int Run(string[] args)
    {
        try
        {
            var paths = args[1].Split(';', StringSplitOptions.RemoveEmptyEntries);
            var result = _clipboard.SavePassportAsync(paths).GetAwaiter().GetResult();

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "passport_done.txt"), result.Text);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            _log.Error("--passport: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --clip-send <сервер> <токен> <путь;путь>: паспорт → файл → отправка на сервер.
public sealed class ClipSendCommand : ICliCommand
{
    private readonly ILogger _log;
    private readonly IClipboardService _clipboard;

    public ClipSendCommand(ILogger log, IClipboardService clipboard)
    {
        _log = log;
        _clipboard = clipboard;
    }

    public bool CanRun(string[] args) => args.Length >= 4 && args[0] == "--clip-send";

    public int Run(string[] args)
    {
        try
        {
            _clipboard.Attach(args[1], args[2]);

            var paths = args[3].Split(';', StringSplitOptions.RemoveEmptyEntries);
            var result = _clipboard.SendPassportAsync(paths).GetAwaiter().GetResult();

            _log.Info("--clip-send: " + result.Text);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "clip_send.txt"), result.Text);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            _log.Error("--clip-send: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --copy <сервер> <токен> <to-server|to-client> <откуда> <куда>: копирование
/// проводника без мышки. Работает той же машиной копирования, что и окно, —
/// проверяется ровно то, что делает человек. Итог — copy_result.txt рядом с exe.
public sealed class CopyCommand : ICliCommand
{
    private readonly ILogger _log;

    public CopyCommand(ILogger log) => _log = log;

    public bool CanRun(string[] args) => args.Length >= 6 && args[0] == "--copy";

    public int Run(string[] args)
    {
        try
        {
            var server = new ServerFs(args[1], args[2]);
            var upload = args[3].StartsWith("to-server", StringComparison.OrdinalIgnoreCase) ||
                         args[3].Equals("server", StringComparison.OrdinalIgnoreCase);

            var plan = upload
                ? FileCopy.PlanLocal(FileCopy.Machine(true), args[4], args[5])
                : FileCopy.PlanRemote(server, FileCopy.Machine(false), args[4], args[5]);

            var report = FileCopy.RunAsync(server, plan, null, CancellationToken.None)
                .GetAwaiter().GetResult();

            var text = new StringBuilder();
            text.AppendLine("план: " + plan.Head);
            text.AppendLine("итог: " + report.Text);

            foreach (var problem in report.Failures) text.AppendLine("не скопировано: " + problem);

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "copy_result.txt"), text.ToString(),
                new UTF8Encoding(false));

            _log.Info("--copy: " + report.Text);
            return report.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            _log.Error("--copy: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --fetch <сервер> <токен>: забрать с сервера то, что там скопировали.
/// Проверка приёма без мышки: паспорт, файлы, буфер. Итог — fetch_result.txt.
public sealed class ClipFetchCommand : ICliCommand
{
    private readonly ILogger _log;
    private readonly IClipboardService _clipboard;

    public ClipFetchCommand(ILogger log, IClipboardService clipboard)
    {
        _log = log;
        _clipboard = clipboard;
    }

    public bool CanRun(string[] args) => args.Length >= 3 && args[0] == "--fetch";

    public int Run(string[] args)
    {
        try
        {
            _clipboard.Attach(args[1], args[2]);

            var result = _clipboard.FetchAsync().GetAwaiter().GetResult();

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "fetch_result.txt"), result.Text,
                new UTF8Encoding(false));

            _log.Info("--fetch: " + result.Text);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            _log.Error("--fetch: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --lan: обойти подсеть и положить таблицу в lan_scan.txt рядом с exe.
public sealed class LanScanCommand : ICliCommand
{
    private readonly ILanScanner _scanner;
    private readonly ILogger _log;

    public LanScanCommand(ILanScanner scanner, ILogger log)
    {
        _scanner = scanner;
        _log = log;
    }

    public bool CanRun(string[] args) => args.Length >= 1 && args[0] == "--lan";

    public int Run(string[] args)
    {
        try
        {
            var hosts = _scanner.ScanAsync(null, null, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

            var text = new System.Text.StringBuilder();
            text.AppendLine("Подсеть: " + _scanner.SubnetText + " · устройств: " + hosts.Count);
            text.AppendLine("IP\tИмя\tТип\tMAC\tПорты\tМодель\tОтклик\tПроизводитель");

            foreach (var host in hosts)
                text.AppendLine(string.Join('\t', host.Ip, host.HostText, host.KindText, host.MacText,
                    host.Ports, host.ModelText, host.RttText, host.VendorText));

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "lan_scan.txt"), text.ToString(),
                new System.Text.UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            ScanLog.Write("--lan: ошибка " + ex.GetType().Name + ": " + ex.Message);
            _log.Error("--lan: " + ex.Message, ex);
            return 1;
        }
    }
}

/// --snmp <ip>: спросить описание устройства по SNMP (проверка принтеров без мышки).
public sealed class SnmpProbeCommand : ICliCommand
{
    private readonly ILogger _log;

    public SnmpProbeCommand(ILogger log) => _log = log;

    public bool CanRun(string[] args) => args.Length >= 2 && args[0] == "--snmp";

    public int Run(string[] args)
    {
        try
        {
            var ip = args[1];
            var lines = new System.Text.StringBuilder();
            lines.AppendLine("SNMP " + ip);

            foreach (var (community, version) in new[] { ("public", 0), ("public", 1), ("private", 0) })
            {
                var text = Snmp.GetAsync(ip, Snmp.SysDescr, 1500, System.Threading.CancellationToken.None,
                    community, version).GetAwaiter().GetResult();

                lines.AppendLine(community + " v" + (version == 0 ? "1" : "2c") + ": " + (text ?? "нет ответа"));
            }

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "snmp_probe.txt"), lines.ToString(),
                new System.Text.UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            _log.Error("--snmp: " + ex.Message, ex);
            return 1;
        }
    }
}
/// --mdns [ip]: имена принтеров из mDNS (для проверки и съёма модели).
public sealed class MdnsProbeCommand : ICliCommand
{
    private readonly ILogger _log;

    public MdnsProbeCommand(ILogger log) => _log = log;

    public bool CanRun(string[] args) => args.Length >= 1 && args[0] == "--mdns";

    public int Run(string[] args)
    {
        try
        {
            var names = Mdns.PrinterNamesAsync(2500, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

            var text = new System.Text.StringBuilder();
            text.AppendLine("mDNS: принтеров " + names.Count);
            foreach (var pair in names) text.AppendLine(pair.Key + "\t" + pair.Value);

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "mdns_probe.txt"), text.ToString(),
                new System.Text.UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            _log.Error("--mdns: " + ex.Message, ex);
            return 1;
        }
    }
}
/// --ssdp: модели роутеров и точек доступа из UPnP.
public sealed class SsdpProbeCommand : ICliCommand
{
    private readonly ILogger _log;

    public SsdpProbeCommand(ILogger log) => _log = log;

    public bool CanRun(string[] args) => args.Length >= 1 && args[0] == "--ssdp";

    public int Run(string[] args)
    {
        try
        {
            var found = Ssdp.RouterModelsAsync(2500, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

            var text = new System.Text.StringBuilder();
            text.AppendLine("SSDP: устройств " + found.Count);
            foreach (var pair in found) text.AppendLine(pair.Key + "\t" + pair.Value);

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ssdp_probe.txt"), text.ToString(),
                new System.Text.UTF8Encoding(false));
            return 0;
        }
        catch (Exception ex)
        {
            _log.Error("--ssdp: " + ex.Message, ex);
            return 1;
        }
    }
}
