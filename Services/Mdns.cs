/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Имена сетевых принтеров через mDNS (Bonjour): принтеры сами рассказывают
/// модель в TXT-записи «ty=» и в имени службы _ipp._tcp / _pdl-datastream._tcp.
public static class Mdns
{
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    /// Карта «IP → модель/имя принтера». Пусто — в сети никто не ответил.
    public static async Task<Dictionary<string, string>> PrinterNamesAsync(int timeoutMs, CancellationToken token)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ScanLog.Write("mDNS: старт");

        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                new MulticastOption(Group.Address));

            foreach (var service in new[] { "_ipp._tcp.local", "_pdl-datastream._tcp.local", "_printer._tcp.local" })
            {
                var query = BuildQuery(service);
                await udp.SendAsync(query, query.Length, Group).ConfigureAwait(false);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);

            while (!timeout.IsCancellationRequested)
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                Collect(reply.Buffer, result);
            }
        }
        catch (OperationCanceledException)
        {
            // Время вышло — нормальное завершение.
        }
        catch
        {
            // mDNS может быть закрыт политикой сети — это не ошибка программы.
        }

        ScanLog.Write("mDNS: принтеров " + result.Count);
        return result;
    }

    // ------------------------------------------------------------ запрос и разбор

    private static byte[] BuildQuery(string service)
    {
        var buffer = new List<byte>
        {
            0x00, 0x00, // id
            0x00, 0x00, // flags: standard query
            0x00, 0x01, // questions
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        };

        foreach (var label in service.Split('.'))
        {
            if (label.Length == 0) continue;
            buffer.Add((byte)label.Length);
            buffer.AddRange(Encoding.ASCII.GetBytes(label));
        }

        buffer.Add(0x00);
        buffer.Add(0x00); buffer.Add(0x0C); // PTR
        buffer.Add(0x00); buffer.Add(0x01); // IN

        return buffer.ToArray();
    }

    private static void Collect(byte[] data, Dictionary<string, string> result)
    {
        try
        {
            var index = 12; // заголовок
            var questions = (data[4] << 8) | data[5];
            var answers = ((data[6] << 8) | data[7]) + ((data[8] << 8) | data[9]);

            for (var i = 0; i < questions; i++)
            {
                ReadName(data, ref index);
                index += 4;
            }

            var ptrs = new List<string>();
            var srvTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < answers && index + 10 < data.Length; i++)
            {
                var name = ReadName(data, ref index);
                var type = (data[index] << 8) | data[index + 1];
                index += 8;

                var length = (data[index] << 8) | data[index + 1];
                index += 2;
                var end = index + length;
                if (end > data.Length) break;

                switch (type)
                {
                    case 12: // PTR
                    {
                        var target = ReadName(data, ref index);
                        ptrs.Add(target);
                        break;
                    }
                    case 33: // SRV
                    {
                        index += 6; // priority, weight, port
                        var target = ReadName(data, ref index);
                        srvTargets[name] = target;
                        break;
                    }
                    case 1: // A
                    {
                        if (length == 4)
                            addresses[name] = $"{data[index]}.{data[index + 1]}.{data[index + 2]}.{data[index + 3]}";
                        break;
                    }
                    case 16: // TXT
                    {
                        var model = ReadTxt(data, index, end);
                        if (model.Length > 0) models[name] = model;
                        break;
                    }
                }

                index = end;
            }

            foreach (var instance in ptrs)
            {
                var target = srvTargets.TryGetValue(instance, out var t) ? t : instance;
                if (!addresses.TryGetValue(target, out var ip))
                {
                    // В SRV мог быть адрес того же имени без точки — пробуем как есть.
                    if (!addresses.TryGetValue(instance, out ip)) continue;
                }

                var model = models.TryGetValue(instance, out var m) ? m : "";
                if (model.Length == 0 && models.TryGetValue(target, out var m2)) model = m2;
                if (model.Length == 0) model = FirstLabel(instance);

                if (ip.Length > 0 && model.Length > 0) result[ip] = model;
            }
        }
        catch
        {
            // Битый пакет — пропускаем.
        }
    }

    /// В TXT-записи берём «ty=» (тип/модель) или «product=».
    private static string ReadTxt(byte[] data, int start, int end)
    {
        var index = start;
        while (index < end)
        {
            var length = data[index++];
            if (length == 0 || index + length > end) break;

            var text = Encoding.UTF8.GetString(data, index, length);
            index += length;

            foreach (var prefix in new[] { "ty=", "product=", "usb_MDL=", "mdl=" })
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return text[prefix.Length..].Trim();
        }

        return "";
    }

    private static string FirstLabel(string name)
    {
        var dot = name.IndexOf('.');
        return (dot > 0 ? name[..dot] : name).Trim();
    }

    private static string ReadName(byte[] data, ref int index)
    {
        var parts = new List<string>();
        var guard = 0;
        var position = index;
        var jumped = false;

        while (position < data.Length && guard++ < 64)
        {
            var length = data[position++];
            if (length == 0) break;

            if ((length & 0xC0) == 0xC0)
            {
                if (position >= data.Length) break;
                var pointer = ((length & 0x3F) << 8) | data[position++];
                if (!jumped) index = position;
                position = pointer;
                jumped = true;
                continue;
            }

            if (position + length > data.Length) break;
            parts.Add(Encoding.UTF8.GetString(data, position, length));
            position += length;

            if (!jumped) index = position;
        }

        return string.Join('.', parts);
    }
}
