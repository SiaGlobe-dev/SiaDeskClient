/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Globalization;
using System.Linq;

namespace SiaDeskClient;

/// Маска вместо значения: видно, что это адрес или номер, но не видно, какой именно.
/// Нужна для скриншотов и видеозаписи — своим узнаваемо, чужим бесполезно.
public static class Masking
{
    /// Адрес: 192.168.100.128 → 192.168.***.***  (видна сеть, спрятан ПК).
    /// IPv6: две первые группы, остальное — звёздочки.
    /// Имя ПК или домен: первые три символа.
    public static string Ip(string? host)
    {
        var value = (host ?? "").Trim();
        if (value.Length == 0) return "";

        // Петля — не тайна: этот адрес одинаков на любом ПК, скрывать нечего.
        if (value is "localhost" or "::1" || value.StartsWith("127.", StringComparison.Ordinal)) return value;

        var parts = value.Split('.');
        if (parts.Length >= 2 && parts.Length <= 4
            && parts.All(p => p.Length > 0 && p.Length <= 3 && p.All(char.IsDigit)))
        {
            var keep = Math.Min(2, parts.Length);
            var masked = parts.Take(keep).ToList();
            for (var i = keep; i < parts.Length; i++) masked.Add("***");
            return string.Join(".", masked);
        }

        if (value.Contains(':'))
        {
            var v6 = value.Split(':').Where(p => p.Length > 0).ToArray();
            if (v6.Length >= 2) return v6[0] + ":" + v6[1] + ":*:*:*:*:*:*";
        }

        return Keep(value, 3);
    }

    /// Порт: 48803 → 48***  (видно, к какому диапазону относится).
    public static string Port(int port)
        => port > 0 ? Keep(port.ToString(CultureInfo.InvariantCulture), 2) : "";

    /// Логин: не показываем ни одной буквы — по первым двум «Администратор» угадывается,
    /// да и вид «Ад***» читается как обрезанное слово, а не как маска.
    public static string Hidden(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : "***";

    /// Номер книги: 1794447629-e083e976-db82-4625-b5c5-115496bbfffd
    /// → **********-e083e976-****-****-****-115496bbfffd
    /// Книгу можно узнать (видны середина и хвост), а время её создания — нет.
    public static string BookId(string? id)
    {
        var value = (id ?? "").Trim();
        if (value.Length == 0) return "";

        var parts = value.Split('-');
        if (parts.Length != 6) return Keep(value, 4);

        return new string('*', parts[0].Length) + "-" + parts[1] + "-****-****-****-" + parts[5];
    }

    /// Адрес магазина: http://192.168.1.10 → http://192.168.***.***  (порт и путь остаются).
    public static string Url(string? url)
    {
        var value = (url ?? "").Trim();
        if (value.Length == 0) return "";

        var scheme = "";
        var rest = value;
        var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd > 0)
        {
            scheme = value[..(schemeEnd + 3)];
            rest = value[(schemeEnd + 3)..];
        }

        var cut = rest.IndexOfAny(['/', ':']);
        var host = cut >= 0 ? rest[..cut] : rest;
        var tail = cut >= 0 ? rest[cut..] : "";
        return scheme + Ip(host) + tail;
    }

    /// <summary>
    /// Локальный путь в интерфейсе. Приватный режим ICON-004-1 (hidden=true)
    /// не показывает ни диск, ни пользователя, ни чувствительные сегменты:
    /// остаётся единый маркер стандарта «•••». ICON-004-2 возвращает путь
    /// как есть. Маска действует только на отображение, не на файловые операции.
    /// </summary>
    public static string Path(string? value, bool hidden, string placeholder = "•••")
    {
        if (!hidden) return value ?? "";
        return string.IsNullOrWhiteSpace(value) ? "" : placeholder;
    }

    /// Первые `keep` символов, остальное — три звёздочки; короткое значение скрывается целиком.
    private static string Keep(string value, int keep)
    {
        if (value.Length == 0) return "";
        if (value.Length <= keep) return new string('*', Math.Max(3, value.Length));
        return value[..keep] + "***";
    }
}
