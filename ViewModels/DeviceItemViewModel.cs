/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Threading.Tasks;
using SiaDeskClient.Models;
using SiaDeskClient.Services;

namespace SiaDeskClient.ViewModels;

/// Плитка одного ПК: что показать и что можно сделать.
/// Ни HTTP, ни файлов, ни DPAPI — только состояние и команды, которые зовут сервисы.
public sealed class DeviceItemViewModel : ViewModelBase
{
    private readonly Device _device;
    private readonly MainViewModel _main;

    private bool? _isOnline;
    private bool? _isReachable;
    private bool _isSelected;
    private byte[]? _shot;

    public DeviceItemViewModel(Device device, MainViewModel main)
    {
        _device = device;
        _main = main;

        OpenCommand = new RelayCommand(() => _main.OpenDevice(this));
        CopyCommand = new RelayCommand(() => _main.CopyDevice(this));
        ToggleAccessCommand = new RelayCommand(() => _main.ToggleAccess(this));
        SettingsCommand = new RelayCommand(() => _main.EditDevice(this));
        TakeShotCommand = new AsyncRelayCommand(() => _main.TakeShotAsync(this), _main.Log);
    }

    public string Id => _device.Id;
    public string Name => _device.Name;
    public string Host => _device.Host;
    public int Port => _device.Port;

    /// В строке IP — только адрес. Порт показывается отдельной строкой ниже.
    public string Address => _device.Host;

    /// Папка, в которой лежит плитка (пусто — корень): подпись на плитке.
    public string FolderName => _device.Group;

    /// Номер папки плитки (пусто — корень): по нему переносим, а не по имени.
    public string FolderId => _device.FolderId;

    /// Что показать вместо адреса: при маске — 192.168.***.***.
    public string IpDisplay => TileSettings.Mask ? Masking.Ip(_device.Host) : _device.Host;

    /// Что показать вместо порта: при маске — 48***.
    public string PortDisplay => TileSettings.Mask ? Masking.Port(_device.Port) : _device.Port.ToString();

    /// Размытие IP на плитке (0 — чётко, при маске не нужно).
    public double IpBlur => TileSettings.Mask ? 0 : TileSettings.IpBlur;

    /// Размытие порта на плитке.
    public double PortBlur => TileSettings.Mask ? 0 : TileSettings.PortBlur;

    public bool HasFolder => _device.Group.Length > 0;

    public string FolderLabel => HasFolder ? _device.Group : "";

    public bool IsFullAccess => _device.Access == DeviceAccess.Full;

    /// Онлайн-состояние: null — ещё не проверяли, true — в сети, false — не ответил.
    public bool? IsOnline
    {
        get => _isOnline;
        set
        {
            if (!Set(ref _isOnline, value)) return;
            Raise(nameof(IsOnlineActive));
            Raise(nameof(IsOffline));
        }
    }

    /// Сам ПК отвечает в сети (ICMP или TCP 445), независимо от службы SiaDesk.
    public bool? IsReachable
    {
        get => _isReachable;
        set
        {
            if (!Set(ref _isReachable, value)) return;
            Raise(nameof(IsReachableActive));
            Raise(nameof(IsReachableOffline));
        }
    }

    // Булевы представления для классов тематических индикаторов (DynamicResource).
    public bool IsOnlineActive => IsOnline == true;
    public bool IsOffline => IsOnline == false;
    public bool IsReachableActive => IsReachable == true;
    public bool IsReachableOffline => IsReachable == false;

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// Снимок экрана в байтах: View превращает его в картинку конвертером.
    public byte[]? Shot
    {
        get => _shot;
        set => Set(ref _shot, value);
    }

    public bool HasShot => _shot is { Length: > 0 };

    // Размеры карточки: берём у главной ViewModel (она считает их из кита),
    // чтобы шаблон привязывался к своим свойствам, а не к родительскому окну.
    public double CardWidth => _main.TileWidth;
    public double CardMinHeight => _main.TileMinHeight;
    public double CardRadius => _main.CardRadius;
    public double CardPadding => _main.CardPadding;
    public double CardMargin => _main.CardMargin;
    public double NameFontSize => _main.NameFontSize;
    public double AddressFontSize => _main.AddressFontSize;
    public double PortFontSize => _main.PortFontSize;
    public double FolderLabelFontSize => _main.FolderLabelFontSize;
    public double PreviewHeight => _main.PreviewHeight;
    public double PreviewRadius => _main.PreviewRadius;
    public double DotSize => _main.DotSize;
    public double ActionSize => _main.ActionSize;
    public double ActionRadius => _main.ActionRadius;
    public double ActionGlyph => _main.ActionGlyph;
    public double ActionPlateSize => _main.ActionPlateSize;
    public bool ShowFolderName => _main.ShowFolderName;
    public bool ShowTilePort => _main.ShowTilePort;
    public bool ShowTileButtons => _main.ShowTileButtons;

    // Готовые типы для рамок: биндинг не превращает double в CornerRadius/Thickness.
    public Avalonia.CornerRadius CardCornerRadius => _main.CardCornerRadius;
    public Avalonia.CornerRadius PreviewCornerRadius => _main.PreviewCornerRadius;
    public Avalonia.CornerRadius ActionCornerRadius => _main.ActionCornerRadius;
    public Avalonia.CornerRadius ActionPlateCornerRadius => _main.ActionPlateCornerRadius;
    public Avalonia.Thickness CardOuterMargin => _main.CardOuterMargin;
    public Avalonia.Thickness CardInnerPadding => _main.CardInnerPadding;

    /// Полосу «папка: …» показываем только когда включён тумблер и папка не пустая.
    public bool ShowFolderBand => HasFolder && ShowFolderName;

    /// Оформление поменялось — сообщаем всем размерам на карточке.
    /// Настройки размытия поменялись — перерисовать плитку.
    internal void RaiseBlur()
    {
        Raise(nameof(IpBlur));
        Raise(nameof(PortBlur));
        Raise(nameof(IpDisplay));
        Raise(nameof(PortDisplay));
    }

    internal void RaiseSizes()
    {
        Raise(nameof(CardWidth));
        Raise(nameof(CardMinHeight));
        Raise(nameof(CardRadius));
        Raise(nameof(CardPadding));
        Raise(nameof(CardMargin));
        Raise(nameof(NameFontSize));
        Raise(nameof(AddressFontSize));
        Raise(nameof(PortFontSize));
        Raise(nameof(FolderLabelFontSize));
        Raise(nameof(PreviewHeight));
        Raise(nameof(PreviewRadius));
        Raise(nameof(DotSize));
        Raise(nameof(ActionSize));
        Raise(nameof(ActionRadius));
        Raise(nameof(ActionGlyph));
        Raise(nameof(ActionPlateSize));
        Raise(nameof(ShowFolderName));
        Raise(nameof(ShowFolderBand));
        Raise(nameof(HasFolder));
        Raise(nameof(FolderLabel));
        Raise(nameof(ShowTilePort));
        Raise(nameof(ShowTileButtons));
        Raise(nameof(CardCornerRadius));
        Raise(nameof(PreviewCornerRadius));
        Raise(nameof(ActionCornerRadius));
        Raise(nameof(ActionPlateCornerRadius));
        Raise(nameof(CardOuterMargin));
        Raise(nameof(CardInnerPadding));
    }

    public RelayCommand OpenCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand ToggleAccessCommand { get; }
    public RelayCommand SettingsCommand { get; }
    public AsyncRelayCommand TakeShotCommand { get; }

    /// Модель нужна главной ViewModel (перенос, копия, открытие сессии).
    internal Device Device => _device;

    internal void Refresh()
    {
        Raise(nameof(IsFullAccess));
        Raise(nameof(FolderName));
        Raise(nameof(HasFolder));
        Raise(nameof(FolderLabel));
        Raise(nameof(Name));
        Raise(nameof(Address));
    }
}
