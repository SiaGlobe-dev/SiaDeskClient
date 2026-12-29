/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using SiaDeskClient.ViewModels;
using SiaDeskClient.Ui;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Composition;

namespace SiaDeskClient;

/// Точка сборки интерфейса: окно получает готовую MainViewModel из DI.
public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Словарь прикладных строк; тема, шрифт и язык применяются runtime ядра.
        Localizer.Instance.Initialize(Path.Combine(AppContext.BaseDirectory, "lang"));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                // Главное окно здесь НЕ назначаем: иначе Avalonia сама покажет его
                // при старте, и «старт в трей» превращается в моргание. Главным оно
                // станет в ShowWindow — когда ярлык, трей или API действительно попросят.
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                string baseDir = AppContext.BaseDirectory;
                string statePath = Path.Combine(baseDir, "ui.json");
                bool wasCanonical = ClientUiMigration.IsCanonicalState(statePath);
                Assembly assembly = Assembly.GetExecutingAssembly();
                string manifestResource = assembly.GetManifestResourceNames()
                    .Single(name => name.EndsWith("ui.manifest.json", StringComparison.Ordinal));
                string manifestJson;
                using (Stream manifest = assembly.GetManifestResourceStream(manifestResource)
                                        ?? throw new InvalidOperationException("ui.manifest.json не встроен в SiaDeskClient"))
                using (var reader = new StreamReader(manifest, Encoding.UTF8))
                    manifestJson = reader.ReadToEnd();
                var descriptor = SiaManifestLoader.Load(manifestJson);
                var host = new ClientProgramHost();
                SiaUiRuntime runtime = SiaUiBootstrap.Use(descriptor, host, statePath, Path.Combine(baseDir, "config.json"));
                ClientUiMigration.Apply(runtime, wasCanonical);
                ClientPrivacy.EnsureOption(runtime);
                ClientPrivacy.SyncMaskFromRuntime(runtime);
                runtime.ApplyToApplication();

                var vm = Program.Services!.GetRequiredService<MainViewModel>();
                var window = new MainWindow(vm, runtime);

                // --tiles: сразу открыть настройку плиток (проверка и снимки).
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--tiles") >= 0)
                {
                    window.ShowWindow();
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => window.OpenTileSettingsForTest(),
                        Avalonia.Threading.DispatcherPriority.Loaded);
                }

                // --scanner: сразу открыть сетевой сканер (ярлык и проверка).
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--scanner") >= 0)
                {
                    window.ShowWindow();
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => window.OpenScannerForTest(),
                        Avalonia.Threading.DispatcherPriority.Loaded);
                }

                // --settings: открыть окно настроек сразу (проверка и снимки).
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--settings") >= 0)
                {
                    window.ShowWindow();
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => window.ShowSettingsForTest(),
                        Avalonia.Threading.DispatcherPriority.Loaded);
                }
                else if (!runtime.State.StartInTray)
                {
                    // Галочка «Запускать свёрнуто в трей» выключена — показываем сразу.
                    window.ShowWindow();
                }

                // --connection <id>: открыть настройки подключения этой плитки (проверка и снимки).
                var argv = Environment.GetCommandLineArgs();
                var connAt = Array.IndexOf(argv, "--connection");
                if (connAt >= 0 && connAt + 1 < argv.Length)
                {
                    window.ShowWindow();
                    var deviceId = argv[connAt + 1];
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => window.OpenConnectionForTest(deviceId),
                        Avalonia.Threading.DispatcherPriority.Loaded);
                }

                // Окна сессии и буфер обмена API получает сервисами, а не статикой окон.
                ApiServer.Start(
                    window,
                    vm,
                    Program.Services!.GetRequiredService<Services.ISessionRegistry>(),
                    Program.Services!.GetRequiredService<Services.IClipboardService>(),
                    Program.Services!.GetRequiredService<ClipboardViewModel>());
            }
            catch (Exception ex)
            {
                Program.Log("ОКНО: " + ex);
                throw;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
