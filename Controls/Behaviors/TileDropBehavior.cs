/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SiaDeskClient.ViewModels;

namespace SiaDeskClient.Controls.Behaviors;

/// Приём плитки в папку: окно принимает сброс, поведение находит папку под курсором
/// и зовёт MainViewModel.MoveDeviceAsync. Ручных словарей и статики в окне нет.
public static class TileDropBehavior
{
    private static Window? _window;

    /// Включить приём сброса на окне (зовётся из View один раз).
    public static void Enable(Window window)
    {
        _window = window;

        DragDrop.SetAllowDrop(window, true);
        window.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        window.AddHandler(DragDrop.DropEvent, OnDrop);
        window.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearHighlight(window));

        EnableEverywhere(window);
    }

    /// Новые контролы (плитки, папки) появляются после перерисовки — зовём ещё раз.
    public static void EnableEverywhere(Visual root)
    {
        if (root is Control control) DragDrop.SetAllowDrop(control, true);
        foreach (var child in root.GetVisualChildren()) EnableEverywhere(child);
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_window is null || _window.DataContext is not MainViewModel main) return;

        var point = e.GetPosition(_window);
        DragGhost.Move(point);

        var folder = FolderUnder(_window, point);
        var ownTile = !string.IsNullOrEmpty(e.DataTransfer.TryGetValue(TileDragBehavior.TileFormat));
        var ownFolder = !string.IsNullOrEmpty(e.DataTransfer.TryGetValue(TileDragBehavior.FolderFormat));

        Highlight(main, folder);

        // Плитку кладём только в папку; папку — в папку или в пустое место (тогда в корень).
        e.DragEffects = (ownTile && folder is not null) || ownFolder
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private static void OnDrop(object? sender, DragEventArgs e)
    {
        if (_window is null || _window.DataContext is not MainViewModel main) return;

        var folder = FolderUnder(_window, e.GetPosition(_window));
        Highlight(main, null);

        var folderId = e.DataTransfer.TryGetValue(TileDragBehavior.FolderFormat);
        if (!string.IsNullOrEmpty(folderId))
        {
            // Пустое место = корень книги.
            _ = main.MoveFolderAsync(folderId, folder?.Id ?? "");
            e.Handled = true;
            return;
        }

        var id = e.DataTransfer.TryGetValue(TileDragBehavior.TileFormat);
        if (folder is null || string.IsNullOrEmpty(id)) return;

        _ = main.MoveDeviceAsync(id, folder.Id);
        e.Handled = true;
    }

    /// Папка под точкой окна: ищем TreeViewItem по визуальному дереву.
    public static FolderViewModel? FolderAt(Window window, Point point) => FolderUnder(window, point);

    private static FolderViewModel? FolderUnder(Window window, Point point)
    {
        var hit = window.InputHitTest(point) as Visual;
        if (hit is null) return null;

        // Папка в дереве слева — TreeViewItem.
        var item = hit.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();
        if (item?.DataContext is FolderViewModel fromTree) return fromTree;

        // Папка-карточка справа: у неё тоже есть DataContext, и на неё можно бросить плитку.
        foreach (var visual in hit.GetSelfAndVisualAncestors())
            if (visual is Control { DataContext: FolderViewModel fromCard }) return fromCard;

        return null;
    }

    private static void Highlight(MainViewModel main, FolderViewModel? folder)
    {
        foreach (var known in Flatten(main)) known.IsDropTarget = ReferenceEquals(known, folder);
    }

    private static void ClearHighlight(Window window)
    {
        if (window.DataContext is MainViewModel main) Highlight(main, null);
    }

    private static System.Collections.Generic.IEnumerable<FolderViewModel> Flatten(MainViewModel main)
    {
        foreach (var root in main.Folders)
            foreach (var folder in Walk(root))
                yield return folder;
    }

    private static System.Collections.Generic.IEnumerable<FolderViewModel> Walk(FolderViewModel folder)
    {
        yield return folder;
        foreach (var child in folder.Children)
            foreach (var nested in Walk(child))
                yield return nested;
    }
}