/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SiaDeskClient;

/// TextBlock с размытием: радиус приходит из привязки, а эффект пересобирается сам.
/// Обычный BlurEffect привязать нельзя — он не в дереве и DataContext ему не достаётся.
public sealed class BlurText : TextBlock
{
    public static readonly StyledProperty<double> BlurRadiusProperty =
        AvaloniaProperty.Register<BlurText, double>(nameof(BlurRadius));

    static BlurText()
    {
        BlurRadiusProperty.Changed.AddClassHandler<BlurText>((text, _) => text.Apply());
    }

    public double BlurRadius
    {
        get => GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    private void Apply()
    {
        var radius = BlurRadius;
        Effect = radius >= 0.2 ? new BlurEffect { Radius = radius } : null;
    }
}
