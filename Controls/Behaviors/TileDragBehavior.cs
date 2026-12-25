/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SiaDeskClient.ViewModels;

namespace SiaDeskClient.Controls.Behaviors;

/// Перетаскивание плитки: attached-свойство на корне карточки.
/// Логику переноса знает ViewModel — поведение только показывает призрак и зовёт DragDrop.
public static class TileDragBehavior
{
    /// Формат данных, по которому при сбросе узнаём свою плитку.
    public static readonly DataFormat<string> TileFormat = DataFormat.CreateStringApplicationFormat("SiaDeskTile");

    /// Формат данных для папки: тянем папку дерева в другую папку или в корень.
    public static readonly DataFormat<string> FolderFormat = DataFormat.CreateStringApplicationFormat("SiaDeskFolder");

    private static bool _busy;

    public static readonly AttachedProperty<bool> IsSourceProperty =
        AvaloniaProperty.RegisterAttached<AttachedHolders, Control, bool>("IsSource");

    public static void SetIsSource(Control control, bool value) => control.SetValue(IsSourceProperty, value);
    public static bool GetIsSource(Control control) => control.GetValue(IsSourceProperty);

    static TileDragBehavior()
    {
        IsSourceProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is true) Attach(control);
        });
    }

    private static void Attach(Control control)
    {
        var start = new Point();
        var pressed = false;
        PointerPressedEventArgs? pressedArgs = null;

        control.PointerPressed += (_, e) =>
        {
            if (_busy) return;
            if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;

            pressed = true;
            pressedArgs = e;
            start = e.GetPosition(control);

            if (control.DataContext is DeviceItemViewModel device)
                if (control.FindAncestorOfType<Window>() is { } window)
                    window.DataContextAsMain()?.SelectDevice(device);
        };

        control.PointerMoved += (_, e) =>
        {
            if (!pressed || _busy || pressedArgs is null) return;
            if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;

            var now = e.GetPosition(control);
            if (Math.Abs(now.X - start.X) < 6 && Math.Abs(now.Y - start.Y) < 6) return;

            pressed = false;
            var args = pressedArgs;
            pressedArgs = null;

            if (control.DataContext is DeviceItemViewModel device)
                _ = StartAsync(control, device, args);
            else if (control.DataContext is FolderViewModel folder)
                _ = StartFolderAsync(control, folder, args);
        };

        control.PointerReleased += (_, _) => pressed = false;
        control.PointerCaptureLost += (_, _) => pressed = false;
    }

    private static async Task StartFolderAsync(Control source, FolderViewModel folder, PointerPressedEventArgs e)
    {
        if (source.FindAncestorOfType<Window>() is not { } window) return;
        if (folder.IsRoot) return;

        _busy = true;
        DragGhost.Show(window, folder.Name, e.GetPosition(window));
        source.Opacity = 0.4;

        using var data = new DataTransfer();
        data.Add(DataTransferItem.Create(FolderFormat, folder.Id));
        data.Add(DataTransferItem.CreateText(folder.Name));

        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        catch
        {
            // Отмена перетаскивания — не ошибка программы.
        }
        finally
        {
            DragGhost.Hide();
            source.Opacity = 1.0;
            _busy = false;
        }
    }

    private static async Task StartAsync(Control source, DeviceItemViewModel device, PointerPressedEventArgs e)
    {
        if (source.FindAncestorOfType<Window>() is not { } window) return;

        _busy = true;
        DragGhost.Show(window, device.Name, e.GetPosition(window));
        source.Opacity = 0.4;

        using var data = new DataTransfer();
        data.Add(DataTransferItem.Create(TileFormat, device.Id));
        data.Add(DataTransferItem.CreateText(device.Name));

        try
        {
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        catch
        {
            // Отмена перетаскивания — не ошибка программы.
        }
        finally
        {
            DragGhost.Hide();
            source.Opacity = 1.0;
            _busy = false;
        }
    }
}

/// Мелкий помощник: достать MainViewModel из DataContext окна.
internal static class WindowContext
{
    public static MainViewModel? DataContextAsMain(this Window window) => window.DataContext as MainViewModel;
}