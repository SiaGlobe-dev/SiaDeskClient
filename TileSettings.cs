/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// «Настройка Клиента» — стандартная форма SiaBlank с разделами «Клиент», «Плитки», «Связь».
/// Клиент: номер книги (уникальный код UNIX-GUID); Плитки: размер и вид карточки;
/// Связь: как часто проверять ПК. Всё применяется сразу, кнопки «Применить» нет.
public sealed class TileSettingsWindow : SiaFrameWindow
{
    public Localizer Loc => Localizer.Instance;

    private readonly ContentControl _previewHost = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private readonly List<Action> _languageBindings = new();
    private readonly ToggleSwitch _showPort;
    private readonly ToggleSwitch _showButtons;
    private readonly ToggleSwitch _showFolderName;
    private ScrollViewer[] _pages = Array.Empty<ScrollViewer>();
    private Action<int>? _selectTab;
    private int _selectedTab;
    private bool _closed;

    public TileSettingsWindow()
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        (Program.Services?.GetService(typeof(Services.IUsageBeacon)) as Services.IUsageBeacon)?.SettingsOpened();
        Width = 940; Height = 760; MinWidth = 760; MinHeight = 600;
        SetHeaderKeys("settings.tile_window.title", "settings.tile_window.subtitle");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // ---------- «Клиент»: номер книги и сведения о сборке ----------
        var book = ClientConfig.BookNumber.Length > 0
            ? ClientConfig.BookNumber
            : ClientConfig.EnsureBookNumber();

        var bookBox = new TextBox
        {
            IsReadOnly = true,
            FontSize = 15,
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        bookBox.Themed(TextBox.FontFamilyProperty, "FlMonoFont");

        var bookHint = Text("settings.tile_window.book.copy_hint", 14, muted: true);
        var bookState = Text("settings.tile_window.book.visible_state", 14, muted: true);

        void RefreshBook()
        {
            var masked = TileSettings.Mask;
            var maskedBook = Masking.BookId(book);
            bookBox.Text = masked ? maskedBook : book;
            bookHint.Text = Loc[masked ? "settings.tile_window.book.mask_hint" : "settings.tile_window.book.copy_hint"];
            bookState.Text = masked
                ? Loc.Format("settings.tile_window.book.mask_state", maskedBook)
                : Loc["settings.tile_window.book.visible_state"];
        }

        RefreshBook();
        _languageBindings.Add(RefreshBook);

        var clientPage = Page(
            Card(
                Text("settings.tile_window.book.heading", 16, bold: true),
                Text("settings.tile_window.book.note", 14, muted: true),
                bookBox,
                bookHint,
                bookState),
            Card(
                Text("settings.tile_window.build.heading", 16, bold: true),
                Text("settings.tile_window.build.note", 14, muted: true),
                KeyValue("settings.tile_window.build.version", AppInfo.Version),
                KeyValue("settings.tile_window.build.mode", AppInfo.Build),
                PathValue("settings.tile_window.build.folder", AppContext.BaseDirectory),
                PathValue("settings.tile_window.build.snapshots", System.IO.Path.Combine(AppContext.BaseDirectory, "snapshots"))));

        // ---------- «Плитки»: образец, размеры, содержимое и приватность ----------
        _previewHost.Content = BuildPreview(TileSettings.Width);

        var widthValue = ValueText();
        var width = MakeSlider(170, 360, 10, TileSettings.Width);
        void RefreshWidthValue()
            => widthValue.Text = Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.Width);
        RefreshWidthValue();
        _languageBindings.Add(RefreshWidthValue);
        width.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.Width = (int)width.Value;
            TileSettings.Save();
            RefreshWidthValue();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        var gapValue = ValueText();
        var gap = MakeSlider(2, 24, 1, TileSettings.Spacing);
        void RefreshGapValue()
            => gapValue.Text = Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.Spacing);
        RefreshGapValue();
        _languageBindings.Add(RefreshGapValue);
        gap.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.Spacing = (int)gap.Value;
            TileSettings.Save();
            RefreshGapValue();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        _showPort = Check("settings.tile_window.tiles.show_port", TileSettings.ShowPort);
        _showPort.IsCheckedChanged += (_, _) =>
        {
            TileSettings.ShowPort = _showPort.IsChecked == true;
            TileSettings.Save();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        _showButtons = Check("settings.tile_window.tiles.show_buttons", TileSettings.ShowButtons);
        _showButtons.IsCheckedChanged += (_, _) =>
        {
            TileSettings.ShowButtons = _showButtons.IsChecked == true;
            TileSettings.Save();
            TileSettings.Changed?.Invoke();
        };

        // «Папка на плитке» — третий крупный переключатель карточки «Содержимое плитки».
        // Каноническое значение живёт в MainViewModel.ShowFolderName (книга подключений),
        // TileSettings.ShowFolderName — его зеркало для плиток; запись идёт через тот же сеттер.
        var main = Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel;
        _showFolderName = Check("settings.tile_window.tiles.show_folder", main?.ShowFolderName ?? TileSettings.ShowFolderName);
        _showFolderName.IsCheckedChanged += (_, _) =>
        {
            bool on = _showFolderName.IsChecked == true;
            if (main is not null)
            {
                main.ShowFolderName = on;
                TileSettings.ShowFolderName = main.ShowFolderName;
            }
            else
            {
                TileSettings.ShowFolderName = on;
                TileSettings.Changed?.Invoke();
            }
            RefreshPreview();
        };

        var mask = Check("settings.tile_window.tiles.mask", TileSettings.Mask);
        mask.Margin = new Thickness(0, 2, 0, 2);

        var ipBlurValue = ValueText();
        var ipBlur = MakeSlider(0, 12, 1, TileSettings.IpBlur);
        void RefreshIpBlurValue()
            => ipBlurValue.Text = Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.IpBlur);
        RefreshIpBlurValue();
        _languageBindings.Add(RefreshIpBlurValue);
        ipBlur.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.IpBlur = (int)ipBlur.Value;
            TileSettings.Save();
            RefreshIpBlurValue();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        var portBlurValue = ValueText();
        var portBlur = MakeSlider(0, 12, 1, TileSettings.PortBlur);
        void RefreshPortBlurValue()
            => portBlurValue.Text = Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.PortBlur);
        RefreshPortBlurValue();
        _languageBindings.Add(RefreshPortBlurValue);
        portBlur.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.PortBlur = (int)portBlur.Value;
            TileSettings.Save();
            RefreshPortBlurValue();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        var headerBlurValue = ValueText();
        var headerBlur = MakeSlider(0, 12, 1, TileSettings.HeaderIpBlur);
        void RefreshHeaderBlurValue()
            => headerBlurValue.Text = Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.HeaderIpBlur);
        RefreshHeaderBlurValue();
        _languageBindings.Add(RefreshHeaderBlurValue);
        headerBlur.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.HeaderIpBlur = (int)headerBlur.Value;
            TileSettings.Save();
            RefreshHeaderBlurValue();
            TileSettings.Changed?.Invoke();
        };

        void SyncBlurState()
        {
            var off = TileSettings.Mask;
            ipBlur.IsEnabled = !off;
            portBlur.IsEnabled = !off;
            headerBlur.IsEnabled = !off;
            ipBlur.Opacity = off ? 0.45 : 1;
            portBlur.Opacity = off ? 0.45 : 1;
            headerBlur.Opacity = off ? 0.45 : 1;
        }

        var blurNote = Text("settings.tile_window.tiles.blur_note", 14, muted: true);
        void RefreshBlurNote()
            => blurNote.Text = Loc.Format(
                "settings.tile_window.tiles.blur_note",
                Masking.BookId("1700000000-0a1b2c3d-1234-5678-9abc-def012345678"));
        RefreshBlurNote();
        _languageBindings.Add(RefreshBlurNote);

        mask.IsCheckedChanged += (_, _) =>
        {
            TileSettings.Mask = mask.IsChecked == true;
            TileSettings.Save();
            SyncBlurState();
            RefreshBook();
            RefreshPrivatePaths();
            RefreshPreview();
            TileSettings.Changed?.Invoke();
        };

        SyncBlurState();

        var tilesPage = Page(
            Card(
                Text("settings.tile_window.tiles.preview_heading", 16, bold: true),
                Text("settings.tile_window.tiles.preview_note", 14, muted: true),
                _previewHost),
            Card(
                Text("settings.tile_window.tiles.appearance_heading", 16, bold: true),
                Text("settings.tile_window.tiles.appearance_note", 14, muted: true),
                Field("settings.tile_window.tiles.width", WithValue(width, widthValue)),
                Field("settings.tile_window.tiles.spacing", WithValue(gap, gapValue))),
            Card(
                Text("settings.tile_window.tiles.content_heading", 16, bold: true),
                _showPort,
                _showButtons,
                _showFolderName),
            Card(
                Text("settings.tile_window.tiles.privacy_heading", 16, bold: true),
                mask,
                blurNote,
                Field("settings.tile_window.tiles.blur_ip", WithValue(ipBlur, ipBlurValue)),
                Field("settings.tile_window.tiles.blur_port", WithValue(portBlur, portBlurValue)),
                Field("settings.tile_window.tiles.blur_header", WithValue(headerBlur, headerBlurValue))));

        // ---------- «Связь»: частота проверки ПК ----------
        var pingValue = ValueText();
        var ping = MakeSlider(5, 300, 5, TileSettings.PingSeconds);
        void RefreshPingValue()
            => pingValue.Text = Loc.Format("settings.tile_window.link.seconds_fmt", TileSettings.PingSeconds);
        RefreshPingValue();
        _languageBindings.Add(RefreshPingValue);
        ping.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            TileSettings.PingSeconds = (int)ping.Value;
            RefreshPingValue();
            TileSettings.PingChanged?.Invoke(TileSettings.PingSeconds);
        };

        var linkPage = Page(
            Card(
                Text("settings.tile_window.link.heading", 16, bold: true),
                Text("settings.tile_window.link.note", 14, muted: true),
                Field("settings.tile_window.link.interval", WithValue(ping, pingValue)),
                Text("settings.tile_window.link.note2", 14, muted: true)));

        // ---------- Общий каркас SiaBlank ----------
        var pages = new[] { clientPage, tilesPage, linkPage };
        _pages = pages;
        var navButtons = new[]
        {
            NavButton("settings.tile_window.nav.client"),
            NavButton("settings.tile_window.nav.tiles"),
            NavButton("settings.tile_window.nav.link")
        };

        void SelectTab(int index)
        {
            _selectedTab = index;
            for (var i = 0; i < pages.Length; i++)
            {
                pages[i].IsVisible = i == index;
                SetPrimary(navButtons[i], i == index);
            }
        }
        _selectTab = SelectTab;

        for (var i = 0; i < navButtons.Length; i++)
        {
            var index = i;
            navButtons[i].Click += (_, _) => SelectTab(index);
        }

        var nav = Column(8,
            Text("settings.tile_window.nav.caption", 14, muted: true, bold: true));
        foreach (var navButton in navButtons) nav.Children.Add(navButton);
        var navCard = Card(nav);

        var pageHost = new Grid();
        foreach (var page in pages) pageHost.Children.Add(page);
        SelectTab(0);

        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("156,*"),
            Margin = new Thickness(0, 16, 0, 0)
        };
        Grid.SetColumn(navCard, 0);
        Grid.SetColumn(pageHost, 1);
        pageHost.Margin = new Thickness(16, 0, 0, 0);
        contentGrid.Children.Add(navCard);
        contentGrid.Children.Add(pageHost);

        var intro = Column(4,
            Text("settings.tile_window.heading", 16, bold: true).Accent(),
            Text("settings.tile_window.lead", 14, muted: true));
        intro.VerticalAlignment = VerticalAlignment.Center;
        var topBar = intro;

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Margin = new Thickness(24, 18, 24, 16)
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(contentGrid, 1);
        root.Children.Add(topBar);
        root.Children.Add(contentGrid);
        Body = root;

        Closed += (_, _) =>
        {
            _closed = true;
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
        };
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
    }

    // Живая диагностика без мышки: выбрать раздел, переключить штатный ToggleSwitch.sia
    // (через его IsCheckedChanged) и прочитать фактическое состояние/предпросмотр/плитки.
    public void SelectTabForTest(int index) => _selectTab?.Invoke(Math.Clamp(index, 0, 2));
    public void SetShowFolderNameForTest(bool on) => _showFolderName.IsChecked = on;

    /// Локальная диагностика: прокрутить выбранную страницу до карточки содержимого.
    public void SetScrollForTest(double y)
    {
        var page = _pages[_selectedTab];
        var max = Math.Max(0, page.Extent.Height - page.Viewport.Height);
        page.Offset = new Vector(0, Math.Clamp(y, 0, max));
    }

    public string TileSettingsStateJson()
    {
        var main = Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel;
        var devices = main?.Tiles.OfType<DeviceItemViewModel>().ToList() ?? new List<DeviceItemViewModel>();
        var preview = _previewHost.Content as Border;
        bool previewFolder = preview?.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => string.Equals(block.Text, Loc["settings.tile_window.tiles.preview_folder"], StringComparison.Ordinal)) == true;
        var contentToggles = new[] { _showPort, _showButtons, _showFolderName };
        var labels = contentToggles
            .Select(t => t.Content is TextBlock block ? block.Text ?? "" : t.Content?.ToString() ?? "")
            .ToList();
        bool donePresent = this.GetVisualDescendants().OfType<Button>()
            .Any(button => string.Equals(button.Content?.ToString(), Loc["settings.tile_window.done"], StringComparison.Ordinal)
                        || string.Equals(button.Content?.ToString(), "Готово", StringComparison.Ordinal));
        return JsonSerializer.Serialize(new
        {
            ok = true,
            language = Localizer.Instance.Language,
            selected_tab = _selectedTab,
            show_folder_name = main?.ShowFolderName ?? TileSettings.ShowFolderName,
            tile_settings_mirror = TileSettings.ShowFolderName,
            toggle_on = _showFolderName.IsChecked == true,
            toggle_is_sia = _showFolderName.Classes.Contains("sia"),
            toggle_label = _showFolderName.Content is TextBlock label ? label.Text ?? "" : "",
            on_label = _showFolderName.OnContent?.ToString() ?? "",
            off_label = _showFolderName.OffContent?.ToString() ?? "",
            content_card_toggles = labels,
            content_card_toggle_styles = contentToggles.Select(t => t.Classes.Contains("sia")).ToList(),
            scroll_y = _pages[_selectedTab].Offset.Y,
            scroll_max = Math.Max(0, _pages[_selectedTab].Extent.Height - _pages[_selectedTab].Viewport.Height),
            preview_has_folder = previewFolder,
            done_button_present = donePresent,
            main_tiles = devices.Count,
            main_tiles_with_folder = devices.Count(device => device.ShowFolderBand),
            main_show_folder_name = main?.ShowFolderName ?? false,
        });
    }

    /// Язык меняется без пересоздания полей: введённые и выбранные значения остаются на месте.
    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            foreach (var apply in _languageBindings) apply();
            RefreshPreview();
        });
    }

    /// Обновить образец плитки после смены размера, маски, размытия или языка.
    private void RefreshPreview()
    {
        if (_closed) return;
        _previewHost.Content = BuildPreview(TileSettings.Width);
    }

    // ---------------------------------------------------------------- части формы

    private TextBlock Text(string key, double fontSize, bool muted = false, bool bold = false)
    {
        var text = new TextBlock
        {
            Text = Loc[key],
            FontSize = fontSize,
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal
        };
        if (muted) text.Muted();
        else text.Body();
        _languageBindings.Add(() => text.Text = Loc[key]);
        return text;
    }

    private ToggleSwitch Check(string key, bool isChecked)
    {
        var toggle = new ToggleSwitch
        {
            Content = Text(key, 15),
            IsChecked = isChecked,
            OnContent = Loc["switch.on"],
            OffContent = Loc["switch.off"],
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.Classes.Add("sia");
        _languageBindings.Add(() =>
        {
            toggle.OnContent = Loc["switch.on"];
            toggle.OffContent = Loc["switch.off"];
        });
        return toggle;
    }

    private Button NavButton(string key)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 9),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold
        };
        button.Ghost();
        button.Content = Loc[key];
        _languageBindings.Add(() => button.Content = Loc[key]);
        return button;
    }

    /// Переключает активную вкладку: активная — Primary, остальные — Ghost.
    private static void SetPrimary(Button button, bool active)
    {
        if (active)
        {
            if (button.Classes.Contains("ghost")) button.Classes.Remove("ghost");
            if (!button.Classes.Contains("primary")) button.Classes.Add("primary");
        }
        else
        {
            if (button.Classes.Contains("primary")) button.Classes.Remove("primary");
            if (!button.Classes.Contains("ghost")) button.Classes.Add("ghost");
        }
    }

    private SiaThemeCard Card(params Control[] children)
    {
        var card = new SiaThemeCard
        {
            Padding = new Thickness(18, 14, 18, 14),
            Child = Column(10, children)
        };
        card.Classes.Add("card");
        return card;
    }

    private static StackPanel Column(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static ScrollViewer Page(params Control[] children)
    {
        var panel = Column(14, children);
        panel.Margin = new Thickness(2, 2, 8, 12);
        return new ScrollViewer
        {
            Content = panel,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    private Control Field(string labelKey, Control field)
    {
        var group = Column(6, Text(labelKey, 15, bold: true), field);
        return group;
    }

    private static Slider MakeSlider(double minimum, double maximum, double tick, double value)
    {
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            TickFrequency = tick,
            IsSnapToTickEnabled = true,
            Value = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.Classes.Add("aged");
        return slider;
    }

    private static TextBlock ValueText() => new TextBlock
    {
        FontSize = 14,
        FontWeight = FontWeight.Bold,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
        TextAlignment = TextAlignment.Right,
        MinWidth = 76
    }.Body();

    private static Control WithValue(Control field, TextBlock value)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(field, 0);
        Grid.SetColumn(value, 1);
        value.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(field);
        row.Children.Add(value);
        return row;
    }

    private readonly List<(TextBlock Field, string Value)> _privatePaths = new();

    private void RefreshPrivatePaths()
    {
        foreach (var item in _privatePaths)
            item.Field.Text = TileSettings.Mask ? "***" : item.Value;
    }

    private Control PathValue(string key, string path)
    {
        var row = KeyValue(key, path, out var field);
        _privatePaths.Add((field, path));
        field.Text = TileSettings.Mask ? "***" : path;
        return row;
    }

    private Control KeyValue(string key, string value) => KeyValue(key, value, out _);

    private Control KeyValue(string key, string value, out TextBlock valueText)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 1, 0, 1)
        };
        var label = Text(key, 14, bold: true);
        label.Margin = new Thickness(0, 0, 12, 0);
        label.VerticalAlignment = VerticalAlignment.Top;

        var text = new TextBlock
        {
            Text = value,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Top
        }.Body();
        valueText = text;

        Grid.SetColumn(label, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(label);
        row.Children.Add(text);
        return row;
    }

    /// Образец плитки: все цвета — из Fl-токенов активной темы.
    private static Border BuildPreview(int width)
    {
        var stack = new StackPanel { Spacing = 8 };

        var dot = new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        dot.Themed(Avalonia.Controls.Shapes.Shape.FillProperty, "FlGreenBrush");
        stack.Children.Add(new Grid { Height = 22, Children = { dot } });

        if (TileSettings.ShowFolderName)
        {
            // Та же логика, что и на карточках главного экрана: имя папки над именем ПК,
            // приглушённым токеном темы; при выключенной опции строка не занимает места.
            stack.Children.Add(new TextBlock
            {
                Text = Localizer.Instance["settings.tile_window.tiles.preview_folder"],
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, -4)
            }.Muted());
        }

        stack.Children.Add(Band(
            Localizer.Instance["settings.tile_window.tiles.preview_name"],
            "FlAccentSoftBrush",
            "FlTextBrush",
            16,
            true));

        stack.Children.Add(Band(
            TileSettings.Mask ? Masking.Ip("192.168.1.10") : "192.168.1.10",
            "FlGreenSoftBrush",
            "FlGreenBrush",
            14,
            false,
            TileSettings.Mask ? 0 : TileSettings.IpBlur));

        if (TileSettings.ShowPort)
        {
            var port = new BlurText
            {
                Text = TileSettings.Mask ? Masking.Port(48803) : "48803",
                BlurRadius = TileSettings.Mask ? 0 : TileSettings.PortBlur,
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            port.Themed(TextBlock.ForegroundProperty, "FlAccentBrush");
            stack.Children.Add(port);
        }

        var preview = new Border
        {
            Width = width,
            Margin = new Thickness(TileSettings.Spacing),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12),
            Child = stack
        };
        preview.Themed(Border.BackgroundProperty, "FlPanelBrush");
        preview.Themed(Border.BorderBrushProperty, "FlAccentBrush");
        preview.Themed(Border.BorderThicknessProperty, "FlCardThickness");
        preview.Themed(Border.CornerRadiusProperty, "FlCardRadius");
        return preview;
    }

    private static Control Band(string text, string backgroundKey, string foregroundKey,
        double fontSize, bool bold, double blur = 0)
    {
        var label = new BlurText
        {
            Text = text,
            BlurRadius = blur,
            FontSize = fontSize,
            FontWeight = bold ? FontWeight.Bold : FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        label.Themed(TextBlock.ForegroundProperty, foregroundKey);

        var band = new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            Child = label
        };
        band.Themed(Border.BackgroundProperty, backgroundKey);
        band.Themed(Border.CornerRadiusProperty, "FlButtonRadius");
        return band;
    }
}

/// Общие настройки плиток: живут рядом с программой.
public static class TileSettings
{
    private static bool _legacyShowInstanceIds = true;
    public static int Width { get; set; } = 240;
    public static bool ShowPort { get; set; } = true;
    public static bool ShowButtons { get; set; } = true;



    /// Отступ между плитками (половина визуального зазора: карточки стоят с двух сторон).
    public static int Spacing { get; set; } = 7;

    /// Показывать на плитке название папки, в которой эта плитка лежит.
    /// В общем списке («Все компьютеры») рядом стоят машины из разных папок,
    /// и без подписи не видно, откуда какая.
    public static bool ShowFolderName { get; set; }

    /// Размытие IP на плитке (0 — чётко).
    public static int IpBlur { get; set; }

    /// Размытие порта на плитке.
    public static int PortBlur { get; set; }

    /// Размытие внешнего и локального IP в шапке.
    public static int HeaderIpBlur { get; set; }

    /// Как часто проверять связь с ПК (секунды).
    /// Маска вместо размытия: вместо адресов показываются заглушки.
    /// SiaGlobe.UI.Standard, ICON-004-1: состояние по умолчанию — данные скрыты.
    public static bool Mask { get; set; } = true;

    /// Показывать полосу с номерами клиента и сервера под шапкой.
    /// Канонический источник — SiaUiRuntime.State.Options["showInstanceIds"];
    /// без runtime используется значение legacy config.json.tiles для миграции/DI.
    public static bool ShowInstanceIds
    {
        get
        {
            var runtime = SiaUiBootstrap.Current;
            if (runtime is not null)
            {
                try
                {
                    var value = runtime.GetOptionValue("showInstanceIds");
                    if (value is JsonValue boolValue && boolValue.TryGetValue<bool>(out bool result)) return result;
                }
                catch { }
            }
            return _legacyShowInstanceIds;
        }
        set
        {
            _legacyShowInstanceIds = value;
            var runtime = SiaUiBootstrap.Current;
            if (runtime is null) return;
            try
            {
                runtime.SetOptionValue("showInstanceIds", JsonValue.Create(value));
            }
            catch (Exception error)
            {
                Program.Log("опция showInstanceIds: " + error.Message);
            }
        }
    }

    public static int PingSeconds { get; set; } = 30;

    /// Плитки нужно перерисовать.
    public static Action? Changed { get; set; }

    /// Изменилась частота проверки связи — форму перезапустить по таймеру.
    public static Action<int>? PingChanged { get; set; }

    /// Прочитать настройки плиток из config.json при запуске.
    public static void Load()
    {
        var tiles = ClientConfig.GetTiles();
        Width = tiles.Width;
        Spacing = tiles.Spacing;
        ShowPort = tiles.ShowPort;
        ShowButtons = tiles.ShowButtons;
        IpBlur = tiles.IpBlur;
        PortBlur = tiles.PortBlur;
        HeaderIpBlur = tiles.HeaderIpBlur;
        Mask = tiles.Mask;
        _legacyShowInstanceIds = tiles.ShowInstanceIds;
    }

    /// Запомнить настройки плиток: они переживают перезапуск.
    public static void Save()
        => ClientConfig.SetTiles(Width, Spacing, ShowPort, ShowButtons, IpBlur, PortBlur, HeaderIpBlur, Mask, ShowInstanceIds);
}
