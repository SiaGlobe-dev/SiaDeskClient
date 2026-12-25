/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Ui;

namespace SiaDeskClient;

/// Всплывающее окно приёма файлов с сервера (этап 2, направление Server → Client).
/// Отдельное Topmost-окно без рамки и без кнопки на панели задач: живёт независимо
/// от SessionWindow/MainWindow, поэтому видно и при свёрнутом клиенте/в трее.
/// По образцу StatusToast из SiaAI-Status: выезжает снизу справа, цвета/шрифт/
/// скругления берёт из активной темы SiaDesk, после «Готово» уезжает обратно.
/// Пока идёт приём или ожидание вставки, окно не прячется по таймеру.
public sealed class Stage2ReceiveToast : Window
{
    private const double ToastWidth = 900;
    private const double ToastHeight = 112;
    private const int Steps = 14;
    private const int SlidePixels = 120;
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    private readonly TextBlock _text = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 58,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brushes.Black,
        ClipToBounds = true
    };
    private readonly ProgressBar _progress = new()
    {
        Height = 6,
        Minimum = 0,
        Maximum = 100,
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly Border _card = new();
    private readonly DispatcherTimer _slide = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _hide = new();
    private string _kind = "stage2-progress";
    private bool _busy;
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
        IsHitTestVisible = false;
        Topmost = true;
        Width = ToastWidth;
        Height = ToastHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Opacity = 0;

        var stack = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_text);
        stack.Children.Add(_progress);
        _card.Child = stack;
        _card.Padding = new Thickness(18, 10, 18, 10);
        _card.BorderThickness = new Thickness(1.5);
        _card.ClipToBounds = true;
        Content = _card;
        ApplyTheme();

        ThemeManager.Changed += OnThemeChanged;
        _slide.Tick += (_, _) => SlideTick();
        _hide.Tick += (_, _) => BeginHide();
    }

    private static Color Parse(string? value, string fallback)
    {
        try { return Color.Parse(string.IsNullOrWhiteSpace(value) ? fallback : value!); }
        catch { return Color.Parse(fallback); }
    }

    private void OnThemeChanged() => ApplyTheme();

    private void ApplyTheme()
    {
        var t = ThemeManager.Current;
        var accent = _kind == "stage2-error" ? Parse(t.Alarm, "#DC2626") : Parse(t.Accent, "#2563EB");
        _text.Foreground = new SolidColorBrush(Parse(t.Text, "#16202A"));
        _card.Background = new SolidColorBrush(Parse(t.Panel, "#FFFFFF"));
        _card.BorderBrush = new SolidColorBrush(accent);
        _card.CornerRadius = new CornerRadius(Math.Max(0, t.CardRadius));
        _card.BorderThickness = new Thickness(Math.Max(1.5, t.CardBorderThickness));
        _progress.Foreground = new SolidColorBrush(accent);
        _progress.Background = new SolidColorBrush(Parse(t.PanelAlt, "#F2F5F9"));
        _progress.CornerRadius = new CornerRadius(Math.Clamp(t.CardRadius, 0, 6));
        try
        {
            if (!string.IsNullOrWhiteSpace(t.UiFont)) _text.FontFamily = new FontFamily(t.UiFont);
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
        _progress.IsVisible = busy;
        _progress.Value = _percent;
        ApplyTheme();
        _hide.Stop();

        if (kind == "stage2-done" || kind == "stage2-error")
        {
            _hide.Interval = TimeSpan.FromSeconds(kind == "stage2-error" ? 10 : 7);
            _hide.Start();
        }
        // stage2-wait: ждём Ctrl+V столько, сколько нужно человеку. stage2-target/progress:
        // таймер скрытия не запускается, пока идёт активная передача.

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
            if (_placed) Position = new PixelPoint(_targetX, _targetY);
        }
    }

    private void PlaceBottomRight()
    {
        if (!IsVisible) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary
                     ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        _area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var scaling = screen?.Scaling ?? 1.0;
        var widthDip = Bounds.Width > 1 ? Bounds.Width : Width;
        var heightDip = Bounds.Height > 1 ? Bounds.Height : Height;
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

    private void BeginHide()
    {
        _hide.Stop();
        if (!IsVisible || !_placed) return;
        _hiding = true;
        _step = 0;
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

    /// Диагностика для /api/inspector/state: отдельное ли окно, Topmost, позиция, прогресс.
    public string StateJson()
    {
        long handle = 0;
        try { handle = TryGetPlatformHandle()?.Handle.ToInt64() ?? 0; } catch { }
        return "\"toast_visible\":" + (IsVisible ? "true" : "false") +
               ",\"toast_topmost\":" + (Topmost ? "true" : "false") +
               ",\"toast_busy\":" + (_busy ? "true" : "false") +
               ",\"toast_bar_visible\":" + (_progress.IsVisible ? "true" : "false") +
               ",\"toast_hiding\":" + (_hiding ? "true" : "false") +
               ",\"toast_percent\":" + _percent.ToString(System.Globalization.CultureInfo.InvariantCulture) +
               ",\"toast_text\":\"" + Esc(_text.Text) + "\"" +
               ",\"toast_x\":" + Position.X + ",\"toast_y\":" + Position.Y +
               ",\"toast_width\":" + (int)Math.Round(Bounds.Width) + ",\"toast_height\":" + (int)Math.Round(Bounds.Height) +
               ",\"toast_handle\":" + handle + ",\"toast_screen_workarea\":{\"x\":" + _area.X + ",\"y\":" + _area.Y + ",\"width\":" + _area.Width + ",\"height\":" + _area.Height + "}";
    }
}
