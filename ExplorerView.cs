/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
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

    private readonly TextBlock _hint = new()
    {
        FontSize = UiFonts.Base,
        VerticalAlignment = VerticalAlignment.Center,
        Opacity = 0.84
    };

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
        _hint.Themed(TextBlock.ForegroundProperty, "FlHeaderTextBrush");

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

        _hint.Bind(TextBlock.TextProperty, new Binding(nameof(ClipboardViewModel.ServerHint)));

        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var left = BuildPane(
            _server,
            false,
            _vm.CopyToClientCommand,
            "explorer.copy.to_client",
            "explorer.copy.to_client_tip");
        left.Margin = new Thickness(8, 8, 4, 8);
        panes.Children.Add(left);

        var right = BuildPane(
            _client,
            true,
            _vm.CopyToServerCommand,
            "explorer.copy.to_server",
            "explorer.copy.to_server_tip");
        right.Margin = new Thickness(4, 8, 8, 8);
        Grid.SetColumn(right, 1);
        panes.Children.Add(right);

        var top = new Border
        {
            Padding = new Thickness(18, 8),
            Child = BuildHeader()
        };
        top.Themed(Border.BackgroundProperty, "FlHeaderBrush");

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var progressPanel = BuildProgressPanel();
        DockPanel.SetDock(progressPanel, Dock.Bottom);
        dock.Children.Add(progressPanel);
        dock.Children.Add(panes);
        Content = dock;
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

        // Пока панель была вне дерева, язык мог смениться — применяем текущий.
        _localizedLanguage = "";
        OnLocalizerChanged(_loc, new PropertyChangedEventArgs(nameof(Localizer.Language)));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loc.PropertyChanged -= OnLocalizerChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// Шапка: название слева, «Закрыть проводник» строго по центру.
    private Control BuildHeader()
    {
        var close = new Button
        {
            FontSize = UiFonts.Base,
            Padding = new Thickness(16, 7),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        close.Ghost();
        Localize(() => close.Content = _loc["explorer.close"]);
        close.Click += (_, _) => CloseRequested?.Invoke();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _hint
            }
        };
        header.Children.Add(left);

        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        return header;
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

    private Control BuildPane(
        NavPane pane,
        bool alignRight,
        ICommand copyCommand,
        string copyTextKey,
        string copyTipKey)
    {
        var alignment = alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var textAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left;

        var titleBlock = new TextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(NavPane.Title)),
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.Bold,
            TextAlignment = textAlignment,
            HorizontalAlignment = alignment
        };
        titleBlock.Themed(TextBlock.ForegroundProperty, "FlTextBrush");

        var subtitleBlock = new TextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(NavPane.Subtitle)),
            FontSize = UiFonts.Base,
            TextAlignment = textAlignment,
            HorizontalAlignment = alignment
        };
        subtitleBlock.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");

        var pathBlock = new TextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(NavPane.PathText)),
            FontSize = UiFonts.Base,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 430,
            TextAlignment = textAlignment,
            HorizontalAlignment = alignment
        };
        pathBlock.Themed(TextBlock.ForegroundProperty, "FlMutedBrush");

        var headerText = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleBlock,
                subtitleBlock,
                pathBlock
            }
        };

        var copy = new Button
        {
            FontSize = UiFonts.Base,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(10, 6),
            Margin = alignRight ? new Thickness(12, 0, 0, 0) : new Thickness(0, 0, 12, 0),
            Opacity = 1,
            IsEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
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

        var headerGrid = new Grid
        {
            ColumnDefinitions = alignRight ? new ColumnDefinitions("Auto,*") : new ColumnDefinitions("*,Auto")
        };
        if (alignRight)
        {
            headerGrid.Children.Add(copy);
            Grid.SetColumn(headerText, 1);
            headerGrid.Children.Add(headerText);
        }
        else
        {
            headerGrid.Children.Add(headerText);
            Grid.SetColumn(copy, 1);
            headerGrid.Children.Add(copy);
        }

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8),
            Child = headerGrid
        };
        header.Themed(Border.BackgroundProperty, "FlAccentSoftBrush");
        header.Themed(Border.BorderBrushProperty, "FlLineBrush");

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

        var inner = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        inner.Children.Add(header);
        inner.Children.Add(status);
        inner.Children.Add(tree);

        var card = new Border
        {
            Margin = new Thickness(8),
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
