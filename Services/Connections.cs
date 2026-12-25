/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SiaDeskClient.Models;

namespace SiaDeskClient.Services;

/// Книга подключений: чтение, запись и операции над папками и плитками.
/// Формат siadesk_connections.json — часть контракта: его читают другие копии
/// программы, поэтому старые ключи (name, parent, group) остаются на месте.
/// С версии 4 папка живёт по номеру: folders[{id, name, parentId, parent}],
/// у подключения появился folderId. Запись двойная (номер + имя), чтобы старая
/// копия программы читала книгу как раньше.
public interface IConnectionRepository
{
    string Path { get; }

    /// Прочитать книгу. Нет файла — пустая книга с корнем «Клиенты».
    ConnectionBook Load();

    /// Записать книгу целиком (папки + подключения + настройки).
    void Save(ConnectionBook book);

    /// Привести файл к формату 4: номера папкам, parentId, folderId.
    /// Перед первой записью рядом остаётся копия книги прежней версии.
    /// true — файл обновлён.
    bool EnsureFormat();

    /// Перенести подключение в папку (пустой номер — корень).
    void MoveDevice(string deviceId, string folderId);

    /// Перенос папки в другую папку (пусто — в корень). false — нельзя (внутрь себя).
    bool MoveFolder(string folderId, string newParentId);

    /// Добавить папку внутрь родителя (пустой номер родителя — корень).
    Folder AddFolder(string parentId, string name);

    /// Переименовать папку по номеру. Номер и подключения не меняются.
    void RenameFolder(string folderId, string newName);

    /// Удалить папку: содержимое поднимается на уровень выше.
    void DeleteFolder(string folderId);

    /// Скопировать подключение (новая запись с новым id и именем).
    Device? CopyDevice(string deviceId, string newName);

    /// Найти подключение по номеру (для формы редактирования).
    Device? Find(string deviceId);

    /// Записать подключение: новая запись (пустой Id) или правка существующей.
    /// plainPassword пустой — пароль остаётся прежним (его не стираем случайно).
    void Upsert(Device device, string plainPassword);

    /// Удалить подключение по номеру.
    void Delete(string deviceId);

    void SetPingSeconds(int seconds);
    void SetShowFolderName(bool on);
}

public sealed class JsonConnectionRepository : IConnectionRepository
{
    private const string FileName = "siadesk_connections.json";

    private readonly ILogger _log;
    private readonly ISecretStore _secrets;
    private readonly string _dir;
    private ConnectionBook? _book;

    /// Файл прочитан в старом виде: без номеров папок или версией ниже 4.
    private bool _formatOutdated;

    /// dir — папка книги; в программе это папка exe, в тестах — временная.
    public JsonConnectionRepository(ILogger log, ISecretStore secrets, string? dir = null)
    {
        _log = log;
        _secrets = secrets;
        _dir = dir ?? AppContext.BaseDirectory;
    }

    public string Path => System.IO.Path.Combine(_dir, FileName);

    public ConnectionBook Load()
    {
        var book = new ConnectionBook();

        try
        {
            if (!File.Exists(Path))
            {
                _book = book;
                return book;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(Path));
            var json = doc.RootElement;

            if (json.TryGetProperty("root_name", out var rn) && rn.GetString() is { Length: > 0 } rootName)
                book.Root.Name = rootName;

            book.LoadedVersion =
                json.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.Number && ver.TryGetInt32(out var version)
                    ? version
                    : 3;

            // Папки лежат плоским списком: собираем дерево. Сначала по номерам,
            // без номеров (старая книга) — по именам, как было раньше.
            var items = new List<(Folder Folder, string ParentId, string ParentName)>();
            var byId = new Dictionary<string, Folder>(StringComparer.Ordinal);
            var byName = new Dictionary<string, Folder>(StringComparer.Ordinal);

            if (json.TryGetProperty("folders", out var folders) && folders.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in folders.EnumerateArray())
                {
                    string Str(string key) => f.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";

                    var name = Str("name");
                    if (name.Length == 0) continue;

                    var folder = new Folder { Id = Str("id"), Name = name };
                    items.Add((folder, Str("parentId"), Str("parent")));

                    byName.TryAdd(name, folder);
                    if (folder.Id.Length > 0) byId.TryAdd(folder.Id, folder);
                }
            }

            // Номера папкам, которых ещё нет: номер один раз и навсегда.
            var assigned = false;
            foreach (var (folder, _, _) in items)
            {
                if (folder.Id.Length > 0) continue;

                folder.Id = ConnectionBook.NewId();
                byId.TryAdd(folder.Id, folder);
                assigned = true;
            }

            foreach (var (folder, parentId, parentName) in items)
            {
                Folder? parent =
                    (parentId.Length > 0 && byId.TryGetValue(parentId, out var known) ? known : null)
                    ?? (parentName.Length > 0 && byName.TryGetValue(parentName, out var named) ? named : null);

                folder.Parent = parent ?? book.Root;
                folder.Parent.Children.Add(folder);
            }

            // Ветка, замкнувшаяся на себя, не должна исчезнуть из дерева:
            // всё, до чего не дойти от корня, поднимаем в корень.
            var reachable = new HashSet<Folder>();
            void Mark(Folder folder)
            {
                if (!reachable.Add(folder)) return;
                foreach (var child in folder.Children.ToArray()) Mark(child);
            }

            Mark(book.Root);

            foreach (var (folder, _, _) in items)
            {
                if (reachable.Contains(folder)) continue;

                _log.Info("книга: папка «" + folder.Name + "» стояла в замкнутой ветке — поднята в корень");
                if (folder.Parent is not null) folder.Parent.Children.Remove(folder);
                folder.Parent = book.Root;
                book.Root.Children.Add(folder);
                Mark(book.Root);
            }

            if (json.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in list.EnumerateArray())
                {
                    string Str(string key) => c.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";

                    var port = c.TryGetProperty("port", out var pv) && pv.ValueKind == JsonValueKind.Number && pv.TryGetInt32(out var parsed)
                        ? parsed
                        : 48803;

                    var device = new Device
                    {
                        Id = Str("id"),
                        Name = Str("name"),
                        Host = Str("host"),
                        Port = port,
                        Group = Str("group"),
                        FolderId = Str("folderId"),
                        Access = Str("access") == "view" ? DeviceAccess.View : DeviceAccess.Full,
                        Fps = c.TryGetProperty("fps", out var fps) && fps.ValueKind == JsonValueKind.Number && fps.TryGetInt32(out var fpsValue) ? fpsValue : 18,
                        Quality = c.TryGetProperty("quality", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt32(out var qValue) ? qValue : 90,
                        Scale = c.TryGetProperty("scale", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetDouble(out var scaleValue) ? scaleValue : 1,
                        Mode = Str("mode") is { Length: > 0 } mode ? mode : "high",
                    Stretch = c.TryGetProperty("stretch", out var stretch) && stretch.ValueKind == JsonValueKind.True,
                        Login = Str("login"),
                        EncryptedPassword = Str("password"),
                        EncryptedDeviceKey = Str("key"),
                        Note = Str("note")
                    };

                    // Папка подключения: сначала номер, потом имя (старая книга),
                    // иначе «Без папки» (корень). Подключение не теряется никогда.
                    var target = ResolveDeviceFolder(book, device.FolderId, device.Group);
                    device.FolderId = target.IsRoot ? "" : target.Id;
                    device.Group = target.IsRoot ? "" : target.Name;
                    target.Devices.Add(device);
                }
            }

            book.PingSeconds = json.TryGetProperty("ping_seconds", out var ping)
                               && ping.ValueKind == JsonValueKind.Number
                               && ping.TryGetInt32(out var seconds)
                ? Math.Max(5, seconds)
                : 30;

            book.ShowFolderName = json.TryGetProperty("show_folder_name", out var show) && show.ValueKind == JsonValueKind.True;

            _formatOutdated = assigned || book.LoadedVersion < ConnectionBook.FormatVersion;
            _book = book;
            return book;
        }
        catch (Exception ex)
        {
            _log.Error("книга подключений: " + ex.Message, ex);
            _book = book;
            return book;
        }
    }

    public bool EnsureFormat()
    {
        var book = _book ?? Load();

        var missing = book.AllFolders().Any(f => !f.IsRoot && f.Id.Length == 0);
        if (!missing && !_formatOutdated && book.LoadedVersion >= ConnectionBook.FormatVersion) return false;

        Backup(book.LoadedVersion);
        Save(book);
        _log.Info("книга подключений: формат " + ConnectionBook.FormatVersion + ", номера папкам выданы");
        return true;
    }

    public void Save(ConnectionBook book)
    {
        try
        {
            // Сохраняем только структуру и подключения: посторонние поля файла
            // (если их дописала другая версия программы) остаются как были.
            var root = File.Exists(Path)
                ? JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new JsonObject()
                : new JsonObject();

            root["root_name"] = book.Root.Name;
            root["ping_seconds"] = book.PingSeconds;
            root["show_folder_name"] = book.ShowFolderName;
            root["version"] = ConnectionBook.FormatVersion;

            // Двойная запись: номер папки — источник истины, имя — для показа и
            // для старых копий программы, которые о номерах ещё не знают.
            var folders = new JsonArray();
            void Walk(Folder folder)
            {
                foreach (var device in folder.Devices)
                {
                    device.FolderId = folder.IsRoot ? "" : folder.Id;
                    device.Group = folder.IsRoot ? "" : folder.Name;
                }

                foreach (var child in folder.Children)
                {
                    if (child.Id.Length == 0) child.Id = ConnectionBook.NewId();

                    folders.Add(new JsonObject
                    {
                        ["id"] = child.Id,
                        ["name"] = child.Name,
                        ["parentId"] = folder.IsRoot ? "" : folder.Id,
                        ["parent"] = folder.IsRoot ? "" : folder.Name
                    });

                    Walk(child);
                }
            }
            Walk(book.Root);
            root["folders"] = folders;

            // Посторонние поля подключения (fps, quality, scale, mode, apps) писали
            // другие версии программы: берём запись из файла и меняем только известные поля.
            var known = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            if (root["connections"] is JsonArray previous)
            {
                foreach (var node in previous)
                {
                    if (node is not JsonObject item) continue;

                    var id = item["id"]?.ToString() ?? "";
                    if (id.Length > 0) known[id] = item;
                }
            }

            var connections = new JsonArray();
            foreach (var device in book.AllDevices())
            {
                var item = known.TryGetValue(device.Id, out var saved)
                    ? (JsonObject)saved.DeepClone()
                    : new JsonObject();

                item["id"] = device.Id;
                item["name"] = device.Name;
                item["host"] = device.Host;
                item["port"] = device.Port;
                item["group"] = device.Group;
                item["folderId"] = device.FolderId;
                item["access"] = device.Access == DeviceAccess.View ? "view" : "full";
                item["login"] = device.Login;
                item["password"] = device.EncryptedPassword;
                item["key"] = device.EncryptedDeviceKey;
                item["fps"] = device.Fps;
                item["quality"] = device.Quality;
                item["scale"] = device.Scale;
                item["mode"] = device.Mode;
                item["stretch"] = device.Stretch;
                if (item["apps"] is null) item["apps"] = new JsonObject();

                connections.Add(item);
            }
            root["connections"] = connections;

            File.WriteAllText(Path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            book.LoadedVersion = ConnectionBook.FormatVersion;
            _formatOutdated = false;
            _book = book;
        }
        catch (Exception ex)
        {
            _log.Error("книга подключений (запись): " + ex.Message, ex);
        }
    }

    /// Копия книги прежнего формата — один раз, рядом с самой книгой.
    private void Backup(int version)
    {
        try
        {
            if (!File.Exists(Path)) return;

            var copy = System.IO.Path.Combine(_dir, "siadesk_connections.v" + Math.Max(3, version) + ".json");
            if (File.Exists(copy)) return;

            File.Copy(Path, copy);
            _log.Info("книга подключений: копия прежнего формата — " + System.IO.Path.GetFileName(copy));
        }
        catch (Exception ex)
        {
            _log.Error("книга подключений (копия формата): " + ex.Message, ex);
        }
    }

    public void MoveDevice(string deviceId, string folderId)
    {
        var book = _book ?? Load();
        var device = book.AllDevices().FirstOrDefault(d => d.Id == deviceId);
        if (device is null) return;

        var from = ContainerOf(book, device);
        var to = book.FolderOrRoot(folderId);

        if (from is not null && ReferenceEquals(from, to)) return;

        from?.Devices.Remove(device);
        if (!to.Devices.Contains(device)) to.Devices.Add(device);

        device.FolderId = to.IsRoot ? "" : to.Id;
        device.Group = to.IsRoot ? "" : to.Name;
        Save(book);
    }

    /// Перенос папки в другую папку (пустой номер — в корень).
    /// Внутрь самой себя переносить нельзя: дерево порвётся.
    public bool MoveFolder(string folderId, string newParentId)
    {
        var book = _book ?? Load();
        var folder = book.FolderById(folderId);
        if (folder is null || folder.IsRoot) return false;

        var target = book.FolderOrRoot(newParentId);
        if (ReferenceEquals(folder, target)) return false;

        // Цель не должна быть внутри переносимой папки.
        foreach (var nested in folder.SelfAndChildren())
            if (ReferenceEquals(nested, target)) return false;

        if (ReferenceEquals(folder.Parent, target)) return false;

        folder.Parent?.Children.Remove(folder);
        folder.Parent = target;
        target.Children.Add(folder);
        Save(book);
        return true;
    }
    public Folder AddFolder(string parentId, string name)
    {
        var book = _book ?? Load();
        var parent = book.FolderOrRoot(parentId);
        var unique = UniqueName(parent, name);

        var folder = new Folder { Id = ConnectionBook.NewId(), Name = unique, Parent = parent };
        parent.Children.Add(folder);
        Save(book);
        return folder;
    }

    public void RenameFolder(string folderId, string newName)
    {
        var book = _book ?? Load();
        var folder = book.FolderById(folderId);
        if (folder is null || folder.IsRoot) return;

        var trimmed = newName.Trim();
        if (trimmed.Length == 0) return;

        folder.Name = trimmed;
        Save(book);
    }

    public void DeleteFolder(string folderId)
    {
        var book = _book ?? Load();
        var folder = book.FolderById(folderId);
        if (folder is null || folder.IsRoot || folder.Parent is null) return;

        var parent = folder.Parent;

        foreach (var child in folder.Children.ToArray())
        {
            folder.Children.Remove(child);
            child.Parent = parent;
            parent.Children.Add(child);
        }

        foreach (var device in folder.Devices.ToArray())
        {
            folder.Devices.Remove(device);
            device.FolderId = parent.IsRoot ? "" : parent.Id;
            device.Group = parent.IsRoot ? "" : parent.Name;
            parent.Devices.Add(device);
        }

        parent.Children.Remove(folder);
        Save(book);
    }

    public Device? CopyDevice(string deviceId, string newName)
    {
        var book = _book ?? Load();
        var source = book.AllDevices().FirstOrDefault(d => d.Id == deviceId);
        if (source is null) return null;

        var copy = new Device
        {
            Id = ConnectionBook.NewId(),
            Name = newName,
            Host = source.Host,
            Port = source.Port,
            Group = source.Group,
            FolderId = source.FolderId,
            Access = source.Access,
            Login = source.Login,
            EncryptedPassword = source.EncryptedPassword,
            EncryptedDeviceKey = source.EncryptedDeviceKey,
            Fps = source.Fps,
            Quality = source.Quality,
            Scale = source.Scale,
            Mode = source.Mode,
            Stretch = source.Stretch
        };

        book.FolderOrRoot(copy.FolderId).Devices.Add(copy);
        Save(book);
        return copy;
    }

    public Device? Find(string deviceId)
    {
        var book = _book ?? Load();
        return book.AllDevices().FirstOrDefault(d => d.Id == deviceId);
    }

    public void Upsert(Device device, string plainPassword)
    {
        var book = _book ?? Load();

        var existing = device.Id.Length > 0
            ? book.AllDevices().FirstOrDefault(d => d.Id == device.Id)
            : null;

        var target = TargetFolder(book, device, existing);

        if (existing is null)
        {
            device.Id = device.Id.Length > 0 ? device.Id : ConnectionBook.NewId();
            device.EncryptedPassword = plainPassword.Length > 0 ? _secrets.Encrypt(plainPassword) : "";
            device.FolderId = target.IsRoot ? "" : target.Id;
            device.Group = target.IsRoot ? "" : target.Name;
            target.Devices.Add(device);
        }
        else
        {
            existing.Name = device.Name;
            existing.Host = device.Host;
            existing.Port = device.Port;
            existing.Login = device.Login;
            existing.EncryptedDeviceKey = device.EncryptedDeviceKey;
            existing.Access = device.Access;
            existing.Fps = device.Fps;
            existing.Quality = device.Quality;
            existing.Scale = device.Scale;
            existing.Mode = device.Mode;
            existing.Stretch = device.Stretch;

            if (plainPassword.Length > 0) existing.EncryptedPassword = _secrets.Encrypt(plainPassword);

            var current = ContainerOf(book, existing);
            if (!ReferenceEquals(current, target))
            {
                current?.Devices.Remove(existing);
                if (!target.Devices.Contains(existing)) target.Devices.Add(existing);
            }

            existing.FolderId = target.IsRoot ? "" : target.Id;
            existing.Group = target.IsRoot ? "" : target.Name;
        }

        Save(book);
    }

    public void Delete(string deviceId)
    {
        var book = _book ?? Load();
        var device = book.AllDevices().FirstOrDefault(d => d.Id == deviceId);
        if (device is null) return;

        ContainerOf(book, device)?.Devices.Remove(device);
        Save(book);
    }

    public void SetPingSeconds(int seconds)
    {
        var book = _book ?? Load();
        book.PingSeconds = Math.Max(5, seconds);
        Save(book);
    }

    public void SetShowFolderName(bool on)
    {
        var book = _book ?? Load();
        book.ShowFolderName = on;
        Save(book);
    }

    /// Папка, в которой лежит подключение (по обходу дерева, а не по имени).
    private static Folder? ContainerOf(ConnectionBook book, Device device)
        => book.AllFolders().FirstOrDefault(f => f.Devices.Contains(device));

    /// Куда положить подключение: номер папки главнее, имя — запасной путь
    /// (форма подключения и старые книги знают только имя).
    private static Folder TargetFolder(ConnectionBook book, Device device, Device? existing)
    {
        if (device.FolderId.Length > 0 && book.FolderById(device.FolderId) is { } byId)
        {
            // Номер известен и имя не меняли — оставляем папку как есть.
            if (device.Group.Length == 0 || string.Equals(byId.Name, device.Group, StringComparison.Ordinal))
                return byId;
        }

        if (device.Group.Length > 0) return book.FolderEnsure(device.Group);

        // Форма не прислала ни номера, ни имени — оставляем там, где было.
        if (existing is not null)
        {
            var current = ContainerOf(book, existing);
            if (current is not null) return current;
        }

        return book.Root;
    }

    /// Папка подключения при чтении: номер → имя → корень.
    private static Folder ResolveDeviceFolder(ConnectionBook book, string folderId, string group)
    {
        if (folderId.Length > 0 && book.FolderById(folderId) is { } byId) return byId;

        if (group.Length > 0)
        {
            foreach (var folder in book.AllFolders())
                if (!folder.IsRoot && folder.Name == group) return folder;
        }

        return book.Root;
    }

    private static string UniqueName(Folder parent, string baseName)
    {
        var name = baseName;
        var index = 2;

        while (parent.Children.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = baseName + " " + index;
            index++;
        }

        return name;
    }
}
