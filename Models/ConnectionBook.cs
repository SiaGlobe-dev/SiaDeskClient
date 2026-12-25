/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;

namespace SiaDeskClient.Models;

/// Вся книга подключений: дерево папок, устройства и две настройки, которые
/// исторически лежат в том же файле (частота пинга и подпись папки на плитке).
/// Папка в книге живёт по номеру (id), а имя — только для показа человеку.
public sealed class ConnectionBook
{
    /// Номер формата книги: v4 — у папок есть id/parentId, у подключения folderId.
    public const int FormatVersion = 4;

    /// Номер формата, который был в прочитанном файле (у новой книги — FormatVersion).
    public int LoadedVersion { get; set; } = 3;

    public Folder Root { get; } = new() { Name = "Клиенты", IsRoot = true };

    public int PingSeconds { get; set; } = 30;

    public bool ShowFolderName { get; set; }

    /// Номер для папки: тот же вид, что у новых подключений (12 hex).
    public static string NewId() => Guid.NewGuid().ToString("n")[..12];

    /// Все папки книги в порядке дерева (корень первым).
    public IEnumerable<Folder> AllFolders() => Root.SelfAndChildren();

    /// Все подключения книги в порядке дерева.
    public IEnumerable<Device> AllDevices()
    {
        foreach (var folder in Root.SelfAndChildren())
            foreach (var device in folder.Devices)
                yield return device;
    }

    /// Папка по номеру: пустой номер — корень, неизвестный — null.
    public Folder? FolderById(string id)
    {
        if (id.Length == 0) return Root;

        foreach (var folder in Root.SelfAndChildren())
            if (folder.Id == id) return folder;

        return null;
    }

    /// Папка по номеру, а если такого нет — корень книги.
    public Folder FolderOrRoot(string id) => FolderById(id) ?? Root;

    /// Папка по имени (пустое имя — корень); если её нет — корень.
    /// Осталось для старых книг и формы подключения: ключ книги — номер.
    public Folder FolderByName(string name)
    {
        if (name.Length == 0) return Root;

        foreach (var folder in Root.SelfAndChildren())
            if (folder.Name == name) return folder;

        return Root;
    }

    /// Папка по имени, а если её нет — создаём в корне (так работала форма подключения).
    public Folder FolderEnsure(string name)
    {
        if (name.Length == 0) return Root;

        foreach (var folder in Root.SelfAndChildren())
            if (folder.Name == name) return folder;

        var created = new Folder { Id = NewId(), Name = name, Parent = Root };
        Root.Children.Add(created);
        return created;
    }
}
