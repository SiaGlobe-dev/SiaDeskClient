/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

using SiaDeskClient.Services;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using SiaGlobe.UI.Kit;
using SiaGlobe.UI.Kit.Controls;
using SiaGlobe.UI.Kit.Icons;
using SiaGlobe.UI.Kit.Theming;
using SiaGlobe.UI.Kit.Windows;

namespace SiaDeskClient;

/// Локальное API заготовки: состояние окна и снимок всего окна.
/// Слушает ТОЛЬКО 127.0.0.1 (никакой сети) и требует локальный токен:
///   GET  /api/ping       — проверка живости (без токена)
///   GET  /api/state      — размеры, позиция, состояние окна (без токена)
///   всё остальное        — только с токеном: ?token=<из api.token> или заголовок X-Sia-Token.
/// Токен создаётся при старте и лежит в `api.token` рядом с exe: посторонний скрипт или
/// страница в браузере его не знает, поэтому дёргать действия клиента извне нельзя.
public static class ApiServer
{
    private static int _port = 48950;
    private static string _token = "";
    private static int _commandCount;
    /// <summary>Счётчик фактически обработанных авторизованных локальных IPC-запросов.</summary>
    public static int CommandCount => Volatile.Read(ref _commandCount);
    /// Окно и его ViewModel приходят при старте: API не держит статики окна.
    private static Window? _window;
    private static MainViewModel? _vm;

    // Окна сессии и буфер обмена — через сервисы, а не статикой окон.
    private static ISessionRegistry? _sessions;
    private static IClipboardService? _clipboardService;
    private static ClipboardViewModel? _clipboard;

    /// Имя файла с токеном.
    public const string TokenFile = "api.token";

    /// Где лежит токен: папка пользователя, а не папка программы.
    /// В `%LOCALAPPDATA%` посторонний процесс другого пользователя файл не прочитает,
    /// и запись не требует прав администратора (программа может стоять в Program Files).
    public static string TokenPath()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SiaGlobe",
                "SiaDeskClient");

            Directory.CreateDirectory(dir);
            return Path.Combine(dir, TokenFile);
        }
        catch
        {
            return Path.Combine(AppContext.BaseDirectory, TokenFile);
        }
    }

    /// Старое место токена — рядом с exe (читаем для совместимости).
    public static string LegacyTokenPath => Path.Combine(AppContext.BaseDirectory, TokenFile);

    public static void Start(Window window, MainViewModel vm, ISessionRegistry sessions,
        IClipboardService clipboardService, ClipboardViewModel clipboard)
    {
        _window = window;
        _vm = vm;
        _sessions = sessions;
        _clipboardService = clipboardService;
        _clipboard = clipboard;
        _port = ReadPort();
        _token = NewToken();

        var file = TokenPath();

        try
        {
            File.WriteAllText(file, _token);
            Program.Log("api token: " + file);
        }
        catch (Exception ex)
        {
            Program.Log("api token: " + ex.Message);

            // Не смогли в папку пользователя — кладём рядом с exe, чтобы API не осталось без запора.
            try
            {
                file = LegacyTokenPath;
                File.WriteAllText(file, _token);
                Program.Log("api token (рядом с exe): " + file);
            }
            catch (Exception ex2) { Program.Log("api token: " + ex2.Message); }
        }

        // Старый токен рядом с exe больше не нужен: подсказка автотестам — одно место.
        try
        {
            if (!string.Equals(file, LegacyTokenPath, StringComparison.OrdinalIgnoreCase) && File.Exists(LegacyTokenPath))
                File.Delete(LegacyTokenPath);
        }
        catch { }

        // Адрес живой копии — в общий runtime.json: вторая копия возьмёт отсюда
        // и порт, и токен, даже если запущена из другой папки.
        if (!InstanceRuntime.Write(_port, _token))
            Program.Log("runtime.json: не записан");

        var thread = new Thread(() => Run(window)) { IsBackground = true, Name = "template-api" };
        thread.Start();
    }

    /// Случайный токен: 24 байта (48 hex-знаков), криптостойкий генератор.
    private static string NewToken()
    {
        var bytes = new byte[24];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// Проверка запроса: хост только 127.0.0.1, токен — для всего, кроме ping/state.
    private static bool Allowed(HttpListenerContext ctx, string path, out string? error)
    {
        error = null;

        // Защита от DNS-rebinding: Host обязан быть 127.0.0.1:<порт>.
        var host = ctx.Request.Url?.Host ?? "";
        if (!string.Equals(host, "127.0.0.1", StringComparison.Ordinal))
        {
            error = "forbidden host";
            return false;
        }

        if (path is "/api/ping" or "/api/state")
        {
            return true;
        }

        var given = ctx.Request.Headers["X-Sia-Token"]
                    ?? ctx.Request.QueryString["token"]
                    ?? "";

        if (!SameToken(given, _token))
        {
            error = "нет локального токена (api.token)";
            return false;
        }

        return true;
    }

    /// Сравнение без утечки по времени.
    private static bool SameToken(string a, string b)
    {
        if (a.Length == 0 || a.Length != b.Length) return false;

        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }


    private static int ReadPort()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "config.json");
            if (File.Exists(file))
            {
                var json = File.ReadAllText(file);
                var marker = "\"port\"";
                var at = json.IndexOf(marker, StringComparison.Ordinal);
                if (at >= 0)
                {
                    var colon = json.IndexOf(':', at);
                    var digits = "";
                    for (var i = colon + 1; i < json.Length; i++)
                    {
                        var ch = json[i];
                        if (char.IsDigit(ch)) digits += ch;
                        else if (digits.Length > 0) break;
                    }
                    if (int.TryParse(digits, out var port) && port > 0) return port;
                }
            }
        }
        catch { }
        return 48950;
    }

    private static void Run(Window window)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
        try { listener.Start(); }
        catch (Exception ex)
        {
            Program.Log("api start error: " + ex.Message);
            InstanceRuntime.Delete();
            return;
        }

        Program.Log("api on " + _port);

        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = listener.GetContext(); }
            catch { return; }

            try
            {
                var path = ctx.Request.Url?.AbsolutePath ?? "/";

                if (!Allowed(ctx, path, out var deny))
                {
                    var denied = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"" + (deny ?? "forbidden") + "\"}");
                    ctx.Response.StatusCode = 403;
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.ContentLength64 = denied.Length;
                    ctx.Response.OutputStream.Write(denied, 0, denied.Length);
                    ctx.Response.OutputStream.Close();
                    continue;
                }

                Interlocked.Increment(ref _commandCount);
                string body;

                switch (path)
                {
                    case "/api/open":
                        body = "{\"ok\":" + (Dispatcher.UIThread.Invoke(() => _vm?.OpenByName(ctx.Request.QueryString["name"] ?? "") ?? false) ? "true" : "false") + "}";
                        break;

                    case "/api/back":
                        Dispatcher.UIThread.Invoke(() => _vm?.BackToList());
                        body = "{\"ok\":true}";
                        break;

                    case "/api/select":
                        body = "{\"ok\":" + (Dispatcher.UIThread.Invoke(() =>
                            _vm?.SelectByName(ctx.Request.QueryString["name"] ?? "") ?? false) ? "true" : "false") + "}";
                        break;

                    case "/api/list-mode":
                    {
                        var list = ctx.Request.QueryString["on"] != "0";
                        Dispatcher.UIThread.Invoke(() => { if (_vm is not null) _vm.IsListMode = list; });
                        body = "{\"ok\":true,\"list\":" + (list ? "true" : "false") + "}";
                        break;
                    }

                    // Проверка настроек: /api/step?font=1 или ?zoom=-0.1
                    case "/api/step":
                        {
                            var fs = ctx.Request.QueryString["font"];
                            var zm = ctx.Request.QueryString["zoom"];
                            Dispatcher.UIThread.Invoke(() =>
                            {
                                var runtime = SiaUiBootstrap.Current;
                                if (runtime is null) return;
                                if (int.TryParse(fs, out var df))
                                    runtime.SetBaseFontSize(runtime.State.FontSize + df);
                                if (double.TryParse(zm, System.Globalization.NumberStyles.Float,
                                        System.Globalization.CultureInfo.InvariantCulture, out var dz))
                                    runtime.SetZoom(runtime.State.Zoom + dz);
                            });
                            body = "{\"ok\":true}";
                            break;
                        }
                    // Перечитать ui.json и применить сразу — для проверки без перезапуска.
                    case "/api/reload":
                        Dispatcher.UIThread.Invoke(() =>
                        {
                            SiaUiBootstrap.Current?.Store.Reload();
                        });
                        body = "{\"ok\":true}";
                        break;

                    // Локальная диагностика прокрутки корня shell и внутреннего ScrollViewer
                    // ядровых настроек: чтение Offset/Extent/Viewport и установка смещения.
                    case "/api/ui-scroll":
                    {
                        var mw = _window as MainWindow;
                        string target = ctx.Request.QueryString["target"] ?? "root";
                        bool hasX = double.TryParse(ctx.Request.QueryString["x"], NumberStyles.Float, CultureInfo.InvariantCulture, out double wantX);
                        bool hasY = double.TryParse(ctx.Request.QueryString["y"], NumberStyles.Float, CultureInfo.InvariantCulture, out double wantY);
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            ScrollViewer? sv = target == "settings"
                                ? mw?.CurrentSettingsWindow?.SettingsScrollViewer
                                : target == "body"
                                    ? mw?.BodyScrollViewer
                                    : mw?.RootScrollViewer;
                            if (sv is null) return "{\"ok\":false,\"error\":\"scroll target unavailable\"}";
                            double maxX = Math.Max(0, sv.Extent.Width - sv.Viewport.Width);
                            double maxY = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
                            if (hasX || hasY)
                            {
                                double ox = hasX ? Math.Clamp(wantX, 0, maxX) : Math.Clamp(sv.Offset.X, 0, maxX);
                                double oy = hasY ? Math.Clamp(wantY, 0, maxY) : Math.Clamp(sv.Offset.Y, 0, maxY);
                                sv.Offset = new Vector(ox, oy);
                            }
                            string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
                            return "{\"ok\":true,\"target\":\"" + target + "\",\"offset_x\":" + F(sv.Offset.X) + ",\"offset_y\":" + F(sv.Offset.Y) +
                                   ",\"extent_width\":" + F(sv.Extent.Width) + ",\"extent_height\":" + F(sv.Extent.Height) +
                                   ",\"viewport_width\":" + F(sv.Viewport.Width) + ",\"viewport_height\":" + F(sv.Viewport.Height) +
                                   ",\"max_x\":" + F(maxX) + ",\"max_y\":" + F(maxY) + "}";
                        });
                        break;
                    }

                    // Тот же путь, что у иконки обновления ICON-001: команда манифеста updates.check →
                    // SiaShellWindow.InvokeCommand → ClientProgramHost → Updater.TryStart.
                    case "/api/update-check":
                    {
                        Dispatcher.UIThread.Invoke(() => (_window as MainWindow)?.InvokeCommand("updates.check"));
                        body = "{\"ok\":true}";
                        break;
                    }

                    // Диагностика крупных ToggleSwitch.sia: фактические границы шаблона,
                    // текста состояния и родительской панели после смены BaseFontSize.
                    case "/api/toggle-state":
                    {
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_window is not MainWindow toggleMain)
                                return "{\"ok\":false,\"error\":\"нет главного окна\"}";
                            var rows = toggleMain.GetVisualDescendants().OfType<ToggleSwitch>()
                                .Where(toggle => toggle.IsEffectivelyVisible)
                                .Select(toggle => new
                                {
                                    content = toggle.Content?.ToString() ?? "",
                                    font_size = toggle.FontSize,
                                    checked_on = toggle.IsChecked == true,
                                    w = Math.Round(toggle.Bounds.Width, 2), h = Math.Round(toggle.Bounds.Height, 2),
                                    desired_w = Math.Round(toggle.DesiredSize.Width, 2), desired_h = Math.Round(toggle.DesiredSize.Height, 2),
                                    parent = toggle.GetVisualParent()?.GetType().Name ?? "",
                                    texts = toggle.GetVisualDescendants().OfType<TextBlock>().Select(block => new
                                    {
                                        text = block.Text ?? "", visible = block.IsEffectivelyVisible,
                                        font_size = block.FontSize,
                                        x = Math.Round(block.Bounds.X, 2), w = Math.Round(block.Bounds.Width, 2),
                                        desired_w = Math.Round(block.DesiredSize.Width, 2),
                                    }).ToList(),
                                }).ToList();
                            return JsonSerializer.Serialize(new { ok = true, toggles = rows });
                        });
                        break;
                    }

                    // Живая проверка SessionWindow без реального подключения: только локальный
                    // заведомо закрытый порт, чтобы форма сеанса осталась видимой для рендера.
                    case "/api/session-test":
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            try
                            {
                                (Program.Services?.GetService(typeof(IDialogService)) as IDialogService)
                                    ?.ShowSession(new SessionRequest("Проверка P5", "127.0.0.1", 9, "", "", "", false));
                            }
                            catch (Exception ex) { Program.Log("session-test: " + ex); }
                        });
                        body = "{\"ok\":true}";
                        break;
                    }

                    // Живая проверка модальных диалогов на SiaFrameWindow. Это только показ:
                    // текстовый ввод или подтверждение закрываются /api/close-aux и ничего не меняют.
                    case "/api/dialog-test":
                    {
                        string kind = ctx.Request.QueryString["kind"] ?? "text";
                        Dispatcher.UIThread.Post(async () =>
                        {
                            try
                            {
                                var dialogs = Program.Services?.GetService(typeof(IDialogService)) as IDialogService;
                                if (dialogs is null) return;
                                if (kind == "confirm")
                                    await dialogs.ConfirmAsync("Проверка диалога", "Диалог подтверждения на SiaFrameWindow. Данные не изменяются.");
                                else
                                    await dialogs.AskTextAsync("Проверка диалога", "Текстовый ввод на SiaFrameWindow", "");
                            }
                            catch (Exception ex) { Program.Log("dialog-test: " + ex.Message); }
                        });
                        body = "{\"ok\":true}";
                        break;
                    }

                    // Панель файлов внутри окна подключения: показать/скрыть.
                    case "/api/navigator":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            var session = _sessions?.Current as SessionWindow;

                            if (session is null) return "{\"ok\":false,\"error\":\"нет окна подключения\"}";

                            session.ToggleFiles();
                            return "{\"ok\":true}";
                        });
                        break;

                    // Проверка без подключения: задать сервер и показать панель файлов.
                    case "/api/navigator/connect":
                        {
                            var baseUrl = ctx.Request.QueryString["base"] ?? "";
                            var token = ctx.Request.QueryString["token"] ?? "";

                            if (baseUrl.Length > 0) _clipboardService?.Attach(baseUrl, token);

                            body = Dispatcher.UIThread.Invoke(() =>
                            {
                                var session = _sessions?.Current as SessionWindow;

                                if (session is null) return "{\"ok\":false,\"error\":\"нет окна подключения\"}";

                                session.ToggleFiles();
                                return "{\"ok\":true,\"base\":\"" + baseUrl.Replace("\\", "\\\\") + "\"}";
                            });
                            break;
                        }

                    // Проверка вида: панель файлов рисуется в картинку без окна.
                    case "/api/navigator/render":
                        Dispatcher.UIThread.Post(RenderFilesPanel);
                        body = "{\"ok\":true,\"note\":\"рендер выполняется\"}";
                        break;

                    case "/api/navigator/state":
                        body = Dispatcher.UIThread.Invoke(() =>
                            _clipboard?.StateJson() ?? "{\"ok\":false,\"error\":\"панель не открыта\"}");
                        break;

                    // Копирование в проводнике без мышки: тот же перенос, что и кнопка.
                    // ?to=server|client&from=<путь>&target=<папка-получатель>
                    case "/api/explorer/copy":
                        body = Dispatcher.UIThread.Invoke(() =>
                            _clipboard?.CopyByApi(
                                ctx.Request.QueryString["to"] ?? "",
                                ctx.Request.QueryString["from"] ?? "",
                                ctx.Request.QueryString["target"] ?? "")
                            ?? "{\"ok\":false,\"error\":\"нет модели проводника\"}");
                        break;

                    case "/api/explorer/open":
                        Dispatcher.UIThread.Invoke(() => _clipboard?.OpenPanesForApi(
                            ctx.Request.QueryString["server"] ?? "",
                            ctx.Request.QueryString["client"] ?? ""));
                        body = "{\"ok\":true}";
                        break;

                    // Живая диагностика шапки проводника: тексты, токены, ICON-008,
                    // зазоры карточек, локализованный tooltip и действие маски путей.
                    case "/api/explorer/header":
                        body = Dispatcher.UIThread.Invoke(() =>
                            _sessions?.Current is SessionWindow headerSession
                                ? headerSession.FilesView?.HeaderStateJson() ?? "{\"ok\":false,\"error\":\"нет вида проводника\"}"
                                : "{\"ok\":false,\"error\":\"нет окна подключения\"}");
                        break;

                    case "/api/explorer/cancel":
                        Dispatcher.UIThread.Invoke(() => _clipboard?.CancelTransferCommand.Execute(null));
                        body = "{\"ok\":true}";
                        break;

                    // Этап 1 буфера: инспектор и ручная отправка текущего паспорта.
                    case "/api/inspector":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_clipboard is null) return "{\"ok\":false,\"error\":\"нет модели буфера\"}";
                            var mode = ctx.Request.QueryString["on"] ?? "toggle";
                            _clipboard.InspectorVisible = mode == "1" || mode == "true"
                                ? true
                                : mode == "0" || mode == "false" ? false : !_clipboard.InspectorVisible;
                            return _clipboard.InspectorStateJson();
                        });
                        break;

                    case "/api/inspector/state":
                        body = Dispatcher.UIThread.Invoke(() =>
                            _clipboard?.InspectorStateJson() ?? "{\"ok\":false,\"error\":\"нет модели буфера\"}");
                        break;

                    case "/api/inspector/clear":
                        Dispatcher.UIThread.Invoke(() => _clipboard?.ClearInspectorLogCommand.Execute(null));
                        body = "{\"ok\":true}";
                        break;

                    case "/api/passport/publish":
                        _ = _clipboardService?.PublishCurrentPassportAsync("api");
                        body = "{\"ok\":true}";
                        break;

                    case "/api/inspector/auto":
                        {
                            if (_clipboardService is null) { body = "{\"ok\":false}"; break; }
                            var mode = ctx.Request.QueryString["on"] ?? "";
                            _clipboardService.AutoPassport = mode == "1" || mode == "true";
                            body = "{\"ok\":true,\"auto_send\":" + (_clipboardService.AutoPassport ? "true" : "false") + "}";
                            break;
                        }

                    // Живая проверка событий буфера без серверного сеанса.
                    // ?kind=stage2-wait|stage2-progress|stage2-done|stage2-error
                    // &text=…&percent=0..100&busy=0|1 — обновляет ту же модель,
                    // инспектор и короткий отклик «Скопировано» в шапке сеанса.
                    case "/api/stage2/toast-test":
                        {
                            if (_clipboard is null) { body = "{\"ok\":false,\"error\":\"нет модели буфера\"}"; break; }
                            string kind = ctx.Request.QueryString["kind"] ?? "stage2-wait";
                            string text = ctx.Request.QueryString["text"]
                                ?? "Ожидание вставки JSON-паспорта 1798244628-dc747d14-9b4b-4fe6-ad58-311a2b0d4f59.json в целевую папку…";
                            int.TryParse(ctx.Request.QueryString["percent"], out int toastPercent);
                            string rawBusy = ctx.Request.QueryString["busy"] ?? "";
                            bool toastBusy = rawBusy is "1" or "true" or "on";
                            string testPassportId = "";
                            if (kind == "stage2-wait")
                            {
                                // Живой предпросмотр ожидания всегда идёт через атомарный
                                // тестовый pending и не может перезаписать реальное ожидание.
                                if (ctx.Request.QueryString["arm"] != "1")
                                {
                                    body = "{\"ok\":false,\"error\":\"для предпросмотра ожидания нужен явный arm=1\"}";
                                    break;
                                }
                                if (_clipboardService is not ClipboardService concrete)
                                {
                                    body = "{\"ok\":false,\"error\":\"тестовое ожидание недоступно\"}";
                                    break;
                                }
                                testPassportId = "1798244628-toast-test";
                                if (!concrete.ArmPendingPasteForTest(testPassportId))
                                {
                                    body = "{\"ok\":false,\"error\":\"уже есть активное ожидание вставки\"}";
                                    break;
                                }
                            }
                            Dispatcher.UIThread.Invoke(() => _clipboard.TestStage2Activity(
                                kind, text, toastPercent, toastBusy, testPassportId));
                            body = "{\"ok\":true,\"armed\":" + (testPassportId.Length > 0 ? "true" : "false") + "}";
                            break;
                        }

                    case "/api/ping":
                        body = "{\"ok\":true}";
                        break;

                    // Открыть форму подключения без мышки: проверка окна, выбора папок и
                    // того, что сохранённые пароль/ключ показаны точками.
                    // ?id=<подключение> — открыть настройки существующей плитки.
                    case "/api/connection-form":
                    {
                        var formId = ctx.Request.QueryString["id"] ?? "";
                        Dispatcher.UIThread.Invoke(() =>
                            (Program.Services?.GetService(typeof(IDialogService)) as IDialogService)
                                ?.ShowConnectionForm(formId));
                        body = "{\"ok\":true}";
                        break;
                    }

                    // Фактическая типографика открытой формы подключения (без мышки).
                    case "/api/connection-form/state":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime connLife &&
                                connLife.Windows.OfType<ConnectionForm>().FirstOrDefault(w => w.IsVisible) is { } connForm)
                            {
                                if (double.TryParse(ctx.Request.QueryString["scroll"], NumberStyles.Float,
                                        CultureInfo.InvariantCulture, out var scrollY))
                                    connForm.SetScrollForTest(scrollY);
                                if (ctx.Request.QueryString["clear_key"] == "1")
                                    connForm.ClearDeviceKeyForTest();
                                return connForm.TypographyStateJson();
                            }
                            return "{\"ok\":false,\"error\":\"форма подключения не открыта\"}";
                        });
                        break;

                    // Открыть «Настройку Клиента» без мышки. Окно модальное, поэтому Post:
                    // запрос отвечает сразу, а окно живёт само.
                    case "/api/tile-settings":
                        Dispatcher.UIThread.Post(() =>
                            (Program.Services?.GetService(typeof(IDialogService)) as IDialogService)
                                ?.ShowTileSettings());
                        body = "{\"ok\":true}";
                        break;

                    // Живая диагностика «Настройки клиента → Плитки → Содержимое плитки»:
                    // ?tab=1 выбирает раздел, ?folder_on=1|0 двигает штатный ToggleSwitch.sia.
                    case "/api/tile-settings/state":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime tileLife)
                                return "{\"ok\":false,\"error\":\"нет desktop lifetime\"}";
                            TileSettingsWindow? win = tileLife.Windows.OfType<TileSettingsWindow>().LastOrDefault(w => w.IsVisible);
                            if (win is null) return "{\"ok\":false,\"error\":\"Настройка клиента не открыта\"}";
                            if (double.TryParse(ctx.Request.QueryString["scroll"], NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out var tileScroll))
                                win.SetScrollForTest(tileScroll);
                            // ?control=<id>&value=<...> двигает фактический контрол строки ядра,
                            // чтобы проверять живую реакцию без мышки (toggle/slider/number/text).
                            string controlId = ctx.Request.QueryString["control"] ?? "";
                            string rawValue = ctx.Request.QueryString["value"] ?? "";
                            if (controlId.Length > 0)
                            {
                                var control = win.FindRowControl(controlId);
                                if (control is null) return "{\"ok\":false,\"error\":\"строка не найдена\"}";
                                switch (control)
                                {
                                    case ToggleSwitch toggle when rawValue is "1" or "true" or "on" or "0" or "false" or "off":
                                        toggle.IsChecked = rawValue is "1" or "true" or "on";
                                        break;
                                    case CheckBox check when rawValue is "1" or "true" or "on" or "0" or "false" or "off":
                                        check.IsChecked = rawValue is "1" or "true" or "on";
                                        break;
                                    case Slider slider when double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var number):
                                        slider.Value = Math.Clamp(number, slider.Minimum, slider.Maximum);
                                        break;
                                    case NumericUpDown numeric when decimal.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalValue):
                                        numeric.Value = decimalValue;
                                        break;
                                    case TextBox text when !text.IsReadOnly:
                                        text.Text = rawValue;
                                        break;
                                    default:
                                        return "{\"ok\":false,\"error\":\"недопустимое значение или тип контрола\"}";
                                }
                            }
                            string folderOn = ctx.Request.QueryString["folder_on"] ?? "";
                            if (folderOn is "1" or "true") win.SetShowFolderNameForTest(true);
                            else if (folderOn is "0" or "false") win.SetShowFolderNameForTest(false);
                            return win.TileSettingsStateJson();
                        });
                        break;

                    case "/api/app-settings":
                        Dispatcher.UIThread.Post(() => (_window as MainWindow)?.ShowSettingsForTest());
                        body = "{\"ok\":true}";
                        break;

                    // Сравнение фактической архитектуры двух окон настроек для приёмки P8.
                    case "/api/settings-audit":
                        body = Dispatcher.UIThread.Invoke(SettingsAuditJson);
                        break;

                    // Живая проверка «Дополнительные настройки → Квадраты»: открыть
                    // немодальное окно, выбрать вкладку и прочитать фактические тексты.
                    case "/api/stream-settings":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_sessions?.Current is not SessionWindow streamSession)
                                return "{\"ok\":false,\"error\":\"нет окна подключения\"}";
                            streamSession.OpenStreamSettingsForTest();
                            if ((ctx.Request.QueryString["tab"] ?? "") == "squares")
                                streamSession.StreamSettingsView?.SelectSquaresForTest();
                            return "{\"ok\":true}";
                        });
                        break;

                    case "/api/stream-settings/state":
                        body = Dispatcher.UIThread.Invoke(() =>
                            _sessions?.Current is SessionWindow streamStateSession
                                ? streamStateSession.StreamSettingsView?.GridPresetsStateJson()
                                  ?? "{\"ok\":false,\"error\":\"окно не открыто\"}"
                                : "{\"ok\":false,\"error\":\"нет окна подключения\"}");
                        break;

                    case "/api/stream-settings/squares":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_sessions?.Current is not SessionWindow squaresSession || squaresSession.StreamSettingsView is not { } streamView)
                                return "{\"ok\":false,\"error\":\"окно не открыто\"}";
                            streamView.SelectSquaresForTest();
                            if (ctx.Request.QueryString["scroll"] is { Length: > 0 } scroll &&
                                double.TryParse(scroll, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out var y))
                                streamView.ScrollSquaresForTest(y);
                            return streamView.GridPresetsStateJson();
                        });
                        break;

                    case "/api/scanner":
                        Dispatcher.UIThread.Post(() => (_window as MainWindow)?.OpenScannerForTest());
                        body = "{\"ok\":true}";
                        break;

                    case "/api/close-aux":
                        Dispatcher.UIThread.Invoke(() =>
                        {
                            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                                foreach (var aux in life.Windows.Where(w => !ReferenceEquals(w, _window) && w.IsVisible).ToList())
                                    aux.Close();
                        });
                        body = "{\"ok\":true}";
                        break;

                    // Просьба к уже запущенной копии: показать окно из трея.
                    // Post, а не Invoke: вторая копия получает ответ сразу и не
                    // ждёт, пока окно дорисуется или пройдёт сканер сети.
                    case "/api/show":
                        Dispatcher.UIThread.Post(() => (_window as MainWindow)?.ShowFromTray());
                        body = "{\"ok\":true}";
                        break;

                    // Живая проверка Стандарта №2 без мышки: те же методы, что вызывают кнопки шапки.
                    case "/api/theme":
                    {
                        var requestedTheme = ctx.Request.QueryString["id"] ?? "luma-1";
                        var runtime = SiaUiBootstrap.Current;
                        Dispatcher.UIThread.Invoke(() => runtime?.SetTheme(requestedTheme));
                        body = "{\"ok\":true,\"theme\":\"" + (runtime?.State.ThemeId ?? "") + "\"}";
                        break;
                    }

                    case "/api/language":
                    {
                        var requestedLanguage = ctx.Request.QueryString["code"] ?? "ru";
                        var runtime = SiaUiBootstrap.Current;
                        Dispatcher.UIThread.Invoke(() => runtime?.SetLanguage(requestedLanguage));
                        body = "{\"ok\":true,\"language\":\"" + (runtime?.State.Language ?? Localizer.Instance.Language) + "\"}";
                        break;
                    }

                    case "/api/mask":
                    {
                        var masked = ctx.Request.QueryString["on"] != "0";
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_window is MainWindow main)
                            {
                                main.SetMaskForTest(masked);
                                return main.MaskVisualStateJson();
                            }
                            return "{\"ok\":false,\"error\":\"нет главного окна\"}";
                        });
                        break;
                    }

                    // Видимость полосы ID — отдельная настройка, не кнопка приватности.
                    // ?on=0|1 — тот же путь чекбокса; без параметра только состояние.
                    case "/api/instance-ids":
                    case "/api/show-instance-ids":
                    {
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_window is not MainWindow main)
                                return "{\"ok\":false,\"error\":\"нет главного окна\"}";
                            var raw = ctx.Request.QueryString["on"] ?? "";
                            if (raw is "0" or "1") main.SetShowInstanceIdsForTest(raw == "1");
                            return main.InstanceIdsStateJson();
                        });
                        break;
                    }

                    case "/api/state":
                        body = Dispatcher.UIThread.Invoke(() => State(window));
                        break;

                    // Что реально применилось к первой плитке: скругление, отступ, кнопки.
                    case "/api/tile":
                        body = Dispatcher.UIThread.Invoke(() =>
                            (_window as MainWindow)?.TileLookJson() ?? "{\"ok\":false}");
                        break;

                    // Фактическая рамка выбранной плитки: SiaThemeCard.IsSelected/.selected → FlAccentBrush, 2 px.
                    case "/api/tile-selection":
                        body = Dispatcher.UIThread.Invoke(() =>
                            (_window as MainWindow)?.TileSelectionJson() ?? "{\"ok\":false}");
                        break;

                    // Диагностика перетаскивания: какая папка под точкой экрана.
                    case "/api/hit":
                        var hx = int.TryParse(ctx.Request.QueryString["x"], out var px) ? px : 0;
                        var hy = int.TryParse(ctx.Request.QueryString["y"], out var py) ? py : 0;
                        body = Dispatcher.UIThread.Invoke(() => (_window as MainWindow)?.HitJson(hx, hy) ?? "{}");
                        break;

                    case "/api/screenshot":
                        var which = (ctx.Request.QueryString["window"] ?? "").ToLowerInvariant();
                        Window shot = which == "session" && _sessions?.Current is { } session2
                            ? session2
                            : window;
                        body = Dispatcher.UIThread.Invoke(() => Screenshot(shot));
                        break;

                    // Где на экране стоит окно: снимок экрана на этом ПК врёт (растяжение DPI),
                    // поэтому край панели и кнопок проверяем числами.
                    case "/api/geometry":
                        body = Dispatcher.UIThread.Invoke(() => Geometry(Pick(window, ctx)));
                        break;

                    // Проверка узкой и широкой ширины окна без мышки.
                    case "/api/window-size":
                    {
                        var w = int.TryParse(ctx.Request.QueryString["w"], out var pw) ? pw : 0;
                        var h = int.TryParse(ctx.Request.QueryString["h"], out var ph) ? ph : 0;
                        if (w < 640 || h < 480)
                        {
                            body = "{\"ok\":false,\"error\":\"bad size\"}";
                            break;
                        }

                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            var target = Pick(window, ctx);
                            if (target.WindowState == WindowState.Maximized)
                                target.WindowState = WindowState.Normal;
                            target.Width = w;
                            target.Height = h;
                            return "{\"ok\":true,\"width\":" + w + ",\"height\":" + h + "}";
                        });
                        break;
                    }

                    // Проверка режима сеанса без реального подключения: состояние модели
                    // и тот же путь переключения, который вызывает кнопка-бейдж.
                    case "/api/session-mode":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_sessions?.Current is not SessionWindow session)
                                return "{\"ok\":false,\"error\":\"нет окна подключения\"}";

                            switch (ctx.Request.QueryString["set"] ?? "")
                            {
                                case "control":
                                    session.SetControlModeForTest(true, true);
                                    break;
                                case "view":
                                    session.SetControlModeForTest(true, false);
                                    break;
                                case "readonly":
                                    session.SetControlModeForTest(false, false);
                                    break;
                                case "toggle":
                                    session.ToggleControlModeForTest();
                                    break;
                            }

                            return session.ModeStatusJson();
                        });
                        break;

                    // Проверка контрастного канта панели сеанса и ручки сворачивания.
                    case "/api/session-panel":
                        body = Dispatcher.UIThread.Invoke(() =>
                        {
                            if (_sessions?.Current is not SessionWindow session)
                                return "{\"ok\":false,\"error\":\"нет окна подключения\"}";
                            switch (ctx.Request.QueryString["set"] ?? "")
                            {
                                case "collapsed":
                                    session.SetPanelCollapsedForTest(true);
                                    break;
                                case "expanded":
                                    session.SetPanelCollapsedForTest(false);
                                    break;
                            }
                            return session.PanelContrastJson();
                        });
                        break;

                    // Какие тексты реально видны в шапке, их ширина и обрезка. Нужно для
                    // проверки всех тем/языков без ручного поиска троеточий на глаз.
                    case "/api/header":
                        body = Dispatcher.UIThread.Invoke(() => HeaderJson(Pick(window, ctx)));
                        break;

                    // Кнопки доступа на плитках/в списке: цветовой режим, контур и центрирование
                    // геометрии мыши/глаза относительно центра кнопки.
                    case "/api/access-icons":
                        body = Dispatcher.UIThread.Invoke(AccessIconsJson);
                        break;

                    // Окно, нарисованное самой Avalonia в PNG: панель и кнопки видны как есть.
                    case "/api/render":
                        body = Dispatcher.UIThread.Invoke(() => Render(Pick(window, ctx)));
                        break;

                    default:
                        body = "{\"ok\":false,\"error\":\"unknown path\"}";
                        break;
                }

                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            }
            catch (Exception ex)
            {
                try
                {
                    var bytes = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}");
                    ctx.Response.ContentLength64 = bytes.Length;
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.OutputStream.Close();
                }
                catch { }
            }
        }
    }

    /// Какое окно проверяем: `window=session` — окно подключения, иначе главное.
    private static Window Pick(Window main, HttpListenerContext ctx)
    {
        var which = (ctx.Request.QueryString["window"] ?? "").ToLowerInvariant();
        if (which == "session" && _sessions?.Current is { } session) return session;
        if (which == "aux" && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            var auxiliary = life.Windows.LastOrDefault(w => w.IsVisible && !ReferenceEquals(w, main));
            if (auxiliary is not null) return auxiliary;
        }
        if (which is "tile" or "tile-settings" && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime tileLife)
        {
            var tile = tileLife.Windows.OfType<TileSettingsWindow>().LastOrDefault(w => w.IsVisible);
            if (tile is not null) return tile;
        }
        if (which is "settings" or "app-settings" && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime settingsLife)
        {
            var settings = settingsLife.Windows.OfType<SiaSettingsWindow>().LastOrDefault(w => w.IsVisible);
            if (settings is not null) return settings;
        }
        return main;
    }

    /// Сравнение фактической архитектуры окон «Настройка клиента» и системных настроек.
    /// Никакие значения пользователя здесь не возвращаются — только типы, классы, шрифты и геометрия.
    private static string SettingsAuditJson()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime life || _window is not Window main)
            return "{\"ok\":false,\"error\":\"нет desktop lifetime\"}";
        var system = life.Windows.OfType<SiaSettingsWindow>().LastOrDefault(w => w.IsVisible);
        var sections = life.Windows.OfType<TileSettingsWindow>().LastOrDefault(w => w.IsVisible);
        if (system is null && sections is null)
            return "{\"ok\":false,\"error\":\"окна настроек не открыты\"}";
        var sysAudit = AuditSettingsWindow(system, main);
        var secAudit = AuditSettingsWindow(sections, main);
        bool sameHeading = false, sameCard = false;
        if (sysAudit is AuditSnapshot a && secAudit is AuditSnapshot b)
        {
            sameHeading = a.HeadingFontSize == b.HeadingFontSize && a.HeadingWeight == b.HeadingWeight && a.HeadingForeground == b.HeadingForeground;
            sameCard = a.CardPadding.SequenceEqual(b.CardPadding) && a.CardMargin.SequenceEqual(b.CardMargin) && a.CardRadius == b.CardRadius
                       && a.CardStrokeThickness == b.CardStrokeThickness && a.CardFill == b.CardFill && a.CardStroke == b.CardStroke;
        }
        return JsonSerializer.Serialize(new
        {
            ok = true,
            both_open = system is not null && sections is not null,
            owner = new { width = Math.Round(main.Bounds.Width, 2), height = Math.Round(main.Bounds.Height, 2) },
            same_heading_style = sameHeading,
            same_card_style = sameCard,
            same_proportions = sysAudit is AuditSnapshot s0 && secAudit is AuditSnapshot s1
                               && Math.Abs(s0.Width - s1.Width) < 0.05 && Math.Abs(s0.Height - s1.Height) < 0.05,
            system = sysAudit is AuditSnapshot sr ? sr.Data : null,
            sections = secAudit is AuditSnapshot tr ? tr.Data : null,
        });
    }

    private sealed class AuditSnapshot
    {
        public object Data { get; init; } = new { };
        public double HeadingFontSize { get; init; }
        public string HeadingWeight { get; init; } = "";
        public string HeadingForeground { get; init; } = "";
        public double[] CardPadding { get; init; } = Array.Empty<double>();
        public double[] CardMargin { get; init; } = Array.Empty<double>();
        public double CardRadius { get; init; }
        public double CardStrokeThickness { get; init; }
        public string CardFill { get; init; } = "";
        public string CardStroke { get; init; } = "";
        public double Width { get; init; }
        public double Height { get; init; }
    }

    private static AuditSnapshot? AuditSettingsWindow(Window? window, Window owner)
    {
        if (window is null) return null;
        var cards = window.GetVisualDescendants().OfType<SiaThemeCard>().Where(c => c.Classes.Contains("card")).ToList();
        var headings = window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("cardTitle")).ToList();
        var firstHeading = headings.FirstOrDefault();
        var firstCard = cards.FirstOrDefault();
        var scroll = (window as SiaFrameWindow)?.Body as ScrollViewer;
        var scrollContent = scroll?.Content as Control;
        var cardData = cards.Select(card =>
        {
            var heading = card.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.IsEffectivelyVisible && t.Classes.Contains("cardTitle"));
            return new
            {
                title = heading?.Text ?? "",
                heading_font = heading is null ? 0 : Math.Round(heading.FontSize, 2),
                heading_classes = heading is null ? "" : string.Join(" ", heading.Classes),
                width = Math.Round(card.Bounds.Width, 2),
                height = Math.Round(card.Bounds.Height, 2),
                padding = new[] { card.Padding.Left, card.Padding.Top, card.Padding.Right, card.Padding.Bottom },
                margin = new[] { card.Margin.Left, card.Margin.Top, card.Margin.Right, card.Margin.Bottom },
                radius = card.Radius.TopLeft,
                stroke_thickness = card.StrokeThickness,
                classes = string.Join(" ", card.Classes),
            };
        }).ToList();
        object? rows = null;
        if (window is SiaSectionsSettingsWindow sections)
        {
            rows = sections.OptionRows.Select(row =>
            {
                var control = sections.FindRowControl(row.Id);
                return new
                {
                    id = row.Id,
                    kind = row.Kind.ToString(),
                    control = control?.GetType().Name ?? "",
                    classes = control is StyledElement styled ? string.Join(" ", styled.Classes) : "",
                    is_enabled = control?.IsEnabled ?? false,
                };
            }).ToList();
        }
        var padding = firstCard?.Padding ?? default;
        var margin = firstCard?.Margin ?? default;
        var data = new
        {
            type = window.GetType().Name,
            base_type = window.GetType().BaseType?.Name ?? "",
            visible = window.IsVisible,
            width = Math.Round(window.Bounds.Width, 2),
            height = Math.Round(window.Bounds.Height, 2),
            owner_width = Math.Round(owner.Bounds.Width, 2),
            owner_height = Math.Round(owner.Bounds.Height, 2),
            ratio_width = Math.Round(window.Bounds.Width / Math.Max(1, owner.Bounds.Width), 4),
            ratio_height = Math.Round(window.Bounds.Height / Math.Max(1, owner.Bounds.Height), 4),
            body_is_scroll = scroll is not null,
            scroll_content = scrollContent?.GetType().Name ?? "",
            scroll_margin = scrollContent is null
                ? Array.Empty<double>()
                : new[] { scrollContent.Margin.Left, scrollContent.Margin.Top, scrollContent.Margin.Right, scrollContent.Margin.Bottom },
            card_count = cards.Count,
            cards = cardData,
            heading_count = headings.Count,
            all_headings_card_title = cards.Count > 0 && headings.Count >= cards.Count,
            rows,
        };
        return new AuditSnapshot
        {
            Data = data,
            HeadingFontSize = firstHeading?.FontSize ?? 0,
            HeadingWeight = firstHeading?.FontWeight.ToString() ?? "",
            HeadingForeground = firstHeading?.Foreground?.ToString() ?? "",
            CardPadding = new[] { padding.Left, padding.Top, padding.Right, padding.Bottom },
            CardMargin = new[] { margin.Left, margin.Top, margin.Right, margin.Bottom },
            CardRadius = firstCard?.Radius.TopLeft ?? 0,
            CardStrokeThickness = firstCard?.StrokeThickness ?? 0,
            CardFill = firstCard?.Fill?.ToString() ?? "",
            CardStroke = firstCard?.Stroke?.ToString() ?? "",
            Width = window.Bounds.Width,
            Height = window.Bounds.Height,
        };
    }

    /// Где окно и его край на экране. Снимок экрана на ПК со масштабом DPI врёт,
    /// поэтому край панели (нет ли обреза справа и сверху) проверяем числами.
    private static string Geometry(Window window)
    {
        try
        {
            var b = window.Bounds;
            var topLeft = window.PointToScreen(new Point(0, 0));
            var bottomRight = window.PointToScreen(new Point(b.Width, b.Height));

            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            var area = screen?.Bounds ?? default;
            var work = screen?.WorkingArea ?? default;
            var scale = screen?.Scaling ?? 1;

            return "{\"ok\":true" +
                   ",\"state\":\"" + window.WindowState + "\"" +
                   ",\"client\":{\"w\":" + (int)Math.Round(b.Width) + ",\"h\":" + (int)Math.Round(b.Height) + "}" +
                   ",\"client_tl\":{\"x\":" + topLeft.X + ",\"y\":" + topLeft.Y + "}" +
                   ",\"client_br\":{\"x\":" + bottomRight.X + ",\"y\":" + bottomRight.Y + "}" +
                   ",\"screen\":{\"x\":" + area.X + ",\"y\":" + area.Y +
                        ",\"w\":" + area.Width + ",\"h\":" + area.Height + "}" +
                   ",\"work\":{\"x\":" + work.X + ",\"y\":" + work.Y +
                        ",\"w\":" + work.Width + ",\"h\":" + work.Height + "}" +
                   ",\"scale\":" + scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                   "}";
        }
        catch (Exception ex)
        {
            return "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
        }
    }

    /// Окно, нарисованное самой Avalonia в PNG: панель, кнопки и поля видны как есть,
    /// без снимка экрана (он на масштабе DPI растягивает картинку).
    private static string Render(Window window)
    {
        try
        {
            var width = (int)Math.Round(window.Bounds.Width);
            var height = (int)Math.Round(window.Bounds.Height);
            if (width <= 0 || height <= 0)
                return "{\"ok\":false,\"error\":\"окно ещё не разложено\"}";

            var root = window.Content as Control ?? window;
            var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(root);

            var file = Path.Combine(AppContext.BaseDirectory,
                ReferenceEquals(window, _window) ? "render_main.png" : "render_session.png");
            bitmap.Save(file, new PngBitmapEncoderOptions());

            Program.Log("render: " + file + " (" + width + "x" + height + ")");
            return "{\"ok\":true,\"path\":\"" + file.Replace("\\", "\\\\") +
                   "\",\"width\":" + width + ",\"height\":" + height + "}";
        }
        catch (Exception ex)
        {
            Program.Log("render error: " + ex.Message);
            return "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
        }
    }

    private static string State(Window window)
    {
        var p = window.Position;
        var b = window.Bounds;
        return "{\"ok\":true,\"x\":" + p.X + ",\"y\":" + p.Y +
               ",\"width\":" + (int)b.Width + ",\"height\":" + (int)b.Height +
               ",\"state\":\"" + window.WindowState + "\"" +
               ",\"visible\":" + (window.IsVisible ? "true" : "false") +
               ",\"look\":" + (_vm?.LookJson() ?? "{}") + "}";
    }

    /// Тексты шапки: натуральная ширина против места в раскладке. Если натуральная
    /// ширина больше — текст обрезан (многоточие или клип), это провал проверки.
    private static string HeaderJson(Window window)
    {
        try
        {
            var header = window.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => border.Name == "HeaderBar");
            if (header is null) return "{\"ok\":false,\"error\":\"шапка не найдена\"}";

            var texts = new List<object>();
            foreach (var block in header.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!block.IsEffectivelyVisible) continue;
                var text = block.Text ?? "";
                if (text.Length == 0) continue;

                var formatted = new FormattedText(text, CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
                    block.FontSize, Brushes.Black);
                var natural = formatted.WidthIncludingTrailingWhitespace;
                var pos = block.TranslatePoint(new Point(0, 0), header);

                texts.Add(new
                {
                    text,
                    x = Math.Round(pos?.X ?? -1, 1),
                    y = Math.Round(pos?.Y ?? -1, 1),
                    w = Math.Round(block.Bounds.Width, 1),
                    h = Math.Round(block.Bounds.Height, 1),
                    weight = block.FontWeight.ToString(),
                    color = (block.Foreground as ISolidColorBrush)?.Color.ToString() ?? "",
                    natural = Math.Round(natural, 1),
                    fit = natural <= block.Bounds.Width + 0.75,
                    trimming = block.TextTrimming.ToString(),
                    clipped = pos is null || pos.Value.X < -0.5 || pos.Value.Y < -0.5
                              || pos.Value.X + block.Bounds.Width > header.Bounds.Width + 0.5
                              || pos.Value.Y + block.Bounds.Height > header.Bounds.Height + 0.5
                });
            }

            // Контурные значки панели инструментов: владелец, геометрия, отсутствие заливки,
            // толщина обводки и размер. Нужно, чтобы живая проверка не полагалась только на глаз.
            var paths = new List<object>();
            foreach (var shape in header.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>())
            {
                if (!shape.IsEffectivelyVisible) continue;
                var ownerButton = shape.GetVisualAncestors().OfType<Button>().FirstOrDefault();
                if (ownerButton is not null && ownerButton.Classes.Contains("sysBtn")) continue;
                paths.Add(new
                {
                    toolbar = true,
                    owner = ownerButton is null ? "" : string.Join(" ", ownerButton.Classes),
                    fill_none = shape.Fill is null,
                    stroke_thickness = double.IsFinite(shape.StrokeThickness) ? shape.StrokeThickness : 0,
                    w = double.IsFinite(shape.Width) ? shape.Width : 0,
                    h = double.IsFinite(shape.Height) ? shape.Height : 0,
                    stroke = shape.Stroke?.ToString() ?? "",
                    data = shape.Data?.ToString() ?? ""
                });
            }

            return JsonSerializer.Serialize(new
            {
                ok = true,
                window = window.GetType().Name,
                header_w = Math.Round(header.Bounds.Width, 1),
                header_h = Math.Round(header.Bounds.Height, 1),
                texts,
                paths
            });
        }
        catch (Exception ex)
        {
            return "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
        }
    }

    /// Значки доступа в карточках ПК: какой виден (мышь/глаз), его штрих, заливка
    /// и смещение геометрического центра от центра кнопки.
    private static string AccessIconsJson()
    {
        try
        {
            if (_window is not MainWindow main) return "{\"ok\":false,\"error\":\"нет главного окна\"}";

            var icons = new List<object>();
            foreach (var button in main.GetVisualDescendants().OfType<Button>()
                         .Where(b => b.Classes.Contains("accessMode")))
            {
                var device = button.DataContext as DeviceItemViewModel;
                var icon = button.GetVisualDescendants().OfType<SiaIcon>()
                    .FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
                var shape = button.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Shapes.Path>()
                    .FirstOrDefault(p => p.IsEffectivelyVisible);
                if (shape?.Data is null) continue;
                var plate = button.GetVisualDescendants().OfType<Border>()
                    .FirstOrDefault(b => b.Classes.Contains("accessPlate") && b.IsEffectivelyVisible);
                double plateX = 0, plateY = 0, plateW = 0, plateH = 0;
                if (plate is not null && plate.TransformToVisual(button) is { } pm)
                {
                    plateX = pm.M31;
                    plateY = pm.M32;
                    plateW = plate.Bounds.Width;
                    plateH = plate.Bounds.Height;
                }

                var geometry = shape.Data.Bounds;
                var matrix = shape.TransformToVisual(button);
                if (matrix is null) continue;
                var m = matrix.Value;
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (var (gx, gy) in new[]
                         {
                             (geometry.X, geometry.Y),
                             (geometry.Right, geometry.Y),
                             (geometry.X, geometry.Bottom),
                             (geometry.Right, geometry.Bottom)
                         })
                {
                    var tx = gx * m.M11 + gy * m.M21 + m.M31;
                    var ty = gx * m.M12 + gy * m.M22 + m.M32;
                    minX = Math.Min(minX, tx);
                    maxX = Math.Max(maxX, tx);
                    minY = Math.Min(minY, ty);
                    maxY = Math.Max(maxY, ty);
                }

                icons.Add(new
                {
                    device = device?.Name ?? "",
                    full_access = device?.IsFullAccess ?? false,
                    view_only_class = button.Classes.Contains("viewOnly"),
                    access_icon = icon?.IconId ?? "unknown",
                    button_w = Math.Round(button.Bounds.Width, 2),
                    button_h = Math.Round(button.Bounds.Height, 2),
                    background = (plate?.Background ?? button.Background)?.ToString() ?? "",
                    button_background = button.Background?.ToString() ?? "",
                    plate_visible = plate is not null,
                    plate_w = Math.Round(plateW, 2),
                    plate_h = Math.Round(plateH, 2),
                    plate_x = Math.Round(plateX, 2),
                    plate_y = Math.Round(plateY, 2),
                    plate_gap_left = Math.Round(plateX, 2),
                    plate_gap_top = Math.Round(plateY, 2),
                    plate_gap_right = Math.Round(button.Bounds.Width - plateX - plateW, 2),
                    plate_gap_bottom = Math.Round(button.Bounds.Height - plateY - plateH, 2),
                    plate_square = plate is not null && Math.Abs(plateW - plateH) < 0.01,
                    stroke = shape.StrokeThickness,
                    fill_none = shape.Fill is null,
                    path_w = double.IsFinite(shape.Width) ? shape.Width : 0,
                    path_h = double.IsFinite(shape.Height) ? shape.Height : 0,
                    ink_w = Math.Round(maxX - minX, 2),
                    ink_h = Math.Round(maxY - minY, 2),
                    dx = Math.Round((minX + maxX) / 2 - button.Bounds.Width / 2, 2),
                    dy = Math.Round((minY + maxY) / 2 - button.Bounds.Height / 2, 2)
                });
            }

            return JsonSerializer.Serialize(new { ok = true, accent = SiaThemeRuntime.Current.Accent, icons });
        }
        catch (Exception ex)
        {
            return "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
        }
    }

    /// Нарисовать панель файлов в PNG. Чтобы стили и шаблоны применились,
    /// панель на секунду ставится в окно за пределами экрана, затем снимается.
    private static void RenderFilesPanel()
    {
        try
        {
            const int width = 1400;
            const int height = 820;

            if (_clipboard is null) return;

            var view = new ExplorerView(_clipboard);

            var host = new Window
            {
                Content = view,
                Width = width,
                Height = height,
                Position = new PixelPoint(-4000, -4000),
                WindowDecorations = Avalonia.Controls.WindowDecorations.None,
                ShowInTaskbar = false
            };

            host.Show();

            DispatcherTimer.RunOnce(() =>
            {
                try
                {
                    var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        new Avalonia.PixelSize(width, height), new Avalonia.Vector(96, 96));

                    bitmap.Render(view);

                    var file = Path.Combine(AppContext.BaseDirectory, "files_panel.png");
                    // Новый способ сохранения: параметры кодировщика вместо числа качества (устарело в Avalonia 12).
                    bitmap.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());

                    Program.Log("render: " + file);
                }
                catch (Exception ex)
                {
                    Program.Log("render error: " + ex.Message);
                }
                finally
                {
                    try { host.Close(); } catch { }
                }
            }, TimeSpan.FromSeconds(1.5));
        }
        catch (Exception ex)
        {
            Program.Log("render start: " + ex.Message);
        }
    }

    /// Снимок всего окна — средствами Avalonia, без внешних зависимостей.
    private static string Screenshot(Window window)
    {
        try
        {
            var width = (int)Math.Round(window.Bounds.Width);
            var height = (int)Math.Round(window.Bounds.Height);
            if (width <= 0 || height <= 0)
                return "{\"ok\":false,\"error\":\"окно ещё не разложено\"}";

            // Снимаем ВСЁ окно вместе с нарисованной панелью: PrintWindow + BMP (без внешних пакетов).
            var file = Path.Combine(AppContext.BaseDirectory, "screenshot.bmp");
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return "{\"ok\":false,\"error\":\"нет окна\"}";

            if (!Shot.CaptureScreen(handle, file))
                return "{\"ok\":false,\"error\":\"не удалось снять окно\"}";

            Program.Log("screenshot: " + file + " (" + width + "x" + height + ")");
            return "{\"ok\":true,\"path\":\"" + file.Replace("\\", "\\\\") + "\",\"width\":" + width + ",\"height\":" + height + "}";
        }
        catch (Exception ex)
        {
            Program.Log("screenshot error: " + ex.Message);
            return "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}";
        }
    }
}
