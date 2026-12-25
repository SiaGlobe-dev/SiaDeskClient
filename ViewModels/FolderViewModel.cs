/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Collections.ObjectModel;
using SiaDeskClient.Models;
using SiaDeskClient.Ui;

namespace SiaDeskClient.ViewModels;

/// Папка дерева: имя, вложенные папки, свои подключения и команда «открыть».
public sealed class FolderViewModel : ViewModelBase
{
    private readonly Folder _folder;
    private readonly MainViewModel _main;

    private bool _isSelected;
    private bool _isDropTarget;

    public FolderViewModel(Folder folder, MainViewModel main)
    {
        _folder = folder;
        _main = main;

        OpenCommand = new RelayCommand(() => _main.SelectFolder(this));
    }

    public string Id => _folder.Id;
    /// Корень книги — служебная подпись интерфейса, поэтому переводится; имена пользовательских папок — данные.
    public string Name => _folder.IsRoot ? Localizer.Instance["main.root_folder"] : _folder.Name;
    public bool IsRoot => _folder.IsRoot;

    public ObservableCollection<FolderViewModel> Children { get; } = new();
    public ObservableCollection<DeviceItemViewModel> Devices { get; } = new();

    public int DeviceCount => Devices.Count;
    public int FolderCount => Children.Count;

    public string Summary
    {
        get
        {
            var text = string.Format(Localizer.Instance["main.folder.summary_pcs"], Devices.Count);
            if (Children.Count > 0) text += string.Format(Localizer.Instance["main.folder.summary_folders"], Children.Count);
            return text;
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// При запуске дерево раскрыто: человек сразу видит всю иерархию папок.
    public bool IsExpanded { get; set; } = true;

    /// Подсветка папки, пока над ней тащат плитку.
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => Set(ref _isDropTarget, value);
    }

    // Размеры карточки — те же, что у плитки ПК: считает главная ViewModel.
    public double CardWidth => _main.TileWidth;
    public double CardMinHeight => _main.TileMinHeight;
    public double CardRadius => _main.CardRadius;
    public double CardPadding => _main.CardPadding;
    public double CardMargin => _main.CardMargin;
    public double NameFontSize => _main.NameFontSize;
    public double NoteFontSize => _main.NoteFontSize;
    public double PreviewHeight => _main.PreviewHeight;
    public double PreviewRadius => _main.PreviewRadius;

    // Готовые типы для рамок: биндинг не превращает double в CornerRadius/Thickness.
    public Avalonia.CornerRadius CardCornerRadius => _main.CardCornerRadius;
    public Avalonia.CornerRadius PreviewCornerRadius => _main.PreviewCornerRadius;
    public Avalonia.Thickness CardOuterMargin => _main.CardOuterMargin;
    public Avalonia.Thickness CardInnerPadding => _main.CardInnerPadding;

    internal void RaiseSizes()
    {
        Raise(nameof(CardWidth));
        Raise(nameof(CardMinHeight));
        Raise(nameof(CardRadius));
        Raise(nameof(CardPadding));
        Raise(nameof(CardMargin));
        Raise(nameof(NameFontSize));
        Raise(nameof(NoteFontSize));
        Raise(nameof(PreviewHeight));
        Raise(nameof(PreviewRadius));
        Raise(nameof(CardCornerRadius));
        Raise(nameof(PreviewCornerRadius));
        Raise(nameof(CardOuterMargin));
        Raise(nameof(CardInnerPadding));
    }

    public RelayCommand OpenCommand { get; }

    internal Folder Folder => _folder;

    internal void RefreshCounts()
    {
        Raise(nameof(DeviceCount));
        Raise(nameof(FolderCount));
        Raise(nameof(Summary));
    }

    internal void RefreshLanguage()
    {
        Raise(nameof(Name));
        Raise(nameof(Summary));
    }
}
