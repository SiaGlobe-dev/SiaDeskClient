/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using SiaDeskClient.Models;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit.Settings;
using SiaGlobe.UI.Kit.Theming;

namespace SiaDeskClient.ViewModels;

/// Корень главного окна: папки, плитки, статусы и команды.
/// Здесь нет ни одного контрола, ни HTTP, ни файлов — только данные и вызовы сервисов.
public sealed class MainViewModel : ViewModelBase
{
    private readonly IConnectionRepository _repo;
    private readonly ISecretStore _secrets;
    private readonly IHealthService _health;
    private readonly IIpService _ip;
    private readonly ISiaUiSettingsService _ui;
    private readonly IDialogService _dialogs;
    private readonly IScreenService _screen;

    private readonly DispatcherTimer _pingTimer = new();
    private bool _scanning;
    private int _scanCount;
    private readonly List<FolderViewModel> _folders = new();
    private readonly Dictionary<string, DeviceItemViewModel> _devices = new();

    private ConnectionBook _book = new();
    private FolderViewModel? _selectedFolder;
    private DeviceItemViewModel? _selectedDevice;
    private bool _isListMode;
    private string _warningText = "";
    private string _localIp = "";
    private string _externalIp = "";
    private string _tilesTitle = "";

    public MainViewModel(
        IConnectionRepository repo,
        ISecretStore secrets,
        IHealthService health,
        IIpService ip,
        ISiaUiSettingsService ui,
        IDialogService dialogs,
        IScreenService screen,
        ILogger log)
    {
        _repo = repo;
        _secrets = secrets;
        _health = health;
        _ip = ip;
        _ui = ui;
        _dialogs = dialogs;
        _screen = screen;
        Log = log;

        AddConnectionCommand = new AsyncRelayCommand(AddConnectionAsync, log);
        CopySelectedCommand = new AsyncRelayCommand(CopySelectedAsync, log, () => SelectedDevice is not null);
        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync, log);
        RenameFolderCommand = new AsyncRelayCommand(RenameFolderAsync, log, CanEditFolder);
        DeleteFolderCommand = new AsyncRelayCommand(DeleteFolderAsync, log, CanEditFolder);
        ScanNetworkCommand = new AsyncRelayCommand(() => ScanAsync(false), log);
        OpenSettingsCommand = new RelayCommand(() => _dialogs.ShowSettings());
        OpenTileSettingsCommand = new RelayCommand(() => _dialogs.ShowTileSettings());
        ToggleTilesModeCommand = new RelayCommand(() => IsListMode = !IsListMode);
        ToggleShowFolderNameCommand = new RelayCommand(ToggleShowFolderName);

        _ui.Changed += OnUiChanged;
        _pingTimer.Tick += (_, _) => { _ = ScanAsync(true); };
        Localizer.Instance.PropertyChanged += (_, _) =>
        {
            Raise(nameof(IpLine));
            RefreshTitle();
            foreach (var folder in _folders) folder.RefreshLanguage();
            RebuildTiles();
        };

        // Настройки плиток (ширина, отступ) применяются сразу, без перезапуска.
        TileSettings.Changed += OnTileSettingsChanged;
        TileSettings.PingChanged += OnPingChanged;

        ReloadBook();

        RefreshTitle();

        StartPing();
        _ = RefreshIpsAsync();
        _ = ScanAsync(true);
    }

    /// Журнал нужен командам (AsyncRelayCommand ловит исключения и пишет сюда).
    public ILogger Log { get; }

    public string BookNumber => ClientConfig.BookNumber;

    /// Адреса этого ПК одной строкой: внешний · локальный.
    public string IpLine => F("main.ip_line",
        TileSettings.Mask ? MaskedAddress(ExternalIp) : (ExternalIp.Length > 0 ? ExternalIp : "—"),
        TileSettings.Mask ? MaskedAddress(LocalIp) : (LocalIp.Length > 0 ? LocalIp : "—"));

    /// Адрес под маской: пусто — прочерк, иначе 192.168.***.***.
    private static string MaskedAddress(string value) => value.Length > 0 ? Masking.Ip(value) : "—";

    /// Размытие адресов в шапке (0 — чётко).
    public double HeaderIpBlur => TileSettings.HeaderIpBlur;

    // ---------------------------------------------------------------- коллекции

    /// Верхний уровень дерева: одна папка «Клиенты», внутри — остальные.
    public ObservableCollection<FolderViewModel> Folders { get; } = new();

    /// Содержимое выбранной папки: плитки ПК и карточки вложенных папок.
    public ObservableCollection<object> Tiles { get; } = new();

    public FolderViewModel? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (!Set(ref _selectedFolder, value) || value is null) return;

            foreach (var folder in _folders) folder.IsSelected = ReferenceEquals(folder, value);
            RebuildTiles();

            RenameFolderCommand.RaiseCanExecuteChanged();
            DeleteFolderCommand.RaiseCanExecuteChanged();
        }
    }

    public DeviceItemViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (ReferenceEquals(_selectedDevice, value)) return;

            if (_selectedDevice is not null) _selectedDevice.IsSelected = false;
            _selectedDevice = value;
            if (value is not null) value.IsSelected = true;

            Raise();
            CopySelectedCommand.RaiseCanExecuteChanged();
        }
    }

    public string TilesTitle
    {
        get => _tilesTitle;
        private set => Set(ref _tilesTitle, value);
    }

    // ---------------------------------------------------------------- состояние

    public bool IsListMode
    {
        get => _isListMode;
        set => Set(ref _isListMode, value);
    }

    /// Показывать на плитке папку, в которой она лежит (живёт в книге подключений).
    /// Тумблер «Папка на плитке» пишет сразу в книгу и перестраивает карточки.
    public bool ShowFolderName
    {
        get => _book.ShowFolderName;
        set
        {
            if (_book.ShowFolderName == value) return;

            try { _repo.SetShowFolderName(value); }
            catch (Exception ex) { Log.Error("папка на плитке: " + ex.Message, ex); }

            _book.ShowFolderName = value;
            TileSettings.ShowFolderName = value;

            Raise(nameof(ShowFolderName));
            RaiseSizes();
            RebuildTiles();
        }
    }

    public int PingSeconds => Math.Max(5, TileSettings.PingSeconds);

    public string WarningText
    {
        get => _warningText;
        private set => Set(ref _warningText, value);
    }

    public string LocalIp
    {
        get => _localIp;
        private set => Set(ref _localIp, value);
    }

    public string ExternalIp
    {
        get => _externalIp;
        private set => Set(ref _externalIp, value);
    }

    private string _title = AppInfo.Name;

    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    /// FontSize больше не масштабирует геометрию: он задаёт только роли шрифта.
    /// Всю геометрию и видимый кегль отдельно масштабирует Zoom через LayoutTransform.
    public double Scale => 1.0;

    public double FolderColumnWidth => Math.Round(300 * Scale);
    public double TileWidth => Math.Round(TileSettings.Width * Scale);

    public double FooterFontSize => SiaFontRoles.Secondary(_ui.FontSize);
    public double NameFontSize => SiaFontRoles.Body(_ui.FontSize);
    public double FolderFontSize => NameFontSize;

    /// Заголовок раздела — единственный крупный текст: остальное одного размера.
    public double TitleFontSize => SiaFontRoles.CardTitle(_ui.FontSize);

    /// Заголовок окна: при маске номер клиента показываем частично.
    private void RefreshTitle()
    {
        var title = F("main.title", AppInfo.Name, AppInfo.Version, AppInfo.Build);
        if (BookNumber.Length > 0)
            title += F("main.title_book", TileSettings.Mask ? Masking.BookId(BookNumber) : BookNumber);
        Title = title;
    }

    // Шрифт один на всю форму: папки, плитки, адреса, порты, подписи — из «Оформления».
    public double AddressFontSize => SiaFontRoles.Secondary(_ui.FontSize);
    public double PortFontSize => SiaFontRoles.Secondary(_ui.FontSize);
    public double FolderLabelFontSize => SiaFontRoles.Secondary(_ui.FontSize);
    public double WarningFontSize => SiaFontRoles.Body(_ui.FontSize);
    public double NoteFontSize => SiaFontRoles.Secondary(_ui.FontSize);

    public double Zoom => _ui.Zoom;

    // Размеры карточки: всё растёт вместе со шрифтом из «Оформления».
    public double PreviewHeight => Math.Round(108 * Scale);
    public double PreviewRadius => Math.Round(9 * Scale);
    public double DotSize => Math.Round(16 * Scale);
    public double ActionSize => Math.Round(36 * Scale);
    public double ActionRadius => Math.Round(ActionSize / 4);
    public double ActionGlyph => Math.Round(24 * Scale);
    // Акцентная плашка режима «Только просмотр» — квадрат 30 DIP внутри кнопки 36 DIP:
    // по 3 DIP воздуха со всех сторон, включая верхнюю границу строки карточки.
    public double ActionPlateSize => Math.Round(30 * Scale);
    public double ActionPlateRadius => Math.Round(ActionPlateSize / 4);
    public double CardPadding => Math.Round(12 * Scale);

    /// Отступ между плитками — настройка «Плитки», значение из «Оформления» не трогаем.
    public double CardMargin => Math.Round(TileSettings.Spacing * Scale);

    public double BandRadius => Math.Round(8 * Scale);
    public double BandPadding => Math.Round(6 * Scale);

    /// Скругление и толщина рамки плитки — ровно из «Оформления», без своих минимумов.
    public double CardRadius => Math.Max(0, SiaThemeRuntime.Current.CardRadius);
    public double CardBorder => Math.Max(0, SiaThemeRuntime.Current.CardBorderThickness);

    // Биндинг не превращает число в CornerRadius/Thickness сам — отдаём готовые типы.
    public CornerRadius CardCornerRadius => new(CardRadius);
    public CornerRadius PreviewCornerRadius => new(PreviewRadius);
    public CornerRadius ActionCornerRadius => new(ActionRadius);
    public CornerRadius ActionPlateCornerRadius => new(ActionPlateRadius);
    public Thickness CardOuterMargin => new(CardMargin);
    public Thickness CardInnerPadding => new(CardPadding);

    /// Что показывать на плитке: порт и кнопки — из настроек плиток.
    public bool ShowTilePort => TileSettings.ShowPort;
    public bool ShowTileButtons => TileSettings.ShowButtons;

    /// Минимальная высота карточки: компактные действия, чистая текстовая часть без цветных полос.
    public double TileMinHeight =>
        Math.Round(225 * Scale) + NameFontSize * 3 + (ShowFolderName ? Math.Round(24 * Scale) : 0);

    // ---------------------------------------------------------------- команды

    public AsyncRelayCommand AddConnectionCommand { get; }
    public AsyncRelayCommand CopySelectedCommand { get; }
    public AsyncRelayCommand AddFolderCommand { get; }
    public AsyncRelayCommand RenameFolderCommand { get; }
    public AsyncRelayCommand DeleteFolderCommand { get; }
    public AsyncRelayCommand ScanNetworkCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand OpenTileSettingsCommand { get; }
    public RelayCommand ToggleTilesModeCommand { get; }
    public RelayCommand ToggleShowFolderNameCommand { get; }

    // ---------------------------------------------------------------- книга

    private void ReloadBook()
    {
        var keep = _selectedFolder?.Id ?? "";

        _book = _repo.Load();
        TileSettings.PingSeconds = Math.Clamp(_book.PingSeconds, 5, 300);
        _folders.Clear();
        _devices.Clear();

        var root = new FolderViewModel(_book.Root, this);
        _folders.Add(root);
        BuildFolder(root);

        Folders.Clear();
        Folders.Add(root);

        TileSettings.ShowFolderName = _book.ShowFolderName;

        SelectedFolder = _folders.FirstOrDefault(f => f.Id == keep) ?? root;
        RebuildTiles();
        RaiseSizes();
    }

    private void BuildFolder(FolderViewModel vm)
    {
        // Корень уже добавлен в список до вызова; здесь только вложенные папки.
        foreach (var child in vm.Folder.Children)
        {
            var childVm = new FolderViewModel(child, this);
            vm.Children.Add(childVm);
            _folders.Add(childVm);
            BuildFolder(childVm);
        }

        foreach (var device in vm.Folder.Devices)
        {
            var deviceVm = new DeviceItemViewModel(device, this);
            deviceVm.Shot = _screen.LoadSnapshot(device.Id, device.Name);
            vm.Devices.Add(deviceVm);
            _devices[device.Id] = deviceVm;
        }

        vm.RefreshCounts();
    }

    private void RebuildTiles()
    {
        Tiles.Clear();
        var folder = _selectedFolder;
        if (folder is null) return;

        if (folder.IsRoot)
        {
            // Плитки — по названию подключения («Имя Компьютера»), а не по порядку
            // строк в книге: «Этот ПК» не должен стоять первым только потому, что
            // он записан раньше. Русский алфавит — через текущую культуру.
            foreach (var device in _folders
                         .SelectMany(f => f.Devices)
                         .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
                Tiles.Add(device);

            TilesTitle = F("main.all_computers", _devices.Count);
            return;
        }

        // Справа — только плитки ПК. Папки живут слева, в дереве, и открываются щелчком.
        foreach (var device in folder.Devices
                     .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
            Tiles.Add(device);

        TilesTitle = folder.Name + " · " + folder.Devices.Count;
    }

    // ---------------------------------------------------------------- действия

    public void SelectFolder(FolderViewModel folder) => SelectedFolder = folder;

    /// Выделить плитку (один щелчок по карточке — её выделяют для копии и переноса).
    public void SelectDevice(DeviceItemViewModel device) => SelectedDevice = device;

    private bool CanEditFolder()
        => SelectedFolder is { IsRoot: false };

    private async Task AddConnectionAsync()
    {
        // Форма живёт отдельно от списка: обновляем его тогда, когда в ней сохранили.
        _dialogs.ShowConnectionForm("", _selectedFolder?.Id ?? "", () =>
        {
            ReloadBook();
            WarningText = T("main.status.connection_added");
        });

        await Task.CompletedTask;
    }

    private async Task CopySelectedAsync()
    {
        var device = SelectedDevice;
        if (device is null) return;

        var copy = _repo.CopyDevice(device.Id, device.Name + T("main.copy_suffix"));
        ReloadBook();

        WarningText = copy is null
            ? T("main.status.copy_failed")
            : F("main.status.copy_created", copy.Name);

        await Task.CompletedTask;
    }

    private async Task AddFolderAsync()
    {
        var parent = _selectedFolder ?? _folders.FirstOrDefault(f => f.IsRoot);
        if (parent is null) return;

        var name = await _dialogs.AskTextAsync(T("main.folder.new_title"),
            parent.IsRoot ? F("main.folder.new_name_root", parent.Name) : F("main.folder.new_name_inside", parent.Name),
            T("main.folder.new_default"));

        if (string.IsNullOrWhiteSpace(name)) return;

        var folder = _repo.AddFolder(parent.IsRoot ? "" : parent.Id, name.Trim());
        ReloadBook();

        SelectedFolder = _folders.FirstOrDefault(f => f.Id == folder.Id) ?? SelectedFolder;
        WarningText = F("main.status.folder_created", folder.Name);
    }

    private async Task RenameFolderAsync()
    {
        var folder = _selectedFolder;
        if (folder is null || folder.IsRoot) return;

        var name = await _dialogs.AskTextAsync(T("main.folder.rename_title"), T("main.folder.rename_prompt"), folder.Name);
        if (string.IsNullOrWhiteSpace(name) || name == folder.Name) return;

        _repo.RenameFolder(folder.Id, name.Trim());
        ReloadBook();
        WarningText = F("main.status.folder_renamed", folder.Name, name.Trim());
    }

    private async Task DeleteFolderAsync()
    {
        var folder = _selectedFolder;
        if (folder is null || folder.IsRoot || folder.Folder.Parent is null) return;

        var text = F("main.folder.delete_confirm", folder.Name);
        if (folder.Devices.Count > 0)
            text += F("main.folder.delete_devices", folder.Devices.Count, folder.Folder.Parent.Name);
        if (folder.Children.Count > 0)
            text += F("main.folder.delete_children", folder.Children.Count);

        if (!await _dialogs.ConfirmAsync(T("main.folder.delete_title"), text)) return;

        var name = folder.Name;
        _repo.DeleteFolder(folder.Id);
        ReloadBook();
        WarningText = F("main.status.folder_deleted", name);
    }

    /// Перенос плитки в папку: зовётся поведением перетаскивания.
    /// Папка адресуется номером: имя у двух папок может совпадать.
    /// Перенос папки: в другую папку или в корень (пустой номер).
    public Task MoveFolderAsync(string folderId, string parentId)
    {
        var folder = _folders.FirstOrDefault(f => f.Id == folderId);
        if (folder is null || folder.IsRoot) return Task.CompletedTask;

        var target = _folders.FirstOrDefault(f => f.Id == parentId);
        var where = target is null || target.IsRoot ? T("main.folder.root") : F("main.folder.quoted", target.Name);

        if (!_repo.MoveFolder(folderId, parentId))
        {
            WarningText = F("main.status.folder_move_failed", where);
            return Task.CompletedTask;
        }

        ReloadBook();
        WarningText = F("main.status.folder_moved", folder.Name, where);
        return Task.CompletedTask;
    }
    public async Task MoveDeviceAsync(string deviceId, string folderId)
    {
        var device = _devices.TryGetValue(deviceId, out var vm) ? vm : null;
        if (device is null) return;

        var target = _folders.FirstOrDefault(f => f.Id == folderId);
        var folderName = target is null || target.IsRoot ? "" : target.Name;

        if (string.Equals(device.FolderId, folderId, StringComparison.Ordinal))
        {
            WarningText = F("main.status.already_in_folder", device.Name);
            return;
        }

        _repo.MoveDevice(deviceId, folderId);
        ReloadBook();

        WarningText = folderName.Length == 0
            ? T("main.status.tile_moved_root")
            : F("main.status.tile_moved_to", folderName);

        await Task.CompletedTask;
    }

    public void OpenDevice(DeviceItemViewModel device)
    {
        var password = _secrets.Decrypt(device.Device.EncryptedPassword);
        if (password.Length == 0)
        {
            WarningText = F("main.status.no_password_open", device.Name);
            return;
        }

        // Ключ устройства тоже шифром: открытым он живёт только здесь, до входа.
        var key = _secrets.DecryptKey(device.Device.EncryptedDeviceKey);

        _dialogs.ShowSession(new SessionRequest(
            device.Name, device.Host, device.Port, device.Device.Login, password, key, device.IsFullAccess,
            device.Device.Stretch));
    }

    public void EditDevice(DeviceItemViewModel device)
    {
        // Правка и удаление плитки — в форме; список обновляем по её сигналу,
        // иначе удалённая плитка остаётся на экране до следующей перерисовки.
        _dialogs.ShowConnectionForm(device.Id, device.FolderId, () =>
        {
            ReloadBook();
            WarningText = T("main.status.list_updated");
        });
    }

    public void CopyDevice(DeviceItemViewModel device)
    {
        SelectedDevice = device;
        _ = CopySelectedAsync();
    }

    public void ToggleAccess(DeviceItemViewModel device)
    {
        var target = device.IsFullAccess ? DeviceAccess.View : DeviceAccess.Full;
        device.Device.Access = target;
        _repo.Save(_book);
        device.Refresh();
        WarningText = target == DeviceAccess.Full
            ? F("main.status.full_access", device.Name)
            : F("main.status.view_only", device.Name);
    }

    public async Task TakeShotAsync(DeviceItemViewModel device)
    {
        var password = _secrets.Decrypt(device.Device.EncryptedPassword);
        if (password.Length == 0)
        {
            WarningText = F("main.status.no_password_shot", device.Name);
            return;
        }

        var (key, _) = await _screen.LoginAsync(device.Host, device.Port, device.Device.Login, password,
            _secrets.DecryptKey(device.Device.EncryptedDeviceKey));
        if (key.Length == 0)
        {
            WarningText = F("main.status.login_failed", device.Name);
            return;
        }

        var bytes = await _screen.CaptureAsync(device.Host, device.Port, key);
        if (bytes is null)
        {
            WarningText = F("main.status.shot_failed", device.Name);
            return;
        }

        _screen.SaveSnapshot(device.Id, device.Name, bytes);
        device.Shot = bytes;
        WarningText = F("main.status.shot_saved", device.Name);
    }

    /// Команда/совместимость «Папки на плитке»; штатный переключатель — в «Настройке клиента → Плитки».
    private void ToggleShowFolderName() => ShowFolderName = !ShowFolderName;

    /// Поменяли ширину или отступ плиток — пересчитываем карточки без перезапуска.
    private void OnTileSettingsChanged()
    {
        RaiseSizes();
        Raise(nameof(IpLine));
        Raise(nameof(HeaderIpBlur));
        RebuildTiles();
    }

    /// Ползунок «Проверять связь каждые … сек» перезапускает таймер сразу.
    private void OnPingChanged(int seconds)
    {
        var value = Math.Clamp(seconds, 5, 300);
        TileSettings.PingSeconds = value;

        if (_book.PingSeconds != value)
        {
            _book.PingSeconds = value;
            _repo.SetPingSeconds(value);
        }

        StartPing();
    }

    /// Проверить связь прямо сейчас: этим пользуется показ окна из трея,
    /// чтобы после долгого простоя не показывать устаревший кружок.
    public void ScanNow() => _ = ScanAsync(true);

    private async Task ScanAsync(bool silent)
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var devices = _devices.Values.Select(v => v.Device).ToArray();
            if (devices.Length == 0) return;

            var results = await _health.PingAllAsync(devices);

            foreach (var result in results)
                if (_devices.TryGetValue(result.DeviceId, out var vm))
                {
                    vm.IsReachable = result.IsReachable;
                    vm.IsOnline = result.IsOnline;
                }

            _scanCount++;

            if (!silent)
            {
                var online = results.Count(r => r.IsOnline);
                WarningText = F("main.status.scanned", results.Count, online);
            }
        }
        finally
        {
            _scanning = false;
        }
    }

    private async Task RefreshIpsAsync()
    {
        LocalIp = _ip.LocalIp();
        Raise(nameof(IpLine));
        ExternalIp = await _ip.ExternalIpAsync();
        Raise(nameof(IpLine));
    }

    private void StartPing()
    {
        _pingTimer.Stop();
        _pingTimer.Interval = TimeSpan.FromSeconds(PingSeconds);
        _pingTimer.Start();
    }

    private void OnUiChanged()
    {
        RaiseSizes();
        RebuildTiles();
    }

    private void RaiseSizes()
    {
        Raise(nameof(HeaderIpBlur));
        Raise(nameof(IpLine));
        RefreshTitle();
        foreach (var device in _devices.Values)
        {
            device.RaiseSizes();
            device.RaiseBlur();
        }
        foreach (var folder in _folders) folder.RaiseSizes();

        Raise(nameof(Scale));
        Raise(nameof(FolderColumnWidth));
        Raise(nameof(TileWidth));
        Raise(nameof(TileMinHeight));
        Raise(nameof(NameFontSize));
        Raise(nameof(FooterFontSize));
        Raise(nameof(FolderFontSize));
        Raise(nameof(TitleFontSize));
        Raise(nameof(AddressFontSize));
        Raise(nameof(PortFontSize));
        Raise(nameof(FolderLabelFontSize));
        Raise(nameof(WarningFontSize));
        Raise(nameof(NoteFontSize));
        Raise(nameof(CardRadius));
        Raise(nameof(CardBorder));
        Raise(nameof(CardCornerRadius));
        Raise(nameof(PreviewCornerRadius));
        Raise(nameof(ActionCornerRadius));
        Raise(nameof(CardOuterMargin));
        Raise(nameof(CardInnerPadding));
        Raise(nameof(ShowTilePort));
        Raise(nameof(ShowTileButtons));
        Raise(nameof(ShowFolderName));
        Raise(nameof(TileMinHeight));
        Raise(nameof(Zoom));
        Raise(nameof(PreviewHeight));
        Raise(nameof(PreviewRadius));
        Raise(nameof(DotSize));
        Raise(nameof(ActionSize));
        Raise(nameof(ActionRadius));
        Raise(nameof(ActionGlyph));
        Raise(nameof(ActionPlateSize));
        Raise(nameof(ActionPlateRadius));
        Raise(nameof(ActionPlateCornerRadius));
        Raise(nameof(CardPadding));
        Raise(nameof(CardMargin));
        Raise(nameof(BandRadius));
        Raise(nameof(BandPadding));
    }

    /// Найти и открыть ПК по имени — этим пользуется API (проверки без мышки).
    public bool OpenByName(string name)
    {
        var device = _devices.Values.FirstOrDefault(d =>
            string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

        if (device is null) return false;

        OpenDevice(device);
        return true;
    }

    /// <summary>Диагностика локального API: выделить плитку по имени, как одиночным щелчком.</summary>
    public bool SelectByName(string name)
    {
        var device = _devices.Values.FirstOrDefault(d =>
            string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (device is null) return false;
        SelectedDevice = device;
        return true;
    }

    /// Вернуться к общему списку «Все компьютеры».
    public void BackToList() => SelectedFolder = _folders.FirstOrDefault(f => f.IsRoot);

    private static string T(string key) => Localizer.Instance[key];

    private static string F(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, Localizer.Instance[key], args);

    /// Данные для проверки оформления через API: что реально применилось.
    public string LookJson() =>
        "{\"font\":" + NameFontSize +
        ",\"zoom\":" + (int)Math.Round(_ui.Zoom * 100) +
        ",\"folder_on_tile\":" + (ShowFolderName ? "1" : "0") +
        ",\"k\":" + Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
        ",\"folder_col\":" + (int)FolderColumnWidth +
        ",\"title_font\":" + (int)TitleFontSize +
        ",\"tile_width\":" + (int)TileWidth +
        ",\"card_border\":" + (int)SiaThemeRuntime.Current.CardBorderThickness +
        ",\"card_radius\":" + (int)SiaThemeRuntime.Current.CardRadius +
        ",\"card_space\":" + (int)Math.Round(CardMargin) +
        ",\"list\":" + (IsListMode ? "1" : "0") +
        ",\"local_ip\":\"" + LocalIp + "\"" +
        ",\"public_ip\":\"" + ExternalIp + "\"" +
        ",\"ping_sec\":" + PingSeconds +
        ",\"online\":" + _devices.Values.Count(d => d.IsOnline == true) +
        ",\"reachable\":" + _devices.Values.Count(d => d.IsReachable == true) +
        ",\"scan_count\":" + _scanCount +
        ",\"selected\":\"" + (SelectedDevice?.Id ?? "") + "\"}";
}
