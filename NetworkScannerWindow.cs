/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using SiaDeskClient.Models;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// <summary>
/// Сетевой сканер (монитор сети) в стандарте SiaBlank: отдельная форма сообщает,
/// что живёт в подсети — ПК, принтеры, роутер, камеры и регистраторы, у кого работает SiaDesk.
/// Цвета, радиусы и шрифты приходят только из Fl-токенов активной темы,
/// подписи — из lang/_parts/scanner.json (Localizer), с живым переключением языка.
/// </summary>
public sealed class NetworkScannerWindow : SiaFrameWindow
{
    // IP · имя · тип · MAC · порты · модель/SN · отклик · производитель.
    private const string ColumnLayout = "130,135,140,130,85,205,65,*";

    private static readonly string[] ColumnKeys =
    {
        "scanner.col.ip",
        "scanner.col.name",
        "scanner.col.type",
        "scanner.col.mac",
        "scanner.col.ports",
        "scanner.col.model",
        "scanner.col.rtt",
        "scanner.col.vendor"
    };

    private enum ScanStage
    {
        Idle,
        Subnet,
        Sadp,
        Done,
        Stopped,
        Failed
    }

    private readonly ILanScanner _scanner;
    private readonly SiaPrivacyToggle _privacyToggle;
    private readonly string _subnet;
    private readonly ObservableCollection<LanHost> _hosts = new();
    private readonly ListBox _list = new();
    private readonly TextBlock _summary = new();
    private readonly TextBlock _status = new();
    private readonly ProgressBar _progress = new();
    private readonly ProgressBar _progressSadp = new();
    private readonly TextBlock _phaseSubnet = new();
    private readonly TextBlock _phaseSadp = new();
    private readonly TextBlock _subnetLine = new();
    private readonly TextBlock _emptyHint = new();
    private readonly Button _scanButton = new();
    private readonly Button _stopButton = new();
    private readonly TextBlock[] _columnHeaders = new TextBlock[ColumnKeys.Length];

    private CancellationTokenSource? _cts;
    private ScanStage _stage = ScanStage.Idle;
    private int _done;
    private int _total;
    private string _error = "";
    private bool _closed;

    public NetworkScannerWindow(ILanScanner scanner)
        : base(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан"))
    {
        _scanner = scanner;
        _subnet = scanner.SubnetText ?? "";

        Width = 1360; Height = 820; MinWidth = 1100; MinHeight = 600;
        WindowState = WindowState.Maximized;
        SetHeaderKeys("scanner.title", "scanner.subtitle");
        _privacyToggle = new SiaPrivacyToggle(Runtime);
        SetHeaderRight(_privacyToggle);

        // ---------------------------------------------------------------- верхняя строка
        _subnetLine.FontSize = 15;
        _subnetLine.FontWeight = FontWeight.SemiBold;
        _subnetLine.Muted();
        _subnetLine.TextWrapping = TextWrapping.NoWrap;
        _subnetLine.TextTrimming = TextTrimming.CharacterEllipsis;
        _subnetLine.VerticalAlignment = VerticalAlignment.Center;

        _scanButton.Primary();
        _scanButton.MinWidth = 170;
        _scanButton.Click += (_, _) => _ = ScanAsync();

        _stopButton.Ghost();
        _stopButton.MinWidth = 170;
        _stopButton.Click += (_, _) => StopFromUi();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(_stopButton);
        actions.Children.Add(_scanButton);

        var intro = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        intro.Children.Add(_subnetLine);
        Grid.SetColumn(actions, 1);
        intro.Children.Add(actions);

        // ---------------------------------------------------------------- карточка состояния
        _summary.FontSize = 16;
        _summary.FontWeight = FontWeight.SemiBold;
        _summary.Margin = new Thickness(0, 0, 0, 8);
        _summary.Body();

        _phaseSubnet.FontSize = 14;
        _phaseSubnet.Margin = new Thickness(0, 2, 0, 0);
        _phaseSubnet.Muted();

        _progress.Height = 8;
        _progress.Minimum = 0;
        _progress.Maximum = 100;
        _progress.Value = 0;
        _progress.Margin = new Thickness(0, 4, 0, 8);
        _progress.Themed(TemplatedControl.ForegroundProperty, "FlAccentBrush")
            .Themed(TemplatedControl.BackgroundProperty, "FlPanelAltBrush");

        _phaseSadp.FontSize = 14;
        _phaseSadp.Margin = new Thickness(0, 2, 0, 0);
        _phaseSadp.Muted();

        _progressSadp.Height = 8;
        _progressSadp.Minimum = 0;
        _progressSadp.Maximum = 100;
        _progressSadp.IsIndeterminate = true;
        _progressSadp.IsVisible = false;
        _progressSadp.Margin = new Thickness(0, 4, 0, 8);
        _progressSadp.Themed(TemplatedControl.ForegroundProperty, "FlAccentBrush")
            .Themed(TemplatedControl.BackgroundProperty, "FlPanelAltBrush");

        _status.FontSize = 14;
        _status.FontWeight = FontWeight.SemiBold;
        _status.Margin = new Thickness(0, 2, 0, 0);
        _status.Body();

        var statePanel = new StackPanel { Spacing = 0 };
        statePanel.Children.Add(_summary);
        statePanel.Children.Add(_phaseSubnet);
        statePanel.Children.Add(_progress);
        statePanel.Children.Add(_phaseSadp);
        statePanel.Children.Add(_progressSadp);
        statePanel.Children.Add(_status);

        var stateCard = new SiaThemeCard
        {
            Child = statePanel,
            Margin = new Thickness(0, 0, 0, 12)
        };
        stateCard.Classes.Add("card");

        // ---------------------------------------------------------------- карточка списка
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(ColumnLayout),
            // 12 px — внутренний отступ Fluent ListBoxItem, 6 px — отступ строки внутри него.
            Margin = new Thickness(18, 0, 18, 6)
        };
        for (var i = 0; i < _columnHeaders.Length; i++)
        {
            var header = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            header.Muted();
            _columnHeaders[i] = header;
            Grid.SetColumn(header, i);
            headerGrid.Children.Add(header);
        }

        var headerLine = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 2) }
            .Themed(Border.BackgroundProperty, "FlLineBrush");

        _list.ItemsSource = _hosts;
        _list.ItemTemplate = RowTemplate();
        _list.Themed(TemplatedControl.BackgroundProperty, "FlPanelBrush");
        _list.Themed(TemplatedControl.BorderBrushProperty, "FlLineBrush");
        _list.Themed(TemplatedControl.ForegroundProperty, "FlTextBrush");
        _list.BorderThickness = new Thickness(0);
        _list.Padding = new Thickness(0);
        _list.Margin = new Thickness(0);
        // Последняя колонка занимает остаток ширины, поэтому горизонтальной прокрутки не нужно.
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        AddRowStateStyles();

        _emptyHint.FontSize = 14;
        _emptyHint.TextAlignment = TextAlignment.Center;
        _emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyHint.VerticalAlignment = VerticalAlignment.Center;
        _emptyHint.Margin = new Thickness(24);
        _emptyHint.IsHitTestVisible = false;
        _emptyHint.Muted();

        var listArea = new Grid();
        listArea.Children.Add(_list);
        listArea.Children.Add(_emptyHint);

        var listPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        listPanel.Children.Add(headerGrid);
        Grid.SetRow(headerLine, 1);
        listPanel.Children.Add(headerLine);
        Grid.SetRow(listArea, 2);
        listPanel.Children.Add(listArea);

        var listCard = new SiaThemeCard { Child = listPanel, Padding = new Thickness(14, 12, 14, 10) };
        listCard.Classes.Add("card");

        // ---------------------------------------------------------------- тело формы
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Margin = new Thickness(18, 14, 18, 16)
        };
        root.Children.Add(intro);
        Grid.SetRow(stateCard, 1);
        root.Children.Add(stateCard);
        Grid.SetRow(listCard, 2);
        root.Children.Add(listCard);

        Body = root;

        Opened += (_, _) => _ = ScanAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
            TileSettings.Changed -= OnPrivacyChanged;
            try { _privacyToggle.Dispose(); } catch { }
            Stop();
        };
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
        TileSettings.Changed += OnPrivacyChanged;

        ApplyLanguage();
    }

    /// <summary>
    /// Наведение и выбор строки — в цветах темы. Fluent-тема красит Presenter системным акцентом;
    /// перекрываем только эти состояния через DynamicResource, чтобы они жили с FlAccentSoftBrush.
    /// </summary>
    private void AddRowStateStyles()
    {
        // Строка списка тянется на всю ширину карточки — колонки совпадают с шапкой.
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        Styles.Add(itemStyle);

        void Add(Func<Selector, Selector> selector, string background, string foreground)
        {
            var style = new Style(selector);
            style.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension(background)));
            style.Setters.Add(new Setter(ContentPresenter.ForegroundProperty, new DynamicResourceExtension(foreground)));
            Styles.Add(style);
        }

        Add(x => x.OfType<ListBoxItem>().Class(":pointerover")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            "FlPanelAltBrush", "FlTextBrush");
        Add(x => x.OfType<ListBoxItem>().Class(":selected")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            "FlAccentSoftBrush", "FlAccentBrush");
        Add(x => x.OfType<ListBoxItem>().Class(":selected").Class(":pointerover")
                .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"),
            "FlAccentSoftBrush", "FlAccentBrush");
    }

    // ---------------------------------------------------------------- язык и подписи

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != "Language") return;
        Dispatcher.UIThread.Post(ApplyLanguage);
    }

    /// <summary>Тумблер «Скрыть IP» в главном окне сразу перерисовывает адреса, имена и MAC сканера.</summary>
    private void OnPrivacyChanged() => Dispatcher.UIThread.Post(ApplyLanguage);

    /// <summary>Переводит все подписи и перестраивает строки списка, сохраняя найденные устройства и выбор.</summary>
    private void ApplyLanguage()
    {
        if (_closed) return;
        var loc = Localizer.Instance;

        _subnetLine.Text = loc.Format("scanner.subnet", SubnetDisplay());

        for (var i = 0; i < _columnHeaders.Length; i++)
        {
            _columnHeaders[i].Text = loc[ColumnKeys[i]];
            ToolTip.SetTip(_columnHeaders[i], _columnHeaders[i].Text);
        }

        _emptyHint.Text = loc["scanner.empty"];

        var selected = _list.SelectedItem as LanHost;
        _list.ItemTemplate = RowTemplate();
        _list.ItemsSource = null;
        _list.ItemsSource = _hosts;
        if (selected is not null)
        {
            var again = _hosts.FirstOrDefault(h => h.Ip == selected.Ip);
            if (again is not null) _list.SelectedItem = again;
        }

        RenderState();
    }

    private string SubnetDisplay()
    {
        if (TileSettings.Mask)
        {
            var parts = _subnet.Split('.');
            return parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0
                ? parts[0] + "." + parts[1] + ".***.***"
                : "***";
        }
        // Сервис отдаёт либо «192.168.4.*», либо русскую фразу об ошибке — её показываем ключом словаря.
        if (_subnet.Length == 0 || _subnet == "не удалось определить")
            return Localizer.Instance["scanner.subnet.unknown"];
        return _subnet;
    }

    private static string KindLabel(LanHost host)
    {
        var loc = Localizer.Instance;
        string? key = host.Kind switch
        {
            "ПК" => "scanner.kind.pc",
            "ПК (Windows)" => "scanner.kind.pc_windows",
            "ПК (Linux)" => "scanner.kind.pc_linux",
            "принтер" => "scanner.kind.printer",
            "роутер (шлюз)" => "scanner.kind.router_gateway",
            "роутер / точка доступа" => "scanner.kind.router_ap",
            "веб-устройство" => "scanner.kind.web",
            "IP-камера" => "scanner.kind.ip_camera",
            "видеорегистратор" => "scanner.kind.nvr",
            "устройство Hikvision" => "scanner.kind.hikvision",
            "устройство" => "scanner.kind.device",
            _ => null
        };

        var label = key is null ? loc["scanner.kind.device"] : loc[key];
        if (host.IsSiaDesk) label += loc["scanner.kind.siadesk_suffix"];
        return label;
    }

    private static string RttLabel(LanHost host) =>
        host.Rtt > 0
            ? host.Rtt.ToString(CultureInfo.InvariantCulture) + " " + Localizer.Instance["scanner.unit.ms"]
            : "—";

    private static string ModelLabel(LanHost host)
    {
        var text = host.Model;
        if (host.Serial.Length > 0) text = (text.Length > 0 ? text + " · " : "") + "SN " + host.Serial;
        if (!host.Activated) text = (text.Length > 0 ? text + " · " : "") + Localizer.Instance["scanner.not_activated"];
        return text.Length > 0 ? text : "—";
    }

    private static string ValueOrDash(string value) => value.Length > 0 ? value : "—";

    // ---------------------------------------------------------------- отрисовка состояния

    private void RenderState()
    {
        if (_closed) return;
        var loc = Localizer.Instance;

        _scanButton.Content = loc["scanner.action.scan"];
        _stopButton.Content = loc["scanner.action.stop"];
        _stopButton.IsEnabled = _stage is ScanStage.Subnet or ScanStage.Sadp;

        if (_stage == ScanStage.Idle)
            _summary.Text = loc["scanner.summary.initial"];
        else if (_hosts.Count > 0 || _stage is ScanStage.Done or ScanStage.Stopped or ScanStage.Failed)
            _summary.Text = Summary(_hosts.ToList());
        else
            _summary.Text = loc["scanner.summary.searching"];

        var status = "";
        switch (_stage)
        {
            case ScanStage.Subnet:
                status = loc["scanner.status.scanning"];
                break;
            case ScanStage.Sadp:
                status = loc["scanner.status.sadp"];
                break;
            case ScanStage.Done:
                status = _hosts.Count == 0 ? loc["scanner.status.none"] : loc["scanner.status.done"];
                break;
            case ScanStage.Stopped:
                status = loc["scanner.status.stopped"];
                break;
            case ScanStage.Failed:
                status = loc.Format("scanner.status.error", _error);
                break;
        }

        _status.Text = status;
        _status.IsVisible = status.Length > 0;
        _status.Themed(TextBlock.ForegroundProperty, _stage switch
        {
            ScanStage.Failed => "FlAlarmBrush",
            ScanStage.Done => "FlGreenBrush",
            ScanStage.Stopped => "FlWarnBrush",
            _ => "FlMutedBrush"
        });

        _phaseSubnet.Text = _stage switch
        {
            ScanStage.Idle => loc["scanner.phase.subnet.waiting"],
            ScanStage.Subnet => _total > 0
                ? loc.Format("scanner.phase.subnet.progress", _done, _total, _hosts.Count)
                : loc["scanner.phase.subnet.start"],
            _ => loc.Format("scanner.phase.subnet.done", _hosts.Count)
        };

        _phaseSadp.Text = _stage switch
        {
            ScanStage.Sadp => loc["scanner.phase.sadp.searching"],
            ScanStage.Idle or ScanStage.Subnet => loc["scanner.phase.sadp.waiting"],
            _ => loc["scanner.phase.sadp.done"]
        };

        _progress.IsVisible = _stage is ScanStage.Subnet or ScanStage.Sadp;
        _progressSadp.IsVisible = _stage == ScanStage.Sadp;
        _emptyHint.IsVisible = _hosts.Count == 0;
    }

    // ---------------------------------------------------------------- строки списка

    private IDataTemplate RowTemplate() =>
        new FuncDataTemplate<LanHost>((host, _) =>
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(ColumnLayout),
                Margin = new Thickness(6, 4)
            };

            void Add(TextBlock block, int column)
            {
                Grid.SetColumn(block, column);
                grid.Children.Add(block);
            }

            Add(Cell(host is null ? "" : (TileSettings.Mask ? Masking.Ip(host.Ip) : host.Ip), true), 0);
            Add(Cell(host is null ? "" : PrivateValue(ValueOrDash(host.HostName)), false), 1);
            Add(Cell(host is null ? "" : KindLabel(host), false), 2);
            Add(Cell(host is null ? "" : PrivateValue(ValueOrDash(host.Mac)), false), 3);
            Add(Cell(host is null ? "" : PrivateValue(ValueOrDash(host.Ports)), false), 4);
            Add(Cell(host is null ? "" : PrivateValue(ModelLabel(host)), false), 5);
            Add(Cell(host is null ? "" : RttLabel(host), false), 6);
            Add(Cell(host is null ? "" : PrivateValue(ValueOrDash(host.Vendor)), false), 7);

            var row = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid
            };
            row.Themed(Border.BorderBrushProperty, "FlLineBrush");
            return row;
        });

    private static TextBlock Cell(string text, bool accent)
        => CellCore(text, accent);

    /// <summary>При включённой маске сетевые имена, MAC, модель, SN, порты и производитель заменяются звёздочками.</summary>
    private static string PrivateValue(string text)
        => TileSettings.Mask && text.Length > 0 && text != "—" ? "***" : text;

    private static TextBlock CellCore(string text, bool accent)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = accent ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0)
        };
        block.Themed(TextBlock.ForegroundProperty, accent ? "FlAccentBrush" : "FlTextBrush");
        ToolTip.SetTip(block, text);
        return block;
    }

    // ---------------------------------------------------------------- сканирование

    private async Task ScanAsync()
    {
        if (_closed) return;

        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var token = cts.Token;

        _hosts.Clear();
        _stage = ScanStage.Subnet;
        _done = 0;
        _total = 0;
        _error = "";
        _progress.Value = 0;
        _progressSadp.IsIndeterminate = true;
        RenderState();

        var progress = new Progress<ScanProgress>(p =>
        {
            if (_closed || _cts != cts) return;

            if (p.Phase == "sadp")
            {
                _stage = ScanStage.Sadp;
                _progress.Value = 100;
                RenderState();
                return;
            }

            _stage = ScanStage.Subnet;
            _done = p.Done;
            _total = p.Total;
            _progress.Value = Math.Clamp(p.Total > 0 ? p.Done * 100.0 / p.Total : 0, 0, 100);
            RenderState();
        });

        // Живая выдача: устройство появляется в таблице сразу, как только ответило.
        var live = new Progress<LanHost>(host =>
        {
            if (_closed || _cts != cts) return;

            var index = -1;
            for (var i = 0; i < _hosts.Count; i++)
            {
                if (_hosts[i].Ip == host.Ip)
                {
                    index = i;
                    break;
                }
            }

            if (index >= 0) _hosts[index] = host;
            else _hosts.Add(host);

            RenderState();
        });

        try
        {
            var hosts = await _scanner.ScanAsync(progress, live, token);
            if (_closed || _cts != cts) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_closed || _cts != cts) return;

                // Финальный ответ сервиса — источник истины: если живая выдача что-то не успела,
                // доводим список до него, не трогая уже показанные строки в обычном случае.
                if (_hosts.Count != hosts.Count || hosts.Any(h => _hosts.All(x => x.Ip != h.Ip)))
                {
                    _hosts.Clear();
                    foreach (var host in hosts) _hosts.Add(host);
                }

                _stage = ScanStage.Done;
                _progress.Value = 100;
                RenderState();
            });
        }
        catch (OperationCanceledException)
        {
            if (_closed || _cts != cts) return;
            _stage = ScanStage.Stopped;
            RenderState();
        }
        catch (Exception ex)
        {
            if (_closed || _cts != cts) return;
            Services.ScanLog.Write("скан: окно получило ошибку — " + ex.GetType().Name + ": " + ex.Message);
            Program.Log("сетевой сканер: " + ex);
            _error = ex.Message;
            _stage = ScanStage.Failed;
            RenderState();
        }
        finally
        {
            if (!_closed && _cts == cts)
            {
                _progress.IsVisible = false;
                _progressSadp.IsVisible = false;
            }
        }
    }

    private static string Summary(IReadOnlyList<LanHost> hosts)
    {
        var pcs = hosts.Count(h => h.Kind.StartsWith("ПК", StringComparison.Ordinal));
        var printers = hosts.Count(h => h.Kind == "принтер");
        var routers = hosts.Count(h => h.IsGateway);
        var cameras = hosts.Count(h => h.Kind == "IP-камера");
        var recorders = hosts.Count(h => h.Kind == "видеорегистратор");
        var desk = hosts.Count(h => h.IsSiaDesk);

        return Localizer.Instance.Format("scanner.summary",
            hosts.Count, pcs, printers, cameras, recorders, routers, desk);
    }

    private void StopFromUi()
    {
        var wasScanning = _stage is ScanStage.Subnet or ScanStage.Sadp;
        Stop();
        if (!wasScanning || _closed) return;

        _stage = ScanStage.Stopped;
        RenderState();
    }

    private void Stop()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // Отмена — не ошибка.
        }

        _cts?.Dispose();
        _cts = null;
    }
}
