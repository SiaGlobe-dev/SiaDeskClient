/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SiaDeskClient.Controls.Behaviors;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Icons;
using SiaGlobe.UI.Kit.Theming;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// <summary>Тонкий владелец главного окна SiaShellWindow: трей, окно и публичные точки проверки.</summary>
public sealed class MainWindow : SiaShellWindow
{
    private readonly MainViewModel _vm;
    private readonly MainBodyView _body;
    private readonly SiaInstanceInfoBar? _instanceBar;
    private readonly SiaPrivacyToggle _privacyToggle;
    private TrayIcon? _tray;
    private TrayIcons? _trayIcons;
    private NativeMenuItem? _trayOpen;
    private NativeMenuItem? _trayScan;
    private NativeMenuItem? _traySettings;
    private NativeMenuItem? _trayHide;
    private NativeMenuItem? _trayExit;
    private bool _openedWired;
    private bool _reallyExit;

    public Localizer Loc => Localizer.Instance;
    public ScrollViewer? BodyScrollViewer => _body.TilesScrollViewer;

    public MainWindow()
        : this(Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel
               ?? throw new InvalidOperationException("окно создаётся через DI: нет MainViewModel"),
               SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
    }

    public MainWindow(MainViewModel vm)
        : this(vm, SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
    }

    public MainWindow(MainViewModel vm, SiaUiRuntime runtime) : base(runtime)
    {
        _vm = vm;
        DataContext = vm;
        ConfigureShellBaseSize(1536, 912, 1180, 680);

        _body = new MainBodyView(vm, runtime);
        Body = _body;
        _body.NetworkScannerRequested += OpenNetworkScanner;
        _instanceBar = new SiaInstanceInfoBar(Runtime, this,
            () => Localizer.Instance.Format("instance.client_id_fmt", AppInfo.InstanceId),
            () => AppInfo.InstanceId,
            () => TileSettings.ShowInstanceIds);
        SetTopStrip(_instanceBar);
        _privacyToggle = new SiaPrivacyToggle(Runtime);
        SetHeaderRight(_privacyToggle);
        TileSettings.Changed += OnTileSettingsChanged;
        if (Runtime.Host is ClientProgramHost updateHost)
            updateHost.UpdateWarning += OnUpdateWarning;

        _vm.Tiles.CollectionChanged += (_, _) => TileDropBehavior.EnableEverywhere(this);

        Opened += (_, _) =>
        {
            if (!_openedWired)
            {
                _openedWired = true;
                TileDropBehavior.Enable(this);
            }
            if (Runtime.State.OpenMaximized) WindowState = WindowState.Maximized;
        };

        // Крестик не выходит, а уводит в трей: связь и снимки продолжают жить.
        Closing += (_, e) =>
        {
            if (_reallyExit) return;
            e.Cancel = true;
            HideToTray();
        };
        Closed += (_, _) =>
        {
            TileSettings.Changed -= OnTileSettingsChanged;
            if (Runtime.Host is ClientProgramHost updateHost)
                updateHost.UpdateWarning -= OnUpdateWarning;
            _body.Detach();
            try { _privacyToggle.Dispose(); } catch { }
            _tray?.Dispose();
            _tray = null;
        };

        EnsureTray();
        ApplyAppIcon();
        UpdateTrayLocalization();
        Program.Log("окно: собрано на SiaGlobe.UI.Kit (SiaShellWindow, SiaDeskClient)");

        Activated += (_, _) =>
        {
            if (IsVisible) _vm.ScanNow();
        };
    }

    protected override void OnRuntimeChanged()
    {
        base.OnRuntimeChanged();
        ClientPrivacy.SyncMaskFromRuntime(Runtime);
        UpdateTrayLocalization();
        ApplyAppIcon();
    }

    private void OnTileSettingsChanged() => ClientPrivacy.SyncOptionFromMask(Runtime);

    private void OnUpdateWarning(string title, string message)
    {
        // Кнопка в шапке доступна только у видимого окна. Для фонового API-вызова
        // не пытаемся показать дочерний диалог скрытому владельцу.
        if (IsVisible) _ = Dialogs.Warning(this, title, message);
    }

    // ---------------------------------------------------------------- маска и ID

    public bool SetMaskForTest(bool masked)
    {
        ClientPrivacy.SetMasked(Runtime, masked);
        ClientPrivacy.SyncMaskFromRuntime(Runtime);
        return TileSettings.Mask;
    }

    public string MaskVisualStateJson()
    {
        bool hidden = ClientPrivacy.Hidden(Runtime);
        string code = hidden ? "ICON-004-1" : "ICON-004-2";
        var icon = _privacyToggle.Content as SiaIcon;
        var paths = icon?.GetVisualDescendants().OfType<Path>().ToList() ?? new List<Path>();
        var bounds = paths.Select(path => path.Data?.Bounds ?? default)
            .Where(b => b.Width > 0 || b.Height > 0).ToList();
        string geometry = bounds.Count == 0
            ? ""
            : string.Join("; ", bounds.Select(b => b.ToString()));
        var spec = SiaIconCatalog.Find(code);
        string expected = spec is not null
            ? string.Join("; ", BoundsOf(spec.Paths).Select(b => b.ToString()))
            : "";
        bool matches = spec is not null && bounds.Count == spec.Paths.Length;
        if (matches)
        {
            var expectedBounds = BoundsOf(spec!.Paths);
            for (int i = 0; i < bounds.Count; i++)
            {
                if (Math.Abs(bounds[i].X - expectedBounds[i].X) > 0.01 ||
                    Math.Abs(bounds[i].Y - expectedBounds[i].Y) > 0.01 ||
                    Math.Abs(bounds[i].Width - expectedBounds[i].Width) > 0.01 ||
                    Math.Abs(bounds[i].Height - expectedBounds[i].Height) > 0.01)
                {
                    matches = false;
                    break;
                }
            }
        }
        return JsonSerializer.Serialize(new
        {
            ok = true,
            mask = hidden,
            icon_code = code,
            icon_key = hidden ? "privacy" : "eye",
            tooltip = ToolTip.GetTip(_privacyToggle)?.ToString() ?? "",
            geometry,
            expected_geometry = expected,
            geometry_matches = matches,
            stroke = paths.FirstOrDefault()?.Stroke?.ToString() ?? "",
            stroke_thickness = paths.FirstOrDefault()?.StrokeThickness ?? 0,
            width = icon?.Width ?? 0,
            height = icon?.Height ?? 0,
            active = _privacyToggle.IsHidden
        });
    }

    private static List<Rect> BoundsOf(IEnumerable<string> paths)
    {
        var result = new List<Rect>();
        foreach (string path in paths)
        {
            try { result.Add(Geometry.Parse(path).Bounds); }
            catch { }
        }
        return result;
    }

    private static bool ShowInstanceIds(SiaUiRuntime runtime)
    {
        try { return runtime.GetOptionValue("showInstanceIds")?.GetValue<bool>() ?? true; }
        catch { return true; }
    }

    public bool SetShowInstanceIdsForTest(bool show)
    {
        if (ShowInstanceIds(Runtime) != show)
            Runtime.SetOptionValue("showInstanceIds", JsonValue.Create(show));
        return ShowInstanceIds(Runtime);
    }

    /// <summary>Живая диагностика полосы ID: настройка, маска и видимость во всех открытых окнах.</summary>
    public string InstanceIdsStateJson()
    {
        var bars = new List<string>();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            foreach (var window in life.Windows)
            {
                if (!window.IsVisible) continue;
                bool? visible = window switch
                {
                    MainWindow => _instanceBar?.IsVisible,
                    SessionWindow session => session.InstanceInfoBarVisible,
                    _ => null
                };
                if (visible is bool value) bars.Add(window.GetType().Name + "=" + (value ? "1" : "0"));
            }
        }
        return JsonSerializer.Serialize(new
        {
            ok = true,
            show_instance_ids = ShowInstanceIds(Runtime),
            main_bar_visible = _instanceBar?.IsVisible == true,
            mask = TileSettings.Mask,
            bars
        });
    }

    // ---------------------------------------------------------------- действия

    public void OpenScannerForTest() => OpenNetworkScanner();
    public void OpenTileSettingsForTest() => _vm.OpenTileSettingsCommand.Execute(null);
    public void ShowSettingsForTest() => OpenSettings();

    private void OpenNetworkScanner()
    {
        if ((Program.Services?.GetService(typeof(Services.ILanScanner))) is not Services.ILanScanner scanner) return;
        new NetworkScannerWindow(scanner).Show(this);
        Program.Log("открыт сетевой сканер");
    }

    public void OpenConnectionForTest(string deviceId)
        => (Program.Services?.GetService(typeof(Services.IDialogService)) as Services.IDialogService)
            ?.ShowConnectionForm(deviceId);

    // ---------------------------------------------------------------- трей

    private static WindowIcon? LoadAppIcon(SiaUiRuntime runtime)
        => SiaAppIcon.Load(AppContext.BaseDirectory, runtime.State.ThemeId, "tray-sc");

    private void ApplyAppIcon()
    {
        var fresh = LoadAppIcon(Runtime);
        if (fresh is null) return;
        Icon = fresh;
        if (_tray is null) return;
        _tray.Icon = fresh;
        // Windows кэширует значок по GUID: переустанавливаем видимость после смены.
        try { _tray.IsVisible = false; _tray.IsVisible = true; } catch { }
    }

    private void EnsureTray()
    {
        if (_tray is not null) return;
        try
        {
            var menu = new NativeMenu();
            _trayOpen = new NativeMenuItem(Localizer.Instance["tray.open"]);
            _trayOpen.Click += (_, _) => ShowFromTray();
            _trayScan = new NativeMenuItem(Localizer.Instance["tray.scan"]);
            _trayScan.Click += (_, _) => OpenNetworkScanner();
            _traySettings = new NativeMenuItem(Localizer.Instance["tray.settings"]);
            _traySettings.Click += (_, _) => { ShowWindow(); OpenSettings(); };
            _trayHide = new NativeMenuItem(Localizer.Instance["tray.hide"]);
            _trayHide.Click += (_, _) => HideToTray();
            _trayExit = new NativeMenuItem(Localizer.Instance["tray.exit"]);
            _trayExit.Click += (_, _) => ExitApp();
            menu.Items.Add(_trayOpen);
            menu.Items.Add(_trayScan);
            menu.Items.Add(_traySettings);
            menu.Items.Add(_trayHide);
            menu.Items.Add(_trayExit);

            _tray = new TrayIcon { ToolTipText = AppInfo.Name, Menu = menu, IsVisible = true };
            _tray.Clicked += (_, _) => ShowFromTray();
            _tray.Icon = LoadAppIcon(Runtime);
            if (Application.Current is { } app)
            {
                _trayIcons ??= new TrayIcons();
                TrayIcon.SetIcons(app, _trayIcons);
                _trayIcons.Add(_tray);
            }
            Program.Log("трей: значок SiaAppIcon поставлен");
        }
        catch (Exception ex)
        {
            Program.Log("трей: ОШИБКА — " + ex.Message);
        }
    }

    private void UpdateTrayLocalization()
    {
        if (_trayOpen is not null) _trayOpen.Header = Localizer.Instance["tray.open"];
        if (_trayScan is not null) _trayScan.Header = Localizer.Instance["tray.scan"];
        if (_traySettings is not null) _traySettings.Header = Localizer.Instance["tray.settings"];
        if (_trayHide is not null) _trayHide.Header = Localizer.Instance["tray.hide"];
        if (_trayExit is not null) _trayExit.Header = Localizer.Instance["tray.exit"];
        if (_tray is not null) _tray.ToolTipText = AppInfo.Name;
    }

    // ---------------------------------------------------------------- окно

    public void ShowFromTray() => ShowWindow();

    /// <summary>Показать окно и сделать его главным. До этого программа живёт в трее.</summary>
    public void ShowWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = this;

        ShowInTaskbar = true;
        if (!IsVisible) Show();
        WindowState = Runtime.State.OpenMaximized
            ? WindowState.Maximized
            : WindowState.Normal;
        Activate();

        Opacity = 1;
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
            SetWindowPos(handle, new IntPtr(-2), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
            SetForegroundWindow(handle);
        }

        InvalidateVisual();
        Dispatcher.UIThread.Post(() =>
        {
            Opacity = 1;
            InvalidateVisual();
        }, DispatcherPriority.Render);

        Program.Log("окно: показано");
        Dispatcher.UIThread.Post(() => _vm.ScanNow());
    }

    private void HideToTray()
    {
        Hide();
        Program.Log("окно убрано в трей");
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private void ExitApp()
    {
        _reallyExit = true;
        _tray?.Dispose();
        _tray = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Environment.Exit(0);
    }

    // ---------------------------------------------------------------- диагностика

    /// <summary>Что лежит под точкой экрана — для проверок без мышки (GET /api/hit).</summary>
    public string HitJson(int screenX, int screenY)
    {
        var point = Avalonia.VisualExtensions.PointToClient(this, new PixelPoint(screenX, screenY));
        var folder = TileDropBehavior.FolderAt(this, point);

        return "{\"ok\":true,\"x\":" + screenX + ",\"y\":" + screenY + ",\"folder\":\"" +
               (folder is null ? "" : (folder.IsRoot ? "корень" : folder.Name).Replace("\"", "'")) + "\"}";
    }

    /// <summary>Что реально применилось к первой плитке: радиус, отступы, поля и кнопки.</summary>
    public string TileLookJson()
    {
        var tile = this.GetVisualDescendants().OfType<SiaThemeCard>()
            .FirstOrDefault(card => card.DataContext is DeviceItemViewModel);
        if (tile is null) return "{\"ok\":false,\"error\":\"плитки нет\"}";

        var button = tile.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.Classes.Contains("icon"));

        var radius = tile.Radius;
        var margin = tile.Margin;
        var padding = tile.Padding;
        var buttonRadius = button?.CornerRadius ?? default;

        return "{\"ok\":true,\"radius\":" + radius.TopLeft.ToString("0.##",
                   System.Globalization.CultureInfo.InvariantCulture) +
               ",\"margin\":" + margin.Left.ToString("0.##",
                   System.Globalization.CultureInfo.InvariantCulture) +
               ",\"padding\":" + padding.Left.ToString("0.##",
                   System.Globalization.CultureInfo.InvariantCulture) +
               ",\"button_radius\":" + buttonRadius.TopLeft.ToString("0.##",
                   System.Globalization.CultureInfo.InvariantCulture) +
               ",\"border\":" + tile.StrokeThickness.ToString("0.##",
                   System.Globalization.CultureInfo.InvariantCulture) +
               ",\"hud\":" + (tile.HudMode ? "true" : "false") + "}";
    }

    /// <summary>
    /// Фактическое выделение видимых плиток (без имён/адресов): привязка DeviceItemViewModel.IsSelected →
    /// SiaThemeCard.IsSelected → класс .selected → Stroke/StrokeThickness из стилей ядра.
    /// </summary>
    public string TileSelectionJson()
    {
        var theme = SiaThemeRuntime.Current;
        var cards = this.GetVisualDescendants().OfType<SiaThemeCard>()
            .Where(card => card.IsEffectivelyVisible && card.DataContext is DeviceItemViewModel)
            .ToList();
        static string Hex(IBrush? brush) => brush is ISolidColorBrush solid ? solid.Color.ToString() : brush?.ToString() ?? "";
        return JsonSerializer.Serialize(new
        {
            ok = cards.Count > 0,
            theme = theme.Id,
            hud = theme.IsHud,
            accent = theme.Accent,
            expected_stroke_thickness = 2.0,
            list_mode = _vm.IsListMode,
            total = cards.Count,
            selected_count = cards.Count(card => card.IsSelected),
            cards = cards.Select(card => new
            {
                selected = card.IsSelected,
                viewmodel_selected = card.DataContext is DeviceItemViewModel device && device.IsSelected,
                class_selected = card.Classes.Contains("selected"),
                stroke = Hex(card.Stroke),
                stroke_thickness = card.StrokeThickness,
                fill = Hex(card.Fill),
                hud = card.HudMode,
                radius = card.Radius.TopLeft,
            }).ToList(),
        });
    }
}
