/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit.Controls;

namespace SiaDeskClient;

/// Карта «умных квадратов» — слой поверх удалённого экрана.
///
/// Рисует ровно то, что реально обрабатывает сервер:
///   • сетку плиток (размер плитки приходит от сервера, а не считается на клиенте);
///   • вспышку каждой изменившейся плитки — она горит ~1,5 с и гаснет.
///
/// Свою вспышку плитка получает в момент, когда клиент её нарисовал, поэтому
/// на экране видно, какие квадраты «сработали» прямо сейчас (например, часы
/// с секундами внизу экрана вспыхивают раз в секунду).
public sealed class SquaresMap : Control
{
    /// Сколько миллисекунд горит квадрат после изменения. Короче секунды —
    /// чтобы квадрат успевал явно «мигнуть» (часы с секундами меняются раз в секунду).
    private const int LifeMs = 700;

    private sealed class Flash
    {
        public int X, Y, W, H;
        public long Stamp;
    }

    private readonly List<Flash> _marks = new();
    private readonly Dictionary<(int X, int Y, int W, int H), Flash> _byKey = new();
    private readonly DispatcherTimer _timer;

    // Кисти — из Fl-токенов активной темы: VECTRA-9 / KIBER-7 / LUMA-1
    // меняют карту сразу, без пересоздания контрола.
    private static readonly StyledProperty<IBrush?> AccentTokenProperty =
        AvaloniaProperty.Register<SquaresMap, IBrush?>("AccentToken");

    private static readonly StyledProperty<IBrush?> WarnTokenProperty =
        AvaloniaProperty.Register<SquaresMap, IBrush?>("WarnToken");

    private static readonly StyledProperty<IBrush?> AlarmTokenProperty =
        AvaloniaProperty.Register<SquaresMap, IBrush?>("AlarmToken");

    /// Показывать сетку квадратов.
    public bool ShowGrid { get; set; } = true;

    /// Показывать вспышки изменившихся квадратов. Сетку можно оставить,
    /// а подсветку выключить отдельным чекбоксом.
    public bool ShowMarks { get; set; } = true;

    public SquaresMap()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;

        this.Themed(AccentTokenProperty, "FlAccentBrush");
        this.Themed(WarnTokenProperty, "FlWarnBrush");
        this.Themed(AlarmTokenProperty, "FlAlarmBrush");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == AccentTokenProperty ||
            change.Property == WarnTokenProperty ||
            change.Property == AlarmTokenProperty)
        {
            InvalidateVisual();
        }
    }

    /// Ширина и высота удалённого кадра в пикселях.
    public int SrcWidth { get; private set; }
    public int SrcHeight { get; private set; }
    public int TileW { get; private set; }
    public int TileH { get; private set; }

    /// Как кадр растянут в окне: Uniform — с полями, Fill — на всю область.
    public Stretch Mode { get; set; } = Stretch.Uniform;

    /// Кадр и сетка пришли с сервера — запомнить и перерисовать.
    public void SetFrame(int width, int height, int tileW, int tileH)
    {
        if (SrcWidth == width && SrcHeight == height && TileW == tileW && TileH == tileH) return;
        SrcWidth = Math.Max(0, width);
        SrcHeight = Math.Max(0, height);
        TileW = Math.Max(0, tileW);
        TileH = Math.Max(0, tileH);
        Clear();
    }

    /// Изменилась плитка — зажечь квадрат в этот момент.
    public void Mark(int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return;

        var key = (x, y, w, h);
        var now = Environment.TickCount64;

        if (_byKey.TryGetValue(key, out var mark))
        {
            mark.Stamp = now;
        }
        else
        {
            mark = new Flash { X = x, Y = y, W = w, H = h, Stamp = now };
            _byKey[key] = mark;
            _marks.Add(mark);
        }

        InvalidateVisual();
    }

    /// Погасить все квадраты (смена сетки, обрыв связи).
    public void Clear()
    {
        _marks.Clear();
        _byKey.Clear();
        InvalidateVisual();
    }

    private void Tick()
    {
        if (_marks.Count == 0) return;

        var now = Environment.TickCount64;
        for (var i = _marks.Count - 1; i >= 0; i--)
        {
            var m = _marks[i];
            if (now - m.Stamp <= LifeMs) continue;
            _byKey.Remove((m.X, m.Y, m.W, m.H));
            _marks.RemoveAt(i);
        }

        // Пока квадраты горят — перерисовываем каждый тик, чтобы шло затухание.
        InvalidateVisual();
    }

    /// Как именно кадр лёг в область: масштаб по осям и смещение.
    /// Uniform — поля по краям, Fill — растянут на всю область (масштабы разные),
    /// UniformToFill — заполняет с обрезкой.
    public readonly record struct Fit(double Sx, double Sy, double Left, double Top);

    public static Fit Map(Rect area, int srcWidth, int srcHeight, Stretch mode)
    {
        if (srcWidth <= 0 || srcHeight <= 0 || area.Width < 1 || area.Height < 1) return new Fit(0, 0, 0, 0);

        switch (mode)
        {
            case Stretch.Fill:
                var fx = area.Width / srcWidth;
                var fy = area.Height / srcHeight;
                return new Fit(fx, fy, 0, 0);

            case Stretch.UniformToFill:
                var a = Math.Max(area.Width / srcWidth, area.Height / srcHeight);
                return new Fit(a, a, (area.Width - srcWidth * a) / 2.0, (area.Height - srcHeight * a) / 2.0);

            default:
                var b = Math.Min(area.Width / srcWidth, area.Height / srcHeight);
                return new Fit(b, b, (area.Width - srcWidth * b) / 2.0, (area.Height - srcHeight * b) / 2.0);
        }
    }

    /// Пересчитать точку окна в пиксель удалённого кадра. Нужно управлению мышью:
    /// при Uniform картинка вписана с полями, при Fill — растянута по обеим осям.
    /// Область передаём снаружи: карта может быть скрыта, а её размер тогда ноль.
    public static bool MapPoint(Point local, Rect area, int srcWidth, int srcHeight, Stretch mode, out int fx, out int fy)
    {
        fx = fy = 0;
        if (srcWidth <= 1 || srcHeight <= 1 || area.Width < 2 || area.Height < 2) return false;

        var fit = Map(area, srcWidth, srcHeight, mode);
        if (fit.Sx <= 0 || fit.Sy <= 0) return false;

        var w = srcWidth * fit.Sx;
        var h = srcHeight * fit.Sy;

        if (local.X < fit.Left || local.Y < fit.Top || local.X >= fit.Left + w || local.Y >= fit.Top + h) return false;

        fx = Math.Clamp((int)Math.Round((local.X - fit.Left) / fit.Sx), 0, srcWidth - 1);
        fy = Math.Clamp((int)Math.Round((local.Y - fit.Top) / fit.Sy), 0, srcHeight - 1);
        return true;
    }

    /// То же по своим границам (когда карта видима).
    public bool TryFramePoint(Point local, out int fx, out int fy) =>
        MapPoint(local, Bounds, SrcWidth, SrcHeight, Mode, out fx, out fy);

    public override void Render(DrawingContext context)
    {
        var area = Bounds;
        if (SrcWidth <= 0 || SrcHeight <= 0 || area.Width < 2 || area.Height < 2) return;

        // Считаем тот же прямоугольник, что заняло изображение: иначе сетка «уедет»
        // при растянутом (Fill) кадре.
        var fit = Map(area, SrcWidth, SrcHeight, Mode);
        if (fit.Sx <= 0 || fit.Sy <= 0) return;

        var left = fit.Left;
        var top = fit.Top;
        var w = SrcWidth * fit.Sx;
        var h = SrcHeight * fit.Sy;

        var accent = ColorOf(GetValue(AccentTokenProperty));
        var warn = ColorOf(GetValue(WarnTokenProperty));
        var alarm = ColorOf(GetValue(AlarmTokenProperty));
        var gridPen = new Pen(new SolidColorBrush(Fade(accent, 115.0 / 255.0)), 1);
        var framePen = new Pen(new SolidColorBrush(Fade(accent, 210.0 / 255.0)), 1.5);

        // Сетка: линии по реальному размеру плитки, который прислал сервер.
        if (ShowGrid && TileW > 0 && TileH > 0)
        {
            for (var x = TileW; x < SrcWidth; x += TileW)
            {
                var px = Math.Round(left + x * fit.Sx) + 0.5;
                context.DrawLine(gridPen, new Point(px, top), new Point(px, top + h));
            }

            for (var y = TileH; y < SrcHeight; y += TileH)
            {
                var py = Math.Round(top + y * fit.Sy) + 0.5;
                context.DrawLine(gridPen, new Point(left, py), new Point(left + w, py));
            }
        }

        // Рамка кадра — видно границы удалённого экрана на чёрном фоне.
        context.DrawRectangle(null, framePen, new Rect(left, top, w, h));

        // Вспышки изменившихся плиток с затуханием.
        if (!ShowMarks) return;
        var now = Environment.TickCount64;
        foreach (var m in _marks)
        {
            var age = Math.Clamp((now - m.Stamp) / (double)LifeMs, 0.0, 1.0);
            var fade = 1.0 - age;

            // Только контур: заливка не должна закрывать картинку, как в Lab.
            var fill = new SolidColorBrush(Fade(warn, 24.0 * fade / 255.0));
            var stroke = new Pen(new SolidColorBrush(Fade(alarm, 245.0 * fade / 255.0)), 2);

            var r = new Rect(
                left + m.X * fit.Sx,
                top + m.Y * fit.Sy,
                m.W * fit.Sx,
                m.H * fit.Sy);

            context.DrawRectangle(fill, stroke, r);
        }
    }

    private static Color ColorOf(IBrush? brush)
        => brush is ISolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static Color Fade(Color color, double factor)
        => Color.FromArgb(
            (byte)Math.Clamp(Math.Round(color.A * factor), 0, 255),
            color.R,
            color.G,
            color.B);
}
