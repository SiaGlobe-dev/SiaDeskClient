/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia;
using Avalonia.Controls;

namespace SiaDeskClient.Controls.Behaviors;

/// Держатель для attached-свойств: сам он ничего не делает, но нужен Avalonia
/// как владелец свойства (статический класс владельцем быть не может).
public sealed class AttachedHolders : AvaloniaObject
{
}