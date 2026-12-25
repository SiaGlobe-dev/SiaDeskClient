/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SiaDeskClient.Models;

/// Папка книги подключений: имя, вложенные папки и свои подключения.
/// Дерево держим коллекциями, чтобы View мог рисовать его через TreeView с шаблоном.
public sealed class Folder
{
    /// Номер папки в книге (12-hex). Имя — только для показа: по нему нельзя
    /// отличить две папки с одинаковым названием в разных ветках.
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// Корень книги: у него нет родителя, и он не считается папкой плитки.
    public bool IsRoot { get; init; }

    public Folder? Parent { get; set; }

    public ObservableCollection<Folder> Children { get; } = new();

    public ObservableCollection<Device> Devices { get; } = new();

    /// Все папки начиная с этой (обход в глубину) — для поиска по имени.
    public IEnumerable<Folder> SelfAndChildren()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var found in child.SelfAndChildren())
                yield return found;
    }
}