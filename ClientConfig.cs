/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace SiaDeskClient;

/// Настройки клиента, которые живут в config.json рядом с программой.
/// Здесь только рабочее поведение — имя, версия и режим сборки берутся из exe.
internal static class ClientConfig
{
    private static string Path_ => Path.Combine(AppContext.BaseDirectory, "config.json");

    /// Номер книги — уникальный код этого клиента: UNIX-время и GUID через дефис.
    /// Живёт в config.json в поле "book_number" и больше никогда не меняется.
    public static string BookNumber { get; private set; } = "";

    /// Проверить номер книги при запуске: нет или испорчен — создать и записать.
    /// Возвращает номер, который теперь лежит в конфиге.
    public static string EnsureBookNumber()
    {
        var root = ReadRoot();

        var existing = root["book_number"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text.Trim()
            : "";

        if (IsBookNumber(existing))
        {
            BookNumber = existing;
            return BookNumber;
        }

        BookNumber = NewBookNumber();
        root["book_number"] = BookNumber;
        WriteRoot(root);

        Program.Log("номер книги: создан " + BookNumber);
        return BookNumber;
    }

    /// Новый номер книги: UNIX-время + GUID, например «1762912345-3f2c9a1e-…».
    public static string NewBookNumber() =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() + "-" + Guid.NewGuid().ToString("D").ToLowerInvariant();

    /// Похоже ли на настоящий номер книги: «число-GUID».
    private static bool IsBookNumber(string text)
    {
        if (text.Length < 12) return false;

        var dash = text.IndexOf('-');
        if (dash < 9) return false;

        for (var i = 0; i < dash; i++)
            if (!char.IsDigit(text[i])) return false;

        return text.Length - dash > 8;
    }

    private static JsonObject ReadRoot()
    {
        try
        {
            if (!File.Exists(Path_)) return new JsonObject();

            return JsonNode.Parse(File.ReadAllText(Path_)) as JsonObject ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }

    private static void WriteRoot(JsonObject root)
    {
        try
        {
            var options = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            File.WriteAllText(Path_, root.ToJsonString(options));
        }
        catch (Exception ex)
        {
            Program.Log("номер книги: запись " + ex.Message);
        }
    }

    /// Сетка умных квадратов: сколько квадратов по ширине и высоте, допуск изменения
    /// и показывать ли карту. Живёт в config.json в блоке "squares" — что настроили,
/// с тем и подключаемся в следующий раз. По умолчанию — «Крупная сетка 12 × 8».
    public static (int Cols, int Rows, int Tol, bool Map) GetSquares()
    {
        try
        {
            if (!File.Exists(Path_)) return (12, 8, 8, false);

            var node = JsonNode.Parse(File.ReadAllText(Path_)) as JsonObject;
            var squares = node?["squares"] as JsonObject;
            if (squares is null) return (12, 8, 8, false);

            var cols = Clamp(Number(squares, "cols", 12), 1, 64);
            var rows = Clamp(Number(squares, "rows", 8), 1, 64);
            var tol = Clamp(Number(squares, "tol", 8), 1, 64);
            var map = Boolean(squares, "map", false);

            return (cols, rows, tol, map);
        }
        catch
        {
            return (12, 8, 8, false);
        }
    }

    public static void SetSquares(int cols, int rows, int tol, bool map)
    {
        try
        {
            var root = ReadRoot();
            root["squares"] = new JsonObject
            {
                ["cols"] = Clamp(cols, 1, 64),
                ["rows"] = Clamp(rows, 1, 64),
                ["tol"] = Clamp(tol, 1, 64),
                ["map"] = map
            };

            WriteRoot(root);
        }
        catch (Exception ex)
        {
            Program.Log("квадраты: запись в config.json — " + ex.Message);
        }
    }

    private static int Number(JsonObject node, string key, int fallback)
    {
        try { return node[key]?.GetValue<int>() ?? fallback; }
        catch { return fallback; }
    }

    private static bool Boolean(JsonObject node, string key, bool fallback)
    {
        try { return node[key]?.GetValue<bool>() ?? fallback; }
        catch { return fallback; }
    }

    private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

    /// Настройки потока удалённого стола: кадров в секунду и качество/цветность.
    /// Живут в config.json в блоке "stream". По умолчанию — 15 к/с (для удалённого
    /// стола) и качество 88 (цветность 4:4:4). Качество ниже 85 — 4:2:2, ниже 65 — 4:2:0.
    public static (int Fps, int Quality) GetStream()
    {
        try
        {
            var stream = ReadRoot()["stream"] as JsonObject;
            if (stream is null) return (15, 88);

            return (
                Clamp(Number(stream, "fps", 15), 5, 30),
                Clamp(Number(stream, "quality", 88), 30, 100));
        }
        catch
        {
            return (15, 88);
        }
    }

    public static void SetStream(int fps, int quality)
    {
        try
        {
            var root = ReadRoot();
            root["stream"] = new JsonObject
            {
                ["fps"] = Clamp(fps, 5, 30),
                ["quality"] = Clamp(quality, 30, 100)
            };

            WriteRoot(root);
        }
        catch (Exception ex)
        {
            Program.Log("поток: запись в config.json — " + ex.Message);
        }
    }

    /// Выбранный монитор удалённого ПК — свой для каждого подключения.
    /// 0 — «Все мониторы» (режим расширения), как в старом SiaDesk.
    public static int GetMonitor(string host, int port)
    {
        try
        {
            if (!File.Exists(Path_)) return 0;

            var node = JsonNode.Parse(File.ReadAllText(Path_)) as JsonObject;
            var map = node?["monitors"] as JsonObject;
            var value = map?[host + ":" + port]?.GetValue<int>();

            return value ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    public static void SetMonitor(string host, int port, int monitor)
    {
        try
        {
            var root = ReadRoot();

            var map = root["monitors"] as JsonObject ?? new JsonObject();
            map[host + ":" + port] = monitor;
            root["monitors"] = map;

            WriteRoot(root);
        }
        catch (Exception ex)
        {
            Program.Log("настройки: " + ex.Message);
        }
    }

    /// Настройки плиток: ширина, отступ между ними и что показывать на карточке.
    /// Живут в config.json в блоке "tiles" — что настроили, с тем и запускаемся.
    public static (int Width, int Spacing, bool ShowPort, bool ShowButtons, int IpBlur, int PortBlur, int HeaderIpBlur, bool Mask, bool ShowInstanceIds) GetTiles()
    {
        try
        {
            var tiles = ReadRoot()["tiles"] as JsonObject;
            // Нет блока tiles / ошибка чтения — безопасное состояние по стандарту: данные скрыты.
            if (tiles is null) return (240, 7, true, true, 0, 0, 0, true, true);

            return (
                Clamp(Number(tiles, "width", 240), 170, 360),
                Clamp(Number(tiles, "spacing", 7), 2, 24),
                Boolean(tiles, "show_port", true),
                Boolean(tiles, "show_buttons", true),
                Clamp(Number(tiles, "ip_blur", 0), 0, 12),
                Clamp(Number(tiles, "port_blur", 0), 0, 12),
                Clamp(Number(tiles, "header_ip_blur", 0), 0, 12),
                Boolean(tiles, "mask", true),
                Boolean(tiles, "show_instance_ids", true));
        }
        catch
        {
            return (240, 7, true, true, 0, 0, 0, true, true);
        }
    }

    public static void SetTiles(int width, int spacing, bool showPort, bool showButtons,
        int ipBlur = 0, int portBlur = 0, int headerIpBlur = 0, bool mask = true, bool showInstanceIds = true)
    {
        try
        {
            var root = ReadRoot();
            root["tiles"] = new JsonObject
            {
                ["width"] = Clamp(width, 170, 360),
                ["spacing"] = Clamp(spacing, 2, 24),
                ["show_port"] = showPort,
                ["show_buttons"] = showButtons,
                ["ip_blur"] = Clamp(ipBlur, 0, 12),
                ["port_blur"] = Clamp(portBlur, 0, 12),
                ["header_ip_blur"] = Clamp(headerIpBlur, 0, 12),
                ["mask"] = mask,
                ["show_instance_ids"] = showInstanceIds,
            };

            WriteRoot(root);
        }
        catch (Exception ex)
        {
            Program.Log("плитки: запись в config.json — " + ex.Message);
        }
    }
}
