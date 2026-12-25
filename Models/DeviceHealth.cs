/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Models;

/// Результат проверки связи: два независимых состояния — отвечает ли сам ПК
/// (ping/порт) и отвечает ли на нём SiaDeskService (/api/health).
public sealed class DeviceHealth
{
    public string DeviceId { get; init; } = "";

    /// ПК доступен в сети: ICMP-пинг или быстрый TCP-порт.
    public bool IsReachable { get; init; }

    /// SiaDeskService ответила на /api/health.
    public bool IsOnline { get; init; }
}