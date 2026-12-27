/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using Microsoft.Extensions.DependencyInjection;
using SiaDeskClient.Services;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Settings;

namespace SiaDeskClient.Composition;

/// Сборка приложения: здесь и только здесь решается, какая реализация какого
/// сервиса используется. Окна и ViewModel получают зависимости в конструктор.
public static class AppBootstrapper
{
    public static ServiceProvider Build()
    {
        var services = new ServiceCollection();

        // Основа: журнал и настройки, на них опираются остальные сервисы.
        services.AddSingleton<ILogger, FileLogger>();
        services.AddSingleton<IConfigService, JsonConfigService>();
        services.AddSingleton<ISecretStore, DpapiSecretStore>();
        services.AddSingleton<ISiaUiSettingsService>(sp =>
            new SiaUiSettingsService(SiaUiBootstrap.Current ?? throw new InvalidOperationException("SiaGlobe.UI.Kit runtime ещё не создан")));
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();

        // Сеть: один набор клиентов на приложение, таймауты задаются в сервисах.
        services.AddHttpClient("ping");
        services.AddHttpClient("ip");
        services.AddHttpClient("local");
        services.AddHttpClient("screen");
        services.AddHttpClient("clipboard");
        services.AddHttpClient("usage");

        services.AddSingleton<IConnectionRepository, JsonConnectionRepository>();
        services.AddSingleton<IIpService, IpService>();
        services.AddSingleton<IUsageBeacon, UsageBeacon>();
        services.AddSingleton<IHealthService, HttpHealthService>();
        services.AddSingleton<ISadpScanner, SadpScanner>();
        services.AddSingleton<ILanScanner, LanScanner>();
        services.AddSingleton<ISingleInstanceGuard, MutexSingleInstanceGuard>();
        services.AddSingleton<ISessionRegistry, SessionRegistry>();
        services.AddSingleton<IScreenService, HttpScreenService>();
        services.AddSingleton<IDialogService, AvaloniaDialogService>();

        // Буфер обмена: устройство буфера, паспорта и сервис передачи.
        services.AddSingleton<IClipboardDevice, WindowsClipboardDevice>();
        services.AddSingleton(sp => new ClipboardPassport(
            AppContext.BaseDirectory,
            () => sp.GetRequiredService<IConfigService>().EnsureBookNumber()));
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<SiaDeskClient.ViewModels.ClipboardViewModel>();

        // Главная ViewModel — одна на приложение: окно получает её готовой.
        services.AddSingleton<SiaDeskClient.ViewModels.MainViewModel>();

        // Команды командной строки: проверки без мышки.
        services.AddTransient<ICliCommand, ClipPassportCommand>();
        services.AddTransient<ICliCommand, PassportCommand>();
        services.AddTransient<ICliCommand, ClipSendCommand>();
        services.AddTransient<ICliCommand, CopyCommand>();
        services.AddTransient<ICliCommand, ClipFetchCommand>();
        services.AddTransient<ICliCommand, LanScanCommand>();
        services.AddTransient<ICliCommand, SnmpProbeCommand>();
        services.AddTransient<ICliCommand, MdnsProbeCommand>();

        return services.BuildServiceProvider();
    }
}
