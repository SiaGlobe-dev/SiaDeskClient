/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace SiaDeskClient.Services;

/// Событие инспектора буфера этапа 1: что пришло/ушло и какой JSON сформирован.
public sealed record PassportActivity(
    DateTime At,
    string Kind,
    string Text,
    string PassportId = "",
    string Json = "",
    bool Busy = false,
    int Done = 0,
    int Total = 0,
    int Percent = 0,
    bool External = false);

/// Этап 1: лёгкий JSON-паспорт вместо байтов файлов.
/// Один захват буфера = один уникальный <UnixTime>-<GUID>.
public static class Stage1PassportBuilder
{
    public static string NewId() => AppInfo.NewId();

    public static JsonObject Build(ClipboardSnapshot snapshot, string senderRole, string senderInstanceId, string program)
    {
        var items = new JsonArray();
        long totalBytes = 0;
        var files = 0;
        var folders = 0;
        var texts = 0;
        var images = 0;

        if (snapshot.Files.Count > 0)
        {
            foreach (var path in snapshot.Files)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        var file = new FileInfo(path);
                        items.Add(BuildFile(file, file.Name));
                        files++;
                        totalBytes += file.Length;
                    }
                    else if (Directory.Exists(path))
                    {
                        var dir = new DirectoryInfo(path);
                        var item = BuildFolder(dir, dir.Name);
                        items.Add(item);
                        folders += 1 + Int(item["folders"]);
                        files += Int(item["files"]);
                        totalBytes += Long(item["size"]);
                    }
                }
                catch
                {
                    // Элемент мог исчезнуть между захватом буфера и обходом.
                }
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(snapshot.Text))
            {
                var bytes = Encoding.UTF8.GetBytes(snapshot.Text);
                var preview = snapshot.Text.Length > 180 ? snapshot.Text.Substring(0, 180) + "…" : snapshot.Text;
                items.Add(new JsonObject
                {
                    ["name"] = "clipboard-text",
                    ["type"] = "text",
                    ["res_id"] = "text",
                    ["path"] = "",
                    ["size"] = bytes.LongLength,
                    ["sha256"] = Hex(SHA256.HashData(bytes)),
                    ["mime"] = "text/plain; charset=utf-8",
                    ["preview"] = preview
                });
                texts++;
                totalBytes += bytes.LongLength;
            }

            if (snapshot.Png is { Length: > 0 } png)
            {
                items.Add(new JsonObject
                {
                    ["name"] = "clipboard-image.png",
                    ["type"] = "image",
                    ["res_id"] = "image",
                    ["path"] = "",
                    ["size"] = png.LongLength,
                    ["sha256"] = Hex(SHA256.HashData(png)),
                    ["mime"] = "image/png"
                });
                images++;
                totalBytes += png.LongLength;
            }
        }

        var client = senderRole == "client";
        return new JsonObject
        {
            ["$schema"] = "sia.passport/1",
            ["stage"] = 1,
            ["passport_id"] = NewId(),
            ["created"] = DateTimeOffset.Now.ToString("o"),
            ["sender_instance_id"] = senderInstanceId,
            ["sender"] = new JsonObject
            {
                ["role"] = senderRole,
                ["instance_id"] = senderInstanceId,
                ["pc"] = Environment.MachineName,
                ["user"] = Environment.UserName,
                ["program"] = program
            },
            ["recipient"] = new JsonObject { ["role"] = client ? "server" : "client" },
            ["direction"] = client ? "client-to-server" : "server-to-client",
            ["transport"] = "metadata-only",
            ["items"] = items,
            ["totals"] = new JsonObject
            {
                ["items"] = items.Count,
                ["files"] = files,
                ["folders"] = folders,
                ["texts"] = texts,
                ["images"] = images,
                ["bytes"] = totalBytes
            },
            ["note"] = "Stage 1: only this JSON passport travels; file bytes stay on sender."
        };
    }

    private static JsonObject BuildFile(FileInfo file, string relative)
    {
        var sha = "";
        try
        {
            using var stream = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            sha = Hex(SHA256.HashData(stream));
        }
        catch
        {
            // Паспорт всё равно фиксирует имя, тип и размер.
        }

        return new JsonObject
        {
            ["name"] = file.Name,
            ["type"] = "file",
            ["res_id"] = ResourceId(relative),
            ["path"] = relative,
            ["size"] = file.Length,
            ["sha256"] = sha
        };
    }

    /// Стабильный идентификатор ресурса этапа 2 по относительному пути паспорта.
    /// Только ASCII-буквы/цифры: служба принимает res_id до 64 символов.
    public static string ResourceId(string relative) =>
        "f" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(relative.Replace('/', '\\')))).Substring(0, 32);

    private static JsonObject BuildFolder(DirectoryInfo dir, string relative)
    {
        var dirs = new List<DirectoryInfo>();
        var files = new List<FileInfo>();
        try
        {
            dirs = dir.GetDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            files = dir.GetFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            // Нет доступа к части папки — оставляем то, что прочитали.
        }

        var children = new JsonArray();
        long size = 0;
        var fileCount = 0;
        var folderCount = 0;
        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var sub in dirs)
        {
            var child = BuildFolder(sub, relative + "\\" + sub.Name);
            children.Add(child);
            size += Long(child["size"]);
            fileCount += Int(child["files"]);
            folderCount += 1 + Int(child["folders"]);
            aggregate.AppendData(Encoding.UTF8.GetBytes("D|" + sub.Name + "|" + (child["sha256"]?.ToString() ?? "") + "\n"));
        }

        foreach (var file in files)
        {
            var child = BuildFile(file, relative + "\\" + file.Name);
            children.Add(child);
            size += file.Length;
            fileCount++;
            aggregate.AppendData(Encoding.UTF8.GetBytes("F|" + file.Name + "|" + file.Length + "|" + (child["sha256"]?.ToString() ?? "") + "\n"));
        }

        string sha;
        if (children.Count == 0)
        {
            sha = Hex(SHA256.HashData(Encoding.UTF8.GetBytes("folder|" + relative.Replace('\\', '/') + "\n")));
        }
        else
        {
            sha = Hex(aggregate.GetHashAndReset());
        }

        return new JsonObject
        {
            ["name"] = dir.Name,
            ["type"] = "folder",
            ["path"] = relative,
            ["size"] = size,
            ["sha256"] = sha,
            ["empty"] = children.Count == 0,
            ["files"] = fileCount,
            ["folders"] = folderCount,
            ["children"] = children
        };
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    private static int Int(JsonNode? node) { try { return node?.GetValue<int>() ?? 0; } catch { return 0; } }
    private static long Long(JsonNode? node) { try { return node?.GetValue<long>() ?? 0; } catch { return 0; } }

    public static string Pretty(JsonObject json) => json.ToJsonString(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    });

    public static string Summary(JsonObject passport)
    {
        var totals = passport["totals"] as JsonObject;
        var items = passport["items"] as JsonArray;
        var names = items?.OfType<JsonObject>()
            .Select(i => i["name"]?.ToString() ?? "")
            .Where(n => n.Length > 0)
            .Take(3).ToList() ?? new List<string>();
        var tail = names.Count > 0 ? " · " + string.Join(", ", names) : "";
        return (Int(totals?["files"]) + " файл., " + Int(totals?["folders"]) + " пап., " +
                (Int(totals?["texts"]) + Int(totals?["images"]) > 0 ? "текст/картинка, " : "") +
                Long(totals?["bytes"]) + " байт" + tail);
    }

    public static string SafePassportId(JsonObject passport)
    {
        var id = passport["passport_id"]?.ToString() ?? "";
        if (id.Length is > 0 and <= 80 && id.All(c => c == '-' || char.IsAsciiLetterOrDigit(c)))
            return id;
        return "";
    }
}
