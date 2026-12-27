/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Text.Json.Nodes;
using SiaGlobe.UI.Kit;

namespace SiaDeskClient;

/// Общие настройки плиток: живут рядом с программой.
public static class TileSettings
{
    private static bool _legacyShowInstanceIds = true;
    public static int Width { get; set; } = 240;
    public static bool ShowPort { get; set; } = true;
    public static bool ShowButtons { get; set; } = true;

    /// Отступ между плитками (половина визуального зазора: карточки стоят с двух сторон).
    public static int Spacing { get; set; } = 7;

    /// Показывать на плитке название папки, в которой эта плитка лежит.
    /// В общем списке («Все компьютеры») рядом стоят машины из разных папок,
    /// и без подписи не видно, откуда какая.
    public static bool ShowFolderName { get; set; }

    /// Размытие IP на плитке (0 — чётко).
    public static int IpBlur { get; set; }

    /// Размытие порта на плитке.
    public static int PortBlur { get; set; }

    /// Размытие внешнего и локального IP в шапке.
    public static int HeaderIpBlur { get; set; }

    /// Маска вместо размытия: вместо адресов показываются заглушки.
    /// SiaGlobe.UI.Standard, ICON-004-1: состояние по умолчанию — данные скрыты.
    public static bool Mask { get; set; } = true;

    /// Показывать полосу с номерами клиента и сервера под шапкой.
    /// Канонический источник — SiaUiRuntime.State.Options["showInstanceIds"];
    /// без runtime используется значение legacy config.json.tiles для миграции/DI.
    public static bool ShowInstanceIds
    {
        get
        {
            var runtime = SiaUiBootstrap.Current;
            if (runtime is not null)
            {
                try
                {
                    var value = runtime.GetOptionValue("showInstanceIds");
                    if (value is JsonValue boolValue && boolValue.TryGetValue<bool>(out bool result)) return result;
                }
                catch { }
            }
            return _legacyShowInstanceIds;
        }
        set
        {
            _legacyShowInstanceIds = value;
            var runtime = SiaUiBootstrap.Current;
            if (runtime is null) return;
            try
            {
                runtime.SetOptionValue("showInstanceIds", JsonValue.Create(value));
            }
            catch (Exception error)
            {
                Program.Log("опция showInstanceIds: " + error.Message);
            }
        }
    }

    /// Как часто проверять связь с ПК (секунды).
    public static int PingSeconds { get; set; } = 30;

    /// Плитки нужно перерисовать.
    public static Action? Changed { get; set; }

    /// Изменилась частота проверки связи — форму перезапустить по таймеру.
    public static Action<int>? PingChanged { get; set; }

    /// Прочитать настройки плиток из config.json при запуске.
    public static void Load()
    {
        var tiles = ClientConfig.GetTiles();
        Width = tiles.Width;
        Spacing = tiles.Spacing;
        ShowPort = tiles.ShowPort;
        ShowButtons = tiles.ShowButtons;
        IpBlur = tiles.IpBlur;
        PortBlur = tiles.PortBlur;
        HeaderIpBlur = tiles.HeaderIpBlur;
        Mask = tiles.Mask;
        _legacyShowInstanceIds = tiles.ShowInstanceIds;
    }

    /// Запомнить настройки плиток: они переживают перезапуск.
    public static void Save()
        => ClientConfig.SetTiles(Width, Spacing, ShowPort, ShowButtons, IpBlur, PortBlur, HeaderIpBlur, Mask, ShowInstanceIds);
}
