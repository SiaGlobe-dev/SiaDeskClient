/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Icons;

namespace SiaDeskClient;

/// <summary>Прикладное тело главного окна: дерево папок, плитки/список и прикладная строка IP.</summary>
public sealed partial class MainBodyView : UserControl
{
    private readonly MainViewModel _vm;
    private readonly SiaUiRuntime _runtime;
    private readonly Button? _maskButton;
    private readonly SiaIcon? _maskIcon;

    public Localizer Loc => Localizer.Instance;
    public event Action? NetworkScannerRequested;
    public ScrollViewer? TilesScrollViewer => this.FindControl<ScrollViewer>("TilesScroll");

    public MainBodyView(MainViewModel vm, SiaUiRuntime runtime)
    {
        AvaloniaXamlLoader.Load(this);
        _vm = vm;
        _runtime = runtime;
        DataContext = vm;
        _maskButton = this.FindControl<Button>("MaskButton");
        _maskIcon = this.FindControl<SiaIcon>("MaskIcon");

        // Единственный локальный стиль — раскрытие узлов дерева; визуальные токены даёт ядро.
        var expanded = new Style(x => x.OfType<TreeViewItem>());
        expanded.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty,
            new Binding(nameof(FolderViewModel.IsExpanded)) { Mode = BindingMode.TwoWay }));
        Styles.Add(expanded);

        TileSettings.Changed += UpdateMaskButton;
        runtime.Changed += UpdateMaskButton;
        UpdateMaskButton();
    }

    public void Detach()
    {
        TileSettings.Changed -= UpdateMaskButton;
        _runtime.Changed -= UpdateMaskButton;
    }

    private static IBrush ThemeBrush(string key)
    {
        try { return Application.Current?.Resources[key] as IBrush ?? Brushes.Transparent; }
        catch { return Brushes.Transparent; }
    }

    public void SetMask(bool masked)
    {
        TileSettings.Mask = masked;
        TileSettings.Save();
        TileSettings.Changed?.Invoke();
        UpdateMaskButton();
        Program.Log("шапка: маска IP = " + (masked ? "вкл" : "выкл"));
    }

    private void OnMaskClick(object? sender, RoutedEventArgs e) => SetMask(!TileSettings.Mask);

    private void UpdateMaskButton()
    {
        if (_maskButton is null) return;
        bool hidden = TileSettings.Mask;
        _maskButton.Classes.Set("active", hidden);
        if (_maskIcon is not null)
        {
            _maskIcon.IconId = hidden ? "ICON-004-1" : "ICON-004-2";
            _maskIcon.ColorKey = hidden ? "FlAccentBrush" : "FlTextBrush";
        }
        _maskButton.Background = hidden ? ThemeBrush("FlAccentSoftBrush") : Brushes.Transparent;
        _maskButton.BorderBrush = hidden ? ThemeBrush("FlAccentBrush") : Brushes.Transparent;
        ToolTip.SetTip(_maskButton, Loc[hidden ? "main.privacy_show_tip" : "main.privacy_hide_tip"]);
    }

    private void OnNetworkScannerClick(object? sender, RoutedEventArgs e) => NetworkScannerRequested?.Invoke();

    private void OnTilesClick(object? sender, RoutedEventArgs e) => _vm.IsListMode = false;

    private void OnListClick(object? sender, RoutedEventArgs e) => _vm.IsListMode = true;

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

    private static bool GeometryMatches(SiaIcon? icon, string code)
    {
        if (icon is null) return false;
        SiaIconSpec? spec = SiaIconCatalog.Find(code);
        if (spec is null) return false;
        var expected = BoundsOf(spec.Paths);
        var actual = icon.GetVisualDescendants().OfType<Path>()
            .Select(path => path.Data?.Bounds ?? default).ToList().Where(bounds => bounds.Width > 0 || bounds.Height > 0).ToList();
        if (actual.Count != expected.Count) return false;
        for (int i = 0; i < actual.Count; i++)
        {
            if (Math.Abs(actual[i].X - expected[i].X) > 0.01
                || Math.Abs(actual[i].Y - expected[i].Y) > 0.01
                || Math.Abs(actual[i].Width - expected[i].Width) > 0.01
                || Math.Abs(actual[i].Height - expected[i].Height) > 0.01) return false;
        }
        return true;
    }

    /// <summary>Живая диагностика кнопки приватности: канонический код, tooltip и фактические пути SiaIcon.</summary>
    public string MaskVisualStateJson()
    {
        bool hidden = TileSettings.Mask;
        string code = hidden ? "ICON-004-1" : "ICON-004-2";
        var paths = _maskIcon?.GetVisualDescendants().OfType<Path>().ToList() ?? new List<Path>();
        var bounds = paths.Select(path => path.Data?.Bounds ?? default).Where(bounds => bounds.Width > 0 || bounds.Height > 0).ToList();
        string geometry = bounds.Count == 0
            ? ""
            : string.Join("; ", bounds.Select(bounds => bounds.ToString()));
        return JsonSerializer.Serialize(new
        {
            ok = true,
            mask = hidden,
            icon_code = code,
            icon_key = hidden ? "privacy" : "eye",
            tooltip = _maskButton is null ? "" : ToolTip.GetTip(_maskButton)?.ToString() ?? "",
            geometry,
            expected_geometry = SiaIconCatalog.Find(code) is { } spec ? string.Join("; ", BoundsOf(spec.Paths).Select(bounds => bounds.ToString())) : "",
            geometry_matches = GeometryMatches(_maskIcon, code),
            stroke = paths.FirstOrDefault()?.Stroke?.ToString() ?? "",
            stroke_thickness = paths.FirstOrDefault()?.StrokeThickness ?? 0,
            width = _maskIcon?.Width ?? 0,
            height = _maskIcon?.Height ?? 0,
            active = _maskButton?.Classes.Contains("active") ?? false
        });
    }
}
