/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using SiaDeskClient.Models;

namespace SiaDeskClient.Services;

/// Протокол SADP (Search Active Devices Protocol) — так находят камеры и
/// видеорегистраторы Hikvision / HiWatch. Ответ приходит по UDP-мультикасту,
/// поэтому устройство видно даже в чужой подсети.
public interface ISadpScanner
{
    Task<IReadOnlyList<LanHost>> ScanAsync(int timeoutMs, CancellationToken token);
}

public sealed class SadpScanner : ISadpScanner
{
    private const string MulticastAddress = "239.255.255.250";
    private const int SadpPort = 37020;

    private readonly ILogger _log;

    public SadpScanner(ILogger log) => _log = log;

    public async Task<IReadOnlyList<LanHost>> ScanAsync(int timeoutMs, CancellationToken token)
    {
        var found = new Dictionary<string, LanHost>(StringComparer.OrdinalIgnoreCase);
        var uuid = Guid.NewGuid().ToString().ToUpperInvariant();
        var probe = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><Probe><Uuid>{uuid}</Uuid><Types>inquiry</Types></Probe>";
        var probeBytes = Encoding.UTF8.GetBytes(probe);

        ScanLog.Write("SADP: старт, таймаут " + timeoutMs + " мс");

        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        var endpoint = new IPEndPoint(IPAddress.Parse(MulticastAddress), SadpPort);

        // Просим по всем рабочим интерфейсам: в офисе бывает и Wi-Fi, и провод, и VPN.
        var sent = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || !ni.SupportsMulticast) continue;

            foreach (var unicast in ni.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;

                try
                {
                    udp.Client.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.MulticastInterface,
                        unicast.Address.GetAddressBytes());

                    await udp.SendAsync(probeBytes, probeBytes.Length, endpoint).ConfigureAwait(false);
                    sent++;
                }
                catch
                {
                    // Интерфейс не умеет мультикаст — это нормально.
                }
            }
        }

        // Некоторые сети режут мультикаст — пробуем ещё широковещательный запрос.
        var broadcastSent = 0;
        foreach (var target in new[] { "255.255.255.255", SubnetBroadcast() })
        {
            if (target.Length == 0) continue;

            try
            {
                var broadcast = new IPEndPoint(IPAddress.Parse(target), SadpPort);
                await udp.SendAsync(probeBytes, probeBytes.Length, broadcast).ConfigureAwait(false);
                broadcastSent++;
            }
            catch
            {
                // Широковещание может быть запрещено — не беда.
            }
        }

        ScanLog.Write("SADP: запрос отправлен через интерфейсов — " + sent + ", broadcast — " + broadcastSent);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs);

        try
        {
            while (!timeout.IsCancellationRequested)
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                var host = Parse(Encoding.UTF8.GetString(reply.Buffer), reply.RemoteEndPoint.Address.ToString());
                ScanLog.Write("SADP: ответ от " + reply.RemoteEndPoint + (host is null ? " (не разобран)" : " — " + host.Model));
                if (host is null) continue;

                var key = host.Mac.Length > 0 ? host.Mac : host.Ip;
                found[key] = host;
            }
        }
        catch (OperationCanceledException)
        {
            ScanLog.Write("SADP: ожидание закончилось, найдено " + found.Count);
        }
        catch (Exception ex)
        {
            ScanLog.Write("SADP: ошибка " + ex.GetType().Name + ": " + ex.Message);
            _log.Error("SADP: " + ex.Message, ex);
        }

        if (found.Count > 0) _log.Info("SADP: найдено устройств Hikvision — " + found.Count);

        return new List<LanHost>(found.Values);
    }

    /// Широковещательный адрес своей подсети (192.168.4.255): его понимают камеры.
    private static string SubnetBroadcast()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            var local = (socket.LocalEndPoint as IPEndPoint)?.Address.GetAddressBytes();
            if (local is null) return "";

            return local[0] + "." + local[1] + "." + local[2] + ".255";
        }
        catch
        {
            return "";
        }
    }
    private static LanHost? Parse(string xml, string from)
    {
        try
        {
            var root = XDocument.Parse(xml).Root;
            if (root is null || root.Name.LocalName != "ProbeMatch") return null;

            var model = Element(root, "DeviceDescription")
                        ?? Element(root, "DeviceType")
                        ?? "Hikvision";

            var ip = Element(root, "IPv4Address") ?? from;
            var httpPort = int.TryParse(Element(root, "HttpPort"), out var port) ? port : 80;
            var mac = Element(root, "MAC") ?? "";
            var serial = Element(root, "DeviceSN") ?? "";
            var activated = string.Equals(Element(root, "Activated"), "true", StringComparison.OrdinalIgnoreCase);

            return new LanHost
            {
                Ip = ip,
                Mac = mac,
                Kind = Category(model),
                Ports = httpPort.ToString(),
                Model = model,
                Serial = serial,
                Activated = activated,
                Vendor = "Hikvision / HiWatch"
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? Element(XElement root, string name) =>
        root.Element(name)?.Value ?? root.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    /// По модели: регистратор (NVR/DVR, DS-7/8/9) или камера (DS-2, IPC, HWI/HWP).
    private static string Category(string model)
    {
        var m = model.ToUpperInvariant();

        // Регистраторы: DS-7/8/9, DS-N…, NVR/DVR.
        if (m.StartsWith("DS-7") || m.StartsWith("DS-8") || m.StartsWith("DS-9") || m.StartsWith("DS-N")
            || m.Contains("NVR") || m.Contains("DVR"))
            return "видеорегистратор";

        // Камеры: DS-2, DS-I…, IPC, HiWatch HWI/HWP.
        if (m.StartsWith("DS-2") || m.StartsWith("DS-I") || m.StartsWith("IPC")
            || m.StartsWith("HWI") || m.StartsWith("HWP"))
            return "IP-камера";

        return "устройство Hikvision";
    }
}
