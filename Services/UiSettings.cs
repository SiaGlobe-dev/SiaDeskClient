/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using SiaDeskClient.Services;
using SiaSettingsKit;

namespace SiaDeskClient.Services;

/// Оформление из кита: шрифт и масштаб. Программа не держит свои числа —
/// A+/A− и вкладка «Оформление» меняют одно значение, а View перерисовывается.
public interface IUiSettingsService
{
    int FontSize { get; }
    double Zoom { get; }

    /// Во сколько раз шрифт больше базового (20) — на это умножаем размеры формы.
    double Scale { get; }

    event Action? Changed;

    void StepFontSize(int delta);
    void StepZoom(double delta);
    void Reload();
}

/// Единый минимум оформления из ui.json. Ни один контрол не рисует шрифт
/// меньше базового fontSize: помощник читает кит и поднимает любое значение.
public static class UiFonts
{
    public static double Base
    {
        get
        {
            try
            {
                return Math.Max(20, SettingsKit.Current.FontSize);
            }
            catch
            {
                return 20;
            }
        }
    }

    public static double AtLeast(double size) => Math.Max(size, Base);
}

public sealed class SiaUiSettingsService : IUiSettingsService
{
    public SiaUiSettingsService()
    {
        SettingsKit.Changed += _ => Changed?.Invoke();
    }

    public int FontSize => (int)Math.Round(SettingsKit.Current.FontSize);

    public double Zoom => SettingsKit.Current.Zoom;

    public double Scale => Math.Max(0.8, FontSize / 20.0);

    public event Action? Changed;

    public void StepFontSize(int delta) => SettingsKit.StepFontSize(delta);

    public void StepZoom(double delta) => SettingsKit.StepZoom(delta);

    public void Reload() => SettingsKit.Load(AppContext.BaseDirectory);
}