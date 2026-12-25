/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.Encodings.Web;

namespace SiaDeskClient.Services;

/// Один элемент передачи: res_id в пакете и путь к файлу на этом ПК.
public readonly record struct ClipboardFilePart(string ResId, string Source, bool IsFolder);

/// Паспорт копирования = пакет буфера, схема sia.clipboard/3.
///
/// Один и тот же JSON в обе стороны и для любого вида копирования. В нём
/// всегда видно, КТО, КОМУ и ЧТО копирует:
///
///   id         — номер пакета: «номер узла_время» (номер узла = номер книги);
///   direction  — client-to-server / server-to-client;
///   from / to  — role, node (номер книги), pc, user, program — обе стороны;
///   data.files.items — плоский список: каждый файл со своим путём внутри
///                      копирования и своим res_id; пустая папка — отдельным
///                      элементом. Никаких ZIP: папка — это набор файлов;
///   target     — куда кладут (заполняет принимающая сторона);
///   result     — что получилось: путь, сколько файлов и папок, сколько байт.
///
/// Файл лежит рядом с программой как PASSPORT.JSON — человек видит, что скопировано,
/// и его же отправляем службе как манифест пакета.
public sealed class ClipboardPassport
{
    private sealed record Packet(JsonObject Manifest, List<ClipboardFilePart> Files);

    private readonly string _workDir;
    private readonly Func<string> _clientId;
    private readonly string _program;
    private readonly Dictionary<string, Packet> _known = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    /// workDir — папка программы (в тестах — временная), clientId — номер книги клиента.
    public ClipboardPassport(string workDir, Func<string> clientId)
    {
        _workDir = workDir;
        _clientId = clientId;
        _program = AppInfo.Name;
    }

    /// Паспорт копирования — прямо в папке программы, имя большими буквами.
    public string PassportPath => Path.Combine(_workDir, "PASSPORT.JSON");

    /// Пакеты, по которым ещё могут прийти просьбы: клиент может перезапуститься.
    public string PendingPath => Path.Combine(_workDir, "PENDING.JSON");

    /// Папка для JSON-пакетов рядом с программой: человек должен видеть файл.
    public string PacketDir
    {
        get
        {
            var dir = Path.Combine(_workDir, "clipboard");

            try { Directory.CreateDirectory(dir); }
            catch { }

            return dir;
        }
    }

    /// Папка, куда складываем принятое: рядом с программой, папка «Clip».
    public string InboxDir
    {
        get
        {
            var dir = Path.Combine(_workDir, "Clip");

            try { Directory.CreateDirectory(dir); }
            catch { }

            return dir;
        }
    }

    /// Номер этого узла — уникальный код клиента (номер книги).
    public string Node => _clientId();

    /// Уникальный номер пакета: номер узла + время. В папке сразу видно,
    /// чей это пакет, и двух одинаковых не бывает.
    public string NewId() => _clientId() + "_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// Отправитель пакета: роль, ПК, пользователь, номер узла и программа.
    public JsonObject From(string role) => new()
    {
        ["role"] = role,
        ["node"] = _clientId(),
        ["pc"] = Environment.MachineName,
        ["user"] = Environment.UserName,
        ["program"] = _program
    };

    /// Получатель пакета: роль и (если знаем) номер узла той стороны.
    public static JsonObject To(string role, string node = "", string pc = "") => new()
    {
        ["role"] = role,
        ["node"] = node,
        ["pc"] = pc
    };

    /// Направление для человека и для журнала: "client-to-server".
    public static string Direction(string from, string to) => from + "-to-" + to;

    /// Паспорт (ЭТАП 1): только описание — что, откуда, сколько. Файлы НЕ читаются
    /// и НЕ отправляются: папка на 10 ГБ даёт паспорт мгновенно, потому что
    /// берётся только имя, размер и путь каждого файла.
    /// Плоский список: папка — набор файлов; пустая папка — отдельный элемент.
    public JsonObject Build(IReadOnlyList<string> paths, string direction, string targetPath,
        out List<ClipboardFilePart> files, out string id, string peerNode = "")
    {
        id = NewId();

        var items = new JsonArray();
        var parts = new List<ClipboardFilePart>();

        long totalBytes = 0;
        var totalFiles = 0;
        var totalFolders = 0;
        var index = 0;

        void AddFile(string full, string rel)
        {
            FileInfo info;

            try { info = new FileInfo(full); }
            catch { return; }

            index++;
            totalFiles++;
            totalBytes += info.Length;

            var resId = "r" + index.ToString("000");
            var sha = "";
            try
            {
                using var stream = File.OpenRead(full);
                sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            catch
            {
                // Файл мог исчезнуть между обходом и чтением: получатель сверит размер/хеш.
            }

            items.Add(new JsonObject
            {
                ["res_id"] = resId,
                ["type"] = "file",
                ["path"] = rel,
                ["name"] = info.Name,
                ["size"] = info.Length,
                ["sha256"] = sha
            });

            parts.Add(new ClipboardFilePart(resId, full, false));
        }

        void AddFolder(string rel)
        {
            index++;
            var resId = "r" + index.ToString("000");

            items.Add(new JsonObject
            {
                ["res_id"] = resId,
                ["type"] = "folder",
                ["path"] = rel,
                ["name"] = Path.GetFileName(rel),
                ["size"] = 0,
                ["empty"] = true
            });

            parts.Add(new ClipboardFilePart(resId, "", true));
        }

        void Walk(string folder, string rel)
        {
            string[] dirs;
            string[] here;

            try
            {
                dirs = Directory.GetDirectories(folder);
                here = Directory.GetFiles(folder);
            }
            catch
            {
                return;
            }

            // Все папки считаем (человеку нужен итог «папок: 2»),
            // а в список элементов пишем ТОЛЬКО пустые: непустые возникнут
            // из путей файлов, второй раз их описывать нельзя.
            totalFolders += dirs.Length;

            if (dirs.Length == 0 && here.Length == 0)
            {
                AddFolder(rel);
                return;
            }

            foreach (var file in here) AddFile(file, rel + "\\" + Path.GetFileName(file));

            foreach (var dir in dirs) Walk(dir, rel + "\\" + Path.GetFileName(dir));
        }

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var root = new DirectoryInfo(path);
                Walk(root.FullName, root.Name);
            }
            else if (File.Exists(path))
            {
                AddFile(path, Path.GetFileName(path));
            }
        }

        files = parts;

        var rootName = paths.Count > 0 ? LeafOf(paths[0]) : "";

        return new JsonObject
        {
            ["$schema"] = "sia.clipboard/3",
            ["id"] = id,
            // Паспорт — часть потокового пакета: после него идут куски данных.
            ["stage"] = "stream",
            ["direction"] = direction,
            ["state"] = "declared",
            ["created"] = DateTimeOffset.Now.ToString("o"),
            ["expires"] = DateTimeOffset.Now.AddMinutes(30).ToString("o"),
            // Кто владелец файлов: при копировании с сервера отправитель — сервер,
            // и в паспорте стоит его номер, а не наш.
            ["from"] = direction.StartsWith("server", StringComparison.Ordinal)
                ? new JsonObject
                {
                    ["role"] = "server",
                    ["node"] = peerNode,
                    ["pc"] = "",
                    ["user"] = "",
                    ["program"] = "SiaDeskServer"
                }
                : From("client"),
            ["to"] = direction.EndsWith("-to-server", StringComparison.Ordinal)
                ? To("server")
                : To("client", _clientId()),
            ["kind"] = "files",
            ["formats"] = new JsonArray { "files" },
            // Откуда копируют — для человека: полный путь и имя папки.
            ["source"] = new JsonObject
            {
                ["path"] = paths.Count > 0 ? paths[0] : "",
                ["name"] = rootName
            },
            ["data"] = new JsonObject
            {
                ["files"] = new JsonObject
                {
                    ["location"] = "stream",
                    ["mode"] = "copy",
                    ["on_conflict"] = "rename",
                    ["total_bytes"] = totalBytes,
                    ["total_files"] = totalFiles,
                    ["total_folders"] = totalFolders,
                    ["items"] = items
                }
            },
            ["target"] = new JsonObject { ["path"] = targetPath ?? "" },
            ["result"] = new JsonObject
            {
                ["path"] = "",
                ["files"] = 0,
                ["folders"] = 0,
                ["bytes"] = 0,
                ["error"] = "",
                ["finished"] = null
            },
            ["count"] = items.Count,
            ["total_size"] = totalBytes,
            ["chunk_size_bytes"] = 262144
        };
    }

    /// Имя папки/файла из пути — без полного пути.
    public static string LeafOf(string path)
    {
        var trimmed = (path ?? "").TrimEnd('\\', '/');

        try
        {
            var name = Path.GetFileName(trimmed);
            return name.Length > 0 ? name : trimmed;
        }
        catch
        {
            return trimmed;
        }
    }

    // ------------------------------------------------------------ папки обмена

    /// Что мы отправили: один файл на пакет, имя = номер пакета.
    public string OutDir
    {
        get
        {
            var dir = Path.Combine(_workDir, "Clipboard", "out");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    /// Куда кладём принятое: своя папка пакета (в ней лежит passport.json).
    public string InDir
    {
        get
        {
            var dir = Path.Combine(_workDir, "Clipboard", "in");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public string OutPath(string id) => Path.Combine(OutDir, id + ".json");

    public string InPath(string id) => Path.Combine(InDir, id, "passport.json");

    /// Записать отправленный паспорт: человек видит файл с понятным именем.
    public string WriteOut(JsonObject manifest)
    {
        var id = manifest["id"]?.ToString() ?? "";
        if (id.Length == 0) return "";

        var path = OutPath(id);
        File.WriteAllText(path, manifest.ToJsonString(Pretty()));
        return path;
    }

    /// Записать принятый паспорт в папку пакета.
    public string WriteIn(JsonObject manifest)
    {
        var id = manifest["id"]?.ToString() ?? "";
        if (id.Length == 0) return "";

        var path = InPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, manifest.ToJsonString(Pretty()));

        return path;
    }

    /// Читать принятый паспорт (для следующего этапа: «что мне пришло»).
    public JsonObject? ReadIn(string id)
    {
        try
        {
            var path = InPath(id);
            if (!File.Exists(path)) return null;

            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// «Куда копируем» — одной строкой для окна и журнала.
    public static string Describe(JsonObject manifest)
    {
        var from = manifest["from"] as JsonObject;
        var to = manifest["to"] as JsonObject;

        string Side(JsonObject? side, string fallback)
        {
            if (side is null) return fallback;

            var role = side["role"]?.ToString() ?? fallback;
            var pc = side["pc"]?.ToString() ?? "";

            return pc.Length > 0 ? role + " «" + pc + "»" : role;
        }

        var files = Long(manifest["data"]?["files"]?["total_files"]);
        var folders = Long(manifest["data"]?["files"]?["total_folders"]);
        var bytes = Long(manifest["data"]?["files"]?["total_bytes"]);

        return Side(from, "клиент") + " → " + Side(to, "сервер") +
               " · файлов " + files + ", папок " + folders + ", " + Trim(bytes);
    }

    /// Число из документа без падения на типе: в JSON «5» бывает и int, и long.
    /// GetValue<long>() на int бросает исключение — из-за этого паспорт не читался.
    public static long Long(JsonNode? node)
    {
        try
        {
            if (node is not JsonValue value) return 0;

            if (value.TryGetValue<long>(out var big)) return big;
            if (value.TryGetValue<int>(out var small)) return small;
            if (value.TryGetValue<double>(out var real)) return (long)real;
        }
        catch
        {
            // Не числовое поле — считаем нулём, паспорт важнее.
        }

        return 0;
    }

    /// Размер по-человечески: «84,2 МБ», «512 КБ».
    public static string Trim(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024 / 1024).ToString("0.0") + " ГБ";
        if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " МБ";
        if (bytes >= 1024) return (bytes / 1024).ToString("0") + " КБ";

        return bytes + " Б";
    }

    /// Манифест для скопированного текста.
    public JsonObject BuildText(string text, string direction, out string id)
    {
        id = NewId();

        return new JsonObject
        {
            ["$schema"] = "sia.clipboard/3",
            ["id"] = id,
            ["direction"] = direction,
            ["state"] = "declared",
            ["created"] = DateTimeOffset.Now.ToString("o"),
            ["expires"] = DateTimeOffset.Now.AddMinutes(10).ToString("o"),
            ["from"] = From("client"),
            ["to"] = To(direction.EndsWith("-to-server", StringComparison.Ordinal) ? "server" : "client"),
            ["kind"] = "text",
            ["formats"] = new JsonArray { "text" },
            ["data"] = new JsonObject
            {
                ["text"] = new JsonObject
                {
                    ["location"] = "inline",
                    ["active_format"] = "text/plain",
                    ["variants"] = new JsonArray
                    {
                        new JsonObject { ["format"] = "text/plain", ["value"] = text }
                    }
                }
            },
            ["count"] = 1,
            ["total_size"] = Encoding.UTF8.GetByteCount(text)
        };
    }

    /// Записать PASSPORT.JSON рядом с программой.
    public string Write(JsonObject manifest)
    {
        File.WriteAllText(PassportPath, manifest.ToJsonString(Pretty()));
        return PassportPath;
    }

    /// Простой паспорт по списку путей (формат команды --passport): ts, side, pc,
    /// count, total_size, items[path, name, kind, size, files, sha256].
    public JsonObject BuildSimple(IReadOnlyList<string> paths)
    {
        var items = new JsonArray();
        var total = 0L;

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                long size = 0;
                var count = 0;

                try
                {
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        size += new FileInfo(file).Length;
                        count++;
                    }
                }
                catch { }

                total += size;

                items.Add(new JsonObject
                {
                    ["path"] = path,
                    ["name"] = new DirectoryInfo(path).Name,
                    ["kind"] = "dir",
                    ["size"] = size,
                    ["files"] = count
                });
            }
            else if (File.Exists(path))
            {
                var info = new FileInfo(path);
                total += info.Length;

                items.Add(new JsonObject
                {
                    ["path"] = path,
                    ["name"] = info.Name,
                    ["kind"] = "file",
                    ["size"] = info.Length,
                    ["sha256"] = Hash(path)
                });
            }
        }

        return new JsonObject
        {
            ["ts"] = DateTimeOffset.Now.ToString("o"),
            ["side"] = "client",
            ["node"] = _clientId(),
            ["pc"] = Environment.MachineName,
            ["count"] = items.Count,
            ["total_size"] = total,
            ["items"] = items
        };
    }

    /// Записать простой паспорт в PASSPORT.JSON. Возвращает путь и сам документ.
    public (string Path, JsonObject Passport) WriteSimple(IReadOnlyList<string> paths)
    {
        var passport = BuildSimple(paths);
        File.WriteAllText(PassportPath, passport.ToJsonString(Pretty()));
        return (PassportPath, passport);
    }

    /// Запомнить пакет: по нему потом отдаём данные, когда сервер попросит.
    public void Remember(string id, JsonObject manifest, IReadOnlyList<ClipboardFilePart> files)
    {
        lock (_sync)
        {
            _known[id] = new Packet(manifest, new List<ClipboardFilePart>(files));
            SavePending();
        }
    }

    /// Найти пакет по номеру (при первом обращении читаем PENDING.JSON с диска).
    public (JsonObject Manifest, List<ClipboardFilePart> Files)? Get(string id)
    {
        lock (_sync)
        {
            if (_known.Count == 0) LoadPending();

            if (!_known.TryGetValue(id, out var value)) return null;
            return (value.Manifest, value.Files);
        }
    }

    /// Просроченные пакеты в список «ожидающих» не держим: иначе файл растёт бесконечно.
    private static bool Expired(JsonObject manifest)
    {
        try
        {
            var raw = manifest["expires"]?.ToString();
            if (string.IsNullOrWhiteSpace(raw)) return false;

            return DateTimeOffset.TryParse(raw, out var when) && when < DateTimeOffset.Now;
        }
        catch
        {
            return false;
        }
    }

    private void SavePending()
    {
        try
        {
            var items = new JsonArray();

            foreach (var (id, value) in _known)
            {
                if (Expired(value.Manifest)) continue;

                var files = new JsonArray();
                foreach (var part in value.Files)
                {
                    files.Add(new JsonObject
                    {
                        ["res"] = part.ResId,
                        ["source"] = part.Source,
                        ["folder"] = part.IsFolder
                    });
                }

                items.Add(new JsonObject
                {
                    ["id"] = id,
                    ["manifest"] = value.Manifest.DeepClone(),
                    ["files"] = files
                });
            }

            File.WriteAllText(PendingPath, items.ToJsonString(Pretty()));
        }
        catch
        {
            // Журнал ведёт сервис: здесь только файл, чтобы не тянуть ILogger в хранилище.
        }
    }

    private void LoadPending()
    {
        try
        {
            if (!File.Exists(PendingPath)) return;

            if (JsonNode.Parse(File.ReadAllText(PendingPath)) is not JsonArray items) return;

            foreach (var entry in items)
            {
                if (entry is not JsonObject item) continue;

                var id = item["id"]?.ToString() ?? "";
                if (id.Length == 0) continue;

                var manifest = item["manifest"] as JsonObject;
                if (manifest is null) continue;

                var files = new List<ClipboardFilePart>();

                if (item["files"] is JsonArray list)
                {
                    foreach (var f in list)
                    {
                        if (f is not JsonObject file) continue;

                        files.Add(new ClipboardFilePart(
                            file["res"]?.ToString() ?? "",
                            file["source"]?.ToString() ?? "",
                            file["folder"]?.GetValue<bool>() ?? false));
                    }
                }

                _known[id] = new Packet(manifest, files);
            }
        }
        catch
        {
            // Битый PENDING.JSON не должен мешать работе: пакет просто не найдётся.
        }
    }

    private static string Hash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch
        {
            return "";
        }
    }

    private static JsonSerializerOptions Pretty() => new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// Элементы пакета по его номеру — для отдачи по просьбе сервера.
    public ClipboardFilePart? Part(string packetId, string resId)
        => Get(packetId)?.Files.FirstOrDefault(part => part.ResId == resId);
}
