/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Icons;
using SiaGlobe.UI.Kit.Windows;
using Path = Avalonia.Controls.Shapes.Path;

namespace SiaDeskClient;

/// <summary>
/// Окно сессии по Стандарту №2: шапка SiaFrameWindow, под ней — строка
/// управления сеансом. Все формы (связь, команды, квадраты, передача, файлы) живут
/// внутри этого окна; цвета и скругления берутся только из активной темы.
/// </summary>
public sealed class SessionWindow : SiaFrameWindow
{
    private const double StandardHeaderHeight = 58;

    // Контурные значки Стандарта №1: поле 24×24, stroke-width 1.75, fill="none".
    // Контурный значок инспектора: планшет буфера со строками, поле 24×24.
    private const string InspectorGlyph =
        "M9 5H7a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2h-2 " +
        "M9 5a2 2 0 0 1 2-2h2a2 2 0 0 1 2 2v1H9z M9 12h6 M9 16h6";

    private readonly Border _grip;
    private readonly SiaPrivacyToggle _privacyToggle;
    private Path? _panelTriangle;
    private Border? _panelEdgeLight;
    private Border? _panelEdgeDark;
    private readonly SessionViewModel _vm;
    private readonly ClipboardViewModel _clipboard;
    private readonly IClipboardService _clipService;
    private readonly IScreenService _screen;
    private readonly IIpService? _ip;
    private readonly ISessionRegistry? _registry;
    private readonly List<(Control Control, string Key)> _tips = new();
    private string _localizedLanguage;

    // Подпись шапки: имя удалённого ПК и адрес с названием подключения.
    private readonly string _hostAddr = "";
    private readonly int _hostPort;
    private readonly string _connName = "";
    private string _remotePcName = "";

    // Панель сессии: значки по центру, выбор монитора — иконками.
    private readonly StackPanel _monitorHost = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Border? _headerBar;
    private SiaInstanceInfoBar? _instanceBar;
    internal bool InstanceInfoBarVisible => _instanceBar?.IsVisible == true;
    private readonly Control _sessionBar;
    private Button? _modeButton;
    // Короткий оранжевый жирный отклик «Скопировано» сразу справа от кнопки команд.
    // Слот фиксированной ширины зарезервирован всегда, поэтому показ текста
    // не сдвигает ряд инструментов и не обрезается родительской раскладкой.
    private TextBlock? _copiedStatus;

    // Кадр сессии: нужен кнопке «Растянуть» — она меняет только посадку кадра в окно.
    private SessionView? _view;
    private Button? _stretchTool;
    private StreamSettingsWindow? _streamSettings;

    // Панель файлов (сервер слева, клиент справа) — живёт прямо в окне подключения.
    private ExplorerView? _files;
    private Grid? _root;
    private bool _panelCollapsed;

    // Режим «поверх панели задач»: пока панель сессии свёрнута, окно занимает
    // весь экран и держит верхний слой, уступая его открытому меню/«Пуску».
    private DispatcherTimer? _layerTimer;
    private bool _cover;

    public SessionWindow(string host, int port, string login, string password, string deviceKey, string access, string deviceName, bool stretch = false)
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        _hostAddr = host;
        _hostPort = port;
        _connName = deviceName;
        _localizedLanguage = Localizer.Instance.Language;

        _registry = Program.Services?.GetService(typeof(ISessionRegistry)) as ISessionRegistry;
        _screen = Program.Services!.GetRequiredService<IScreenService>();
        _ip = Program.Services!.GetService(typeof(IIpService)) as IIpService;
        _clipboard = Program.Services!.GetRequiredService<ClipboardViewModel>();
        _clipService = Program.Services!.GetRequiredService<IClipboardService>();
        _clipboard.PropertyChanged += OnClipboardPropertyChanged;

        // Окно остаётся обычным большим окном Стандарта №2; сеанс открывается развёрнутым.
        Width = 1440; Height = 900; MinWidth = 1180; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowState = WindowState.Maximized;

        // Состояние сессии — в модели; кадры и ввод остаются у вида.
        _vm = new SessionViewModel(
            new SessionRequest(deviceName, host, port, login, password, deviceKey, access != "view"),
            _screen,
            Program.Services!.GetRequiredService<IClipboardService>(),
            Program.Services!.GetRequiredService<ILogger>(),
            _clipboard);

        var view = new SessionView(_vm);
        _view = view;
        // В окне активного подключения в тонкой полосе — сразу оба ID.
        _instanceBar = new SiaInstanceInfoBar(Runtime, this, SessionIdentityText, SessionIdentityCopy,
            () => TileSettings.ShowInstanceIds);
        SetTopStrip(_instanceBar);
        _clipService.PassportStateChanged += OnPassportStateChanged;

        // У подключения своя настройка «Растягивать кадр»: у каждого ПК по-своему.
        if (stretch) view.SetStretchWide(true);

        // Вошли — уточняем имя ПК в подписи (служба точно на связи).
        _vm.Connected += () => _ = LoadRemotePcAsync();

        // Панель файлов — команда модели, окно только показывает её внутри себя.
        _vm.FilesRequested += ToggleFiles;

        _headerBar = HeaderBorder;
        _sessionBar = BuildSessionBar();
        // Нижняя граница развёрнутой панели сеанса: белая + чёрная линии по 1 px.
        ApplySessionPanelContrastEdge();

        // Кнопка «свернуть панель» возвращается треугольником вверху окна.
        _panelTriangle = TriangleHandle();
        _grip = new Border
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4, 10, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            Child = _panelTriangle
        };
        _tips.Add((_grip, "session.tool.show_panel"));
        // В покое язычок полупрозрачный (50%); при наведении — полностью виден для клика.
        _grip.PointerEntered += (_, _) => { if (_panelTriangle is not null) _panelTriangle.Opacity = 1.0; };
        _grip.PointerExited += (_, _) => { if (_panelTriangle is not null) _panelTriangle.Opacity = 0.5; };
        _grip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            SetPanelCollapsed(false);
        };

        // Отдельной второй панели нет: кнопки сеанса живут по центру первой шапки SiaBlank.
        // При сворачивании панели скрывается шапка вместе с ними, кадр занимает всё окно.
        var root = new Grid();
        root.Children.Add(view);
        root.Children.Add(_grip);
        _root = root;
        Body = root;
        SetHeaderCenter(_sessionBar);
        // Справа в шапке — штатный глазик приватности и системные кнопки окна.
        _privacyToggle = new SiaPrivacyToggle(Runtime);
        SetHeaderRight(_privacyToggle);

        _vm.MonitorButtons.CollectionChanged += (_, _) => RebuildMonitorButtons();
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        RebuildMonitorButtons();

        // Один ПК — одно окно подключения: адрес запоминаем, повторный клик по плитке поднимет это окно.
        _registry?.Register(_hostAddr, _hostPort, this);

        TileSettings.Changed += RefreshIdentity;
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;

        Closed += (_, _) =>
        {
            StopCover();
            _registry?.Unregister(this);
            TileSettings.Changed -= RefreshIdentity;
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
            _clipService.PassportStateChanged -= OnPassportStateChanged;
            _clipboard.PropertyChanged -= OnClipboardPropertyChanged;
            _vm.Dispose();
            _streamSettings?.Close();
            try { _privacyToggle.Dispose(); } catch { }
        };

        // Первичная раскладка подписей и подсказок — уже на нужном языке.
        ApplyLocalization();

        // Имя удалённого ПК спросим сразу: оно уточнит шапку окна.
        _ = LoadRemotePcAsync();
    }

    /// Открыть «Доп настройки» — отдельное перемещаемое окно, а не форма внутри сессии.
    private void OpenStreamSettings()
    {
        if (_streamSettings is { IsVisible: true })
        {
            _streamSettings.Activate();
            return;
        }

        _streamSettings = new StreamSettingsWindow();
        _streamSettings.Show();
    }

    /// <summary>Единое окно настроек ядра открывает его shell-владелец, без второго экземпляра.</summary>
    private void OpenApplicationSettings()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var shell = desktop.MainWindow as SiaShellWindow
                        ?? desktop.Windows.OfType<SiaShellWindow>().FirstOrDefault();
            if (shell is not null)
            {
                shell.OpenSettings();
                return;
            }
        }
        var settings = new SiaSettingsWindow(Runtime);
        settings.Show(this);
        settings.Activate();
    }

    // Локальная проверка «Дополнительные настройки → Квадраты» без мышки.
    public void OpenStreamSettingsForTest() => OpenStreamSettings();
    public StreamSettingsWindow? StreamSettingsView => _streamSettings;

    // ---------------------------------------------------------------- панель

    /// Блок управления сеансом в центре первой шапки SiaBlank: кнопка режима (глаз/мышь),
    /// сворачивание, растягивание, монитор, проводник, сетка, настройки и команды.
    /// Справа в шапке — только системные кнопки окна.
    private Control BuildSessionBar()
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        actions.Children.Add(ModeButton());

        actions.Children.Add(ToolIcon(
            "ICON-031",
            "session.tool.collapse",
            TogglePanel));

        // «Растянуть» — слева от монитора: кадр ложится на всю ширину окна,
        // когда пропорции оставляют поля и мешают работать.
        _stretchTool = ToolIcon("ICON-032", null, ToggleStretch);
        actions.Children.Add(_stretchTool);

        actions.Children.Add(IconField("ICON-030", "session.tool.monitor_field"));
        actions.Children.Add(_monitorHost);

        actions.Children.Add(ToolIcon(
            "ICON-014",
            "session.tool.folder",
            () => _vm.ShowFilesCommand.Execute(null)));

        actions.Children.Add(ToolLocal(
            InspectorGlyph,
            "session.tool.inspector",
            () => _clipboard.ToggleInspectorCommand.Execute(null)));

        actions.Children.Add(ToolIcon(
            "ICON-022",
            "session.tool.tiles",
            OpenStreamSettings));

        actions.Children.Add(ToolIcon(
            "ICON-002",
            "session.tool.gear",
            OpenApplicationSettings));

        var commands = ToolIcon(
            "ICON-037",
            "session.tool.commands",
            () => _vm.ShowCommandsCommand.Execute(null));

        _copiedStatus = new TextBlock
        {
            Text = Localizer.Instance["session.copied"],
            FontSize = 14,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            IsVisible = false
        };
        _copiedStatus.Themed(TextBlock.ForegroundProperty, "FlNoticeBrush");
        var copiedSlot = new Border
        {
            Width = 100,
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = _copiedStatus
        };
        actions.Children.Add(commands);
        actions.Children.Add(copiedSlot);

        actions.Margin = new Thickness(0);
        return actions;
    }

    /// Кнопка режима: единый акцентный элемент в ряду инструментов.
    /// Иконка — перечёркнутый глаз ICON-004-1 для только просмотра или мышь для управления;
    /// подсказка локализована.
    private Button ModeButton()
    {
        var button = new Button
        {
            Command = _vm.ToggleControlCommand,
            Width = 36,
            Height = 36,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1.5),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        button.Classes.Add("modeButton");
        ToolTip.SetShowOnDisabled(button, true);
        _modeButton = button;
        UpdateModeButton();
        return button;
    }

    /// Обновить иконку, активность и подсказку кнопки режима при входе, смене прав или языка.
    private void UpdateModeButton()
    {
        if (_modeButton is null) return;

        // Цвет — только у ограничения (перечёркнутый глаз). Штатное управление (мышь) — нейтральная
        // контурная кнопка, как соседние: TextBrush в светлых темах и в VECTRA-9.
        var viewOnly = !_vm.ControlOn;
        if (viewOnly)
        {
            if (!_modeButton.Classes.Contains("viewOnly")) _modeButton.Classes.Add("viewOnly");
        }
        else
        {
            _modeButton.Classes.Remove("viewOnly");
        }

        _modeButton.Content = new SiaIcon(
            viewOnly ? "ICON-004-1" : "ICON-038", 24,
            viewOnly ? "FlLogoFgBrush" : "FlTextBrush");
        _modeButton.Themed(Button.BackgroundProperty, viewOnly ? "FlAccentBrush" : "FlPanelAltBrush");
        _modeButton.Themed(Button.BorderBrushProperty, viewOnly ? "FlAccentBrush" : "FlLineBrush");
        _modeButton.Themed(Button.ForegroundProperty, viewOnly ? "FlLogoFgBrush" : "FlTextBrush");
        _modeButton.Cursor = new Cursor(_vm.CanControl ? StandardCursorType.Hand : StandardCursorType.Arrow);

        var tipKey = _vm.ControlOn
            ? "session.control.control_tip"
            : _vm.CanControl ? "session.control.view_tip" : "session.control.locked_tip";
        ToolTip.SetTip(_modeButton, Localizer.Instance[tipKey]);
    }

    /// Квадратное поле с иконкой — не кнопка: используется для метки монитора.
    private Border IconField(string iconId, string tipKey)
    {
        var field = new Border
        {
            Width = 36,
            Height = 36,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Child = new SiaIcon(iconId, 24, "FlTextBrush")
        };
        field.Themed(Border.CornerRadiusProperty, "FlButtonRadius");
        field.Themed(Border.BackgroundProperty, "FlPanelAltBrush");
        field.Themed(Border.BorderBrushProperty, "FlLineBrush");
        _tips.Add((field, tipKey));
        return field;
    }

    /// Контурный значок Стандарта №1: поле 24×24, stroke-width 1.75, fill="none".
    /// Режим Stretch.None используется для заранее центрированных путей глаза и мыши.
    private static Path Glyph(string data, string brushKey = "FlTextBrush",
        Stretch stretch = Stretch.Uniform)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            Stretch = stretch,
            Width = 24,
            Height = 24,
            Fill = null,
            StrokeThickness = 1.75,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        path.Themed(Path.StrokeProperty, brushKey);

        return path;
    }

    private Button ToolIcon(string iconId, string? tipKey, Action click)
    {
        return MakeTool(new SiaIcon(iconId, 24, "FlTextBrush"), tipKey, click);
    }

    private Button ToolLocal(string data, string? tipKey, Action click)
    {
        return MakeTool(Glyph(data), tipKey, click);
    }

    /// Кнопка строки сеанса по стилю ядра: ghost-подложка из темы, канонический SiaIcon.
    private Button MakeTool(Control content, string? tipKey, Action click)
    {
        var button = new Button
        {
            Width = 36,
            Height = 36,
            MinHeight = 0,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = content
        };
        button.Classes.Add("ghost");
        button.Click += (_, _) => click();

        if (tipKey is not null) _tips.Add((button, tipKey));
        return button;
    }

    // ---------------------------------------------------------------- подписи и язык

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        var language = Localizer.Instance.Language;
        if (language == _localizedLanguage) return;
        _localizedLanguage = language;
        Dispatcher.UIThread.Post(ApplyLocalization);
    }

    /// Подсказки, шапка и кнопки мониторов — на текущем языке.
    private void ApplyLocalization()
    {
        var loc = Localizer.Instance;
        foreach (var (control, key) in _tips)
            ToolTip.SetTip(control, loc[key]);

        UpdateStretchTip();
        UpdateModeButton();
        if (_copiedStatus is not null) _copiedStatus.Text = loc["session.copied"];
        UpdateCopiedStatus();
        RefreshIdentity();
        RebuildMonitorButtons();
    }

    /// Короткое «Скопировано» приходит из модели буфера на UI-потоке.
    private void OnClipboardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ClipboardViewModel.CopiedVisible)) return;
        if (Dispatcher.UIThread.CheckAccess()) UpdateCopiedStatus();
        else Dispatcher.UIThread.Post(UpdateCopiedStatus);
    }

    /// Отклик живёт только в подключённом сеансе и ровно столько, сколько его держит таймер модели.
    private void UpdateCopiedStatus()
    {
        if (_copiedStatus is null) return;
        _copiedStatus.IsVisible = _clipboard.CopiedVisible && _clipService.Endpoint is not null;
    }

    private void UpdateStretchTip()
    {
        if (_stretchTool is null) return;
        var key = _view is { StretchWide: true } ? "session.tool.stretch_restore" : "session.tool.stretch";
        ToolTip.SetTip(_stretchTool, Localizer.Instance[key]);
    }

    /// Маска или язык переключились во время сеанса — обновить шапку и подпись.
    private void RefreshIdentity()
    {
        SetHeaderLiteral(WindowTitle(), WindowSubtitle());
        RefreshInstanceInfo();
    }

    private void RefreshInstanceInfo() => _instanceBar?.Refresh();

    private void OnPassportStateChanged() => Dispatcher.UIThread.Post(RefreshInstanceInfo);

    private string SessionIdentityText()
    {
        var server = _clipService.ConnectedServerInstanceId;
        return Localizer.Instance.Format("instance.session_ids_fmt", AppInfo.InstanceId,
            server.Length > 0 ? server : "—");
    }

    private string SessionIdentityCopy()
    {
        var server = _clipService.ConnectedServerInstanceId;
        return AppInfo.InstanceId + (server.Length > 0 ? "  |  " + server : "");
    }

    private string WindowTitle()
    {
        var name = string.IsNullOrWhiteSpace(_remotePcName) ? AddressText() : _remotePcName.Trim();
        return Localizer.Instance.Format("session.window.title_fmt", AppInfo.Name, name);
    }

    private string WindowSubtitle()
    {
        var conn = string.IsNullOrWhiteSpace(_connName)
            ? Localizer.Instance["session.connection_fallback"]
            : _connName.Trim();
        return Localizer.Instance.Format("session.subtitle_fmt", AddressText(), conn);
    }

    private string AddressText()
    {
        var host = DisplayHost();
        return TileSettings.Mask ? Masking.Ip(host) : host;
    }

    /// Адрес, к которому реально подключаемся: для localhost показываем
    /// сетевой IP этого ПК, для имени — первый IPv4 из DNS.
    private string DisplayHost()
    {
        var host = _hostAddr.Trim();

        if (host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host == "::1")
        {
            var local = _ip?.LocalIp() ?? "";
            if (!string.IsNullOrWhiteSpace(local)) return local;
        }

        if (IPAddress.TryParse(host, out var literal))
        {
            return IPAddress.IsLoopback(literal) ? host : literal.ToString();
        }

        try
        {
            foreach (var address in Dns.GetHostAddresses(host))
            {
                if (address.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(address))
                {
                    return address.ToString();
                }
            }
        }
        catch
        {
            // Имя не разрешилось — показываем то, что ввёл пользователь.
        }

        return host;
    }

    /// Растянуть кадр по ширине окна или вернуть пропорции.
    private void ToggleStretch()
    {
        if (_view is null) return;

        _view.SetStretchWide(!_view.StretchWide);
        UpdateStretchTip();
    }

    /// Кнопки мониторов: «1», «2», «Все». Один экран — одна иконка, два — три.
    private void RebuildMonitorButtons()
    {
        _monitorHost.Children.Clear();

        var loc = Localizer.Instance;
        foreach (var choice in _vm.MonitorButtons)
        {
            var index = choice.Index;
            var active = _vm.Monitor == index;

            var label = new TextBlock
            {
                Text = choice.Label,
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.Themed(TextBlock.ForegroundProperty, active ? "FlPrimaryFgBrush" : "FlTextBrush");

            var button = new Button
            {
                Width = 36,
                Height = 36,
                MinHeight = 0,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = label,
                Command = _vm.SelectMonitorCommand,
                CommandParameter = index
            };
            button.Classes.Add(active ? "primary" : "ghost");
            ToolTip.SetTip(button, index == 0
                ? loc["session.monitor.all_tip"]
                : loc.Format("session.monitor.tip_fmt", index));
            _monitorHost.Children.Add(button);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.Monitor))
        {
            RebuildMonitorButtons();
            return;
        }

        if (e.PropertyName is nameof(SessionViewModel.ControlOn) or nameof(SessionViewModel.CanControl))
            UpdateModeButton();
    }

    // ---------------------------------------------------------------- панель файлов

    /// Спросить у службы имя удалённого ПК и обновить шапку окна.
    private async System.Threading.Tasks.Task LoadRemotePcAsync()
    {
        var pc = await _screen.GetPcNameAsync(_hostAddr, _hostPort);
        if (pc.Length == 0) return;

        Dispatcher.UIThread.Post(() =>
        {
            _remotePcName = pc.Trim();
            RefreshIdentity();
        });
    }

    /// <summary>Настройки поменяли — открытый проводник пересобираем с новым шрифтом.</summary>
    protected override void OnRuntimeChanged()
    {
        base.OnRuntimeChanged();
        Dispatcher.UIThread.Post(() =>
        {
            if (_files is not { IsVisible: true } || _root is null) return;
            _files.IsVisible = false;
            _root.Children.Remove(_files);
            _files = null;
            ToggleFiles();
        });
    }

    /// Показать/скрыть панель файлов внутри окна подключения.
    public void ToggleFiles()
    {
        if (_root is null) return;

        if (_files is null)
        {
            _files = new ExplorerView(_clipboard) { IsVisible = false };
            _files.CloseRequested += () => { if (_files is not null) _files.IsVisible = false; };
            _root.Children.Add(_files);
        }

        _files.IsVisible = !_files.IsVisible;

        // Каждое открытие — свежие данные: на сервере могли удалить файлы.
        if (_files.IsVisible) _files.Refresh();
    }

    // Диагностика локального API для проверки шапки без реального подключения.

    public void SetControlModeForTest(bool canControl, bool controlOn)
        => _vm.SetControlStateForTest(canControl, controlOn);

    public void ToggleControlModeForTest() => _vm.ToggleControlCommand.Execute(null);

    public string ModeStatusJson()
    {
        var title = System.Text.Json.JsonSerializer.Serialize(_vm.ControlTitle);
        var viewOnly = !_vm.ControlOn;
        var modeIcon = _modeButton?.Content as SiaIcon;
        var iconId = modeIcon?.IconId ?? (viewOnly ? "ICON-004-1" : "ICON-038");
        var icon = System.Text.Json.JsonSerializer.Serialize(iconId);
        bool geometryMatches = viewOnly && IconGeometryMatches(modeIcon, "ICON-004-1");
        var iconPaths = modeIcon?.GetVisualDescendants().OfType<Path>().ToList() ?? new List<Path>();
        var tip = System.Text.Json.JsonSerializer.Serialize(
            _modeButton is null ? "" : ToolTip.GetTip(_modeButton)?.ToString() ?? "");
        var background = System.Text.Json.JsonSerializer.Serialize(
            _modeButton?.Background?.ToString() ?? "");
        var iconStroke = System.Text.Json.JsonSerializer.Serialize(
            iconPaths.FirstOrDefault()?.Stroke?.ToString() ?? "");
        return "{\"ok\":true,\"can_control\":" + (_vm.CanControl ? "true" : "false") +
               ",\"control_on\":" + (_vm.ControlOn ? "true" : "false") +
               ",\"button_icon\":" + icon +
               ",\"geometry_matches_icon004_1\":" + (geometryMatches ? "true" : "false") +
               ",\"icon_stroke_thickness\":" + (iconPaths.FirstOrDefault()?.StrokeThickness ?? 0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
               ",\"icon_size\":" + (modeIcon?.Width ?? 0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
               ",\"view_only_class\":" + (_modeButton?.Classes.Contains("viewOnly") == true ? "true" : "false") +
               ",\"background\":" + background +
               ",\"icon_stroke\":" + iconStroke +
               ",\"tooltip\":" + tip +
               ",\"title\":" + title + "}";
    }

    private static bool IconGeometryMatches(SiaIcon? icon, string code)
    {
        if (icon is null) return false;
        SiaIconSpec? spec = SiaIconCatalog.Find(code);
        if (spec is null) return false;
        var actual = icon.GetVisualDescendants().OfType<Path>()
            .Select(path => path.Data?.Bounds ?? default).Where(bounds => bounds.Width > 0 || bounds.Height > 0).ToList();
        if (actual.Count != spec.Paths.Length) return false;
        for (int i = 0; i < actual.Count; i++)
        {
            Rect expected;
            try { expected = Geometry.Parse(spec.Paths[i]).Bounds; }
            catch { return false; }
            if (Math.Abs(actual[i].X - expected.X) > 0.01
                || Math.Abs(actual[i].Y - expected.Y) > 0.01
                || Math.Abs(actual[i].Width - expected.Width) > 0.01
                || Math.Abs(actual[i].Height - expected.Height) > 0.01) return false;
        }
        return true;
    }

    /// Состояние панели файлов для проверки через API.
    public ExplorerView? FilesView => _files;

    /// Свернуть/развернуть панель управления (шапка и строка сеанса), окно остаётся на месте.
    private void TogglePanel()
    {
        SetPanelCollapsed(!_panelCollapsed);
    }

    private void SetChromeVisible(bool visible)
    {
        if (_headerBar is not null) _headerBar.IsVisible = visible;
        _sessionBar.IsVisible = visible;
    }

    /// Панель свёрнута — полный экран поверх панели задач; развернута — обычный режим.
    private void SetPanelCollapsed(bool collapsed)
    {
        _panelCollapsed = collapsed;

        if (collapsed)
        {
            SetChromeVisible(false);
            _grip.IsVisible = true;
            SetCover(true);
        }
        else
        {
            _grip.IsVisible = false;
            SetChromeVisible(true);
            SetCover(false);
        }
    }

    /// <summary>Двойной универсальный кант по всей нижней границе панели сеанса:
    /// внутри белая линия 1 px, под ней чёрная 1 px. Работает на светлом и тёмном
    /// фоне удалённого экрана. Полоса не участвует в hit-test и скрывается вместе
    /// с HeaderBar при сворачивании панели.</summary>
    private void ApplySessionPanelContrastEdge()
    {
        if (_headerBar is null) return;
        _headerBar.BorderThickness = new Thickness(0);
        var content = _headerBar.Child;
        var host = new Grid();
        if (content is not null)
        {
            _headerBar.Child = null;
            host.Children.Add(content);
        }

        _panelEdgeLight = new Border
        {
            Height = 1,
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false
        };
        _panelEdgeDark = new Border
        {
            Height = 1,
            Background = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false
        };
        var edge = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Height = 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false
        };
        edge.Children.Add(_panelEdgeLight);
        edge.Children.Add(_panelEdgeDark);
        host.Children.Add(edge);
        _headerBar.Child = host;
    }

    /// Верхний слой и полный экран: панель задач остаётся под окном.
    /// Таймер только уступает/возвращает слой, окно не двигает.
    private void SetCover(bool on)
    {
        if (_cover == on) return;
        _cover = on;

        if (on)
        {
            // Панель свёрнута — окно без рамки и без шапки: иначе у верхней кромки
            // проступает стандартная полоса окна с подписью и кнопками.
            WindowDecorations = WindowDecorations.None;
            ExtendClientAreaToDecorationsHint = false;
            ExtendClientAreaTitleBarHeightHint = 0;
            WindowState = WindowState.FullScreen;
            Topmost = true;
            _layerTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _layerTimer.Tick -= OnLayerTick;
            _layerTimer.Tick += OnLayerTick;
            _layerTimer.Start();
        }
        else
        {
            StopCover();

            // Сначала возвращаем рамку и шапку SiaBlank, и только потом разворачиваем окно:
            // смена оформления сбрасывает состояние окна в обычное.
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = StandardHeaderHeight;
            WindowDecorations = WindowDecorations.BorderOnly;

            WindowState = WindowState.Maximized;

            // Windows применяет новый стиль не в тот же миг: повторяем разворот после раскладки,
            // чтобы кнопка «свернуть/развернуть панель» не влияла на размер окна.
            Dispatcher.UIThread.Post(() =>
            {
                if (_cover) return;
                WindowState = WindowState.Maximized;
                Activate();
            }, DispatcherPriority.Background);
        }
    }

    private void StopCover()
    {
        _cover = false;
        if (_layerTimer is not null)
        {
            _layerTimer.Stop();
            _layerTimer.Tick -= OnLayerTick;
        }
        Topmost = false;
    }

    private void OnLayerTick(object? sender, EventArgs e)
    {
        var yield = ShellLayer.IsShellInFront();
        if (Topmost == yield) Topmost = !yield;
    }

    /// Рукоятка «показать панель»: полупрозрачный язычок с чёрной рамкой и светлой
    /// полупрозрачной заливкой. На светлом экране читается рамка, на тёмном — заливка.
    private static Path TriangleHandle()
    {
        var triangle = new Path
        {
            Data = Geometry.Parse("M2,3 L20,3 L11,15 Z"),
            Fill = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
            Stroke = Brushes.Black,
            StrokeThickness = 2.0,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
            Opacity = 0.5,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return triangle;
    }

    /// <summary>Диагностика контрастного канта и треугольника для локального API.</summary>
    public string PanelContrastJson()
    {
        var ti = System.Globalization.CultureInfo.InvariantCulture;
        var t = _panelTriangle;
        return "{\"ok\":true" +
               ",\"collapsed\":" + (_panelCollapsed ? "true" : "false") +
               ",\"header_visible\":" + (_headerBar?.IsVisible == true ? "true" : "false") +
               ",\"grip_visible\":" + (_grip.IsVisible ? "true" : "false") +
               ",\"edge_light\":\"" + (_panelEdgeLight?.Background?.ToString() ?? "") + "\"" +
               ",\"edge_dark\":\"" + (_panelEdgeDark?.Background?.ToString() ?? "") + "\"" +
               ",\"edge_light_height\":" + (_panelEdgeLight?.Height ?? 0).ToString("0.##", ti) +
               ",\"edge_dark_height\":" + (_panelEdgeDark?.Height ?? 0).ToString("0.##", ti) +
               ",\"triangle_opacity\":" + (t?.Opacity ?? 0).ToString("0.##", ti) +
               ",\"triangle_fill\":\"" + (t?.Fill?.ToString() ?? "") + "\"" +
               ",\"triangle_stroke\":\"" + (t?.Stroke?.ToString() ?? "") + "\"" +
               ",\"triangle_stroke_thickness\":" + (t?.StrokeThickness ?? 0).ToString("0.##", ti) +
               "}";
    }

    public void SetPanelCollapsedForTest(bool collapsed) => SetPanelCollapsed(collapsed);
}
