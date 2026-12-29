/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;

namespace SiaDeskClient;

/// <summary>Прикладное тело главного окна: дерево папок, плитки/список и прикладная строка IP.</summary>
public sealed partial class MainBodyView : UserControl
{
    private readonly MainViewModel _vm;

    public Localizer Loc => Localizer.Instance;
    public event Action? NetworkScannerRequested;
    public ScrollViewer? TilesScrollViewer => this.FindControl<ScrollViewer>("TilesScroll");

    public MainBodyView(MainViewModel vm, SiaUiRuntime runtime)
    {
        AvaloniaXamlLoader.Load(this);
        _vm = vm;
        DataContext = vm;

        // Единственный локальный стиль — раскрытие узлов дерева; визуальные токены даёт ядро.
        var expanded = new Style(x => x.OfType<TreeViewItem>());
        expanded.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty,
            new Binding(nameof(FolderViewModel.IsExpanded)) { Mode = BindingMode.TwoWay }));
        Styles.Add(expanded);
        _ = runtime;
    }

    public void Detach()
    {
    }

    private void OnNetworkScannerClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => NetworkScannerRequested?.Invoke();

    private void OnTilesClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _vm.IsListMode = false;

    private void OnListClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _vm.IsListMode = true;
}
