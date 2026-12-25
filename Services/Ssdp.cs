/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace SiaDeskClient.Services;

/// SSDP/UPnP: роутеры и точки доступа сами рассказывают модель в XML-описании.
/// Работает там, где SNMP выключен, а веб-интерфейс — только «Opening…».
public static class Ssdp
{
    private static readonly IPEndPoint Group = new(IPAddress.Parse("239.255.255.250"), 1900);

    /// Карта «IP → модель» из UPnP-описаний.
    public static async Task<Dictionary<string, string>> RouterModelsAsync(int timeoutMs, CancellationToken token)
    {
        ScanLog.Write("SSDP: старт");
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            var request = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 2\r\n" +
                "ST: upnp:rootdevice\r\n\r\n");

            await udp.SendAsync(request, request.Length, Group).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);

            while (!timeout.IsCancellationRequested)
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(reply.Buffer);

                var location = Regex.Match(text, @"LOCATION:\s*(\S+)", RegexOptions.IgnoreCase);
                if (!location.Success) continue;

                var ip = reply.RemoteEndPoint.Address.ToString();
                locations[ip] = location.Groups[1].Value.Trim();
            }
        }
        catch (OperationCanceledException)
        {
            // Время вышло — нормальное завершение.
        }
        catch
        {
            // UPnP может быть выключен — это не ошибка программы.
        }

        ScanLog.Write("SSDP: ответов " + locations.Count);

        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) };

        foreach (var pair in locations)
        {
            try
            {
                var xml = await http.GetStringAsync(pair.Value, token).ConfigureAwait(false);
                var model = ModelOf(xml);
                if (model.Length > 0) result[pair.Key] = model;
            }
            catch
            {
                // Описание не отдалось — пропускаем.
            }
        }

        ScanLog.Write("SSDP: моделей " + result.Count);
        return result;
    }

    private static string ModelOf(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var name in new[] { "modelName", "modelNumber", "friendlyName" })
            {
                var element = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
                var text = element?.Value?.Trim() ?? "";
                if (text.Length > 0 && !text.Contains("Internet Gateway", StringComparison.OrdinalIgnoreCase))
                    return text;
            }
        }
        catch
        {
            // Не XML — ничего не берём.
        }

        return "";
    }
}
