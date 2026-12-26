/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaButtonKit;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace SiaDeskClient;

/// Двухпанельный менеджер удалённого доступа (как FileZilla):
/// СЛЕВА — дерево папок и файлов СЕРВЕРА, СПРАВА — дерево этого ПК (КЛИЕНТ).
/// Это только вид: панели, выбор и перенос живут в ClipboardViewModel.
/// Цвета, шрифты, радиусы и толщины приходят из Fl-токенов активной темы.
public sealed class ExplorerView : UserControl
{
    private readonly ClipboardViewModel _vm;
    private readonly NavPane _server;
    private readonly NavPane _client;
    private readonly Localizer _loc = Localizer.Instance;
    private readonly List<Action> _relocalize = new();
    private string _localizedLanguage = Localizer.Instance.Language;

    private Border _serverHeaderCard = null!;
    private Border _clientHeaderCard = null!;
    private Border _serverPaneCard = null!;
    private Border _clientPaneCard = null!;
    private TextBlock _serverPathHeader = null!;
    private TextBlock _clientPathHeader = null!;
    private TextBlock _serverTitleHeader = null!;
    private TextBlock _serverSubtitleHeader = null!;
    private TextBlock _clientTitleHeader = null!;
    private TextBlock _clientSubtitleHeader = null!;
    private Button _serverCopy = null!;
    private Button _clientCopy = null!;
    private Button _closeExplorer = null!;
    private ShapePath? _closeGlyph;

    // Полоса прогресса переноса и подпись к ней — на биндингах модели.
    private readonly ProgressBar _progress;
    private readonly TextBlock _progressText;

    public ExplorerView(ClipboardViewModel vm)
    {
        _vm = vm;
        DataContext = vm;

        _server = vm.ServerPane;
        _client = vm.ClientPane;

        // Шрифт — из активной темы (FlUiFont); цвета — только Fl-токены, чтобы
        // LUMA-1 / VECTRA-9 / KIBER-7 переключались на лету.
        this.Themed(TemplatedControl.FontFamilyProperty, "FlUiFont");
        this.Themed(TemplatedControl.BackgroundProperty, "FlBgBrush");
        this.Themed(TemplatedControl.ForegroundProperty, "FlTextBrush");
        _progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 12,
            Width = 78,
            IsVisible = false
        };
        _progress.Bind(ProgressBar.ValueProperty, new Binding(nameof(ClipboardViewModel.Progress)));
        _progress.Bind(ProgressBar.IsIndeterminateProperty, new Binding(nameof(ClipboardViewModel.IsIndeterminate)));
        _progress.Bind(IsVisibleProperty, new Binding(nameof(ClipboardViewModel.IsTransferring)));

        _progressText = new TextBlock
        {
            FontSize = UiFonts.Base,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 150,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsVisible = false
        };
        _progressText.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.ProgressText)));
        _progressText.Bind(IsVisibleProperty, new Binding(nameof(ClipboardViewModel.IsTransferring)));

        // Двухблочная шапка и две панели — одна сетка: заголовки больше не отнимают
        // отдельную полноширинную строку с IP/портом и текстовым «Закрыть проводник».
        var panes = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 10,
            RowSpacing = 8,
            Margin = new Thickness(8, 8, 8, 8)
        };
        var leftHeader = BuildPaneHeader(_server, false, _vm.CopyToClientCommand,
            "explorer.copy.to_client", "explorer.copy.to_client_tip", closeButton: false);
        _serverHeaderCard = leftHeader;
        panes.Children.Add(leftHeader);
        var rightHeader = BuildPaneHeader(_client, true, _vm.CopyToServerCommand,
            "explorer.copy.to_server", "explorer.copy.to_server_tip", closeButton: true);
        _clientHeaderCard = rightHeader;
        Grid.SetColumn(rightHeader, 1);
        panes.Children.Add(rightHeader);

        var left = BuildPane(_server);
        _serverPaneCard = left;
        Grid.SetRow(left, 1);
        panes.Children.Add(left);
        var right = BuildPane(_client);
        _clientPaneCard = right;
        Grid.SetColumn(right, 1);
        Grid.SetRow(right, 1);
        panes.Children.Add(right);

        var dock = new DockPanel();
        var progressPanel = BuildProgressPanel();
        DockPanel.SetDock(progressPanel, Dock.Bottom);
        dock.Children.Add(progressPanel);
        dock.Children.Add(panes);
        Content = dock;
        UpdatePathDisplay();
    }

    /// Строку локализации применяем сразу и запоминаем, чтобы обновить её
    /// при переключении языка без пересборки дерева и потери выбора.
    private void Localize(Action apply)
    {
        apply();
        _relocalize.Add(apply);
    }

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loc.Language == _localizedLanguage) return;
        _localizedLanguage = _loc.Language;

        foreach (var apply in _relocalize) apply();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _loc.PropertyChanged += OnLocalizerChanged;
        _server.PropertyChanged += OnPanePropertyChanged;
        _client.PropertyChanged += OnPanePropertyChanged;
        TileSettings.Changed += OnPrivacyChanged;
        UpdatePathDisplay();

        // Пока панель была вне дерева, язык мог смениться — применяем текущий.
        _localizedLanguage = "";
        OnLocalizerChanged(_loc, new PropertyChangedEventArgs(nameof(Localizer.Language)));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loc.PropertyChanged -= OnLocalizerChanged;
        _server.PropertyChanged -= OnPanePropertyChanged;
        _client.PropertyChanged -= OnPanePropertyChanged;
        TileSettings.Changed -= OnPrivacyChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NavPane.PathText)) UpdatePathDisplay();
    }

    private void OnPrivacyChanged() => UpdatePathDisplay();

    /// <summary>
    /// ICON-004-1 (глобальная маска включена): обе строки пути показывают только
    /// маркер «•••». ICON-004-2: возвращается реальный текущий путь. Модель и
    /// файловые операции не маскируются — это только отображение в шапке.
    /// </summary>
    private void UpdatePathDisplay()
    {
        if (_serverPathHeader is null || _clientPathHeader is null) return;
        _serverPathHeader.Text = Masking.Path(_server.PathText, TileSettings.Mask);
        _clientPathHeader.Text = Masking.Path(_client.PathText, TileSettings.Mask);
    }

    /// <summary>
    /// Одна из двух карточек единой шапки проводника. SERVER: заголовок и подпись
    /// одной строкой, путь под ними, кнопка «Копировать на клиент» справа по низу.
    /// CLIENT: кнопка слева по низу, заголовок и путь справа, ICON-008 в правом
    /// верхнем углу. Все поверхности, текст, отступы и радиусы — из Fl-токенов.
    /// </summary>
    private Border BuildPaneHeader(
        NavPane pane, bool alignRight, ICommand copyCommand,
        string copyTextKey, string copyTipKey, bool closeButton)
    {
        var alignment = alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var textAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left;

        var title = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(NavPane.Title)));
        title.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        if (alignRight) _clientTitleHeader = title; else _serverTitleHeader = title;

        var separator = new TextBlock
        {
            Text = " - ",
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.Normal,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        separator.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");

        var subtitle = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.Normal,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        subtitle.Bind(TextBlock.TextProperty, new Binding(nameof(NavPane.Subtitle)));
        subtitle.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        if (alignRight) _clientSubtitleHeader = subtitle; else _serverSubtitleHeader = subtitle;

        var titleLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, separator, subtitle }
        };

        var path = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            TextAlignment = textAlignment,
            HorizontalAlignment = alignment
        };
        path.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        if (alignRight) _clientPathHeader = path; else _serverPathHeader = path;

        var headerText = new StackPanel
        {
            Spacing = 1,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { titleLine, path }
        };

        var copy = new Button
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(12, 7),
            Margin = alignRight ? new Thickness(0, 0, 12, 0) : new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = alignRight ? HorizontalAlignment.Left : HorizontalAlignment.Right
        };
        copy.Primary();
        copy.Themed(TemplatedControl.ForegroundProperty, "FlPrimaryFgBrush");
        Localize(() =>
        {
            copy.Content = _loc[copyTextKey];
            ToolTip.SetTip(copy, _loc[copyTipKey]);
        });
        copy.Click += (_, _) =>
        {
            if (copyCommand.CanExecute(null)) copyCommand.Execute(null);
        };
        if (alignRight) _clientCopy = copy; else _serverCopy = copy;

        var grid = new Grid
        {
            ColumnDefinitions = alignRight ? new ColumnDefinitions("Auto,*,Auto") : new ColumnDefinitions("*,Auto")
        };
        if (alignRight)
        {
            grid.Children.Add(copy);
            Grid.SetColumn(headerText, 1);
            grid.Children.Add(headerText);
        }
        else
        {
            grid.Children.Add(headerText);
            Grid.SetColumn(copy, 1);
            grid.Children.Add(copy);
        }

        var card = new Border
        {
            Padding = new Thickness(14, 10),
            ClipToBounds = true,
            Child = grid
        };
        card.Themed(Border.BackgroundProperty, "FlAccentSoftBrush");
        card.Themed(Border.BorderBrushProperty, "FlLineBrush");
        card.Themed(Border.BorderThicknessProperty, "FlCardThickness");
        card.Themed(Border.CornerRadiusProperty, "FlCardRadius");
        card.DataContext = pane;
        if (!closeButton) return card;

        // Компактная квадратная красная кнопка: фон — FlAlarmBrush темы, белый
        // векторный ICON-008 из SiaButtonKit, подсказка локализуется на RU/EN/ZH.
        var side = Math.Max(34, Math.Round(UiFonts.Base * 1.7));
        var close = new Button
        {
            Width = side,
            Height = side,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = CloseGlyph(side),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        close.WithClass("explorerClose");
        Localize(() => ToolTip.SetTip(close, _loc["explorer.close"]));
        close.Click += (_, _) => CloseRequested?.Invoke();
        _closeExplorer = close;
        Grid.SetColumn(close, 2);
        grid.Children.Add(close);
        return card;
    }

    /// <summary>ICON-008: каноническая линейная геометрия SiaButtonKit.Icons.Close.</summary>
    private Control CloseGlyph(double side)
    {
        var icon = Icons.Close;
        var path = new ShapePath
        {
            Data = Geometry.Parse(icon.Data),
            Stroke = Brushes.White,
            StrokeThickness = icon.StrokeWidth,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(icon.StrokeWidth),
            IsHitTestVisible = false
        };
        var field = new Grid { Width = 24, Height = 24, IsHitTestVisible = false };
        field.Children.Add(path);
        _closeGlyph = path;
        var glyph = Math.Round(side * 0.64);
        return new Viewbox
        {
            Width = glyph,
            Height = glyph,
            Stretch = Stretch.Uniform,
            Child = field,
            IsHitTestVisible = false
        };
    }

    /// Нижняя панель передачи: слева файлы, в центре объём, справа статус и стоп.
    private Control BuildProgressPanel()
    {
        _progress.Width = double.NaN;
        _progress.Height = 14;
        _progress.Themed(TemplatedControl.ForegroundProperty, "FlAccentBrush");
        _progress.Themed(TemplatedControl.BackgroundProperty, "FlLineBrush");
        _progress.VerticalAlignment = VerticalAlignment.Center;

        _progressText.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        _progressText.MaxWidth = double.PositiveInfinity;
        var files = new StackPanel { Spacing = 4 };
        var fileName = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = UiFonts.Base,
            VerticalAlignment = VerticalAlignment.Center
        };
        fileName.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        fileName.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.CurrentFileName)));
        var fileTitle = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var fileLabel = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        fileLabel.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        Localize(() => fileLabel.Text = _loc["explorer.current_file"]);
        fileTitle.Children.Add(fileLabel);
        Grid.SetColumn(fileName, 1);
        fileTitle.Children.Add(fileName);
        files.Children.Add(fileTitle);

        var current = new TextBlock
        {
            FontSize = UiFonts.Base,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        current.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        current.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.FileIndex)));
        var total = new TextBlock
        {
            FontSize = UiFonts.Base,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 0, 0)
        };
        total.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        total.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.FileCount)));
        _progress.VerticalAlignment = VerticalAlignment.Center;
        var fileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        fileRow.Children.Add(current);
        Grid.SetColumn(_progress, 1);
        fileRow.Children.Add(_progress);
        Grid.SetColumn(total, 2);
        fileRow.Children.Add(total);
        files.Children.Add(fileRow);

        var bytes = new StackPanel { Spacing = 4 };
        var volume = new TextBlock
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        volume.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        volume.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.FileVolume)));
        var percent = new TextBlock
        {
            FontSize = UiFonts.Base,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        percent.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        percent.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.FilePercentText)));
        var volumeTop = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        volumeTop.Children.Add(volume);
        Grid.SetColumn(percent, 1);
        volumeTop.Children.Add(percent);
        bytes.Children.Add(volumeTop);

        var fileBar = new ProgressBar
        {
            Height = 14,
            Minimum = 0,
            Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center
        };
        fileBar.Themed(TemplatedControl.ForegroundProperty, "FlAccentBrush");
        fileBar.Themed(TemplatedControl.BackgroundProperty, "FlLineBrush");
        fileBar.Bind(ProgressBar.ValueProperty, new Binding(nameof(ClipboardViewModel.Progress)));
        var totalVolume = new TextBlock
        {
            FontSize = UiFonts.Base,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        totalVolume.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        totalVolume.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.TotalVolume)));
        var volumeBottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        volumeBottom.Children.Add(fileBar);
        Grid.SetColumn(totalVolume, 1);
        volumeBottom.Children.Add(totalVolume);
        bytes.Children.Add(volumeBottom);

        // Стоп — опасное действие: контур и значок из FlAlarmBrush, без
        // зашитых в ButtonColors цветов (иначе тема не переключится на лету).
        var stopGlyph = new ShapePath
        {
            Data = Geometry.Parse(Icons.Stop),
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stopGlyph.Themed(ShapePath.FillProperty, "FlAlarmBrush");
        var stop = new Button
        {
            Content = stopGlyph,
            Padding = new Thickness(8, 6),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stop.Ghost();
        stop.Themed(TemplatedControl.ForegroundProperty, "FlAlarmBrush");
        stop.Themed(TemplatedControl.BorderBrushProperty, "FlAlarmBrush");
        Localize(() => ToolTip.SetTip(stop, _loc["explorer.stop_copy"]));
        stop.Click += (_, _) => _vm.CancelTransferCommand.Execute(null);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,2*,Auto"),
            ColumnSpacing = 16
        };
        grid.Children.Add(files);
        Grid.SetColumn(bytes, 1);
        grid.Children.Add(bytes);
        // Справа от полос — только кнопка отмены: текст «Статус: …» дублирует
        // текущий файл, счётчик, проценты и объём в левой и центральной частях.
        Grid.SetColumn(stop, 2);
        grid.Children.Add(stop);

        var panel = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8),
            Child = grid
        };
        panel.Themed(Border.BackgroundProperty, "FlPanelBrush");
        panel.Themed(Border.BorderBrushProperty, "FlLineBrush");
        panel.Bind(IsVisibleProperty, new Binding(nameof(ClipboardViewModel.TransferVisible)));
        return panel;
    }

    /// Просьба закрыть панель файлов (кнопка ✕ в её шапке).
    public event Action? CloseRequested;

    /// Перечитать обе панели перед показом: данные живут в модели.
    public void Refresh() => _vm.Refresh();

    /// Состояние панелей для проверки через API.
    public string StateJson() => _vm.StateJson();

    // ------------------------------ вид панели ------------------------------

    private Border BuildPane(NavPane pane)
    {
        var statusText = new TextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(NavPane.StatusText)),
            FontSize = UiFonts.Base
        };
        statusText.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");
        var status = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 7),
            Child = statusText
        };
        status.Themed(Border.BackgroundProperty, "FlPanelAltBrush");
        status.Themed(Border.BorderBrushProperty, "FlLineBrush");

        var tree = new TreeView
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            [!TreeView.ItemsSourceProperty] = new Binding(nameof(NavPane.Roots)),
            ItemTemplate = new FuncTreeDataTemplate<NavNode>(
                (node, _) => TreeRow(node),
                node => node.Children)
        };
        tree.Themed(TemplatedControl.BackgroundProperty, "FlPanelBrush");
        tree.Themed(TemplatedControl.ForegroundProperty, "FlTextBrush");

        tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters =
            {
                new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(NavNode.IsExpanded)) { Mode = BindingMode.TwoWay }),
                new Setter(TreeViewItem.IsSelectedProperty, new Binding(nameof(NavNode.IsSelected)) { Mode = BindingMode.TwoWay })
            }
        });

        tree.SelectionChanged += (_, _) =>
        {
            if (tree.SelectedItem is NavNode node) pane.Selected = node;
        };

        // Шапка вынесена в отдельную карточку над деревом. Здесь остаются только
        // список и нижняя строка состояния, поэтому места для файлов стало больше.
        var inner = new DockPanel();
        DockPanel.SetDock(status, Dock.Bottom);
        inner.Children.Add(status);
        inner.Children.Add(tree);

        var card = new Border
        {
            ClipToBounds = true,
            Child = inner
        };
        card.Themed(Border.BackgroundProperty, "FlPanelBrush");
        card.Themed(Border.BorderBrushProperty, "FlLineBrush");
        card.Themed(Border.BorderThicknessProperty, "FlCardThickness");
        card.Themed(Border.CornerRadiusProperty, "FlCardRadius");

        card.DataContext = pane;
        return card;
    }

    /// <summary>Живая диагностика двухблочной шапки: фактические тексты, токены,
    /// геометрия, локализованные подсказки и действие глобальной маски.</summary>
    public string HeaderStateJson()
    {
        static string BrushHex(IBrush? brush) =>
            brush is ISolidColorBrush solid ? solid.Color.ToString() : brush?.ToString() ?? "";
        static JsonObject CardState(Border card) => new()
        {
            ["x"] = Math.Round(card.Bounds.X, 2),
            ["y"] = Math.Round(card.Bounds.Y, 2),
            ["width"] = Math.Round(card.Bounds.Width, 2),
            ["height"] = Math.Round(card.Bounds.Height, 2),
            ["background"] = BrushHex(card.Background),
            ["border"] = BrushHex(card.BorderBrush),
            ["thickness"] = card.BorderThickness.Top,
            ["radius"] = card.CornerRadius.TopLeft
        };
        static JsonObject CopyState(Button copy) => new()
        {
            ["text"] = copy.Content?.ToString() ?? "",
            ["visible"] = copy.IsVisible,
            ["enabled"] = copy.IsEnabled,
            ["background"] = BrushHex(copy.Background),
            ["foreground"] = BrushHex(copy.Foreground),
            ["radius"] = copy.CornerRadius.TopLeft,
            ["vertical_alignment"] = copy.VerticalAlignment.ToString(),
            ["width"] = Math.Round(copy.Bounds.Width, 2),
            ["height"] = Math.Round(copy.Bounds.Height, 2),
            ["tooltip"] = ToolTip.GetTip(copy)?.ToString() ?? ""
        };
        var server = CardState(_serverHeaderCard);
        var client = CardState(_clientHeaderCard);
        server["path_text"] = _serverPathHeader.Text ?? "";
        server["path_color"] = BrushHex(_serverPathHeader.Foreground);
        client["path_text"] = _clientPathHeader.Text ?? "";
        client["path_color"] = BrushHex(_clientPathHeader.Foreground);
        var closeGlyph = new JsonObject
        {
            ["present"] = _closeExplorer is not null,
            ["name"] = "ICON-008",
            ["source"] = "SiaButtonKit.Icons.Close",
            ["geometry"] = Icons.Close.Data,
            ["stroke"] = BrushHex(_closeGlyph?.Stroke),
            ["stroke_thickness"] = _closeGlyph?.StrokeThickness ?? 0,
            ["round_cap"] = (_closeGlyph?.StrokeLineCap.ToString() ?? "") == nameof(PenLineCap.Round)
        };
        var close = new JsonObject
        {
            ["visible"] = _closeExplorer?.IsVisible ?? false,
            ["width"] = Math.Round(_closeExplorer?.Bounds.Width ?? 0, 2),
            ["height"] = Math.Round(_closeExplorer?.Bounds.Height ?? 0, 2),
            ["square"] = _closeExplorer is not null && Math.Abs(_closeExplorer.Bounds.Width - _closeExplorer.Bounds.Height) < 0.01,
            ["background"] = BrushHex(_closeExplorer?.Background),
            ["radius"] = _closeExplorer?.CornerRadius.TopLeft ?? 0,
            ["margin_left"] = _closeExplorer?.Margin.Left ?? 0,
            ["horizontal_alignment"] = _closeExplorer?.HorizontalAlignment.ToString() ?? "",
            ["vertical_alignment"] = _closeExplorer?.VerticalAlignment.ToString() ?? "",
            ["tooltip"] = _closeExplorer is null ? "" : ToolTip.GetTip(_closeExplorer)?.ToString() ?? "",
            ["icon"] = closeGlyph
        };
        var gaps = new JsonObject
        {
            ["header_cards"] = Math.Round(_clientHeaderCard.Bounds.X - (_serverHeaderCard.Bounds.X + _serverHeaderCard.Bounds.Width), 2),
            ["pane_cards"] = Math.Round(_clientPaneCard.Bounds.X - (_serverPaneCard.Bounds.X + _serverPaneCard.Bounds.Width), 2),
            ["header_to_pane"] = Math.Round(_serverPaneCard.Bounds.Y - (_serverHeaderCard.Bounds.Y + _serverHeaderCard.Bounds.Height), 2)
        };
        return new JsonObject
        {
            ["ok"] = true,
            ["privacy_hidden"] = TileSettings.Mask,
            ["privacy_icon"] = StandardPrivacyIcons.Code(TileSettings.Mask),
            ["legacy_top_service_row"] = false,
            ["header_row"] = new JsonObject { ["server"] = server, ["client"] = client },
            ["gaps"] = gaps,
            ["buttons"] = new JsonObject
            {
                ["copy_to_client"] = CopyState(_serverCopy),
                ["copy_to_server"] = CopyState(_clientCopy),
                ["close"] = close
            },
            ["server_title"] = _serverTitleHeader.Text ?? "",
            ["server_subtitle"] = _serverSubtitleHeader.Text ?? "",
            ["client_title"] = _clientTitleHeader.Text ?? "",
            ["client_subtitle"] = _clientSubtitleHeader.Text ?? "",
            ["underlying_server_path"] = _server.PathText,
            ["underlying_client_path"] = _client.PathText
        }.ToJsonString();
    }

    private static Control TreeRow(NavNode node)
    {
        var icon = new ShapePath
        {
            Data = NavIcons.Get(node.IconKey),
            Width = 16,
            Height = 17,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.Themed(ShapePath.FillProperty, node.IsFolder ? "FlAccentBrush" : "FlMutedBrush");

        var name = new TextBlock
        {
            DataContext = node,
            [!TextBlock.TextProperty] = new Binding(nameof(NavNode.Name)),
            FontSize = UiFonts.Base,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.Themed(TextBlock.ForegroundProperty, node.IsFolder ? "FlTextBrush" : "FlMutedBrush");

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                icon,
                name
            }
        };

        if (node.IsFolder) return stack;

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Children =
            {
                stack,
                Sized(node.SizeText, 1),
                Dated(node.DateText, 2)
            }
        };

        static TextBlock Sized(string text, int column)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = UiFonts.Base,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            block.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");

            Grid.SetColumn(block, column);
            return block;
        }

        static TextBlock Dated(string text, int column)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = UiFonts.Base,
                Opacity = 0.75,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            block.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");

            Grid.SetColumn(block, column);
            return block;
        }
    }

}
