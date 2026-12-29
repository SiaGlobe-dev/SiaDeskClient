/* MIT License · Copyright (c) 2026 Elena Me, SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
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

/// «Дополнительные настройки» — стандартная форма SiaSectionsSettingsWindow:
/// широкие карточки «Поток», «Пресеты потока», «Умные квадраты» и «Пресеты сетки»,
/// один общий свиток, без вкладок, верхних плашек и кнопки «Готово».
/// Всё применяется сразу, без кнопки «Применить».
public sealed class StreamSettingsWindow : SiaSectionsSettingsWindow
{
    public Localizer Loc => Localizer.Instance;

    private readonly TextBlock _chromaValue;
    private readonly Dictionary<string, TextBlock> _texts = new();

    public StreamSettingsWindow()
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        _chromaValue = new TextBlock
        {
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Fonts.Add(_chromaValue, 18);
        _chromaValue.Themed(TextBlock.ForegroundProperty, "FlAccentBrush");

        var squares = ClientConfig.GetSquares();
        int cols = squares.Cols, rows = squares.Rows, tol = squares.Tol;
        bool map = squares.Map;

        void ApplySquares()
        {
            ClientConfig.SetSquares(cols, rows, tol, map);
            StreamSettings.Changed?.Invoke();
        }

        void ApplyPreset(int newFps, int newQuality)
        {
            bool changed = StreamSettings.Fps != newFps || StreamSettings.Quality != newQuality;
            StreamSettings.Fps = newFps;
            StreamSettings.Quality = newQuality;
            if (changed)
            {
                StreamSettings.Save();
                StreamSettings.Changed?.Invoke();
            }
            RefreshRows();
            UpdateChroma();
        }

        void ApplyGridPreset(int newCols, int newRows)
        {
            cols = newCols;
            rows = newRows;
            tol = 8;
            map = false;
            ApplySquares();
            RefreshRows();
        }

        var flowExtra = new StackPanel { Spacing = 8 };
        flowExtra.Children.Add(_chromaValue);
        flowExtra.Children.Add(KeyText("settings.stream_window.flow.chroma_note", 16, muted: true));

        var streamPresets = new StackPanel { Spacing = 8 };
        streamPresets.Children.Add(TwoColumnButtons(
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
                () => ApplyPreset(30, 90))));

        var gridPresetButtons = new StackPanel { Spacing = 8 };
        gridPresetButtons.Children.Add(ThreeColumnButtons(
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
                () => ApplyGridPreset(48, 32))));

        var sections = new List<SiaSettingsSection>
        {
            new()
            {
                Id = "stream-flow", GroupId = "stream",
                TitleKey = "settings.stream_window.flow.heading",
                NoteKey = "settings.stream_window.flow.note",
                Options = new[]
                {
                    SiaOptionRow.Slider(
                        "stream-fps", "settings.stream_window.flow.fps",
                        () => StreamSettings.Fps,
                        value =>
                        {
                            int next = (int)Math.Round(value);
                            if (StreamSettings.Fps == next) return;
                            StreamSettings.Fps = next;
                            StreamSettings.Save();
                            StreamSettings.Changed?.Invoke();
                        },
                        5, 30, 1,
                        formatValue: () => Loc.Format("settings.stream_window.flow.fps_fmt", StreamSettings.Fps)),
                    SiaOptionRow.Slider(
                        "stream-quality", "settings.stream_window.flow.quality",
                        () => StreamSettings.Quality,
                        value =>
                        {
                            int next = (int)Math.Round(value);
                            if (StreamSettings.Quality == next) return;
                            StreamSettings.Quality = next;
                            UpdateChroma();
                            StreamSettings.Save();
                            StreamSettings.Changed?.Invoke();
                        },
                        30, 100, 5,
                        formatValue: () => Loc.Format("settings.stream_window.flow.percent_fmt", StreamSettings.Quality)),
                },
                FooterFactory = () => flowExtra,
            },
            new()
            {
                Id = "stream-presets", GroupId = "stream",
                TitleKey = "settings.stream_window.presets.heading",
                NoteKey = "settings.stream_window.presets.note",
                FooterFactory = () => streamPresets,
            },
            new()
            {
                Id = "squares-fields", GroupId = "squares",
                TitleKey = "settings.stream_window.squares.heading",
                NoteKey = "settings.stream_window.squares.note",
                Options = new[]
                {
                    SiaOptionRow.Number(
                        "squares-cols", "settings.stream_window.squares.cols",
                        () => cols,
                        value =>
                        {
                            int next = (int)Math.Round(value);
                            if (cols == next) return;
                            cols = next;
                            ApplySquares();
                        },
                        1, 64, 1, numberFormat: "0"),
                    SiaOptionRow.Number(
                        "squares-rows", "settings.stream_window.squares.rows",
                        () => rows,
                        value =>
                        {
                            int next = (int)Math.Round(value);
                            if (rows == next) return;
                            rows = next;
                            ApplySquares();
                        },
                        1, 64, 1, numberFormat: "0"),
                    SiaOptionRow.Number(
                        "squares-tolerance", "settings.stream_window.squares.tolerance",
                        () => tol,
                        value =>
                        {
                            int next = (int)Math.Round(value);
                            if (tol == next) return;
                            tol = next;
                            ApplySquares();
                        },
                        1, 64, 1,
                        descriptionKey: "settings.stream_window.squares.note2",
                        numberFormat: "0"),
                    SiaOptionRow.Toggle(
                        "squares-map", "settings.stream_window.squares.map",
                        () => map,
                        on =>
                        {
                            if (map == on) return;
                            map = on;
                            ApplySquares();
                        },
                        onTextKey: "switch.on", offTextKey: "switch.off"),
                },
            },
            new()
            {
                Id = "squares-grid-presets", GroupId = "squares",
                TitleKey = "settings.stream_window.grid_presets.heading",
                NoteKey = "settings.stream_window.grid_presets.note",
                FooterFactory = () => gridPresetButtons,
            },
        };

        InitializeSections("settings.stream_window.title", "settings.stream_window.subtitle", sections);
        UpdateChroma();
    }

    /// Язык/тема/шрифт пришли из runtime: база обновляет карточки, строки и подписи,
    /// затем пересчитывается прикладная цветность и форматированные значения.
    protected override void RefreshLocalization()
    {
        base.RefreshLocalization();
        if (_chromaValue is null) return;
        UpdateChroma();
    }

    private void UpdateChroma()
    {
        if (_chromaValue is null) return;
        _chromaValue.Text = Loc.Format(
            "settings.stream_window.flow.chroma_fmt",
            StreamSettings.ChromaLabel(StreamSettings.Quality));
    }

    // ---------------------------------------------------------------- части формы

    private TextBlock KeyText(string key, double designPx, bool muted = false, bool bold = false)
    {
        var text = new TextBlock
        {
            Text = Loc[key],
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap
        };
        Fonts.Add(text, designPx);
        if (muted) text.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        else text.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        RegisterLanguageText(text, key);
        _texts[key] = text;
        return text;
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
                KeyText(nameKey, 18, bold: true),
                KeyText(hintKey, 16, muted: true))
        };
        button.Ghost();
        button.Click += (_, _) => apply();
        return button;
    }

    private static StackPanel Column(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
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

    // Локальная диагностика окна настроек: фактические карточки, строки и тексты
    // после смены языка и прокрутки, без подмены строк в обход словарей.

    public void SelectSquaresForTest()
    {
        if (SettingsScrollViewer is not { } scroll || scroll.Content is not Control content) return;
        if (FindRowControl("squares-cols") is not { } row) return;
        var pos = row.TranslatePoint(new Point(0, 0), content);
        if (pos is null) return;
        ScrollToForTest(Math.Max(0, pos.Value.Y - 16));
    }

    public void ScrollSquaresForTest(double y) => ScrollToForTest(y);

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

        var cards = this.GetVisualDescendants().OfType<SiaThemeCard>()
            .Where(c => c.Classes.Contains("card")).ToList();
        var cardTexts = new Dictionary<string, TextBlock>();
        for (var i = 0; i < Sections.Count && i < cards.Count; i++)
        {
            var section = Sections[i];
            if (cards[i].Child is not StackPanel stack) continue;
            var direct = stack.Children.OfType<TextBlock>().ToList();
            if (direct.Count > 0) cardTexts[section.TitleKey] = direct[0];
            if (!string.IsNullOrWhiteSpace(section.NoteKey) && direct.Count > 1)
                cardTexts[section.NoteKey!] = direct[1];
        }

        var texts = new JsonObject();
        foreach (var key in keys)
        {
            TextBlock? block = null;
            if (!cardTexts.TryGetValue(key, out block)) _texts.TryGetValue(key, out block);
            if (block is null) continue;
            texts[key] = new JsonObject
            {
                ["text"] = block.Text ?? "",
                ["font_size"] = block.FontSize,
                ["width"] = Math.Round(block.Bounds.Width, 2),
                ["height"] = Math.Round(block.Bounds.Height, 2)
            };
        }

        var scroll = SettingsScrollViewer;
        var content = scroll?.Content as Control;
        var fields = new JsonObject();
        foreach (var (key, id) in new (string Key, string Id)[]
                 {
                     ("settings.stream_window.squares.cols", "squares-cols"),
                     ("settings.stream_window.squares.rows", "squares-rows"),
                     ("settings.stream_window.squares.tolerance", "squares-tolerance")
                 })
        {
            if (FindRowControl(id) is not NumericUpDown input) continue;
            var wrapper = input.Parent as StackPanel;
            var label = wrapper?.Children.OfType<TextBlock>().FirstOrDefault();
            var pos = content is null ? null : input.TranslatePoint(new Point(0, 0), content);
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

        bool donePresent = this.GetVisualDescendants().OfType<Button>().Any(b =>
            b.Content is string s && string.Equals(s, Loc["settings.stream_window.done"], StringComparison.Ordinal));
        bool navPresent = this.GetVisualDescendants().OfType<Button>().Any(b =>
            b.Content is string s &&
            (string.Equals(s, Loc["settings.stream_window.nav.stream"], StringComparison.Ordinal) ||
             string.Equals(s, Loc["settings.stream_window.nav.squares"], StringComparison.Ordinal)));

        return new JsonObject
        {
            ["ok"] = true,
            ["language"] = Localizer.Instance.Language,
            ["base_type"] = GetType().BaseType?.Name ?? "",
            ["window_width"] = Math.Round(Bounds.Width, 2),
            ["window_height"] = Math.Round(Bounds.Height, 2),
            ["cards_count"] = cards.Count,
            ["sections_count"] = Sections.Count,
            ["option_rows_count"] = OptionRows.Count,
            ["body_scroll"] = scroll is not null,
            ["tabs_present"] = navPresent,
            ["done_button_present"] = donePresent,
            ["squares_visible"] = cards.Count > 2 && cards[2].IsEffectivelyVisible,
            ["scroll_offset"] = Math.Round(scroll?.Offset.Y ?? 0, 2),
            ["extent_height"] = Math.Round(scroll?.Extent.Height ?? 0, 2),
            ["viewport_height"] = Math.Round(scroll?.Viewport.Height ?? 0, 2),
            ["fields_columns"] = 1,
            ["fields_column_spacing"] = 0.0,
            ["fields"] = fields,
            ["texts"] = texts
        }.ToJsonString();
    }
}
