/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SiaDeskClient.Ui;

namespace SiaDeskClient;

/// Одна половина двухпанельного менеджера: дерево папок и файлов одной стороны.
/// Как в FileZilla: слева сервер, справа клиент, обе панели — раскрывающиеся деревья.
/// Подписи и статусы приходят из Localizer и обновляются при смене языка.
public sealed class NavPane : INotifyPropertyChanged
{
    private readonly Localizer _loc = Localizer.Instance;
    private NavNode? _selected;
    private string _pathText = "";
    private string _statusText = "";
    private string _title = "";
    private string _subtitle = "";
    private string? _titleKey;
    private string? _subtitleKey;
    private string? _emptyKey;
    private string _emptyText = "";
    private string? _rootNameKey;
    private string _localizedLanguage;

    public NavPane()
    {
        _localizedLanguage = _loc.Language;
        _loc.PropertyChanged += OnLocalizerChanged;
    }

    public string Title
    {
        get => _titleKey is null ? _title : _loc[_titleKey];
        init => _title = value;
    }

    /// Ключ локализации заголовка (для живой смены языка).
    public string TitleKey
    {
        get => _titleKey ?? "";
        init => _titleKey = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public string Subtitle
    {
        get => _subtitleKey is null ? _subtitle : _loc[_subtitleKey];
        init => _subtitle = value;
    }

    /// Ключ локализации подзаголовка (для живой смены языка).
    public string SubtitleKey
    {
        get => _subtitleKey ?? "";
        init => _subtitleKey = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public ObservableCollection<NavNode> Roots { get; } = new();

    public NavNode? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;

            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedTitle));

            if (value is null)
            {
                RefreshStatusText();
                return;
            }

            PathText = value.FullPath;

            if (value.IsFolder)
            {
                value.EnsureLoaded();
            }

            RefreshStatusText();
        }
    }

    /// Папка, в которую попадёт перенос: выбранная папка или папка выбранного файла.
    public string TargetFolder
    {
        get
        {
            if (_selected is null) return "";
            if (_selected.IsFolder) return _selected.FullPath;

            return ParentOf(_selected.FullPath);
        }
    }

    private static string ParentOf(string path)
    {
        try
        {
            var parent = System.IO.Path.GetDirectoryName(path);
            return parent ?? "";
        }
        catch { return ""; }
    }

    public string SelectedTitle => _selected is null ? _loc["explorer.select_folder"] : _selected.Name;
    public string PathText { get => _pathText; private set { _pathText = value; OnPropertyChanged(); } }
    public string StatusText { get => _statusText; private set { _statusText = value; OnPropertyChanged(); } }

    /// Показать готовое дерево (сервер, «этот компьютер»).
    public void LoadRoot(NavNode root)
    {
        _emptyKey = null;
        _emptyText = "";
        _rootNameKey = null;

        Roots.Clear();
        Roots.Add(root);

        root.IsExpanded = true;

        var first = root.Children.FirstOrDefault(c => c.IsFolder);

        if (first is not null)
        {
            first.IsExpanded = true;
            first.IsSelected = true;
            Selected = first;
            return;
        }

        root.IsSelected = true;
        Selected = root;
    }

    /// Показать дерево и держать имя корня локализованным (без пересборки веток).
    public void LoadRoot(NavNode root, string rootNameKey)
    {
        LoadRoot(root);
        _rootNameKey = rootNameKey;
        ApplyRootName();
    }

    /// Пустая панель «не подключено» (сервер, пока нет соединения).
    public void LoadEmpty(string why)
    {
        _emptyKey = null;
        _emptyText = why;
        _rootNameKey = null;

        var root = new NavNode
        {
            Name = why,
            FullPath = "",
            IsFolder = true,
            IconKey = "drive",
            Preset = true
        };

        Roots.Clear();
        Roots.Add(root);
        root.IsExpanded = true;

        PathText = "";
        Selected = null;
        RefreshStatusText();
        OnPropertyChanged(nameof(SelectedTitle));
    }

    /// Пустая панель с локализуемой причиной: и имя корня, и статус меняют язык.
    public void LoadEmptyKey(string whyKey)
    {
        _emptyKey = whyKey;
        _emptyText = "";
        _rootNameKey = null;

        var root = new NavNode
        {
            Name = _loc[whyKey],
            FullPath = "",
            IsFolder = true,
            IconKey = "drive",
            Preset = true
        };

        Roots.Clear();
        Roots.Add(root);
        root.IsExpanded = true;

        PathText = "";
        Selected = null;
        RefreshStatusText();
        OnPropertyChanged(nameof(SelectedTitle));
    }

    private void RefreshStatusText()
    {
        string text;

        if (_selected is { } node)
        {
            if (node.IsFolder)
            {
                var folders = node.Children.Count(c => c.IsFolder);
                var files = node.Children.Count(c => !c.IsFolder);
                text = _loc.Format("explorer.status.folders_fmt", folders, files);
            }
            else
            {
                text = _loc.Format("explorer.status.file_fmt", node.SizeText, node.DateText);
            }
        }
        else
        {
            text = _emptyKey is not null ? _loc[_emptyKey] : _emptyText;
        }

        StatusText = text;
    }

    private void ApplyRootName()
    {
        if (_rootNameKey is not null && Roots.Count > 0)
        {
            Roots[0].Name = _loc[_rootNameKey];
        }
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        var language = _loc.Language;
        if (language == _localizedLanguage) return;
        _localizedLanguage = language;

        if (_emptyKey is not null && Roots.Count > 0)
        {
            Roots[0].Name = _loc[_emptyKey];
        }

        ApplyRootName();

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SelectedTitle));
        RefreshStatusText();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// Иконки навигатора: диск, папка, файл — векторные, без внешних картинок.
/// Геометрии — неизменяемые фигуры в полях: словаря-кэша здесь нет.
public static class NavIcons
{
    private static readonly Geometry DriveIcon = Geometry.Parse(
        "M2,5 H18 A2,2 0 0 1 20,7 V12 A2,2 0 0 1 18,14 H2 A2,2 0 0 1 0,12 V7 A2,2 0 0 1 2,5 Z " +
        "M14,8 A1,1 0 1 0 14,10 A1,1 0 1 0 14,8 Z M16.5,8 A1,1 0 1 0 16.5,10 A1,1 0 1 0 16.5,8 Z");

    private static readonly Geometry FolderIcon = Geometry.Parse(
        "M1,4 A1,1 0 0 1 2,3 H7 L9,5 H17 A1,1 0 0 1 18,6 V15 A1,1 0 0 1 17,16 H2 A1,1 0 0 1 1,15 Z");

    private static readonly Geometry FileIcon = Geometry.Parse(
        "M4,1 H11 L15,5 V17 A1,1 0 0 1 14,18 H4 A1,1 0 0 1 3,17 V2 A1,1 0 0 1 4,1 Z M11,1 V5 H15");

    public static Geometry Get(string key)
        => key.Equals("drive", StringComparison.OrdinalIgnoreCase) ? DriveIcon
            : key.Equals("folder", StringComparison.OrdinalIgnoreCase) ? FolderIcon
            : FileIcon;

    /// Цвет значка из активной темы. Для живой смены темы View привязывает
    /// заливку Path к тому же Fl-токену через UiStyle.Themed.
    public static IBrush BrushFor(string key, bool isFolder)
    {
        string token = isFolder ? "FlAccentBrush" : "FlMutedBrush";

        if (Application.Current is { } app && app.TryFindResource(token, out var value) && value is IBrush brush)
        {
            return brush;
        }

        return Brushes.Transparent;
    }
}
