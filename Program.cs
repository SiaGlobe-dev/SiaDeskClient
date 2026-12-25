/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using SiaDeskClient.Composition;
using SiaDeskClient.Services;

namespace SiaDeskClient;

/// Вход в программу: DI, команды командной строки, одна копия и старт Avalonia.
/// Вся предметная логика живёт в сервисах и ViewModel, здесь только порядок запуска.
internal static class Program
{
    /// Контейнер приложения: окна и API берут из него сервисы и ViewModel.
    public static IServiceProvider Services { get; private set; } = null!;

    [STAThread]
    public static void Main(string[] args)
    {
        Services = AppBootstrapper.Build();

        var log = Services.GetRequiredService<ILogger>();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("ОШИБКА: " + e.ExceptionObject);

        // Проверки без мышки: паспорт буфера и отправка — отдельными командами.
        foreach (var command in Services.GetServices<ICliCommand>())
        {
            if (!command.CanRun(args)) continue;

            Environment.ExitCode = command.Run(args);
            return;
        }

        var guard = Services.GetRequiredService<ISingleInstanceGuard>();
        if (!guard.TryAcquire())
        {
            log.Info("вторая копия — просим показать окно первой и выходим");
            guard.ShowRunningInstance();
            return;
        }

        log.Info("старт: " + string.Join(" ", args));

        var config = Services.GetRequiredService<IConfigService>();
        var secrets = Services.GetRequiredService<ISecretStore>();

        // Номер книги — уникальный код клиента (UNIX-GUID). Проверяем ДО окна.
        try { config.EnsureBookNumber(); }
        catch (Exception ex) { log.Error("номер книги: " + ex.Message, ex); }

        // Настройки плиток (ширина, отступ) — из config.json до сборки окна.
        try { TileSettings.Load(); }
        catch (Exception ex) { log.Error("настройки плиток: " + ex.Message, ex); }

        // Настройки потока (FPS, качество) — из config.json до сборки окна.
        try { StreamSettings.Load(); }
        catch (Exception ex) { log.Error("настройки потока: " + ex.Message, ex); }

        // Пароли подключений — только шифром DPAPI: старые открытые записи переводим при старте.
        try { secrets.MigrateFile(Path.Combine(AppContext.BaseDirectory, "siadesk_connections.json")); }
        catch (Exception ex) { log.Error("книга подключений: " + ex.Message, ex); }

        // Книга: папки получают номера (формат 4), рядом остаётся копия прежнего формата.
        try { Services.GetRequiredService<IConnectionRepository>().EnsureFormat(); }
        catch (Exception ex) { log.Error("книга подключений: формат: " + ex.Message, ex); }

        // Настройки читаем ДО окна: панель и форма должны стартовать с сохранёнными значениями.
        try { SiaSettingsKit.SettingsKit.Load(AppContext.BaseDirectory); }
        catch (Exception ex) { log.Error("настройки: " + ex.Message, ex); }

        // Проверка обновления через Sia Store (как у всех программ экосистемы).
        Updater.CheckAtStartup();

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            log.Error("СТАРТ: " + ex.Message, ex);
            throw;
        }
        finally
        {
            // Адрес этой копии больше не нужен: вторая копия не должна
            // стучаться в уже закрытую программу.
            InstanceRuntime.Delete();
            guard.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    /// Простой журнал рядом с exe: сюда пишем действия шапки и ошибки.
    /// Остаётся адаптером — весь код ходит через ILogger, а файл и формат прежние.
    public static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "template.log"),
                "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
        }
        catch { }
    }
}