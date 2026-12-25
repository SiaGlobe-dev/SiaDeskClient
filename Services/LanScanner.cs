/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SiaDeskClient.Models;

namespace SiaDeskClient.Services;

/// Сетевой сканер: обходит свою подсеть /24 и рассказывает, что за устройства
/// в ней живут. Всё только чтение — никуда не подключается с паролями.
public interface ILanScanner
{
    /// Своя подсеть в виде «192.168.4.*» — для подписи в окне.
    string SubnetText { get; }

    /// found — каждый найденный хост сразу, чтобы окно показывало его без ожидания конца.
    Task<IReadOnlyList<LanHost>> ScanAsync(IProgress<ScanProgress>? progress,
        IProgress<LanHost>? found, CancellationToken token);
}

public sealed class LanScanner : ILanScanner
{
    /// Порты, по которым узнаём устройство. SiaDesk — 48951…48960.
    private static readonly int[] ProbePorts = { 22, 80, 443, 445, 3389, 9100, 631, 515, 48803 };

    /// Порт службы SiaDesk, которая слушает локальную сеть (0.0.0.0).
    private const int SiaDeskServicePort = 48803;

    private readonly ILogger _log;
    private readonly ISadpScanner _sadp;
    private readonly HttpClient _http;
    private readonly string _localIp;
    private readonly string _gateway;

    public LanScanner(ILogger log, ISadpScanner sadp)
    {
        _log = log;
        _sadp = sadp;
        _http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
        _localIp = LocalIp();
        _gateway = Gateway();
    }

    public string SubnetText
    {
        get
        {
            var prefix = SubnetPrefix(_localIp);
            return prefix.Length > 0 ? prefix + ".*" : "не удалось определить";
        }
    }

    public async Task<IReadOnlyList<LanHost>> ScanAsync(IProgress<ScanProgress>? progress,
        IProgress<LanHost>? live, CancellationToken token)
    {
        var prefix = SubnetPrefix(_localIp);
        if (prefix.Length == 0) return Array.Empty<LanHost>();

        ScanLog.Write("скан: старт, подсеть " + prefix + ".*, свой IP " + _localIp + ", шлюз " + _gateway);

        var addresses = Enumerable.Range(1, 254).Select(i => prefix + "." + i).ToArray();
        var found = new List<LanHost>();
        var done = 0;


        using var gate = new SemaphoreSlim(48);

        var tasks = addresses.Select(async ip =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var host = await ProbeAsync(ip, _gateway, token).ConfigureAwait(false);
                if (host is not null)
                {
                    lock (found) found.Add(host);
                    live?.Report(host);
                }
            }
            finally
            {
                gate.Release();
                var step = Interlocked.Increment(ref done);
                progress?.Report(new ScanProgress("subnet", step, addresses.Length, false));
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        ScanLog.Write("скан: сетка проверена, найдено " + found.Count);

        // Второй этап: камеры и регистраторы Hikvision/HiWatch по мультикасту.
        progress?.Report(new ScanProgress("sadp", 0, 0, true));

        ScanLog.Write("скан: этап SADP");

        IReadOnlyList<LanHost> hik;
        try
        {
            hik = await _sadp.ScanAsync(2500, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ScanLog.Write("скан: SADP не удался — " + ex.GetType().Name + ": " + ex.Message);
            hik = Array.Empty<LanHost>();
        }

        ScanLog.Write("скан: SADP дал устройств " + hik.Count);

        foreach (var device in hik)
        {
            var known = found.FirstOrDefault(h => h.Ip == device.Ip);
            if (known is null)
            {
                found.Add(device);
                live?.Report(device);
                continue;
            }

            // Камеру уже видели обходом — дополняем моделью, серийником и MAC.
            var merged = known with
            {
                Kind = device.Kind,
                Model = device.Model,
                Serial = device.Serial,
                Activated = device.Activated,
                Mac = known.Mac.Length > 0 ? known.Mac : device.Mac,
                Vendor = device.Vendor
            };

            found[found.IndexOf(known)] = merged;
            live?.Report(merged);
        }

        // Модели роутеров и точек доступа из UPnP (SSDP) — там, где SNMP закрыт.
        try
        {
            var routers = await Ssdp.RouterModelsAsync(2000, token).ConfigureAwait(false);
            if (routers.Count > 0)
            {
                for (var i = 0; i < found.Count; i++)
                {
                    var host = found[i];
                    if (host.Model.Length > 0) continue;
                    if (!routers.TryGetValue(host.Ip, out var model) || model.Length == 0) continue;

                    var enriched = host with
                    {
                        Model = model,
                        Kind = host.IsGateway ? "роутер (шлюз)" : "роутер / точка доступа"
                    };

                    found[i] = enriched;
                    live?.Report(enriched);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ScanLog.Write("скан: SSDP не удался — " + ex.GetType().Name + ": " + ex.Message);
        }

        // Имена принтеров по mDNS: модель в TXT-записи «ty=», если SNMP у принтера закрыт.
        try
        {
            var printers = await Mdns.PrinterNamesAsync(2000, token).ConfigureAwait(false);
            if (printers.Count > 0)
            {
                for (var i = 0; i < found.Count; i++)
                {
                    var host = found[i];
                    if (host.Kind != "принтер" || host.Model.Length > 0) continue;
                    if (!printers.TryGetValue(host.Ip, out var model) || model.Length == 0) continue;

                    var enriched = host with { Model = model };
                    found[i] = enriched;
                    live?.Report(enriched);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ScanLog.Write("скан: mDNS не удался — " + ex.GetType().Name + ": " + ex.Message);
        }

        ScanLog.Write("скан: готово, устройств " + found.Count);
        _log.Info("сетевой сканер: найдено устройств — " + found.Count + " в " + prefix + ".*");
        return found.OrderBy(h => IpToLong(h.Ip)).ToArray();
    }

    private async Task<LanHost?> ProbeAsync(string ip, string gateway, CancellationToken token)
    {
        var rtt = await PingAsync(ip, token).ConfigureAwait(false);

        // Не отвечает на ping — но может быть живым: пробуем пару портов.
        if (rtt <= 0 && !await AnyPortAsync(ip, new[] { 445, 80, 3389 }, token).ConfigureAwait(false))
            return null;

        var mac = await Task.Run(() => MacOf(ip), token).ConfigureAwait(false);
        var vendor = VendorOf(mac);
        var serial = "";

        var ports = new List<int>();
        foreach (var port in ProbePorts)
            if (await PortAsync(ip, port, token).ConfigureAwait(false))
                ports.Add(port);

        var siaPort = await SiaDeskPortAsync(ip, token).ConfigureAwait(false);
        var isGateway = ip == gateway;

        // Веб-интерфейс роутеров/точек доступа часто выдаёт бренд без пароля.
        var brand = "";
        if ((ports.Contains(80) || ports.Contains(443)) && !ports.Contains(445) && !ports.Contains(3389)
            && siaPort == 0)
        {
            try
            {
                brand = await WebBrandAsync(ip, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                ScanLog.Write("скан: бренд " + ip + " — " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        var kind = Classify(isGateway, ports, siaPort > 0, brand.Length > 0);
        if (brand.Length > 0) vendor = brand;
        var name = await HostNameAsync(ip, token).ConfigureAwait(false);

        // Принтер: точную модель спрашиваем по SNMP (sysDescr), запасной — hrDeviceDescr.
        var model = "";
        if (kind == "принтер")
        {
            // Модель принтера: hrDeviceDescr, потом sysDescr, потом IPP.
            model = await Snmp.GetAsync(ip, Snmp.HrDeviceDescr, 900, token).ConfigureAwait(false) ?? "";
            if (model.Length == 0)
                model = await Snmp.GetAsync(ip, Snmp.SysDescr, 900, token).ConfigureAwait(false) ?? "";
            if (model.Length == 0 && ports.Contains(631))
                model = await Ipp.ModelAsync(ip, 1200, token).ConfigureAwait(false) ?? "";

            model = CleanModel(model);

            // Серийник и производитель — оттуда же, из SNMP.
            serial = await Snmp.GetAsync(ip, Snmp.PrinterSerial, 900, token).ConfigureAwait(false) ?? "";
            serial = CleanModel(serial);

            var byModel = VendorFromModel(model);
            if (byModel.Length > 0) vendor = byModel;
        }

        return new LanHost
        {
            Ip = ip,
            Mac = mac,
            HostName = name,
            Kind = kind,
            Ports = string.Join(", ", ports),
            IsSiaDesk = siaPort > 0,
            IsGateway = isGateway,
            Rtt = rtt,
            Model = model,
            Serial = serial,
            Vendor = vendor
        };
    }

    private static string Classify(bool gateway, List<int> ports, bool siaDesk, bool routerLike)
    {
        if (gateway) return "роутер (шлюз)";
        if (routerLike) return "роутер / точка доступа";
        if (ports.Contains(9100) || ports.Contains(631) || ports.Contains(515)) return "принтер";
        if (ports.Contains(445) || ports.Contains(3389)) return siaDesk ? "ПК" : "ПК (Windows)";
        if (ports.Contains(22)) return "ПК (Linux)";
        if (ports.Contains(80) || ports.Contains(443)) return "веб-устройство";
        return "устройство";
    }

    private static async Task<long> PingAsync(string ip, CancellationToken token)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(IPAddress.Parse(ip), 350).WaitAsync(token).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static async Task<bool> AnyPortAsync(string ip, IEnumerable<int> ports, CancellationToken token)
    {
        foreach (var port in ports)
            if (await PortAsync(ip, port, token).ConfigureAwait(false))
                return true;
        return false;
    }

    private static async Task<bool> PortAsync(string ip, int port, CancellationToken token)
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(IPAddress.Parse(ip), port);
            var finished = await Task.WhenAny(connect, Task.Delay(300, token)).ConfigureAwait(false);
            return finished == connect && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// Есть ли на этом ПК служба SiaDesk: она слушает сеть на своём порту.
    private async Task<int> SiaDeskPortAsync(string ip, CancellationToken token)
        => await PortAsync(ip, SiaDeskServicePort, token).ConfigureAwait(false) ? SiaDeskServicePort : 0;

    private static async Task<string> HostNameAsync(string ip, CancellationToken token)
    {
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(600), token);
            return ShortName((await lookup.ConfigureAwait(false)).HostName);
        }
        catch
        {
            return "";
        }
    }

    /// Обратный DNS на роутерах часто отдаёт «ts2.local» — оставляем только имя ПК.
    private static string ShortName(string host)
    {
        var text = (host ?? "").Trim().TrimEnd('.');
        foreach (var suffix in new[] { ".localdomain", ".local", ".lan", ".home", ".workgroup" })
        {
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return text[..^suffix.Length];
        }

        return text;
    }

    /// Описание принтера приходит многострочным — оставляем одну строку без лишних пробелов.
    private static string OneLine(string text)
    {
        var line = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        while (line.Contains("  ")) line = line.Replace("  ", " ");
        return line.Length > 120 ? line[..120] : line;
    }
    /// Xerox дописывает «;Sys SW Version …» — оставляем только модель.
    private static string CleanModel(string text)
    {
        var line = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        var semi = line.IndexOf(';');
        if (semi > 0) line = line[..semi].Trim();
        while (line.Contains("  ")) line = line.Replace("  ", " ");
        return line.Length > 120 ? line[..120] : line;
    }

    /// Производитель по модели: MAC-таблица врёт (Xerox числился как HP).
    private static string VendorFromModel(string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.Contains("xerox")) return "Xerox";
        if (m.Contains("kyocera")) return "Kyocera";
        if (m.Contains("canon")) return "Canon";
        if (m.Contains("brother")) return "Brother";
        if (m.Contains("epson")) return "Epson";
        if (m.Contains("ricoh")) return "Ricoh";
        if (m.Contains("sharp")) return "Sharp";
        if (m.Contains("konica") || m.Contains("minolta")) return "Konica Minolta";
        if (m.Contains("hewlett") || m.Contains("hp ")) return "Hewlett-Packard";
        return "";
    }
    /// Бренд по HTML страницы входа: TP-Link, Keenetic, MikroTik и т. д.
    private static async Task<string> WebBrandAsync(string ip, CancellationToken token)
    {
        var pages = new[] { "http://" + ip + "/", "http://" + ip + "/webpages/" };
        var brands = new (string Marker, string Name)[]
        {
            ("tp-link", "TP-Link"), ("archer", "TP-Link"), ("deco", "TP-Link"), ("omada", "TP-Link"),
            ("keenetic", "Keenetic"), ("mikrotik", "MikroTik"), ("routeros", "MikroTik"),
            ("ubiquiti", "Ubiquiti"), ("unifi", "Ubiquiti"), ("asus", "ASUS"), ("zyxel", "Zyxel"),
            ("d-link", "D-Link"), ("huawei", "Huawei"), ("cisco", "Cisco"), ("tenda", "Tenda"),
            ("netis", "Netis"), ("totolink", "TOTOLINK")
        };

        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

        foreach (var page in pages)
        {
            try
            {
                var html = await client.GetStringAsync(page, token).ConfigureAwait(false);
                var lowered = html.ToLowerInvariant();

                foreach (var brand in brands)
                    if (lowered.Contains(brand.Marker)) return brand.Name;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Страница не отдалась — пробуем следующую.
            }
        }

        return "";
    }
    // ------------------------------------------------------------ сеть и MAC

    private static string LocalIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string SubnetPrefix(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? parts[0] + "." + parts[1] + "." + parts[2] : "";
    }

    private static string Gateway()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;

                foreach (var address in ni.GetIPProperties().GatewayAddresses)
                {
                    var ip = address.Address?.ToString() ?? "";
                    if (ip.Length > 6 && ip != "0.0.0.0") return ip;
                }
            }
        }
        catch
        {
            // Без шлюза сканер работает: просто не подсветит роутер.
        }

        return "";
    }

    private static long IpToLong(string ip)
    {
        var bytes = IPAddress.TryParse(ip, out var address) ? address.GetAddressBytes() : new byte[4];
        return ((long)bytes[0] << 24) | ((long)bytes[1] << 16) | ((long)bytes[2] << 8) | bytes[3];
    }

    /// MAC через ARP: SendARP спрашивает соседа по IP, ответ приходит из кэша Windows.
    private static string MacOf(string ip)
    {
        try
        {
            var address = BitConverter.ToInt32(IPAddress.Parse(ip).GetAddressBytes(), 0);
            var mac = new byte[6];
            var length = mac.Length;

            if (SendARP(address, 0, mac, ref length) != 0 || length == 0) return "";

            var text = new StringBuilder();
            for (var i = 0; i < length; i++)
            {
                if (i > 0) text.Append('-');
                text.Append(mac[i].ToString("X2"));
            }

            return text.ToString();
        }
        catch
        {
            return "";
        }
    }

    /// Производитель по первым байтам MAC. Небольшая таблица — самые частые в офисах.
    private static string VendorOf(string mac)
    {
        if (mac.Length < 8) return "";

        var prefix = mac[..8].Replace("-", "").ToUpperInvariant();

        return prefix switch
        {
            "001B63" or "3C22FB" or "F0DBE2" or "A4C3F0" => "Apple",
            "001DD9" or "0024E8" or "6CC217" or "9C934E" => "Hewlett-Packard",
            "00266B" or "A46C2A" or "B0C554" => "Canon",
            "0026AB" or "44D244" or "649B8F" => "Epson",
            "106F3F" or "C0EEFB" => "TP-Link",
            "00307D" or "0024A5" => "Cisco",
            "001E58" or "30B5C2" => "D-Link",
            "001C4A" or "2C3A4E" => "MikroTik",
            "04D4C4" or "00A0A2" => "Keenetic",
            "00E04C" or "00F0E4" => "Realtek",
            "001B21" or "081196" => "Intel",
            "3CAA3F" or "D850E6" => "ASUS",
            "8CF9C9" or "B0C0E5" => "Xiaomi",
            "24A43C" or "C82A14" => "Samsung",
            _ => ""
        };
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(int destIp, int srcIp, byte[] macAddr, ref int physicalAddrLen);
}
