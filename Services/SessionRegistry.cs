/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using Avalonia.Controls;

namespace SiaDeskClient.Services;

/// Открытые окна приложения — через сервис, а не статикой окон:
/// окна не должны помнить друг о друге статическими полями.
public interface ISessionRegistry
{
    /// Текущее окно сессии (null — сессия не открыта).
    Window? Current { get; set; }

    /// К этому ПК уже открыто окно? Тогда поднимаем его: один ПК — одно подключение.
    bool TryActivate(string host, int port);

    /// Запомнить открытое окно подключения (адрес ПК — ключ).
    void Register(string host, int port, Window window);

    /// Окно закрылось — адрес свободен для нового подключения.
    void Unregister(Window window);
}

public sealed class SessionRegistry : ISessionRegistry
{
    // Одно живое окно на адрес: host:port. Повторный клик по плитке поднимает его.
    private readonly Dictionary<string, Window> _open = new(StringComparer.OrdinalIgnoreCase);

    public Window? Current { get; set; }

    public bool TryActivate(string host, int port)
    {
        var key = Key(host, port);
        if (!_open.TryGetValue(key, out var window)) return false;

        if (window is null)
        {
            _open.Remove(key);
            return false;
        }

        // Поднимаем открытое окно так же, как ярлык поднимает главное окно программы.
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        Current = window;
        return true;
    }

    public void Register(string host, int port, Window window)
    {
        _open[Key(host, port)] = window;
        Current = window;
    }

    public void Unregister(Window window)
    {
        string? found = null;
        foreach (var pair in _open)
        {
            if (!ReferenceEquals(pair.Value, window)) continue;
            found = pair.Key;
            break;
        }

        if (found is not null) _open.Remove(found);
        if (ReferenceEquals(Current, window)) Current = null;
    }

    private static string Key(string host, int port) => (host ?? "").Trim().ToLowerInvariant() + ":" + port;
}
