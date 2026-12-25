/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Models;

/// Монитор удалённого ПК: номер, имя и размер в пикселях.
public sealed class MonitorInfo
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsPrimary { get; init; }

    public string Title => IsPrimary
        ? "Монитор " + Index + " (основной) — " + Width + "×" + Height
        : "Монитор " + Index + " — " + Width + "×" + Height;

    /// Подпись для списка выбора: «Все мониторы» — это тоже выбор (номер 0).
    public string DisplayTitle => Index == 0 ? "Все мониторы" : Title;
}