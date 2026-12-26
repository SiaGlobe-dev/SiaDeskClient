/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SiaDeskClient.Controls.Behaviors;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;

namespace SiaDeskClient;

/// <summary>Главное окно по Стандарту №2: собственная шапка SiaBlank, темы, языки, тематический трей.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private InstanceInfoBar? _instanceBar;
    private TrayIcon? _tray;
    private TrayIcons? _trayIcons;
    private NativeMenuItem? _trayOpen;
    private NativeMenuItem? _trayScan;
    private NativeMenuItem? _traySettings;
    private NativeMenuItem? _trayHide;
    private NativeMenuItem? _trayExit;
    private Bitmap? _headerLogoBitmap;
    private bool _openedWired;
    private bool _headerWired;
    private bool _reallyExit;

    /// <summary>Индексер для привязок разметки: {Binding Loc[app.name], RelativeSource=…}.</summary>
    public Localizer Loc => Localizer.Instance;

    public MainWindow()
        : this(Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel
               ?? throw new InvalidOperationException("окно создаётся через DI: нет MainViewModel"))
    {
    }

    public MainWindow(MainViewModel vm)
    {
        Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);

        _vm = vm;
        DataContext = vm;

        // Совместимость: старые настройки SiaSettingsKit ещё читаются, но значок Sc всегда тематический.
        SiaSettingsKit.SettingsKit.Changed += OnSettingsChanged;
        Closed += (_, _) => SiaSettingsKit.SettingsKit.Changed -= OnSettingsChanged;
        ThemeManager.Changed += OnUiThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnUiThemeChanged;
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
        Closed += (_, _) => Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
        TileSettings.Changed += OnTileSettingsChanged;
        Closed += (_, _) => TileSettings.Changed -= OnTileSettingsChanged;

        InitializeHeader();

        Opened += (_, _) =>
        {
            if (!_headerWired)
            {
                _headerWired = true;
                if (this.FindControl<Border>("HeaderBar") is { } header)
                    WindowChrome.AttachDrag(this, header);
            }

            // Привязки перетаскивания вешаем один раз: при скрытии в трей окно не пересоздаётся.
            if (_openedWired) return;
            _openedWired = true;
            TileDropBehavior.Enable(this);
            TileDropBehavior.EnableEverywhere(this);
        };

        _vm.Tiles.CollectionChanged += (_, _) => TileDropBehavior.EnableEverywhere(this);

        // Крестик не выходит, а уводит в трей: связь и снимки продолжают жить.
        Closing += (_, e) =>
        {
            if (_reallyExit) return;
            e.Cancel = true;
            HideToTray();
        };

        EnsureTray();
        ApplyHeaderState();
        Program.Log("окно: собрано по Стандарту №2 (SiaBlank, Sc, LUMA-1/VECTRA-9/KIBER-7)");

        // Окно снова активно (из трея или с панели задач) — обновляем кружки.
        Activated += (_, _) =>
        {
            if (IsVisible) _vm.ScanNow();
        };
    }

    private void InitializeHeader()
    {
        if (this.FindControl<ContentControl>("InstanceInfoBarHost") is { } infoHost)
        {
            _instanceBar = new InstanceInfoBar(this,
                () => Localizer.Instance.Format("instance.client_id_fmt", AppInfo.InstanceId),
                () => AppInfo.InstanceId);
            infoHost.Content = _instanceBar;
        }

        if (this.FindControl<TextBlock>("FooterVersion") is { } version)
            version.Text = "v" + AppInfo.Version + " · " + AppInfo.Build;

        UpdateMaskButton();
    }

    private void SetMask(bool masked)
    {
        TileSettings.Mask = masked;
        TileSettings.Save();
        TileSettings.Changed?.Invoke();
        UpdateMaskButton();
        Program.Log("шапка: маска IP = " + (masked ? "вкл" : "выкл"));
    }

    /// <summary>SiaGlobe.UI.Standard: одна кнопка приватности с парой ICON-004-1 ↔ ICON-004-2.</summary>
    private void OnMaskClick(object? sender, RoutedEventArgs e) => SetMask(!TileSettings.Mask);

    private void UpdateMaskButton()
    {
        if (this.FindControl<Button>("MaskButton") is not { } button) return;
        bool hidden = TileSettings.Mask;
        if (hidden)
        {
            if (!button.Classes.Contains("active")) button.Classes.Add("active");
        }
        else
        {
            button.Classes.Remove("active");
        }

        // ICON-004-1 (перечёркнутый, акцентный) — чувствительные данные скрыты;
        // ICON-004-2 (открытый, цвет текста) — данные показаны. Tooltip меняется парно.
        if (this.FindControl<Avalonia.Controls.Shapes.Path>("MaskGlyph") is { } glyph)
        {
            glyph.Data = StandardPrivacyIcons.Geometry(hidden);
            glyph.Stroke = ThemeBrush(hidden ? "FlAccentBrush" : "FlHeaderTextBrush");
        }
        ToolTip.SetTip(button, Loc[hidden ? "main.privacy_show_tip" : "main.privacy_hide_tip"]);
    }

    private static IBrush ThemeBrush(string key)
    {
        try { return Application.Current?.Resources[key] as IBrush ?? Brushes.Transparent; }
        catch { return Brushes.Transparent; }
    }

    /// <summary>Публичная точка для локального API проверки: тот же путь, что у кнопки «Скрытие чувствительных данных».</summary>
    public bool SetMaskForTest(bool masked)
    {
        SetMask(masked);
        return TileSettings.Mask;
    }

    /// <summary>Публичная точка для локального API: чекбокс «Показывать номера клиента и сервера».</summary>
    public bool SetShowInstanceIdsForTest(bool show)
    {
        if (TileSettings.ShowInstanceIds != show)
        {
            TileSettings.ShowInstanceIds = show;
            TileSettings.Save();
            TileSettings.Changed?.Invoke();
            Program.Log("шапка: полоса ID = " + (show ? "вкл" : "выкл"));
        }
        return TileSettings.ShowInstanceIds;
    }

    /// <summary>Живая диагностика полосы ID: настройка, маска и видимость во всех открытых окнах.</summary>
    public string InstanceIdsStateJson()
    {
        var bars = new System.Collections.Generic.List<string>();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            foreach (var w in life.Windows)
            {
                if (!w.IsVisible) continue;
                bool? visible = w switch
                {
                    MainWindow => _instanceBar?.IsVisible,
                    StandardWindow standard => standard.InstanceInfoBarVisible,
                    _ => null
                };
                if (visible is bool b) bars.Add(w.GetType().Name + "=" + (b ? "1" : "0"));
            }
        }
        return JsonSerializer.Serialize(new
        {
            ok = true,
            show_instance_ids = TileSettings.ShowInstanceIds,
            main_bar_visible = _instanceBar?.IsVisible == true,
            mask = TileSettings.Mask,
            bars
        });
    }

    /// <summary>Живая диагностика кнопки приватности: код иконки, tooltip и фактическая геометрия.</summary>
    public string MaskVisualStateJson()
    {
        bool hidden = TileSettings.Mask;
        var button = this.FindControl<Button>("MaskButton");
        var glyph = this.FindControl<Avalonia.Controls.Shapes.Path>("MaskGlyph");
        var actualBounds = glyph?.Data?.Bounds ?? default;
        var expectedBounds = StandardPrivacyIcons.Geometry(hidden).Bounds;
        bool geometryMatches = glyph?.Data is not null
            && Math.Abs(actualBounds.X - expectedBounds.X) < 0.01
            && Math.Abs(actualBounds.Y - expectedBounds.Y) < 0.01
            && Math.Abs(actualBounds.Width - expectedBounds.Width) < 0.01
            && Math.Abs(actualBounds.Height - expectedBounds.Height) < 0.01;
        return JsonSerializer.Serialize(new
        {
            ok = true,
            mask = hidden,
            icon_code = StandardPrivacyIcons.Code(hidden),
            icon_key = StandardPrivacyIcons.Key(hidden),
            tooltip = ToolTip.GetTip(button)?.ToString() ?? "",
            geometry = actualBounds.ToString(),
            expected_geometry = expectedBounds.ToString(),
            geometry_matches = geometryMatches,
            stroke = glyph?.Stroke?.ToString() ?? "",
            stroke_thickness = glyph?.StrokeThickness ?? 0,
            width = glyph?.Width ?? 0,
            height = glyph?.Height ?? 0,
            active = button?.Classes.Contains("active") ?? false
        });
    }

    // ---------------------------------------------------------------- шапка

    private void OnLangClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string code })
            Localizer.Instance.SetLanguage(code);
    }

    private void OnLocalizerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(ApplyHeaderState);
    }

    /// Настройки плиток/приватности: кнопка-глазик и (отдельно) видимость полосы ID.
    /// С UI-потока обновляем сразу, чтобы чекбокс применился в тот же такт.
    private void OnTileSettingsChanged()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            UpdateMaskButton();
            ApplyHeaderState();
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            UpdateMaskButton();
            ApplyHeaderState();
        });
    }

    private void OnThemeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            ThemeManager.Apply(id);
            ApplyHeaderState();
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => _vm.OpenSettingsCommand.Execute(null);

    private void OnUpdateClick(object? sender, RoutedEventArgs e) => Updater.Start(silent: false);

    private void OnNetworkScannerClick(object? sender, RoutedEventArgs e) => OpenNetworkScanner();

    private void OnTilesClick(object? sender, RoutedEventArgs e) => _vm.IsListMode = false;

    private void OnListClick(object? sender, RoutedEventArgs e) => _vm.IsListMode = true;

    private static void OnOpenSiteClick(object? sender, RoutedEventArgs e) => OpenUrl("https://siaplc.ru");

    private static void OnOpenAuthorClick(object? sender, RoutedEventArgs e) => OpenUrl("https://vk.ru/siaplc");

    private static void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            { UseShellExecute = true });
        }
        catch (Exception ex) { Program.Log("не удалось открыть ссылку: " + ex.Message); }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => WindowChrome.ToggleMaximize(this);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Подсветка активных языков и тем, цветной знак Sc в шапке и живые подписи трея.</summary>
    private void ApplyHeaderState()
    {
        _instanceBar?.Refresh();
        UpdateMaskButton();
        SetActive("LangRuButton", Localizer.Instance.Language == "ru");
        SetActive("LangEnButton", Localizer.Instance.Language == "en");
        SetActive("LangZhButton", Localizer.Instance.Language == "zh");

        var theme = ThemeManager.Current.Id;
        SetActive("ThemeLumaButton", theme == "luma-1");
        SetActive("ThemeVectraButton", theme == "vectra-9");
        SetActive("ThemeKiberButton", theme == "kiber-7");

        try
        {
            var id = theme is "vectra-9" or "kiber-7" ? theme : "luma-1";
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "tray-sc-" + id + ".png");
            if (File.Exists(path) && this.FindControl<Image>("HeaderLogo") is { } logo)
            {
                var next = new Bitmap(path);
                var old = _headerLogoBitmap;
                _headerLogoBitmap = next;
                logo.Source = next;
                old?.Dispose();
            }
        }
        catch (Exception ex) { Program.Log("шапка: знак Sc — " + ex.Message); }

        if (_trayOpen is not null) _trayOpen.Header = Localizer.Instance["tray.open"];
        if (_trayScan is not null) _trayScan.Header = Localizer.Instance["tray.scan"];
        if (_traySettings is not null) _traySettings.Header = Localizer.Instance["tray.settings"];
        if (_trayHide is not null) _trayHide.Header = Localizer.Instance["tray.hide"];
        if (_trayExit is not null) _trayExit.Header = Localizer.Instance["tray.exit"];
    }

    private void SetActive(string name, bool active)
    {
        if (this.FindControl<Button>(name) is not { } button) return;
        if (active)
        {
            if (!button.Classes.Contains("active")) button.Classes.Add("active");
        }
        else
        {
            button.Classes.Remove("active");
        }
    }

    // ---------------------------------------------------------------- действия

    /// <summary>Открыть сканер по ключу --scanner (проверка и ярлык «Сетевой сканер»).</summary>
    public void OpenScannerForTest() => OpenNetworkScanner();

    /// <summary>Открыть «Настройку Клиента» по ключу --tiles (проверка и снимки).</summary>
    public void OpenTileSettingsForTest() => _vm.OpenTileSettingsCommand.Execute(null);

    private void OpenNetworkScanner()
    {
        if ((Program.Services?.GetService(typeof(Services.ILanScanner))) is not Services.ILanScanner scanner) return;

        new NetworkScannerWindow(scanner).Show(this);
        Program.Log("открыт сетевой сканер");
    }

    // ---------------------------------------------------------------- трей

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
            _traySettings.Click += (_, _) => { ShowWindow(); _vm.OpenSettingsCommand.Execute(null); };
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
            _tray.Icon = BuildThemeTrayIcon() ?? BuildAppIcon(SiaSettingsKit.SettingsKit.Current) ?? TrayPicture();
            ApplyWindowIcon(SiaSettingsKit.SettingsKit.Current);

            if (Application.Current is { } app)
            {
                _trayIcons ??= new TrayIcons();
                TrayIcon.SetIcons(app, _trayIcons);
                _trayIcons.Add(_tray);
            }

            Program.Log("трей: тематический знак Sc поставлен");
        }
        catch (Exception ex)
        {
            Program.Log("трей: ОШИБКА — " + ex.Message);
        }
    }

    private void OnSettingsChanged(SiaSettingsKit.UiSettings ui)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyIcon(ui));
    }

    /// <summary>Применить значок к окну и трею сразу: тематический Sc имеет приоритет.</summary>
    private void ApplyIcon(SiaSettingsKit.UiSettings ui)
    {
        var fresh = BuildThemeTrayIcon() ?? BuildAppIcon(ui);
        if (fresh is null)
        {
            Program.Log("трей: значок не собрался");
            return;
        }

        Icon = fresh;

        if (_tray is not null)
        {
            _tray.Icon = fresh;
            // Windows кэширует значок по GUID: переустанавливаем видимость после смены.
            try { _tray.IsVisible = false; _tray.IsVisible = true; } catch { }
        }

        Program.Log("трей: значок обновлён");
    }

    private void ApplyWindowIcon(SiaSettingsKit.UiSettings ui)
    {
        var fresh = BuildThemeTrayIcon() ?? BuildAppIcon(ui);
        if (fresh is not null) Icon = fresh;
    }

    /// <summary>Тематический знак Sc: один мастер, три тематических цвета.</summary>
    private static WindowIcon? BuildThemeTrayIcon()
    {
        try
        {
            var id = ThemeManager.Current.Id;
            if (id is not ("luma-1" or "vectra-9" or "kiber-7")) id = "luma-1";
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "tray-sc-" + id + ".png");
            return File.Exists(path) ? new WindowIcon(path) : null;
        }
        catch (Exception ex)
        {
            Program.Log("трей: BuildThemeTrayIcon — " + ex.Message);
            return null;
        }
    }

    private void OnUiThemeChanged()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ApplyHeaderState();
            var fresh = BuildThemeTrayIcon();
            if (fresh is null) return;
            Icon = fresh;
            if (_tray is not null)
            {
                _tray.Icon = fresh;
                try { _tray.IsVisible = false; _tray.IsVisible = true; } catch { }
            }
            Program.Log("трей: цвет значка Sc применён для темы " + ThemeManager.Current.Id);
        });
    }

    /// <summary>Старый fallback SiaSettingsKit используется только если тематический файл отсутствует.</summary>
    private static WindowIcon? BuildAppIcon(SiaSettingsKit.UiSettings ui)
    {
        try
        {
            var trayFromButton = SiaSettingsKit.SettingsKit.TrayIconPath(AppInfo.Name);
            if (File.Exists(trayFromButton)) return new WindowIcon(trayFromButton);

            if (!string.IsNullOrWhiteSpace(ui.IconVariant) && ui.IconVariant != "default")
            {
                var dir = SiaSettingsKit.IconSet.DirFor(AppContext.BaseDirectory);
                var variantDir = new DirectoryInfo(Path.Combine(dir, ui.IconVariant));
                if (variantDir.Exists)
                {
                    var ico = variantDir.GetFiles("*.ico", SearchOption.AllDirectories).FirstOrDefault();
                    if (ico is not null) return new WindowIcon(ico.FullName);
                }
            }

            var bytes = SiaSettingsKit.IconRenderer.BuildIco(ui.Icon);
            using var ms = new MemoryStream(bytes);
            return new WindowIcon(ms);
        }
        catch (Exception ex)
        {
            Program.Log("трей: BuildAppIcon — " + ex.Message);
            return null;
        }
    }

    /// <summary>Последний fallback — встроенная иконка Sc из ресурсов exe.</summary>
    private static WindowIcon TrayPicture()
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://SiaDeskClient/Assets/icon.ico"));
            return new WindowIcon(stream);
        }
        catch { }

        const int side = 64;
        var bmp = new RenderTargetBitmap(new PixelSize(side, side), new Vector(96, 96));
        using (var dc = bmp.CreateDrawingContext())
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse(ThemeManager.Current.Accent), 0),
                    new GradientStop(Color.Parse(ThemeManager.Current.AccentHover), 1)
                }
            };
            dc.DrawRectangle(brush, null, new Rect(0, 0, side, side), 16, 16);
            var text = new FormattedText("Sc", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Bold),
                34, new SolidColorBrush(Color.Parse(ThemeManager.Current.LogoFg)));
            dc.DrawText(text, new Point((side - text.Width) / 2, (side - text.Height) / 2));
        }
        return new WindowIcon(bmp);
    }

    // ---------------------------------------------------------------- окно

    /// <summary>Показать окно из трея: значок, ярлык или вторая копия через API.</summary>
    public void ShowFromTray() => ShowWindow();

    /// <summary>Показать окно и сделать его главным. До этого программа живёт в трее.</summary>
    public void ShowWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = this;

        ShowInTaskbar = true;
        if (!IsVisible) Show();
        WindowState = SiaSettingsKit.SettingsKit.Current.OpenMaximized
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
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Opacity = 1;
            InvalidateVisual();
        }, Avalonia.Threading.DispatcherPriority.Render);

        Program.Log("окно: показано (развёрнуто)");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _vm.ScanNow());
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
        var tile = this.GetVisualDescendants().OfType<ThemeCard>()
            .FirstOrDefault(card => card.DataContext is DeviceItemViewModel);

        if (tile is null) return "{\"ok\":false,\"error\":\"плитки нет\"}";

        var button = tile.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("icon"));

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

    /// <summary>Настройки — для проверки и снимков (--settings).</summary>
    public void ShowSettingsForTest() => _vm.OpenSettingsCommand.Execute(null);

    /// <summary>Настройки подключения — для проверки и снимков (--connection &lt;id&gt;).</summary>
    public void OpenConnectionForTest(string deviceId)
        => (Program.Services?.GetService(typeof(Services.IDialogService)) as Services.IDialogService)
            ?.ShowConnectionForm(deviceId);
}
