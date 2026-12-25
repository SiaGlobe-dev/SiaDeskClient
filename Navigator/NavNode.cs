/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using SiaDeskClient.Ui;

namespace SiaDeskClient;

/// Узел дерева навигатора: папка или файл. Дети подгружаются лениво — при первом
/// раскрытии, как в двухпанельном менеджере: в дереве и папки, и файлы.
public sealed class NavNode : INotifyPropertyChanged
{
    private bool _loaded;
    private bool _expanded;
    private bool _isSelected;
    private string _name = "";

    /// Имя узла обновляется при смене языка (корни дерева), поэтому уведомляет.
    public required string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
        }
    }
    public required string FullPath { get; init; }
    public bool IsFolder { get; init; }
    public string SizeText { get; init; } = "";
    public string DateText { get; init; } = "";

    public ObservableCollection<NavNode> Children { get; } = new();

    /// Иконка: drive / folder / file.
    public string IconKey { get; init; } = "file";

    public bool HasChildren { get; set; }

    /// Узел задан вручную (сервер, «этот компьютер»): файловую систему не читать.
    public bool Preset { get; init; }

    /// Своя загрузка детей — для панели сервера (данные приходят по сети).
    public Func<NavNode, List<NavNode>>? ChildLoader { get; init; }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            OnPropertyChanged();
            if (value) EnsureLoaded();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    /// Системные папки, которые не показываем: Windows, Program Files и подобное.
    /// Это список имён (не кэш состояния): один и тот же для всех узлов дерева.
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Users", "Program Files", "Program Files (x86)", "ProgramData",
        "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs",
        "MSOCache", "Config.Msi", "$WinREAgent", "$SysReset", "$Windows.~BT",
        "$Windows.~WS", "Documents and Settings", "OneDrive", "OneDriveTemp",
        "AppData", "Application Data", "Local Settings", "Default"
    };

    /// Скрытая или системная папка — не показываем.
    public static bool IsSystemDir(DirectoryInfo dir)
    {
        if (Skip.Contains(dir.Name)) return true;

        try
        {
            if ((dir.Attributes & FileAttributes.Hidden) != 0) return true;
            if ((dir.Attributes & FileAttributes.System) != 0) return true;
        }
        catch { }

        return false;
    }

    /// Загрузить содержимое папки: сначала папки, потом файлы.
    public void EnsureLoaded()
    {
        if (_loaded || !IsFolder) return;

        // Панель сервера: дети приходят от службы, а не из локальной файловой системы.
        if (ChildLoader is not null)
        {
            _loaded = true;
            Children.Clear();

            try
            {
                foreach (var child in ChildLoader(this)) Children.Add(child);
            }
            catch { }

            OnPropertyChanged(nameof(Children));
            return;
        }

        // Узел собран вручную — дети уже на месте.
        if (Preset) return;

        _loaded = true;
        Children.Clear();

        try
        {
            var dirs = new DirectoryInfo(FullPath).GetDirectories()
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Take(200);

            foreach (var dir in dirs)
            {
                if (IsSystemDir(dir)) continue;

                var hasSub = HasAnySubfolder(dir);

                var child = new NavNode
                {
                    Name = dir.Name,
                    FullPath = dir.FullName,
                    IsFolder = true,
                    IconKey = "folder",
                    HasChildren = hasSub
                };

                // Заглушка: без неё в дереве нет значка раскрытия, пока папка
                // ещё не загружена (дерево считает её пустой).
                if (hasSub) child.Children.Add(NavNode.More());

                Children.Add(child);
            }
        }
        catch { }

        foreach (var file in ReadFiles(FullPath)) Children.Add(file);

        // Порядок как в Проводнике: папки сверху, дальше по имени.
        NavSort.Reorder(this);

    }

    /// Перечитать папку заново (после копирования файлов).
    public void Reload()
    {
        _loaded = false;
        Children.Clear();

        if (IsFolder) EnsureLoaded();

        IsSelected = true;
    }

    /// Заглушка «есть вложенные папки» — даёт значок раскрытия в дереве.
    public static NavNode More() => new()
    {
        Name = "…",
        FullPath = "",
        IsFolder = false,
        Preset = true,
        IconKey = "file"
    };

    private static bool HasAnySubfolder(DirectoryInfo dir)
    {
        try { return dir.EnumerateDirectories().Any(); }
        catch { return false; }
    }

    /// Файлы папки — листья дерева.
    public static List<NavNode> ReadFiles(string folder)
    {
        var result = new List<NavNode>();

        try
        {
            foreach (var file in new DirectoryInfo(folder).GetFiles()
                         .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(500))
            {
                result.Add(new NavNode
                {
                    Name = file.Name,
                    FullPath = file.FullName,
                    IsFolder = false,
                    IconKey = "file",
                    SizeText = SizeOf(file.Length),
                    DateText = file.LastWriteTime.ToString("dd.MM.yyyy HH:mm")
                });
            }
        }
        catch { }

        return result;
    }

    public static string SizeOf(long bytes)
    {
        var loc = Localizer.Instance;
        if (bytes < 1024) return loc.Format("explorer.unit.bytes_fmt", bytes);
        if (bytes < 1024 * 1024) return loc.Format("explorer.unit.kb_fmt", (bytes / 1024.0).ToString("0.0"));
        if (bytes < 1024L * 1024 * 1024) return loc.Format("explorer.unit.mb_fmt", (bytes / (1024.0 * 1024)).ToString("0.0"));
        return loc.Format("explorer.unit.gb_fmt", (bytes / (1024.0 * 1024 * 1024)).ToString("0.00"));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
