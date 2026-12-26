/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Ui;
using SiaDeskClient.Services;

namespace SiaDeskClient;

/// Всплывающее окно приёма файлов с сервера (этап 2, направление Server → Client).
/// Отдельное Topmost-окно без рамки и без кнопки на панели задач: живёт независимо
/// от SessionWindow/MainWindow, поэтому видно и при свёрнутом клиенте/в трее.
/// В ожидании вставки — заголовок «Ожидание вставки» слева, тонкий убывающий
/// прогресс справа и крестик ручной отмены. Максимум ожидания — 20 секунд.
public sealed class Stage2ReceiveToast : Window
{
    private const double ToastWidth = 900;
    /// Компактная высота ожидания вставки (было 112).
    private const double ToastHeight = 86;
    /// Прежняя высота для активной передачи и длинных итогов/ошибок.
    private const double ToastFullHeight = 112;
    private const int Steps = 14;
    private const int SlidePixels = 120;
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    /// Сколько секунд горит ожидание вставки, если человек не вставил файл и не закрыл окно.
    public const int WaitSeconds = ClipboardService.PendingPasteWaitSeconds;
    private static readonly long WaitTicks = (long)(WaitSeconds * (double)Stopwatch.Frequency);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    /// Закрытие ожидания: "user" — крестиком, "timeout" — истекли 20 секунд.
    /// Возвращает true, если ожидание отменено и окно можно убирать; false —
    /// вставка уже атомарно принята сервисом, поэтому сейчас придёт прогресс передачи.
    public event Func<string, bool>? Dismissed;

    private readonly TextBlock _caption = new()
    {
        Name = "ToastCaption",
        FontSize = 13,
        FontWeight = FontWeight.Bold,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brushes.Black
    };
    private readonly TextBlock _text = new()
    {
        Name = "ToastText",
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 40,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brushes.Black,
        ClipToBounds = true
    };
    private readonly ProgressBar _progress = new()
    {
        Name = "ToastProgress",
        Height = 4,
        Minimum = 0,
        Maximum = 100,
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 8, 0)
    };
    private readonly Button _close = new()
    {
        Name = "ToastCloseButton",
        Width = 24,
        Height = 24,
        MinWidth = 0,
        MinHeight = 0,
        Padding = new Thickness(0),
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Focusable = false,
        Cursor = new Cursor(StandardCursorType.Hand),
        IsVisible = false
    };
    private readonly Path _closeGlyph = new()
    {
        Data = Geometry.Parse("M6 6 L18 18 M18 6 L6 18"),
        Width = 14,
        Height = 14,
        Stretch = Stretch.Uniform,
        StrokeThickness = 1.75,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Fill = Brushes.Transparent
    };
    private readonly Border _card = new();
    private readonly DispatcherTimer _slide = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _hide = new();
    private readonly DispatcherTimer _waitTick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private string _kind = "stage2-progress";
    private bool _busy;
    private bool _waiting;
    private bool _closeHover;
    private long _waitUntil;
    private long _waitSerial;
    private int _percent;
    private bool _hiding;
    private bool _placed;
    private PixelRect _area;
    private int _targetX;
    private int _targetY;
    private int _currentY;
    private int _step;

    public Stage2ReceiveToast()
    {
        Title = "SiaDesk — приём файлов";
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        Width = ToastWidth;
        Height = ToastHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Opacity = 0;

        _close.Content = _closeGlyph;
        _close.Click += (_, _) => OnCloseClick();
        _close.PointerEntered += (_, _) => { _closeHover = true; ApplyTheme(); };
        _close.PointerExited += (_, _) => { _closeHover = false; ApplyTheme(); };

        var head = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            MinHeight = 24,
            Margin = new Thickness(0, 0, 0, 4)
        };
        head.Children.Add(_caption);
        Grid.SetColumn(_caption, 0);
        Grid.SetColumn(_progress, 1);
        head.Children.Add(_progress);
        Grid.SetColumn(_close, 2);
        head.Children.Add(_close);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
        body.Children.Add(head);
        Grid.SetRow(_text, 1);
        body.Children.Add(_text);
        _card.Child = body;
        _card.Padding = new Thickness(16, 8, 10, 10);
        _card.BorderThickness = new Thickness(1.5);
        _card.ClipToBounds = true;
        Content = _card;
        ApplyTheme();
        ApplyLocalization();

        ThemeManager.Changed += OnThemeChanged;
        Localizer.Instance.PropertyChanged += OnLocalizerChanged;
        _slide.Tick += (_, _) => SlideTick();
        _hide.Tick += (_, _) => BeginHide();
        _waitTick.Tick += (_, _) => WaitTick();
        Closed += (_, _) =>
        {
            _slide.Stop();
            _hide.Stop();
            _waitTick.Stop();
            ThemeManager.Changed -= OnThemeChanged;
            Localizer.Instance.PropertyChanged -= OnLocalizerChanged;
        };
    }

    private static Color Parse(string? value, string fallback)
    {
        try { return Color.Parse(string.IsNullOrWhiteSpace(value) ? fallback : value!); }
        catch { return Color.Parse(fallback); }
    }

    private void OnThemeChanged() => ApplyTheme();
    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e) => ApplyLocalization();

    private static string CaptionKey(string kind) => kind switch
    {
        "stage2-wait" => "toast.stage2.waiting",
        "stage2-error" => "toast.stage2.error",
        "stage2-done" or "stage2-sent" => "toast.stage2.done",
        _ => "toast.stage2.receiving"
    };

    private void ApplyLocalization()
    {
        string caption = Localizer.Instance[CaptionKey(_kind)];
        _caption.Text = caption;
        Title = "SiaDesk — " + caption;
        ToolTip.SetTip(_close, Localizer.Instance["toast.stage2.close_tip"]);
    }

    private void ApplyTheme()
    {
        var t = ThemeManager.Current;
        var accent = _kind == "stage2-error" ? Parse(t.Alarm, "#DC2626") : Parse(t.Accent, "#2563EB");
        _text.Foreground = new SolidColorBrush(Parse(t.Text, "#16202A"));
        _caption.Foreground = new SolidColorBrush(accent);
        _card.Background = new SolidColorBrush(Parse(t.Panel, "#FFFFFF"));
        _card.BorderBrush = new SolidColorBrush(accent);
        _card.CornerRadius = new CornerRadius(Math.Max(0, t.CardRadius));
        _card.BorderThickness = new Thickness(Math.Max(1.5, t.CardBorderThickness));
        _progress.Foreground = new SolidColorBrush(accent);
        _progress.Background = new SolidColorBrush(Parse(t.PanelAlt, "#F2F5F9"));
        _progress.CornerRadius = new CornerRadius(Math.Clamp(t.CardRadius, 0, 6));
        _closeGlyph.Stroke = new SolidColorBrush(Parse(_closeHover ? t.Accent : t.Text, "#16202A"));
        _close.Background = _closeHover ? new SolidColorBrush(Parse(t.AccentSoft, "#E8F0FF")) : Brushes.Transparent;
        try
        {
            if (!string.IsNullOrWhiteSpace(t.UiFont))
            {
                var font = new FontFamily(t.UiFont);
                _text.FontFamily = font;
                _caption.FontFamily = font;
            }
        }
        catch { }
    }

    /// Обновить плашку. kind — stage2-wait/target/progress/done/error.
    public void Update(string kind, string text, int percent, bool busy)
    {
        _kind = kind;
        _busy = busy;
        _percent = Math.Clamp(percent, 0, 100);
        _text.Text = text ?? "";

        bool waiting = kind == "stage2-wait";
        double wantedHeight = waiting ? ToastHeight : ToastFullHeight;
        bool heightChanged = Math.Abs(Height - wantedHeight) > 0.01;
        Height = wantedHeight;
        _text.MaxHeight = waiting ? 40 : 58;
        if (waiting) BeginWaiting(); else StopWaiting();
        _close.IsVisible = !_busy;
        _progress.IsVisible = waiting || _busy;
        _progress.Value = waiting ? 100 : _percent;
        ApplyTheme();
        ApplyLocalization();
        _hide.Stop();

        if (kind == "stage2-done" || kind == "stage2-error")
        {
            _hide.Interval = TimeSpan.FromSeconds(kind == "stage2-error" ? 10 : 7);
            _hide.Start();
        }
        // stage2-target/progress: таймер скрытия не запускается, пока идёт активная передача.
        // stage2-wait: собственный плавный отсчёт 20 секунд и крестик ручной отмены.

        if (!IsVisible)
        {
            _placed = false;
            _hiding = false;
            _slide.Stop();
            Opacity = 0;
            Show();
            // Как в SiaAI-Status: дождёмся фактической раскладки и только потом ставим
            // окно к правому нижнему краю рабочей области (без перекрытия панели задач).
            Dispatcher.UIThread.Post(PlaceBottomRight, DispatcherPriority.Loaded);
        }
        else if (_hiding)
        {
            // Новый прогресс во время уезда — возвращаем плашку на место.
            _hiding = false;
            _slide.Stop();
            _step = Steps;
            if (_placed) RefreshTargetOnly();
        }
        else if (heightChanged && _placed)
        {
            // Ожидание 86 → передача 112: окно стало выше, поднимаем его,
            // сохраняя нижнее выравнивание по рабочей области.
            Dispatcher.UIThread.Post(RefreshTargetOnly, DispatcherPriority.Loaded);
        }
    }

    // ---------------------------------------------------------------- ожидание вставки 20 секунд

    private void BeginWaiting()
    {
        _waitSerial++;
        _waiting = true;
        _percent = 100;
        _progress.Value = 100;
        _waitUntil = Stopwatch.GetTimestamp() + WaitTicks;
        _waitTick.Stop();
        _waitTick.Start();
    }

    private void StopWaiting()
    {
        _waiting = false;
        _waitTick.Stop();
    }

    private void WaitTick()
    {
        if (!_waiting || !IsVisible)
        {
            _waitTick.Stop();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        long remainingTicks = _waitUntil - now;
        double value = Math.Clamp(remainingTicks * 100.0 / WaitTicks, 0, 100);
        _progress.Value = value;
        _percent = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        if (remainingTicks <= 0) DismissWaiting("timeout");
    }

    private void DismissWaiting(string reason)
    {
        if (!_waiting) return;
        bool hide = true;
        try { hide = Dismissed?.Invoke(reason) ?? true; } catch { hide = true; }
        _waiting = false;
        _waitTick.Stop();
        _close.IsVisible = false;
        if (!hide)
        {
            // Вставка уже принята сервисом: не закрываем окно и не показываем
            // ложный процент; следующий stage2-progress подхватит эту же плашку.
            return;
        }
        _percent = 0;
        _progress.Value = 0;
        _progress.IsVisible = false;
        if (IsVisible && _placed) BeginHide(); else Hide();
    }

    private void OnCloseClick()
    {
        if (_waiting) DismissWaiting("user");
        else BeginHide();
    }

    // ---------------------------------------------------------------- размещение и слайд

    private void PlaceBottomRight()
    {
        if (!IsVisible) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary
                     ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        _area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var scaling = screen?.Scaling ?? 1.0;
        var widthDip = Width;
        var heightDip = Height;
        var widthPx = (int)Math.Ceiling(widthDip * scaling);
        var heightPx = (int)Math.Ceiling(heightDip * scaling);
        var margin = (int)Math.Ceiling(16 * scaling);
        _targetX = _area.X + _area.Width - widthPx - margin;
        _targetY = _area.Y + _area.Height - heightPx - margin;
        _currentY = _targetY + SlidePixels;
        _step = 0;
        _placed = true;
        _hiding = false;
        Position = new PixelPoint(_targetX, _currentY);
        Opacity = 1;
        // Не забирает фокус у Проводника/другого приложения и не появляется в Alt+Tab.
        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
                SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        }
        catch { }
        _slide.Start();
    }

    /// Пересчитать нижний правый угол без нового выезда (высота сменилась 86 ↔ 112).
    private void RefreshTargetOnly()
    {
        if (!IsVisible || !_placed || _hiding) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary
                     ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        _area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var scaling = screen?.Scaling ?? 1.0;
        var widthPx = (int)Math.Ceiling(Width * scaling);
        var heightPx = (int)Math.Ceiling(Height * scaling);
        var margin = (int)Math.Ceiling(16 * scaling);
        _targetX = _area.X + _area.Width - widthPx - margin;
        _targetY = _area.Y + _area.Height - heightPx - margin;
        _currentY = _targetY;
        Position = new PixelPoint(_targetX, _currentY);
    }

    private void BeginHide()
    {
        _hide.Stop();
        if (!IsVisible || !_placed) return;
        _hiding = true;
        _step = 0;
        _close.IsVisible = false;
        _slide.Start();
    }

    private void SlideTick()
    {
        if (!_placed) return;
        if (_hiding)
        {
            _step++;
            var done = _step >= Steps;
            var t = Math.Min(_step, Steps);
            _currentY = _targetY + SlidePixels * t / Steps;
            Position = new PixelPoint(_targetX, _currentY);
            if (done)
            {
                _slide.Stop();
                _hiding = false;
                _placed = false;
                Hide();
            }
        }
        else
        {
            if (_step < Steps) _step++;
            _currentY = _targetY + SlidePixels * (Steps - _step) / Steps;
            Position = new PixelPoint(_targetX, _currentY);
            if (_step >= Steps) _slide.Stop();
        }
    }

    private static string Esc(string? text) => (text ?? "")
        .Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    private double RemainingMs => _waiting
        ? Math.Max(0, (_waitUntil - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency)
        : 0;

    /// Диагностика для /api/inspector/state: отдельное ли окно, Topmost, позиция, прогресс.
    public string StateJson()
    {
        long handle = 0;
        try { handle = TryGetPlatformHandle()?.Handle.ToInt64() ?? 0; } catch { }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return "\"toast_visible\":" + (IsVisible ? "true" : "false") +
               ",\"toast_topmost\":" + (Topmost ? "true" : "false") +
               ",\"toast_kind\":\"" + Esc(_kind) + "\"" +
               ",\"toast_caption\":\"" + Esc(_caption.Text) + "\"" +
               ",\"toast_busy\":" + (_busy ? "true" : "false") +
               ",\"toast_waiting\":" + (_waiting ? "true" : "false") +
               ",\"toast_wait_serial\":" + _waitSerial.ToString(inv) +
               ",\"toast_wait_seconds\":" + WaitSeconds +
               ",\"toast_wait_remaining_ms\":" + ((int)Math.Round(RemainingMs)).ToString(inv) +
               ",\"toast_bar_visible\":" + (_progress.IsVisible ? "true" : "false") +
               ",\"toast_percent\":" + _percent.ToString(inv) +
               ",\"toast_progress_value\":" + _progress.Value.ToString("0.###", inv) +
               ",\"toast_close_visible\":" + (_close.IsVisible ? "true" : "false") +
               ",\"toast_hiding\":" + (_hiding ? "true" : "false") +
               ",\"toast_text\":\"" + Esc(_text.Text) + "\"" +
               ",\"toast_x\":" + Position.X + ",\"toast_y\":" + Position.Y +
               ",\"toast_width\":" + (int)Math.Round(Bounds.Width) + ",\"toast_height\":" + (int)Math.Round(Bounds.Height) +
               ",\"toast_handle\":" + handle + ",\"toast_screen_workarea\":{\"x\":" + _area.X + ",\"y\":" + _area.Y + ",\"width\":" + _area.Width + ",\"height\":" + _area.Height + "}";
    }
}
