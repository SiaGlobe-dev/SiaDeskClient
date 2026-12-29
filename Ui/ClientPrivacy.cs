/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Text.Json.Nodes;
using SiaGlobe.UI.Kit;

namespace SiaDeskClient.Ui;

/// <summary>
/// Единый положительный смысл приватности SiaGlobe.UI.Standard: showSensitive=false —
/// чувствительные данные скрыты (маска включена), true — пользователь сам разрешил показ.
/// Доменный <see cref="TileSettings.Mask"/> остаётся инверсным зеркалом для существующего кода.
/// </summary>
public static class ClientPrivacy
{
    public const string OptionId = "showSensitive";

    public static bool IsShown(SiaUiRuntime runtime)
    {
        try
        {
            return runtime.GetOptionValue(OptionId) is JsonValue value &&
                   value.TryGetValue<bool>(out bool shown) && shown;
        }
        catch
        {
            return false;
        }
    }

    public static bool Hidden(SiaUiRuntime runtime) => !IsShown(runtime);

    /// <summary>Первый запуск после обновления: старый tiles.mask переносится в showSensitive.</summary>
    public static void EnsureOption(SiaUiRuntime runtime)
    {
        if (runtime.State.Options.ContainsKey(OptionId)) return;
        runtime.SetOptionValue(OptionId, JsonValue.Create(!TileSettings.Mask));
    }

    public static void SyncMaskFromRuntime(SiaUiRuntime runtime)
    {
        bool masked = !IsShown(runtime);
        if (TileSettings.Mask == masked) return;
        TileSettings.Mask = masked;
        TileSettings.Save();
        TileSettings.Changed?.Invoke();
    }

    public static void SyncOptionFromMask(SiaUiRuntime runtime)
    {
        bool shown = !TileSettings.Mask;
        if (runtime.State.Options.ContainsKey(OptionId) && IsShown(runtime) == shown) return;
        runtime.SetOptionValue(OptionId, JsonValue.Create(shown));
    }

    public static void SetShown(SiaUiRuntime runtime, bool shown)
    {
        runtime.SetOptionValue(OptionId, JsonValue.Create(shown));
        SyncMaskFromRuntime(runtime);
    }

    public static void SetMasked(SiaUiRuntime runtime, bool masked) => SetShown(runtime, !masked);
}
