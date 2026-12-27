/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SiaGlobe.UI.Kit.Theming;

namespace SiaDeskClient.Controls.Converters;

/// Цвета в ките настроек хранятся строками: разбираем их с запасным значением.
internal static class Colors2
{
    public static Color Parse(string value, string fallback)
        => Color.TryParse(value, out var color) ? color : Color.Parse(fallback);
}

/// Цвет кружка связи: зелёный — в сети, красный — нет, серый — не проверяли.
public sealed class OnlineToBrushConverter : IValueConverter
{
    public static readonly OnlineToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new SolidColorBrush(Color.Parse(value switch
        {
            true => SiaThemeRuntime.Current.Green,
            false => SiaThemeRuntime.Current.Alarm,
            _ => SiaThemeRuntime.Current.Muted
        }));

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Рамка выбранной плитки: цвет кнопок, иначе — цвет рамки карточек.
public sealed class SelectedToBrushConverter : IValueConverter
{
    public static readonly SelectedToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return new SolidColorBrush(Color.Parse(value is true ? SiaThemeRuntime.Current.Accent : SiaThemeRuntime.Current.Line));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Толщина рамки: выбранная плитка — толще на 2.
public sealed class SelectedToThicknessConverter : IValueConverter
{
    public static readonly SelectedToThicknessConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var border = Math.Max(1, SiaThemeRuntime.Current.CardBorderThickness);
        return new Thickness(value is true ? border + 2 : border);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Байты снимка → картинка. Нет снимка — пусто (место под снимок всё равно есть).
public sealed class BytesToImageConverter : IValueConverter
{
    public static readonly BytesToImageConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        try
        {
            if (value is not byte[] bytes || bytes.Length == 0) return null;
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Обратная величина масштаба для LayoutTransformControl (1.0 = 100 %).
public sealed class ZoomToTransformConverter : IValueConverter
{
    public static readonly ZoomToTransformConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var zoom = value is double d ? d : 1.0;
        return new ScaleTransform(zoom, zoom);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
/// Подсветка папки, над которой тащат плитку: мягкий цвет кнопок.
public sealed class DropTargetToBrushConverter : IValueConverter
{
    public static readonly DropTargetToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true
            ? new SolidColorBrush(Color.Parse(SiaThemeRuntime.Current.AccentSoft))
            : Avalonia.Media.Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Инверсия логического значения: показать один из двух значков доступа.
public sealed class InverseBoolConverter : IValueConverter
{
    public static readonly InverseBoolConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;
}
