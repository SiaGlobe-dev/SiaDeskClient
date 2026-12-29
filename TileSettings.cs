/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// «Настройка клиента» на прикладном механизме SiaGlobe.UI.Kit: широкие карточки SiaThemeCard,
/// заголовки .cardTitle, единый BaseFontSize/Zoom и пропорции SiaSettingsWindow. Слева нет меню
/// разделов, сверху нет отдельной информационной плашки: вместо вкладок — один общий свиток секций
/// «Клиент», «Плитки», «Связь». Значения по-прежнему применяются сразу, без кнопки «Готово».
public sealed class TileSettingsWindow : SiaSectionsSettingsWindow
{
    public Localizer Loc => Localizer.Instance;

    private readonly ContentControl _previewHost = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        HorizontalContentAlignment = HorizontalAlignment.Left
    };
    private readonly ToggleSwitch _showPort = null!;
    private readonly ToggleSwitch _showButtons = null!;
    private readonly ToggleSwitch _showFolderName = null!;
    private readonly string _book = "";
    private readonly TextBlock? _bookHint;
    private readonly TextBlock? _bookState;
    private readonly List<(TextBlock Field, string Value)> _privatePaths = new();

    public TileSettingsWindow()
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        (Program.Services?.GetService(typeof(Services.IUsageBeacon)) as Services.IUsageBeacon)?.SettingsOpened();
        _book = ClientConfig.BookNumber.Length > 0 ? ClientConfig.BookNumber : ClientConfig.EnsureBookNumber();
        _previewHost.Content = BuildPreview(TileSettings.Width);

        _bookHint = MutedBlock();
        _bookState = MutedBlock();
        var bookFooter = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
        bookFooter.Children.Add(_bookHint);
        bookFooter.Children.Add(_bookState);

        var main = Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel;
        var sections = new List<SiaSettingsSection>
        {
            new()
            {
                Id = "client-book", GroupId = "client",
                TitleKey = "settings.tile_window.book.heading",
                NoteKey = "settings.tile_window.book.note",
                Options = new[]
                {
                    SiaOptionRow.Text(
                        "book-number", "settings.tile_window.book.heading",
                        () => TileSettings.Mask ? Masking.BookId(_book) : _book, null,
                        isReadOnly: true, maxLength: 128, monospace: true, stretch: true, showLabel: false),
                },
                FooterFactory = () => bookFooter,
            },
            new()
            {
                Id = "client-build", GroupId = "client",
                TitleKey = "settings.tile_window.build.heading",
                NoteKey = "settings.tile_window.build.note",
                FooterFactory = BuildInfoFooter,
            },
            new()
            {
                Id = "tile-preview", GroupId = "tiles",
                TitleKey = "settings.tile_window.tiles.preview_heading",
                NoteKey = "settings.tile_window.tiles.preview_note",
                PreviewFactory = () => _previewHost,
            },
            new()
            {
                Id = "tile-appearance", GroupId = "tiles",
                TitleKey = "settings.tile_window.tiles.appearance_heading",
                NoteKey = "settings.tile_window.tiles.appearance_note",
                Options = new[]
                {
                    SiaOptionRow.Slider(
                        "tile-width", "settings.tile_window.tiles.width",
                        () => TileSettings.Width,
                        value =>
                        {
                            TileSettings.Width = (int)Math.Round(value);
                            TileSettings.Save();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        170, 360, 10,
                        formatValue: () => Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.Width)),
                    SiaOptionRow.Slider(
                        "tile-spacing", "settings.tile_window.tiles.spacing",
                        () => TileSettings.Spacing,
                        value =>
                        {
                            TileSettings.Spacing = (int)Math.Round(value);
                            TileSettings.Save();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        2, 24, 1,
                        formatValue: () => Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.Spacing)),
                },
            },
            new()
            {
                Id = "tile-content", GroupId = "tiles",
                TitleKey = "settings.tile_window.tiles.content_heading",
                Options = new[]
                {
                    SiaOptionRow.Toggle(
                        "show-port", "settings.tile_window.tiles.show_port",
                        () => TileSettings.ShowPort,
                        on =>
                        {
                            TileSettings.ShowPort = on;
                            TileSettings.Save();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        onTextKey: "switch.on", offTextKey: "switch.off"),
                    SiaOptionRow.Toggle(
                        "show-buttons", "settings.tile_window.tiles.show_buttons",
                        () => TileSettings.ShowButtons,
                        on =>
                        {
                            TileSettings.ShowButtons = on;
                            TileSettings.Save();
                            TileSettings.Changed?.Invoke();
                        },
                        onTextKey: "switch.on", offTextKey: "switch.off"),
                    SiaOptionRow.Toggle(
                        "folder-on-tile", "settings.tile_window.tiles.show_folder",
                        () => main?.ShowFolderName ?? TileSettings.ShowFolderName,
                        on =>
                        {
                            // Каноническое значение — MainViewModel.ShowFolderName в книге подключений;
                            // TileSettings.ShowFolderName остаётся его зеркалом для плиток.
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
                        },
                        tooltipKey: "settings.tile_window.tiles.show_folder_tip",
                        onTextKey: "switch.on", offTextKey: "switch.off"),
                },
            },
            new()
            {
                Id = "tile-privacy", GroupId = "tiles",
                TitleKey = "settings.tile_window.tiles.privacy_heading",
                Options = new[]
                {
                    SiaOptionRow.Toggle(
                        "mask", "settings.show_sensitive",
                        () => !TileSettings.Mask,
                        shown =>
                        {
                            TileSettings.Mask = !shown;
                            TileSettings.Save();
                            ClientPrivacy.SyncOptionFromMask(Runtime);
                            RefreshBookChrome();
                            RefreshPrivatePaths();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        descriptionFactory: () => Loc.Format(
                            "settings.tile_window.tiles.blur_note",
                            Masking.BookId("1700000000-0a1b2c3d-1234-5678-9abc-def012345678")),
                        onTextKey: "switch.on", offTextKey: "switch.off"),
                    SiaOptionRow.Slider(
                        "blur-ip", "settings.tile_window.tiles.blur_ip",
                        () => TileSettings.IpBlur,
                        value =>
                        {
                            TileSettings.IpBlur = (int)Math.Round(value);
                            TileSettings.Save();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        0, 12, 1,
                        formatValue: () => Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.IpBlur),
                        isEnabledProvider: () => !TileSettings.Mask),
                    SiaOptionRow.Slider(
                        "blur-port", "settings.tile_window.tiles.blur_port",
                        () => TileSettings.PortBlur,
                        value =>
                        {
                            TileSettings.PortBlur = (int)Math.Round(value);
                            TileSettings.Save();
                            RefreshPreview();
                            TileSettings.Changed?.Invoke();
                        },
                        0, 12, 1,
                        formatValue: () => Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.PortBlur),
                        isEnabledProvider: () => !TileSettings.Mask),
                    SiaOptionRow.Slider(
                        "blur-header", "settings.tile_window.tiles.blur_header",
                        () => TileSettings.HeaderIpBlur,
                        value =>
                        {
                            TileSettings.HeaderIpBlur = (int)Math.Round(value);
                            TileSettings.Save();
                            TileSettings.Changed?.Invoke();
                        },
                        0, 12, 1,
                        formatValue: () => Loc.Format("settings.tile_window.tiles.px_fmt", TileSettings.HeaderIpBlur),
                        isEnabledProvider: () => !TileSettings.Mask),
                },
            },
            new()
            {
                Id = "connection-ping", GroupId = "link",
                TitleKey = "settings.tile_window.link.heading",
                NoteKey = "settings.tile_window.link.note",
                Options = new[]
                {
                    SiaOptionRow.Slider(
                        "ping-seconds", "settings.tile_window.link.interval",
                        () => TileSettings.PingSeconds,
                        value =>
                        {
                            TileSettings.PingSeconds = (int)Math.Round(value);
                            TileSettings.PingChanged?.Invoke(TileSettings.PingSeconds);
                        },
                        5, 300, 5,
                        formatValue: () => Loc.Format("settings.tile_window.link.seconds_fmt", TileSettings.PingSeconds),
                        descriptionKey: "settings.tile_window.link.note2"),
                },
            },
        };

        InitializeSections("settings.tile_window.title", "settings.tile_window.subtitle", sections);
        _showPort = FindRowInput<ToggleSwitch>("show-port")
            ?? throw new InvalidOperationException("SiaSectionsSettingsWindow: строка show-port не создана");
        _showButtons = FindRowInput<ToggleSwitch>("show-buttons")
            ?? throw new InvalidOperationException("SiaSectionsSettingsWindow: строка show-buttons не создана");
        _showFolderName = FindRowInput<ToggleSwitch>("folder-on-tile")
            ?? throw new InvalidOperationException("SiaSectionsSettingsWindow: строка folder-on-tile не создана");
        RefreshBookChrome();
        RefreshPrivatePaths();
        RefreshPreview();
    }

    /// Язык/тема/опции пришли из runtime: строки ядра уже обновлены, синхронизируем
    /// положительный showSensitive с доменной маской и живой предпросмотр.
    protected override void OnRuntimeChanged()
    {
        base.OnRuntimeChanged();
        ClientPrivacy.SyncMaskFromRuntime(Runtime);
        if (_bookHint is null || _bookState is null) return;
        RefreshBookChrome();
        RefreshPrivatePaths();
        RefreshPreview();
    }

    // Живая диагностика без мышки: штатный ToggleSwitch.sia и общий свиток карточек.
    public void SetShowFolderNameForTest(bool on) => _showFolderName.IsChecked = on;

    public void SetScrollForTest(double y) => ScrollToForTest(y);

    public string TileSettingsStateJson()
    {
        var main = Program.Services?.GetService(typeof(MainViewModel)) as MainViewModel;
        var devices = main?.Tiles.OfType<DeviceItemViewModel>().ToList() ?? new List<DeviceItemViewModel>();
        var preview = _previewHost.Content as Border;
        bool previewFolder = preview?.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => string.Equals(block.Text, Loc["settings.tile_window.tiles.preview_folder"], StringComparison.Ordinal)) == true;
        bool previewPort = preview?.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible
                && (string.Equals(block.Text, "48803", StringComparison.Ordinal)
                    || string.Equals(block.Text, Masking.Port(48803), StringComparison.Ordinal))) == true;
        var contentToggles = new[] { _showPort, _showButtons, _showFolderName };
        var labels = contentToggles.Select(t => t.Content?.ToString() ?? "").ToList();
        var headingBlocks = ThemeCards
            .Select(card => card.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(block => block.IsEffectivelyVisible && block.Classes.Contains("cardTitle")))
            .Where(block => block is not null)
            .Select(block => block!)
            .ToList();
        var visibleTexts = this.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).ToList();
        bool introBanner = visibleTexts.Any(block =>
            string.Equals(block.Text, Loc["settings.tile_window.heading"], StringComparison.Ordinal)
            || string.Equals(block.Text, Loc["settings.tile_window.lead"], StringComparison.Ordinal));
        bool donePresent = this.GetVisualDescendants().OfType<Button>()
            .Any(button => string.Equals(button.Content?.ToString(), Loc["settings.tile_window.done"], StringComparison.Ordinal)
                        || string.Equals(button.Content?.ToString(), "Готово", StringComparison.Ordinal));
        var scroll = SettingsScrollViewer;
        var rowState = OptionRows.Select(row =>
        {
            var control = FindRowControl(row.Id);
            string value = control switch
            {
                Slider slider => slider.Value.ToString("0.##", CultureInfo.InvariantCulture),
                ToggleSwitch toggle => toggle.IsChecked == true ? "on" : "off",
                CheckBox check => check.IsChecked == true ? "on" : "off",
                TextBox text => text.IsReadOnly ? "readonly" : text.Text ?? "",
                _ => "",
            };
            return new
            {
                id = row.Id,
                kind = row.Kind.ToString(),
                value,
                enabled = control?.IsEnabled ?? false,
                value_text = FindRowValueText(row.Id) ?? "",
            };
        }).ToList();
        return JsonSerializer.Serialize(new
        {
            ok = true,
            layout = "single-scroll-sections",
            surface = "SiaSectionsSettingsWindow",
            language = Localizer.Instance.Language,
            tabs_present = false,
            sidebar_present = false,
            intro_banner_present = introBanner,
            theme_cards = ThemeCards.Count,
            card_titles = headingBlocks.Select(block => block.Text ?? "").ToList(),
            all_headings_are_card_title = headingBlocks.Count == ThemeCards.Count && headingBlocks.All(block => block.Classes.Contains("cardTitle")),
            option_rows = OptionRows.Select(row => new { id = row.Id, kind = row.Kind.ToString() }).ToList(),
            section_groups = Sections.Select(section => section.GroupId).Distinct().ToList(),
            settings = new
            {
                width = TileSettings.Width,
                spacing = TileSettings.Spacing,
                show_port = TileSettings.ShowPort,
                show_buttons = TileSettings.ShowButtons,
                folder = main?.ShowFolderName ?? TileSettings.ShowFolderName,
                mask = TileSettings.Mask,
                show_sensitive = !TileSettings.Mask,
                ip_blur = TileSettings.IpBlur,
                port_blur = TileSettings.PortBlur,
                header_blur = TileSettings.HeaderIpBlur,
                ping_seconds = TileSettings.PingSeconds,
            },
            rows = rowState,
            show_folder_name = main?.ShowFolderName ?? TileSettings.ShowFolderName,
            tile_settings_mirror = TileSettings.ShowFolderName,
            toggle_on = _showFolderName.IsChecked == true,
            toggle_is_sia = _showFolderName.Classes.Contains("sia"),
            toggle_label = _showFolderName.Content?.ToString() ?? "",
            on_label = _showFolderName.OnContent?.ToString() ?? "",
            off_label = _showFolderName.OffContent?.ToString() ?? "",
            content_card_toggles = labels,
            content_card_toggle_styles = contentToggles.Select(t => t.Classes.Contains("sia")).ToList(),
            scroll_y = scroll?.Offset.Y ?? 0,
            scroll_max = scroll is null ? 0 : Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height),
            preview_width = preview?.Width ?? 0,
            preview_has_folder = previewFolder,
            preview_has_port = previewPort,
            done_button_present = donePresent,
            main_tiles = devices.Count,
            main_tiles_with_folder = devices.Count(device => device.ShowFolderBand),
            main_show_folder_name = main?.ShowFolderName ?? false,
        });
    }

    /// Обновить образец плитки после смены размера, маски, размытия, языка или папки.
    private void RefreshPreview() => _previewHost.Content = BuildPreview(TileSettings.Width);

    private void RefreshBookChrome()
    {
        if (_bookHint is null || _bookState is null) return;
        bool masked = TileSettings.Mask;
        string maskedBook = Masking.BookId(_book);
        _bookHint.Text = Loc[masked ? "settings.tile_window.book.mask_hint" : "settings.tile_window.book.copy_hint"];
        _bookState.Text = masked
            ? Loc.Format("settings.tile_window.book.mask_state", maskedBook)
            : Loc["settings.tile_window.book.visible_state"];
    }

    private Control BuildInfoFooter()
    {
        var footer = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        footer.Children.Add(KeyValue("settings.tile_window.build.version", AppInfo.Version));
        footer.Children.Add(KeyValue("settings.tile_window.build.mode", AppInfo.Build));
        footer.Children.Add(PathValue("settings.tile_window.build.folder", AppContext.BaseDirectory));
        footer.Children.Add(PathValue("settings.tile_window.build.snapshots", System.IO.Path.Combine(AppContext.BaseDirectory, "snapshots")));
        return footer;
    }

    private void RefreshPrivatePaths()
    {
        foreach (var item in _privatePaths)
            item.Field.Text = TileSettings.Mask ? "***" : item.Value;
    }

    private TextBlock MutedBlock()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Fonts.Add(text, 16);
        return text.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
    }

    private TextBlock StaticText(string key, double designPx, FontWeight weight)
    {
        var text = new TextBlock { Text = Loc[key], FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        Fonts.Add(text, designPx);
        RegisterLanguageText(text, key);
        return text.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
    }

    private Control KeyValue(string key, string value) => KeyValue(key, value, out _);

    private Control KeyValue(string key, string value, out TextBlock valueText)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 1, 0, 1)
        };
        var label = StaticText(key, 18, FontWeight.SemiBold);
        label.Margin = new Thickness(0, 0, 12, 0);
        label.VerticalAlignment = VerticalAlignment.Top;
        var text = new TextBlock
        {
            Text = value,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top
        };
        Fonts.Add(text, 18);
        text.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        valueText = text;
        Grid.SetColumn(label, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(label);
        row.Children.Add(text);
        return row;
    }

    private Control PathValue(string key, string path)
    {
        var row = KeyValue(key, path, out var field);
        _privatePaths.Add((field, path));
        field.Text = TileSettings.Mask ? "***" : path;
        return row;
    }

    /// Язык/тема/шрифт пришли из runtime: сначала обновляются декларативные строки ядра,
    /// затем — прикладные динамические подсказки, приватные пути и живой предпросмотр.
    protected override void RefreshLocalization()
    {
        base.RefreshLocalization();
        if (_bookHint is null || _bookState is null) return;
        RefreshBookChrome();
        RefreshPrivatePaths();
        RefreshPreview();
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
