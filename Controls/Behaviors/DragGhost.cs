/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Settings;

namespace SiaDeskClient.Controls.Behaviors;

/// Призрак плитки, который летит за курсором во время перетаскивания.
/// Живёт во View: ни ViewModel, ни сервисы про него не знают.
///
/// Это своё маленькое окно, а не Popup с размещением «Pointer»: на экране с
/// масштабом Windows (125/150 %) попап считал точки как пиксели, и призрак
/// уезжал вперёд мыши. Здесь позиция берётся из физических координат курсора
/// (GetCursorPos) или из точки окна — один к одному, независимо от масштаба.
public static class DragGhost
{
    private static Window? _window;
    private static TextBlock? _text;
    private static Window? _owner;
    private static DispatcherTimer? _timer;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    public static void Show(Window owner, string title, Point pointer)
    {
        _owner = owner;

        _text ??= new TextBlock
        {
            FontSize = SiaUiFonts.Base,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 260
        };
        _text.Themed(TextBlock.ForegroundProperty, "FlTextBrush");
        _text.Themed(TextBlock.FontFamilyProperty, "FlUiFont");

        _text.Text = title;

        if (_window is null)
        {
            // Призрак — тоже часть SiaBlank: цвета берём из Fl-токенов,
            // рамка и радиус — из геометрии активной темы.
            var panel = new Border
            {
                Padding = new Thickness(10, 6, 10, 6),
                Opacity = 0.96,
                Child = _text
            };
            panel.Themed(Border.BackgroundProperty, "FlAccentSoftBrush");
            panel.Themed(Border.BorderBrushProperty, "FlAccentBrush");
            panel.Themed(Border.BorderThicknessProperty, "FlCardThickness");
            panel.Themed(Border.CornerRadiusProperty, "FlButtonRadius");

            _window = new Window
            {
                WindowDecorations = WindowDecorations.None,
                CanResize = false,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                Focusable = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Background = Brushes.Transparent,
                TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                Content = panel
            };

            _window.Show();

            // Не забирать фокус у перетаскивания и не попадать в Alt+Tab.
            var handle = _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
                SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        }
        else if (!_window.IsVisible)
        {
            _window.Show();
        }

        Move(pointer);

        // Во время системного перетаскивания обычные события мыши почти не приходят —
        // подстраховываемся физической позицией курсора.
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (_window is not { IsVisible: true }) return;
        if (!GetCursorPos(out var point)) return;

        _window.Position = new PixelPoint(point.X + 16, point.Y + 16);
    }

    /// Двигать призрак за курсором: точка окна → экранные пиксели.
    public static void Move(Point pointer)
    {
        if (_window is null || !_window.IsVisible || _owner is null) return;

        var screen = _owner.PointToScreen(pointer);
        _window.Position = new PixelPoint(screen.X + 16, screen.Y + 16);
    }

    public static void Hide()
    {
        _timer?.Stop();
        if (_window is { IsVisible: true }) _window.Hide();
        _owner = null;
    }
}
