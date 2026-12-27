/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient.Services;

/// Что нужно окну сессии: адрес, вход и режим доступа. Пароль приходит уже открытым
/// (его расшифровал ISecretStore) и живёт только до создания окна.
public sealed record SessionRequest(
    string DeviceName, string Host, int Port, string Login, string Password, string DeviceKey, bool FullAccess,
    bool Stretch = false);

/// Строка списка команд (трей-меню сессии и форма команд внутри окна).
public sealed record CommandItem(string Title, string Command);

/// Все окна-диалоги за одним интерфейсом: ViewModel не создаёт окна сама.
/// Формы сессии (связь, команды, квадраты, передача) окон не открывают — они живут
/// внутри окна подключения; здесь остались только общие диалоги программы.
public interface IDialogService
{
    Task<string?> AskTextAsync(string title, string prompt, string value);
    Task<bool> ConfirmAsync(string title, string text);

    /// Выбор файлов и папки — тоже диалог, поэтому живёт здесь, а не в ViewModel.
    Task<IReadOnlyList<string>> PickFilesAsync(string title);
    Task<string> PickFolderAsync(string title);

    void ShowSettings();
    void ShowTileSettings();
    /// changed — что сделать после сохранения или удаления (форма живёт отдельно от списка).
    void ShowConnectionForm(string deviceId, string folderId = "", Action? changed = null);
    void ShowSession(SessionRequest request);
}

public sealed class AvaloniaDialogService : IDialogService
{
    private readonly ISessionRegistry _sessions;

    public AvaloniaDialogService(ISessionRegistry sessions) => _sessions = sessions;

    /// Владелец диалога — главное окно приложения. Окно выбирается здесь, а не в ViewModel.
    private static Window Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
        ?? throw new InvalidOperationException("нет главного окна");

    public Task<string?> AskTextAsync(string title, string prompt, string value)
        => Dialogs.AskText(Owner, title, prompt, value);

    public Task<bool> ConfirmAsync(string title, string text)
        => Dialogs.Confirm(Owner, title, text);

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title)
    {
        var paths = new List<string>();

        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true
        });

        foreach (var file in files)
        {
            var path = file.Path.LocalPath;
            if (File.Exists(path)) paths.Add(path);
        }

        return paths;
    }

    public async Task<string> PickFolderAsync(string title)
    {
        var folders = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].Path.LocalPath : "";
    }

    public void ShowSettings()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var shell = desktop.MainWindow as SiaShellWindow
                        ?? desktop.Windows.OfType<SiaShellWindow>().FirstOrDefault();
            if (shell is not null)
            {
                shell.OpenSettings();
                return;
            }
        }
        Program.Log("настройки: shell ещё не создан");
    }

    public void ShowTileSettings() => new TileSettingsWindow().Show(Owner);

    /// Форма подключения сама читает книгу: правит запись по id (пустой id — новая).
    /// folderId — папка, в которой стоит человек: новая плитка попадёт туда же.
    public void ShowConnectionForm(string deviceId, string folderId = "", Action? changed = null)
    {
        try
        {
            Program.Log("форма подключения: создаю окно");
            var form = new ConnectionForm(ConnPath(), deviceId, folderId, changed);

            // Показываем поверх главного окна: без владельца форма открывалась ЗА ним,
            // и казалось, что кнопка «＋» ничего не делает.
            form.Show(Owner);
            form.Activate();

            Program.Log("форма подключения: окно показано");
        }
        catch (Exception ex)
        {
            Program.Log("форма подключения: " + ex);
        }
    }

    public void ShowSession(SessionRequest request)
    {
        // Один ПК — одно подключение: окно к этому адресу уже открыто — поднимаем его,
        // второго окна и второй сессии к тому же ПК не заводим.
        if (_sessions.TryActivate(request.Host, request.Port))
        {
            Program.Log("подключение: окно к " + request.Host + " уже открыто — поднял его");
            return;
        }

        new SessionWindow(
            request.Host, request.Port, request.Login, request.Password, request.DeviceKey,
            request.FullAccess ? "full" : "view", request.DeviceName, request.Stretch).Show();
    }

    private static string ConnPath() => Path.Combine(AppContext.BaseDirectory, "siadesk_connections.json");
}
