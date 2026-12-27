/* MIT License · Copyright (c) 2026 Elena Me, SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// Настройки потока удалённого стола: FPS и качество/цветность.
/// Живут в config.json в блоке "stream"; читаются при запуске и при подключении.
public static class StreamSettings
{
    public static int Fps { get; set; } = 15;
    public static int Quality { get; set; } = 88;

    /// Настройки поменяли — активная сессия должна переподключиться.
    public static Action? Changed { get; set; }

    public static void Load()
    {
        var stream = ClientConfig.GetStream();
        Fps = stream.Fps;
        Quality = stream.Quality;
    }

    public static void Save() => ClientConfig.SetStream(Fps, Quality);

    /// Цветность по качеству — та же сетка, что у сервера: 85+ → 4:4:4, 65+ → 4:2:2, иначе 4:2:0.
    public static string ChromaLabel(int quality) =>
        quality >= 85 ? "4:4:4" : quality >= 65 ? "4:2:2" : "4:2:0";
}

/// «Дополнительные настройки» — стандартная форма SiaBlank с разделами «Поток» и «Квадраты».
/// Поток (FPS, качество/цветность), готовые пресеты и сетка умных квадратов.
/// Всё применяется сразу, без кнопки «Применить».
public sealed class StreamSettingsWindow : SiaFrameWindow
{
    public Localizer Loc => Localizer.Instance;

    private readonly TextBlock _fpsValue;
    private readonly TextBlock _qualityValue;
    private readonly TextBlock _chromaValue;
    private readonly List<Action> _languageBindings = new();
    private readonly Dictionary<string, TextBlock> _texts = new();
    private Action<int>? _selectTab;
    private ScrollViewer? _squaresPage;
    private NumericUpDown _gridCols = null!;
    private NumericUpDown _gridRows = null!;
    private NumericUpDown _gridTol = null!;
    private Grid _squaresFieldsGrid = null!;
    private bool _closed;
    private bool _bulkUpdate;

    public StreamSettingsWindow()
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        Width = 940; Height = 760; MinWidth = 760; MinHeight = 600;
        SetHeaderKeys("settings.stream_window.title", "settings.stream_window.subtitle");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _fpsValue = ValueText();
        _qualityValue = ValueText();
        _chromaValue = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        }.Accent();

        void UpdateFpsValue()
            => _fpsValue.Text = Loc.Format("settings.stream_window.flow.fps_fmt", StreamSettings.Fps);

        void UpdateQualityValue()
        {
            _qualityValue.Text = Loc.Format("settings.stream_window.flow.percent_fmt", StreamSettings.Quality);
            _chromaValue.Text = Loc.Format(
                "settings.stream_window.flow.chroma_fmt",
                StreamSettings.ChromaLabel(StreamSettings.Quality));
        }

        UpdateFpsValue();
        UpdateQualityValue();
        _languageBindings.Add(UpdateFpsValue);
        _languageBindings.Add(UpdateQualityValue);

        // ---------------- FPS ----------------
        var fps = MakeSlider(5, 30, 1, StreamSettings.Fps);
        fps.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _bulkUpdate) return;
            StreamSettings.Fps = (int)fps.Value;
            UpdateFpsValue();
            StreamSettings.Save();
            StreamSettings.Changed?.Invoke();
        };

        // ---------------- качество / цветность ----------------
        var quality = MakeSlider(30, 100, 5, StreamSettings.Quality);
        quality.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _bulkUpdate) return;
            StreamSettings.Quality = (int)quality.Value;
            UpdateQualityValue();
            StreamSettings.Save();
            StreamSettings.Changed?.Invoke();
        };

        void ApplyPreset(int newFps, int newQuality)
        {
            var changed = StreamSettings.Fps != newFps || StreamSettings.Quality != newQuality;
            _bulkUpdate = true;
            try
            {
                fps.Value = newFps;
                quality.Value = newQuality;
            }
            finally
            {
                _bulkUpdate = false;
            }
            if (!changed) return;

            StreamSettings.Fps = newFps;
            StreamSettings.Quality = newQuality;
            UpdateFpsValue();
            UpdateQualityValue();
            StreamSettings.Save();
            StreamSettings.Changed?.Invoke();
        }

        // ---------------- сетка квадратов ----------------
        var squares = ClientConfig.GetSquares();
        var cols = Num(1, 64, squares.Cols);
        var rows = Num(1, 64, squares.Rows);
        var tol = Num(1, 64, squares.Tol);
        _gridCols = cols;
        _gridRows = rows;
        _gridTol = tol;
        var map = new ToggleSwitch
        {
            Content = Text("settings.stream_window.squares.map", 15),
            IsChecked = squares.Map,
            VerticalAlignment = VerticalAlignment.Center
        };
        map.Classes.Add("sia");
        map.OnContent = Loc["switch.on"];
        map.OffContent = Loc["switch.off"];
        _languageBindings.Add(() =>
        {
            map.OnContent = Loc["switch.on"];
            map.OffContent = Loc["switch.off"];
        });

        void ApplySquares()
        {
            if (_bulkUpdate) return;
            ClientConfig.SetSquares((int)cols.Value, (int)rows.Value, (int)tol.Value, map.IsChecked == true);
            StreamSettings.Changed?.Invoke();
        }

        void ApplyGridPreset(int newCols, int newRows)
        {
            _bulkUpdate = true;
            try
            {
                cols.Value = newCols;
                rows.Value = newRows;
                tol.Value = 8;
                map.IsChecked = false;
            }
            finally
            {
                _bulkUpdate = false;
            }
            ClientConfig.SetSquares(newCols, newRows, 8, false);
            StreamSettings.Changed?.Invoke();
        }

        cols.ValueChanged += (_, _) => ApplySquares();
        rows.ValueChanged += (_, _) => ApplySquares();
        tol.ValueChanged += (_, _) => ApplySquares();
        map.IsCheckedChanged += (_, _) => ApplySquares();

        // ---------------- «Поток» ----------------
        var flowPage = Page(
            Card(
                Text("settings.stream_window.flow.heading", 16, bold: true),
                Text("settings.stream_window.flow.note", 14, muted: true),
                Field("settings.stream_window.flow.fps", WithValue(fps, _fpsValue)),
                Field("settings.stream_window.flow.quality", WithValue(quality, _qualityValue)),
                _chromaValue,
                Text("settings.stream_window.flow.chroma_note", 14, muted: true)),
            Card(
                Text("settings.stream_window.presets.heading", 16, bold: true),
                Text("settings.stream_window.presets.note", 14, muted: true),
                TwoColumnButtons(
                    PresetButton(
                        "settings.stream_window.presets.remote.name",
                        "settings.stream_window.presets.remote.hint",
                        () => ApplyPreset(15, 75)),
                    PresetButton(
                        "settings.stream_window.presets.video.name",
                        "settings.stream_window.presets.video.hint",
                        () => ApplyPreset(20, 75)),
                    PresetButton(
                        "settings.stream_window.presets.economy.name",
                        "settings.stream_window.presets.economy.hint",
                        () => ApplyPreset(10, 50)),
                    PresetButton(
                        "settings.stream_window.presets.best.name",
                        "settings.stream_window.presets.best.hint",
                        () => ApplyPreset(30, 90)))));

        // ---------------- «Квадраты» ----------------
        var squaresPage = Page(
            Card(
                Text("settings.stream_window.squares.heading", 16, bold: true),
                Text("settings.stream_window.squares.note", 14, muted: true),
                _squaresFieldsGrid = ThreeColumnFields(
                    ("settings.stream_window.squares.cols", cols),
                    ("settings.stream_window.squares.rows", rows),
                    ("settings.stream_window.squares.tolerance", tol)),
                map,
                Text("settings.stream_window.squares.note2", 14, muted: true)),
            Card(
                Text("settings.stream_window.grid_presets.heading", 16, bold: true),
                Text("settings.stream_window.grid_presets.note", 14, muted: true),
                ThreeColumnButtons(
                    PresetButton(
                        "settings.stream_window.grid_presets.fine.name",
                        "settings.stream_window.grid_presets.fine.hint",
                        () => ApplyGridPreset(12, 8)),
                    PresetButton(
                        "settings.stream_window.grid_presets.middle.name",
                        "settings.stream_window.grid_presets.middle.hint",
                        () => ApplyGridPreset(24, 16)),
                    PresetButton(
                        "settings.stream_window.grid_presets.coarse.name",
                        "settings.stream_window.grid_presets.coarse.hint",
                        () => ApplyGridPreset(48, 32)))));

        // ---------------- Общий каркас SiaBlank ----------------
        var pages = new Control[] { flowPage, squaresPage };
        _squaresPage = squaresPage;
        var navButtons = new[]
        {
            NavButton("settings.stream_window.nav.stream"),
            NavButton("settings.stream_window.nav.squares")
        };

        void SelectTab(int index)
        {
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

        var tabBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0)
        };
        foreach (var navButton in navButtons) tabBar.Children.Add(navButton);

        var pageHost = new Grid();
        foreach (var page in pages) pageHost.Children.Add(page);
        SelectTab(0);

        var done = TextButton("settings.stream_window.done", true);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        done.MinWidth = 110;
        done.Margin = new Thickness(16, 0, 0, 0);
        done.Click += (_, _) => Close();

        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var intro = Column(4,
            Text("settings.stream_window.heading", 16, bold: true).Accent(),
            Text("settings.stream_window.lead", 14, muted: true));
        intro.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(intro, 0);
        Grid.SetColumn(done, 1);
        done.VerticalAlignment = VerticalAlignment.Center;
        topBar.Children.Add(intro);
        topBar.Children.Add(done);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Margin = new Thickness(24, 18, 24, 16)
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(tabBar, 1);
        Grid.SetRow(pageHost, 2);
        root.Children.Add(topBar);
        root.Children.Add(tabBar);
        root.Children.Add(pageHost);
        Body = root;

        Closed += (_, _) =>
        {
            _closed = true;
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
        };
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
    }

    /// Язык меняется на месте: значения ползунков, счётчиков и флажков не сбрасываются.
    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            foreach (var apply in _languageBindings) apply();
        });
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
        _texts[key] = text;
        _languageBindings.Add(() => text.Text = Loc[key]);
        return text;
    }

    // Локальная диагностика окна «Квадраты»: фактические отображаемые TextBlocks
    // после смены языка и прокрутки, без подмены строк в обход словарей.
    public void SelectSquaresForTest() => _selectTab?.Invoke(1);

    public void ScrollSquaresForTest(double y)
    {
        if (_squaresPage is null) return;
        var max = Math.Max(0, _squaresPage.Extent.Height - _squaresPage.Viewport.Height);
        _squaresPage.Offset = new Vector(0, Math.Clamp(y, 0, max));
    }

    public string GridPresetsStateJson()
    {
        var keys = new[]
        {
            "settings.stream_window.grid_presets.heading",
            "settings.stream_window.grid_presets.note",
            "settings.stream_window.grid_presets.fine.name",
            "settings.stream_window.grid_presets.fine.hint",
            "settings.stream_window.grid_presets.middle.name",
            "settings.stream_window.grid_presets.middle.hint",
            "settings.stream_window.grid_presets.coarse.name",
            "settings.stream_window.grid_presets.coarse.hint"
        };
        var texts = new JsonObject();
        foreach (var key in keys)
        {
            if (!_texts.TryGetValue(key, out var block)) continue;
            texts[key] = new JsonObject
            {
                ["text"] = block.Text ?? "",
                ["font_size"] = block.FontSize,
                ["width"] = Math.Round(block.Bounds.Width, 2),
                ["height"] = Math.Round(block.Bounds.Height, 2)
            };
        }
        var fields = new JsonObject();
        foreach (var (key, input) in new (string Key, NumericUpDown Input)[]
                 {
                     ("settings.stream_window.squares.cols", _gridCols),
                     ("settings.stream_window.squares.rows", _gridRows),
                     ("settings.stream_window.squares.tolerance", _gridTol)
                 })
        {
            _texts.TryGetValue(key, out var label);
            var pos = input.TranslatePoint(new Point(0, 0), _squaresFieldsGrid);
            fields[key] = new JsonObject
            {
                ["label"] = label?.Text ?? "",
                ["label_width"] = Math.Round(label?.Bounds.Width ?? 0, 2),
                ["label_height"] = Math.Round(label?.Bounds.Height ?? 0, 2),
                ["label_font_size"] = label?.FontSize ?? 0,
                ["input_x"] = Math.Round(pos?.X ?? -1, 2),
                ["input_y"] = Math.Round(pos?.Y ?? -1, 2),
                ["input_width"] = Math.Round(input.Bounds.Width, 2),
                ["input_height"] = Math.Round(input.Bounds.Height, 2),
                ["horizontal_alignment"] = input.HorizontalAlignment.ToString(),
                ["numeric_width_set"] = double.IsFinite(input.Width),
                ["value"] = (double)(input.Value ?? 0)
            };
        }
        return new JsonObject
        {
            ["ok"] = true,
            ["language"] = Localizer.Instance.Language,
            ["window_width"] = Math.Round(Bounds.Width, 2),
            ["window_height"] = Math.Round(Bounds.Height, 2),
            ["squares_visible"] = _squaresPage?.IsVisible ?? false,
            ["scroll_offset"] = Math.Round(_squaresPage?.Offset.Y ?? 0, 2),
            ["extent_height"] = Math.Round(_squaresPage?.Extent.Height ?? 0, 2),
            ["viewport_height"] = Math.Round(_squaresPage?.Viewport.Height ?? 0, 2),
            ["fields_columns"] = 3,
            ["fields_column_spacing"] = _squaresFieldsGrid.ColumnSpacing,
            ["fields"] = fields,
            ["texts"] = texts
        }.ToJsonString();
    }

    private Button NavButton(string key)
    {
        var button = new Button
        {
            Content = Loc[key],
            Padding = new Thickness(18, 9),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold
        };
        button.Ghost();
        _languageBindings.Add(() => button.Content = Loc[key]);
        return button;
    }

    private Button TextButton(string key, bool primary)
    {
        var button = new Button
        {
            Content = Loc[key],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(18, 9),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold
        };
        if (primary) button.Primary();
        else button.Ghost();
        _languageBindings.Add(() => button.Content = Loc[key]);
        return button;
    }

    private Button PresetButton(string nameKey, string hintKey, Action apply)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12, 9),
            Content = Column(3,
                Text(nameKey, 15, bold: true),
                Text(hintKey, 14, muted: true))
        };
        button.Ghost();
        button.Click += (_, _) => apply();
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
        panel.Margin = new Thickness(2, 10, 8, 12);
        return new ScrollViewer
        {
            Content = panel,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    private Control Field(string labelKey, Control field)
        => Column(6, Text(labelKey, 15, bold: true), field);

    /// <summary>Три поля настроек в один горизонтальный ряд: равные колонки *,*,
    /// с зазором Fluent/SiaBlank 17 px; подпись сверху слева, контрол тянется на колонку.</summary>
    private Grid ThreeColumnFields(params (string LabelKey, Control Field)[] fields)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 17
        };
        for (var i = 0; i < fields.Length; i++)
        {
            var column = Field(fields[i].LabelKey, fields[i].Field);
            Grid.SetColumn(column, i);
            grid.Children.Add(column);
        }
        return grid;
    }

    private static Grid TwoColumnButtons(params Button[] buttons)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto")
        };
        for (var i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            button.Margin = new Thickness(
                i % 2 == 0 ? 0 : 6,
                i < 2 ? 0 : 6,
                i % 2 == 0 ? 6 : 0,
                0);
            Grid.SetColumn(button, i % 2);
            Grid.SetRow(button, i / 2);
            grid.Children.Add(button);
        }
        return grid;
    }

    private static Grid ThreeColumnButtons(params Button[] buttons)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        for (var i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            button.Margin = new Thickness(i == 0 ? 0 : 6, 0, i == buttons.Length - 1 ? 0 : 6, 0);
            Grid.SetColumn(button, i);
            grid.Children.Add(button);
        }
        return grid;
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

    private static NumericUpDown Num(int min, int max, int value)
    {
        var number = new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Increment = 1,
            FormatString = "0",
            Value = value,
            MinWidth = 120,
            MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 15,
            Padding = new Thickness(10, 6),
            BorderThickness = new Thickness(1.5)
        };
        number.Themed(NumericUpDown.BackgroundProperty, "FlInputBgBrush");
        number.Themed(NumericUpDown.ForegroundProperty, "FlTextBrush");
        number.Themed(NumericUpDown.BorderBrushProperty, "FlLineStrongBrush");
        number.Themed(NumericUpDown.CornerRadiusProperty, "FlButtonRadius");
        return number;
    }
}
