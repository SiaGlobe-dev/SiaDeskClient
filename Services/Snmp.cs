/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Минимальный SNMP v1 GET без сторонних библиотек: один запрос — один ответ.
/// Нужен, чтобы узнать точную модель сетевого принтера (sysDescr / hrDeviceDescr).
public static class Snmp
{
    /// «Описание системы» — почти все принтеры отдают там своё полное имя.
    public const string SysDescr = "1.3.6.1.2.1.1.1.0";

    /// Описание устройства из Host Resources MIB — запасной вариант.
    public const string HrDeviceDescr = "1.3.6.1.2.1.25.3.2.1.3.1";

    /// Серийный номер принтера (Printer-MIB).
    public const string PrinterSerial = "1.3.6.1.2.1.43.5.1.1.17.1";

    /// Спросить строку по OID. null — устройство молчит или SNMP закрыт.
    public static async Task<string?> GetAsync(string ip, string oid, int timeoutMs, CancellationToken token,
        string community = "public", int version = 0)
    {
        try
        {
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = timeoutMs;

            var request = BuildGet(oid, Random.Shared.Next(1, int.MaxValue), community, version);
            var endpoint = new IPEndPoint(IPAddress.Parse(ip), 161);

            await udp.SendAsync(request, request.Length, endpoint).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(timeoutMs);

            var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            return ParseString(reply.Buffer);
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------ BER-кодирование

    private static byte[] BuildGet(string oid, int requestId, string community, int version)
    {
        var pdu = new List<byte>();
        pdu.AddRange(Integer(requestId));
        pdu.AddRange(Integer(0)); // error-status
        pdu.AddRange(Integer(0)); // error-index

        var varbind = new List<byte>();
        varbind.AddRange(Oid(oid));
        varbind.AddRange(new byte[] { 0x05, 0x00 }); // NULL

        var list = new List<byte>();
        list.AddRange(Tlv(0x30, varbind));

        var binding = new List<byte>();
        binding.AddRange(Tlv(0x30, list));
        pdu.AddRange(binding);

        var body = new List<byte>();
        body.AddRange(Integer(version));         // 0 = v1, 1 = v2c
        body.AddRange(Octet(community));
        body.AddRange(Tlv(0xA0, pdu));           // GetRequest

        return Tlv(0x30, body);
    }

    private static byte[] Tlv(byte tag, List<byte> content)
    {
        var result = new List<byte> { tag };
        result.AddRange(Length(content.Count));
        result.AddRange(content);
        return result.ToArray();
    }

    private static byte[] Length(int value)
    {
        if (value < 0x80) return new[] { (byte)value };

        var bytes = new List<byte>();
        var v = value;
        while (v > 0)
        {
            bytes.Insert(0, (byte)(v & 0xFF));
            v >>= 8;
        }

        bytes.Insert(0, (byte)(0x80 | bytes.Count));
        return bytes.ToArray();
    }

    private static byte[] Integer(int value) => Tlv(0x02, new List<byte>
    {
        (byte)((value >> 24) & 0xFF),
        (byte)((value >> 16) & 0xFF),
        (byte)((value >> 8) & 0xFF),
        (byte)(value & 0xFF)
    });

    private static byte[] Octet(string text) => Tlv(0x04, new List<byte>(Encoding.ASCII.GetBytes(text)));

    private static byte[] Oid(string oid)
    {
        var parts = oid.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var content = new List<byte>();

        content.Add((byte)(int.Parse(parts[0]) * 40 + int.Parse(parts[1])));

        for (var i = 2; i < parts.Length; i++)
        {
            long value = long.Parse(parts[i]);
            var chunk = new List<byte> { (byte)(value & 0x7F) };

            value >>= 7;
            while (value > 0)
            {
                chunk.Insert(0, (byte)(0x80 | (value & 0x7F)));
                value >>= 7;
            }

            content.AddRange(chunk);
        }

        return Tlv(0x06, content);
    }

    // ------------------------------------------------------------ разбор ответа

    /// Идём по структуре ответа и берём первое строковое значение.
    private static string? ParseString(byte[] data)
    {
        var index = 0;
        if (!ReadTlv(data, ref index, out var tag, out var body)) return null;
        if (tag != 0x30) return null;

        var inner = 0;

        // version
        if (!ReadTlv(body, ref inner, out _, out _)) return null;
        // community
        if (!ReadTlv(body, ref inner, out _, out _)) return null;
        // PDU (GetResponse 0xA2)
        if (!ReadTlv(body, ref inner, out var pduTag, out var pdu)) return null;
        if (pduTag != 0xA2) return null;

        var p = 0;
        if (!ReadTlv(pdu, ref p, out _, out _)) return null; // request-id
        if (!ReadTlv(pdu, ref p, out _, out _)) return null; // error-status
        if (!ReadTlv(pdu, ref p, out _, out _)) return null; // error-index
        if (!ReadTlv(pdu, ref p, out _, out var list)) return null; // varbind list

        var l = 0;
        if (!ReadTlv(list, ref l, out _, out var varbind)) return null;

        var v = 0;
        if (!ReadTlv(varbind, ref v, out _, out _)) return null; // OID
        if (!ReadTlv(varbind, ref v, out var valueTag, out var value)) return null;

        if (valueTag != 0x04) return null; // не строка (noSuchObject и т. п.)

        var text = Encoding.UTF8.GetString(value).Trim();
        return text.Length > 0 ? text : null;
    }

    private static bool ReadTlv(byte[] data, ref int index, out byte tag, out byte[] body)
    {
        tag = 0;
        body = Array.Empty<byte>();
        if (index + 2 > data.Length) return false;

        tag = data[index++];
        var length = (int)data[index++];

        if ((length & 0x80) != 0)
        {
            var count = length & 0x7F;
            if (count == 0 || index + count > data.Length) return false;

            length = 0;
            for (var i = 0; i < count; i++) length = (length << 8) | data[index++];
        }

        if (length < 0 || index + length > data.Length) return false;

        body = new byte[length];
        Array.Copy(data, index, body, 0, length);
        index += length;
        return true;
    }
}
