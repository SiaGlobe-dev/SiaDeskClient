/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Модель принтера через IPP (порт 631): принтер отдаёт printer-make-and-model.
/// Работает, когда SNMP закрыт, а веб-интерфейс — просто картинка.
public static class Ipp
{
    /// Пути, по которым принимают IPP разные принтеры.
    private static readonly string[] Paths = { "/ipp/print", "/ipp", "/printers", "/" };

    public static async Task<string?> ModelAsync(string ip, int timeoutMs, CancellationToken token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };

        var body = Request(ip);

        foreach (var path in Paths)
        {
            try
            {
                using var content = new ByteArrayContent(body);
                content.Headers.TryAddWithoutValidation("Content-Type", "application/ipp");

                using var reply = await client.PostAsync("http://" + ip + ":631" + path, content, token)
                    .ConfigureAwait(false);

                if (!reply.IsSuccessStatusCode) continue;

                var bytes = await reply.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                var model = Parse(bytes);
                if (!string.IsNullOrWhiteSpace(model)) return model.Trim();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Этот путь не подошёл — пробуем следующий.
            }
        }

        return null;
    }

    // ------------------------------------------------------------ запрос

    private static byte[] Request(string ip)
    {
        var bytes = new List<byte>
        {
            0x01, 0x01,             // IPP 1.1
            0x00, 0x0B,             // Get-Printer-Attributes
            0x00, 0x00, 0x00, 0x01, // request-id
            0x01,                   // operation-attributes-tag
            0x47,                   // charset
            0x00, 0x12,             // длина
        };
        bytes.AddRange(Encoding.ASCII.GetBytes("attributes-charset"));
        bytes.Add(0x00); bytes.Add(0x05);
        bytes.AddRange(Encoding.ASCII.GetBytes("utf-8"));

        bytes.Add(0x48); // natural-language
        var language = Encoding.ASCII.GetBytes("printer-uri");
        bytes.Add(0x00); bytes.Add((byte)language.Length);
        bytes.AddRange(language);
        bytes.Add(0x00); bytes.Add(0x02);
        bytes.AddRange(new byte[] { 0x72, 0x75 });

        bytes.Add(0x45); // uri
        AddValue(bytes, "http://" + ip + "/ipp/print");

        // Спрашиваем только нужные атрибуты: имя, описание и модель.
        foreach (var attribute in new[] { "printer-name", "printer-info", "printer-make-and-model" })
        {
            bytes.Add(0x47);
            var name = Encoding.ASCII.GetBytes(attribute);
            bytes.Add(0x00); bytes.Add((byte)name.Length);
            bytes.AddRange(name);
            bytes.Add(0x00); bytes.Add(0x00);
        }

        bytes.Add(0x03); // end-of-attributes-tag
        return bytes.ToArray();
    }

    private static void AddValue(List<byte> bytes, string value)
    {
        var text = Encoding.ASCII.GetBytes(value);
        bytes.Add(0x00); bytes.Add((byte)text.Length);
        bytes.AddRange(text);
    }

    // ------------------------------------------------------------ разбор ответа

    private static string? Parse(byte[] data)
    {
        var index = 8; // версия, статус, request-id
        string name = "", info = "", model = "";
        byte currentTag = 0;

        while (index < data.Length)
        {
            var tag = data[index++];

            if (tag == 0x03) break;             // конец атрибутов
            if (tag <= 0x0F) { currentTag = tag; continue; }

            if (index + 2 > data.Length) break;
            var nameLength = (data[index] << 8) | data[index + 1];
            index += 2;
            if (index + nameLength > data.Length) break;

            var attribute = Encoding.ASCII.GetString(data, index, nameLength);
            index += nameLength;

            if (index + 2 > data.Length) break;
            var valueLength = (data[index] << 8) | data[index + 1];
            index += 2;
            if (index + valueLength > data.Length) break;

            var value = Encoding.UTF8.GetString(data, index, valueLength);
            index += valueLength;

            switch (attribute)
            {
                case "printer-name":
                    name = value;
                    break;
                case "printer-info":
                    info = value;
                    break;
                case "printer-make-and-model":
                    model = value;
                    break;
            }
        }

        if (model.Length > 0) return model;
        if (info.Length > 0) return info;
        return name.Length > 0 ? name : null;
    }
}
