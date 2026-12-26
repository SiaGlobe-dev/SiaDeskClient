/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Куда отправлять и откуда забирать буфер: адрес службы и токен сессии.
public sealed record ClipboardEndpoint(string ServerBase, string Token);

/// Сколько отправлено из всего — для полосы прогресса.
/// FileIndex/FileCount — место текущего файла в общем списке,
/// FileSent/FileTotal — байты текущего файла.
public readonly record struct ClipboardTransfer(
    long Sent,
    long Total,
    string Name,
    int FileIndex = 0,
    int FileCount = 0,
    long FileSent = 0,
    long FileTotal = 0);

/// Итог одной операции буфера: Ok — получилось, Text — что показать человеку.
public sealed record ClipboardResult(bool Ok, string Text)
{
    public static ClipboardResult Good(string text) => new(true, text);
    public static ClipboardResult Bad(string text) => new(false, text);
}

/// Просьба сервера отдать один элемент пакета.
public sealed record ClipboardRequest(string Packet, string ResId);

/// Буфер обмена как сервис: паспорт, передача файлов и текста, приём с сервера
/// и слежение за буфером Windows. Ни одного окна и ни одной статической переменной:
/// всё состояние живёт в этом объекте, а UI подписывается на события.
public enum PasteCancelOutcome
{
    /// Ожидания этого паспорта уже нет (снято ранее или заменено другим).
    None = 0,
    /// Ожидание ещё было активно и отменено этим вызовом.
    Cancelled = 1,
    /// Вставка уже атомарно принята сервисом — передачу отменять нельзя.
    AlreadyAccepted = 2
}

public interface IClipboardService
{
    ClipboardEndpoint? Endpoint { get; }
    bool IsAttached { get; }

    string PassportPath { get; }
    string PacketDir { get; }
    string InboxDir { get; }
    /// ID этого запущенного экземпляра <UnixTime>-<GUID>.
    string InstanceId { get; }
    string ActivePassportJson { get; }
    string ActivePassportId { get; }
    /// <summary>Отменяет только ещё ожидающий паспорт: принятую вставку/передачу не трогает.</summary>
    PasteCancelOutcome CancelPendingPaste(string reason = "user", string? expectedPassportId = null);
    bool HasPendingPaste { get; }
    string ConnectedServerInstanceId { get; }
    string ServiceInstanceId { get; }

    bool IsWatching { get; }

    /// Подключение к службе: с этого момента паспорт и приём работают.
    void Attach(string serverBase, string token);
    void Detach();

    /// Слежение за буфером Windows и опрос сервера (идемпотентно).
    void StartWatching();
    void StopWatching();

    /// Журнал операций буфера — строки для окна и файла журнала.
    event Action<string>? Line;

    /// Принят ПАСПОРТ (этап 1): номер пакета, путь к записанному JSON и строка для окна.
    event Action<string, string, string>? PassportReceived;
    /// Этап 1: событие для встроенного инспектора буфера.
    event Action<PassportActivity>? PassportActivity;
    /// Изменились ID сторон/активный паспорт — полосы и инспектор обновляют текст.
    event Action? PassportStateChanged;

    /// Этап 1: сформировать лёгкий JSON-паспорт из буфера Windows и отправить
    /// в единственный активный слот службы. Байты файлов не передаются.
    Task<ClipboardResult> PublishCurrentPassportAsync(string trigger = "manual", CancellationToken token = default);
    /// Автоотправка при изменении локального буфера (для отладки можно выключить).
    bool AutoPassport { get; set; }

    /// Забирать ли файлы сразу после паспорта. По умолчанию ДА: копирование
    /// завершается реальным переносом данных, а не остановкой на JSON.
    bool Materialize { get; set; }

    /// Идёт отдача файла по просьбе сервера: имя пакета, затем прогресс и итог.
    event Action<string>? TransferStarted;
    event Action<ClipboardTransfer>? TransferProgress;
    event Action<string>? TransferFinished;

    /// «Копировать»: собрать и записать PASSPORT.JSON из буфера Windows.
    /// send — сразу отправить паспорт службе (файлы поедут по её команде).
    Task<ClipboardResult> CopyClipboardAsync(bool send, CancellationToken token = default);

    /// Собрать простой паспорт по путям (команда --passport).
    Task<ClipboardResult> SavePassportAsync(IReadOnlyList<string> paths, CancellationToken token = default);

    /// Отправить только паспорт: файлы служба заберёт сама.
    Task<ClipboardResult> SendPassportAsync(IReadOnlyList<string> paths,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default);

    /// Отправить пакет: паспорт, затем байты файлов кусками и подтверждение.
    /// direction — "client-to-server" (владелец файлов клиент) или
    /// "server-to-client" (файлы на сервере, peerNode — его номер узла).
    /// targetPath — необязательная папка получателя (Проводник).
    Task<ClipboardResult> SendPathsAsync(IReadOnlyList<string> paths,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default,
        string direction = "client-to-server", string peerNode = "", string targetPath = "");

    /// Сервер → Клиент по выбору в Проводнике: служба собирает манифест из
    /// файлов сервера, клиент скачивает куски в свою папку и сверяет SHA-256.
    Task<ClipboardResult> CopyServerPathAsync(string serverPath, string targetPath,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default);

    /// Отправить то, что лежит в буфере этого ПК (файлы, текст, картинку).
    Task<ClipboardResult> SendClipboardAsync(IProgress<ClipboardTransfer>? progress = null,
        CancellationToken token = default);

    /// Забрать с сервера скопированное там и положить в свой буфер.
    Task<ClipboardResult> FetchAsync(CancellationToken token = default);

    /// Что служба просит отдать.
    Task<IReadOnlyList<ClipboardRequest>> FetchRequestsAsync(CancellationToken token = default);

    /// Отдать один элемент пакета по просьбе службы.
    Task<ClipboardResult> SendRequestedItemAsync(string packet, string res,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default);

    /// Сказать службе, что элемент отдан.
    Task CompleteRequestAsync(string packet, string res, CancellationToken token = default);
}

/// Реализация буфера: HTTP из фабрики, буфер Windows через IClipboardDevice,
/// паспорта — через ClipboardPassport. Таймеры слежения живут здесь же.
public sealed partial class ClipboardService : IClipboardService, IDisposable
{
    private const int Chunk = 262144;

    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;
    private readonly IClipboardDevice _device;
    private readonly ClipboardPassport _passport;

    private readonly object _watchSync = new();
    private readonly HashSet<string> _served = new(StringComparer.Ordinal);
    /// Паспорта, которые уже приняли: повторно не пишем и не шумим в журнале.
    private readonly HashSet<string> _passportsSeen = new(StringComparer.Ordinal);
    private Timer? _watch;
    private Timer? _incoming;
    private Timer? _requests;
    private volatile ClipboardEndpoint? _endpoint;
    private long _seen;
    /// Счётчик опросов: раз в минуту напоминаем службе свой номер узла.
    private int _announceTicks;
    private int _sending;
    private int _fetching;
    private bool _offlineWarned;

    public ClipboardService(IHttpClientFactory http, ILogger log, IClipboardDevice device, ClipboardPassport passport)
    {
        _http = http;
        _log = log;
        _device = device;
        _passport = passport;
    }

    public ClipboardEndpoint? Endpoint => _endpoint;
    public bool IsAttached => _endpoint is not null;
    public string PassportPath => _passport.PassportPath;
    public string PacketDir => _passport.PacketDir;
    public string InboxDir => _passport.InboxDir;
    public string InstanceId => _instanceId;
    public bool IsWatching => _watch is not null;

    public event Action<string>? Line;
    public event Action<string>? TransferStarted;
    public event Action<ClipboardTransfer>? TransferProgress;
    public event Action<string>? TransferFinished;
    public event Action<string, string, string>? PassportReceived;

    /// После паспорта сразу забираем данные (а не только показываем путь к JSON).
    public bool Materialize { get; set; } = true;

    private HttpClient Client()
    {
        var client = _http.CreateClient("clipboard");
        client.Timeout = TimeSpan.FromSeconds(120);
        return client;
    }

    private void Log(string text)
    {
        Line?.Invoke(text);
        _log.Info("буфер: " + text);
    }

    // ------------------------------------------------------------ подключение

    public void Attach(string serverBase, string token)
    {
        var server = (serverBase ?? "").TrimEnd('/');
        if (server.Length == 0)
        {
            Detach();
            return;
        }

        _endpoint = new ClipboardEndpoint(server, token ?? "");
        _offlineWarned = false;
        StartWatching();
        Log("подключение к службе: " + server);

        // Представляемся службе: она подставит наш номер в паспорт получателю.
        AnnounceNode();
    }

    /// «Я клиент, мой номер узла такой-то» — чтобы в паспорте у сервера
    /// стоял номер получателя, а не пусто. Повторяем раз в минуту:
    /// служба могла перезапуститься и забыть.
    private void AnnounceNode()
    {
        var endpoint = _endpoint;
        if (endpoint is null) return;

        _ = Task.Run(async () =>
        {
            try
            {
                using var reply = await Client().PostAsync(Url(endpoint, "/api/node/announce"),
                    JsonBody(new JsonObject
                    {
                        ["role"] = "client",
                        ["node"] = _passport.Node,
                        ["pc"] = Environment.MachineName
                    }));

                if (reply.IsSuccessStatusCode)
                    Log("служба знает наш номер: " + _passport.Node);
            }
            catch
            {
                // Служба ещё не поднялась — представимся в следующий раз.
            }
        });
    }

    public void Detach()
    {
        if (_endpoint is null) return;

        _endpoint = null;
        StopWatching();
        lock (_stage1Sync)
        {
            _serverInstanceId = "";
            _serviceInstanceId = "";
            _passportRevision = 0;
        }
        RaisePassportState();
        Log("отключено от службы — паспорт больше не отправляем");
    }

    // ------------------------------------------------------------ слежение

    public void StartWatching()
    {
        lock (_watchSync)
        {
            if (_watch is not null) return;

            _seen = _device.SequenceNumber();

            // Этап 1: только лёгкий JSON-паспорт. Частый опрос даёт мгновенную
            // доставку; старые таймеры загрузки файлов из буфера не запускаются.
            _watch = new Timer(_ => WatchTick(), null, 180, 180);
            _incoming = new Timer(_ => IncomingTick(), null, 120, 180);
            // Этап 2: отдельный опрос просьб получателя. Пока идёт отдача файлов,
            // приём новых паспортов этим таймером не блокируется.
            _stage2Timer = new Timer(_ => Stage2SenderTick(), null, 260, 260);

            Log("слежение включено (этап 1: только JSON-паспорт, без байтов файлов)");
        }
    }

    public void StopWatching()
    {
        lock (_watchSync)
        {
            if (_watch is null) return;

            _watch.Dispose();
            _watch = null;

            _incoming?.Dispose();
            _incoming = null;

            _requests?.Dispose();
            _requests = null;

            _stage2Timer?.Dispose();
            _stage2Timer = null;

            Log("слежение выключено");
        }
    }

    /// Буфер Windows поменялся: формируем только лёгкий JSON-паспорт (этап 1).
    private void WatchTick()
    {
        if (Volatile.Read(ref _sending) != 0) return;

        try
        {
            var now = _device.SequenceNumber();
            if (now == Interlocked.Read(ref _seen)) return;
            Interlocked.Exchange(ref _seen, now);

            // Наш собственный буфер (метка SiaDesk) — не копирование человека:
            // иначе получится петля «хозяин положил → клиент отправил → хозяин положил».
            if (_device.HasMarker())
            {
                Log("изменение от самой программы (метка SiaDesk) — пропускаем");
                return;
            }

            if (_endpoint is null)
            {
                if (_offlineWarned) return;
                _offlineWarned = true;
                Log("сервер не выбран — паспорта не создаём");
                return;
            }

            _offlineWarned = false;
            // Диагностический режим локального контура: можно временно выключить
            // отправку на одной стороне, чтобы проверить направление независимо.
            if (!_autoPassport) return;

            var snapshot = _device.Read();

            if (snapshot.Files.Count > 0)
            {
                // ЭТАП 1: собираем и отправляем ТОЛЬКО паспорт, байты не читаются для передачи.
                Log("буфер Windows: файлы/папки — формирую лёгкий JSON-паспорт");
                _ = PublishSnapshotStage1Async(snapshot, "auto");
                return;
            }

            if (!string.IsNullOrWhiteSpace(snapshot.Text) || snapshot.Png is { Length: > 0 })
            {
                var what = snapshot.Text.Length > 0 && snapshot.Png is { Length: > 0 }
                    ? "текст и картинка"
                    : snapshot.Text.Length > 0
                        ? "текст (" + snapshot.Text.Length + " знаков)"
                        : "картинка (" + (snapshot.Png!.Length / 1024) + " КБ)";

                Log("скопирован " + what);
                _ = PublishSnapshotStage1Async(snapshot, "auto");
            }
        }
        catch (Exception ex)
        {
            Log("слежение — " + ex.Message);
        }
    }

    /// Приём: раз в 2,5 секунды спрашиваем службу, не скопировали ли что-то на той стороне.
    private void IncomingTick()
    {
        if (Interlocked.CompareExchange(ref _fetching, 1, 0) != 0) return;

        try
        {
            if (_endpoint is null) return;

            // Раз в минуту напоминаем службе, кто мы: она могла перезапуститься.
            if (++_announceTicks % 24 == 0) AnnounceNode();

            // Этап 1: принимаем только один активный паспорт и никогда не
            // скачиваем байты. Полученный JSON сразу кладётся файлом в буфер.
            PollStage1Async().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log("приём — " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _fetching, 0);
        }
    }

    /// Служба просит отдать элемент — показываем ход и отдаём.
    private void RequestsTick()
    {
        if (Volatile.Read(ref _sending) != 0) return;

        try
        {
            var list = FetchRequestsAsync().GetAwaiter().GetResult();

            foreach (var request in list)
            {
                if (!_served.Add(request.Packet + "|" + request.ResId)) continue;

                Interlocked.Exchange(ref _sending, 1);

                try
                {
                    TransferStarted?.Invoke(request.Packet);

                    var progress = new Progress<ClipboardTransfer>(transfer => TransferProgress?.Invoke(transfer));
                    var report = SendRequestedItemAsync(request.Packet, request.ResId, progress)
                        .GetAwaiter().GetResult();

                    Log(report.Text + " (пакет " + request.Packet + ")");

                    // Пакет неизвестен (например, клиент перезапускался) — не считаем
                    // его отданным: попробуем ещё раз, когда описание появится.
                    if (!report.Ok) _served.Remove(request.Packet + "|" + request.ResId);

                    CompleteRequestAsync(request.Packet, request.ResId).GetAwaiter().GetResult();
                    TransferFinished?.Invoke(report.Text);
                }
                catch (Exception ex)
                {
                    Log("отдача не удалась — " + ex.Message);
                    _served.Remove(request.Packet + "|" + request.ResId);
                    TransferFinished?.Invoke("ошибка: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _sending, 0);
                }
            }
        }
        catch (Exception ex)
        {
            Log("запросы — " + ex.Message);
        }
    }

    // ------------------------------------------------------------ отправка

    public async Task<ClipboardResult> CopyClipboardAsync(bool send, CancellationToken token = default)
    {
        var snapshot = _device.Read();

        // Файлы и папки — главный случай: их копируют мышкой в Проводнике.
        if (snapshot.Files.Count > 0)
        {
            var manifest = _passport.Build(snapshot.Files,
                ClipboardPassport.Direction("client", "server"), "",
                out var files, out _);

            var path = _passport.Write(manifest);

            var head = "паспорт: " + ClipboardPassport.Describe(manifest) + " · " + path;

            if (!send) return ClipboardResult.Good(head);

            // Паспорт и данные — одним движением: сначала JSON, затем файлы.
            // «Только паспорт» оставлял пакет незавершённым, и вставка пустела.
            var sent = await SendPathsAsync(snapshot.Files, null, token);
            return ClipboardResult.Good(head + " · " + sent.Text);
        }

        // Текст — тоже копирование, паспорт нужен и для него.
        if (!string.IsNullOrWhiteSpace(snapshot.Text))
        {
            var manifest = _passport.BuildText(snapshot.Text,
                ClipboardPassport.Direction("client", "server"), out _);

            var path = _passport.Write(manifest);
            var head = "скопирован текст, знаков: " + snapshot.Text.Length + " · " + path;

            if (!send) return ClipboardResult.Good(head);

            return await SendContentAsync(snapshot.Text, snapshot.Png, null, token);
        }

        if (snapshot.Png is { Length: > 0 })
        {
            if (!send) return ClipboardResult.Good("скопирована картинка, " + (snapshot.Png.Length / 1024) + " КБ");

            return await SendContentAsync("", snapshot.Png, null, token);
        }

        return ClipboardResult.Bad("в буфере пусто — скопируйте файл, папку, текст или картинку");
    }

    public Task<ClipboardResult> SavePassportAsync(IReadOnlyList<string> paths, CancellationToken token = default)
    {
        try
        {
            var (path, passport) = _passport.WriteSimple(paths);

            var text = "файл: " + path + Environment.NewLine +
                       "элементов: " + passport["count"] + Environment.NewLine +
                       "размер: " + passport["total_size"];

            return Task.FromResult(ClipboardResult.Good(text));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ClipboardResult.Bad("паспорт не записан: " + ex.Message));
        }
    }

    public async Task<ClipboardResult> SendPassportAsync(IReadOnlyList<string> paths,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default)
    {
        return await SendPathsAsync(paths, progress, token);
    }

    public async Task<ClipboardResult> SendPathsAsync(IReadOnlyList<string> paths,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default,
        string direction = "client-to-server", string peerNode = "", string targetPath = "")
    {
        if (paths.Count == 0) return ClipboardResult.Bad("ничего не выбрано");

        var endpoint = _endpoint;
        if (endpoint is null) return ClipboardResult.Bad("нет подключения — отправить некуда");

        var manifest = _passport.Build(paths, direction, targetPath, out var parts, out var id, peerNode);

        // Пустой паспорт не отправляем: значит, по путям ничего не нашли.
        if (parts.Count == 0)
            return ClipboardResult.Bad("паспорт не отправлен — по этим путям ничего нет: " +
                                       string.Join("; ", paths.Take(3)));

        var outPath = _passport.WriteOut(manifest);
        _passport.Write(manifest);
        _passport.Remember(id, manifest, parts);

        Log("паспорт: " + ClipboardPassport.Describe(manifest) + " · " + outPath);
        var alreadyPresent = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            using var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/prepare"), JsonBody(manifest), token);

            if (!reply.IsSuccessStatusCode)
                return ClipboardResult.Bad("служба не приняла паспорт: " + await reply.Content.ReadAsStringAsync(token));

            // Служба вернула документ с заполненным получателем — сохраняем ИМЕННО ЕГО,
            // чтобы у отправителя в out лежал тот же паспорт, что у получателя.
            try
            {
                var answer = JsonNode.Parse(await reply.Content.ReadAsStringAsync(token));
                if (answer?["manifest"] is JsonObject filled)
                {
                    File.WriteAllText(outPath, filled.ToJsonString(Pretty()));
                    _passport.Write(filled);
                }
                if (answer?["already_present"] is JsonArray present)
                {
                    foreach (var entry in present)
                    {
                        var resId = entry?.ToString() ?? "";
                        if (resId.Length > 0) alreadyPresent.Add(resId);
                    }
                }
            }
            catch
            {
                // Не разобрали ответ — остаётся наш собственный паспорт, он верный.
            }
        }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("паспорт не отправлен: " + ex.Message);
        }

        var files = ClipboardPassport.Long(manifest["data"]?["files"]?["total_files"]);
        var folders = ClipboardPassport.Long(manifest["data"]?["files"]?["total_folders"]);
        var bytes = ClipboardPassport.Long(manifest["data"]?["files"]?["total_bytes"]);
        var fileParts = parts.Where(part => !part.IsFolder).ToList();
        var fileCount = fileParts.Count;
        long uploaded = 0;
        var number = 0;
        var skipped = 0;

        try
        {
            foreach (var part in fileParts)
            {
                token.ThrowIfCancellationRequested();
                number++;
                var size = new FileInfo(part.Source).Length;

                // Повторная попытка после обрыва: этот файл уже лежит в целевой
                // папке сервера с тем же размером и SHA-256. Не отправляем его
                // заново и показываем в общем прогрессе как уже принятый.
                if (alreadyPresent.Contains(part.ResId))
                {
                    uploaded += size;
                    skipped++;
                    progress?.Report(new ClipboardTransfer(uploaded, bytes, Path.GetFileName(part.Source),
                        number, fileCount, size, size));
                    continue;
                }

                progress?.Report(new ClipboardTransfer(uploaded, bytes, Path.GetFileName(part.Source),
                    number, fileCount, 0, size));

                await UploadItemAsync(endpoint, id, part, size, progress, token,
                    number, fileCount, bytes, uploaded);
                uploaded += size;
            }

            // Байты уже у службы: она сверит размер и SHA-256 каждого файла.
            var stateError = await StateAsync(endpoint, id, "ready", "", token);
            if (stateError is not null)
                return ClipboardResult.Bad("служба не приняла данные: " + stateError);
            if (skipped > 0)
                Log("уже на сервере, повторно не отправлялись: " + skipped + " файл(ов)");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log("передача не удалась: файлов " + files + ", папок " + folders + " — " + ex.Message);
            return ClipboardResult.Bad("передача не удалась: " + ex.Message);
        }

        Log("передано: файлов " + files + ", папок " + folders + ", " +
            ClipboardPassport.Trim(bytes) + " (пакет " + id + ")");

        return ClipboardResult.Good("передано: файлов " + files + ", папок " + folders +
                                    ", " + ClipboardPassport.Trim(bytes));
    }

    public async Task<ClipboardResult> CopyServerPathAsync(string serverPath, string targetPath,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default)
    {
        var endpoint = _endpoint;
        if (endpoint is null) return ClipboardResult.Bad("нет подключения — сервер не выбран");
        if (string.IsNullOrWhiteSpace(serverPath) || string.IsNullOrWhiteSpace(targetPath))
            return ClipboardResult.Bad("не указан путь на сервере или папка получения");

        string id;
        JsonObject manifest;
        try
        {
            using var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/server-offer"),
                JsonBody(new JsonObject { ["path"] = serverPath, ["target"] = targetPath }), token);
            var body = await reply.Content.ReadAsStringAsync(token);
            if (!reply.IsSuccessStatusCode)
                return ClipboardResult.Bad("сервер не подготовил пакет: " + body);

            var answer = JsonNode.Parse(body) as JsonObject;
            id = answer?["id"]?.ToString() ?? "";
            manifest = answer?["manifest"] as JsonObject ?? new JsonObject();
            if (id.Length == 0 || manifest.Count == 0)
                return ClipboardResult.Bad("сервер вернул пустой паспорт");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("сервер не подготовил пакет: " + ex.Message);
        }

        _passportsSeen.Add(id);
        var passportPath = _passport.WriteIn(manifest);
        _passport.Write(manifest);

        var files = ClipboardPassport.Long(manifest["data"]?["files"]?["total_files"]);
        var folders = ClipboardPassport.Long(manifest["data"]?["files"]?["total_folders"]);
        var bytes = ClipboardPassport.Long(manifest["data"]?["files"]?["total_bytes"]);
        var head = "паспорт получен: сервер → клиент · файлов " + files + ", папок " + folders +
                   ", " + ClipboardPassport.Trim(bytes) + " · " + passportPath;
        Log(head);
        PassportReceived?.Invoke(id, passportPath, head);

        return await DownloadToTargetAsync(endpoint, id, manifest, targetPath, progress, token);
    }

    /// Скачать готовый пакет в выбранную папку: потоково, кусками, с проверкой
    /// размера и SHA-256 каждого файла. Пустые папки создаются отдельными элементами.
    private async Task<ClipboardResult> DownloadToTargetAsync(ClipboardEndpoint endpoint, string id,
        JsonObject manifest, string targetPath, IProgress<ClipboardTransfer>? progress, CancellationToken token)
    {
        try
        {
            var items = manifest["data"]?["files"]?["items"] as JsonArray;
            if (items is null) return ClipboardResult.Bad("в паспорте нет списка файлов");

            var totalBytes = ClipboardPassport.Long(manifest["data"]?["files"]?["total_bytes"]);
            var fileCount = items.Count(entry => (entry?["type"]?.ToString() ?? "file") != "folder");
            var folderCount = ClipboardPassport.Long(manifest["data"]?["files"]?["total_folders"]);
            Directory.CreateDirectory(targetPath);

            long done = 0;
            var number = 0;
            var saved = 0;
            var folders = 0;
            var failed = new List<string>();
            var buffer = new byte[262144];

            foreach (var entry in items)
            {
                if (entry is not JsonObject item) continue;
                token.ThrowIfCancellationRequested();

                var type = item["type"]?.ToString() ?? "file";
                var path = item["path"]?.ToString() ?? item["name"]?.ToString() ?? "";
                var name = item["name"]?.ToString() ?? Path.GetFileName(path);
                var resId = item["res_id"]?.ToString() ?? "";
                var size = ClipboardPassport.Long(item["size"]);
                var sha = (item["sha256"]?.ToString() ?? "").ToLowerInvariant();
                var target = SafePath(targetPath, path);
                if (target is null)
                {
                    failed.Add(name + " — путь недопустим");
                    continue;
                }

                if (type == "folder")
                {
                    try { Directory.CreateDirectory(target); folders++; }
                    catch (Exception ex) { failed.Add(name + " — " + ex.Message); }
                    continue;
                }

                number++;
                progress?.Report(new ClipboardTransfer(done, totalBytes, name, number, fileCount, 0, size));

                try
                {
                    using var reply = await Client().GetAsync(
                        Url(endpoint, "/api/clipboard/res?packet=" + Uri.EscapeDataString(id) +
                                       "&res_id=" + Uri.EscapeDataString(resId)),
                        HttpCompletionOption.ResponseHeadersRead, token);
                    if (!reply.IsSuccessStatusCode)
                    {
                        failed.Add(name + " — сервер не отдал (" + (int)reply.StatusCode + ")");
                        continue;
                    }

                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    long sent = 0;
                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var source = await reply.Content.ReadAsStreamAsync(token))
                    await using (var to = new FileStream(target, FileMode.Create, FileAccess.Write,
                                     FileShare.None, 262144, true))
                    {
                        while (true)
                        {
                            var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                            if (read == 0) break;
                            await to.WriteAsync(buffer.AsMemory(0, read), token);
                            hasher.AppendData(buffer, 0, read);
                            sent += read;
                            done += read;
                            progress?.Report(new ClipboardTransfer(done, totalBytes, name, number, fileCount, sent, size));
                        }
                    }

                    var realSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                    if (sent != size)
                    {
                        failed.Add(name + " — размер не совпал (" + sent + " из " + size + ")");
                        try { File.Delete(target); } catch { }
                        continue;
                    }
                    if (sha.Length == 64 && realSha != sha)
                    {
                        failed.Add(name + " — SHA-256 не совпал");
                        try { File.Delete(target); } catch { }
                        continue;
                    }

                    saved++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed.Add(name + " — " + ex.Message);
                }
            }

            await DoneAsync(endpoint, id, saved, folders, done, token);
            if (failed.Count > 0)
            {
                Log("не доехало " + failed.Count + " из " + fileCount + ": " +
                    string.Join("; ", failed.Take(5)));
                return ClipboardResult.Bad("не доехало файлов " + failed.Count + " из " + fileCount +
                                           " · " + string.Join("; ", failed.Take(2)));
            }

            var text = "забрано файлов " + saved + " из " + fileCount +
                       (folders > 0 ? ", папок " + folders : "") + ", " + ClipboardPassport.Trim(done);
            Log(text + " (пакет " + id + ", сервер → клиент)");
            return ClipboardResult.Good(text);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("забрать не удалось: " + ex.Message);
        }
    }

    public async Task<ClipboardResult> SendClipboardAsync(IProgress<ClipboardTransfer>? progress = null,
        CancellationToken token = default)
    {
        var snapshot = _device.Read();

        if (snapshot.Files.Count > 0) return await SendPathsAsync(snapshot.Files, progress, token);

        if (snapshot.Text.Length > 0 || snapshot.Png is { Length: > 0 })
            return await SendContentAsync(snapshot.Text, snapshot.Png, progress, token);

        return ClipboardResult.Bad("в буфере этого ПК нет файлов, текста или картинки");
    }

    /// Текст и картинка едут одним пакетом: так вставка на той стороне получает
    /// и подпись, и изображение сразу, одним движением.
    private async Task<ClipboardResult> SendContentAsync(string text, byte[]? png,
        IProgress<ClipboardTransfer>? progress, CancellationToken token)
    {
        if (text.Length == 0 && png is not { Length: > 0 }) return ClipboardResult.Bad("нечего отправлять");

        var endpoint = _endpoint;
        if (endpoint is null) return ClipboardResult.Bad("нет подключения — отправить некуда");

        var id = _passport.NewId();
        var formats = new JsonArray();
        var data = new JsonObject();

        if (text.Length > 0)
        {
            formats.Add("text");
            data["text"] = new JsonObject
            {
                ["location"] = "inline",
                ["active_format"] = "text/plain",
                ["variants"] = new JsonArray { new JsonObject { ["format"] = "text/plain", ["value"] = text } }
            };
        }

        var imageRes = "";
        if (png is { Length: > 0 })
        {
            formats.Add("image");
            imageRes = "res_img_001";

            data["image"] = new JsonObject
            {
                ["location"] = "stream",
                ["res_id"] = imageRes,
                ["mime"] = "image/png",
                ["size"] = png.Length,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant()
            };
        }

        var manifest = new JsonObject
        {
            ["$schema"] = "sia.clipboard/3",
            ["id"] = id,
            ["direction"] = ClipboardPassport.Direction("client", "server"),
            ["state"] = "declared",
            ["created"] = DateTimeOffset.Now.ToString("o"),
            ["from"] = _passport.From("client"),
            ["to"] = ClipboardPassport.To("server"),
            ["kind"] = png is { Length: > 0 } ? (text.Length > 0 ? "text+image" : "image") : "text",
            ["formats"] = formats,
            ["data"] = data,
            ["target"] = new JsonObject { ["path"] = "" },
            ["result"] = new JsonObject
            {
                ["path"] = "",
                ["files"] = 0,
                ["folders"] = 0,
                ["bytes"] = 0,
                ["error"] = "",
                ["finished"] = null
            }
        };

        try
        {
            using (var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/prepare"), JsonBody(manifest), token))
            {
                if (!reply.IsSuccessStatusCode) return ClipboardResult.Bad("сервер не принял пакет");
            }

            if (png is { Length: > 0 }) await UploadAsync(endpoint, id, imageRes, png, token);

            await StateAsync(endpoint, id, "ready", "", token);
        }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("отправка не удалась: " + ex.Message);
        }

        progress?.Report(new ClipboardTransfer(png?.Length ?? text.Length, png?.Length ?? text.Length, "текст"));

        Log("отправлено: текст " + text.Length + " знаков, картинка " + (png?.Length ?? 0) + " байт");
        return ClipboardResult.Good("отправлено: текст " + text.Length + " знаков, картинка " +
                                    (png is null ? "нет" : (png.Length / 1024) + " КБ"));
    }

    /// Отправить картинку кусками (тело запроса — байты).
    private async Task UploadAsync(ClipboardEndpoint endpoint, string packet, string resId, byte[] payload,
        CancellationToken token)
    {
        var index = 0;

        for (var offset = 0; offset < payload.Length; offset += Chunk, index++)
        {
            var length = Math.Min(Chunk, payload.Length - offset);
            var part = new byte[length];
            Array.Copy(payload, offset, part, 0, length);

            using var content = new ByteArrayContent(part);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            var url = Url(endpoint, "/api/clipboard/chunk?packet=" + Uri.EscapeDataString(packet) +
                                   "&res_id=" + Uri.EscapeDataString(resId) + "&index=" + index);

            using var reply = await Client().PostAsync(url, content, token);
            if (!reply.IsSuccessStatusCode)
                throw new InvalidOperationException("кусок " + index + ": " + await reply.Content.ReadAsStringAsync(token));
        }
    }

    // ------------------------------------------------------------ приём

    public async Task<ClipboardResult> FetchAsync(CancellationToken token = default)
    {
        var endpoint = _endpoint;
        if (endpoint is null) return ClipboardResult.Bad("нет подключения — забрать неоткуда");

        JsonObject? packet = null;

        try
        {
            using (var reply = await Client().GetAsync(Url(endpoint, "/api/clipboard/pending?for=client"), token))
            {
                if (!reply.IsSuccessStatusCode) return ClipboardResult.Bad("сервер не ответил");

                var node = JsonNode.Parse(await reply.Content.ReadAsStringAsync(token)) as JsonObject;
                if (node?["packets"] is JsonArray packets && packets.Count > 0)
                {
                    // Берём САМЫЙ СВЕЖИЙ пакет, который ещё НЕ приняли.
                    // Уже принятый пропускаем: иначе при двух пакетах опрос
                    // вечно упирается в первый, а второй так и не доходит.
                    for (var index = packets.Count - 1; index >= 0; index--)
                    {
                        if (packets[index] is not JsonObject candidate) continue;

                        var candidateId = candidate["id"]?.ToString() ?? "";
                        if (candidateId.Length == 0 || _passportsSeen.Contains(candidateId)) continue;

                        packet = candidate;

                        if (candidate["manifest"]?["data"]?["image"] is JsonObject) break;
                    }
                }
            }

            if (packet is null) return ClipboardResult.Bad("на сервере нечего забирать");

            var id = packet["id"]?.ToString() ?? "";
            var manifest = packet["manifest"] as JsonObject;
            if (manifest is null || id.Length == 0) return ClipboardResult.Bad("пакет без описания");

            // ПЕРВЫМ делом — паспорт: кто, что и сколько скопировал. Пока данных
            // нет (пакет только объявлен), файлы не трогаем и ничего не вставляем:
            // раньше клиент бросался качать недоехавшее и оставлял один файл.
            var from = manifest["from"] as JsonObject;
            var direction = manifest["direction"]?.ToString() ?? "";
            var where = (from?["role"]?.ToString() ?? "сервер") +
                        (from?["pc"] is { } pc ? " «" + pc + "»" : "");

            var declared = packet["state"]?.ToString() ?? "";
            var files = manifest["data"]?["files"] as JsonObject;
            var items = files?["items"] as JsonArray;
            var totalFiles = ClipboardPassport.Long(files?["total_files"]);
            var totalBytes = ClipboardPassport.Long(files?["total_bytes"]);

            // Один пакет показываем РОВНО ОДИН РАЗ: опрос идёт каждые 2,5 с,
            // и без этой памяти журнал забивался одинаковыми строками.
            if (!_passportsSeen.Add(id))
                return ClipboardResult.Good("паспорт уже принят: " + where + " · пакет " + id);

            // Паспорт записан файлами; дальше идут данные, если получатель готов.
            var passportPath = _passport.WriteIn(manifest);
            _passport.Write(manifest);            // PASSPORT.JSON — последний полученный

            var passportText = "паспорт получен: " + where + " → клиент · файлов " + totalFiles +
                               ", " + ClipboardPassport.Trim(totalBytes) + " · " + passportPath;

            Log(passportText);
            PassportReceived?.Invoke(id, passportPath, passportText);

            var targetPath = manifest["target"]?["path"]?.ToString() ?? "";
            var directTarget = targetPath.Length > 0 && items is { Count: > 0 };
            if (!Materialize && !directTarget) return ClipboardResult.Good(passportText);

            if (items is { Count: > 0 } && declared != "ready")
            {
                // Данные ещё едут: показываем паспорт и ждём следующий опрос.
                return ClipboardResult.Good("паспорт получен: " + where + " · файлов " + totalFiles +
                                            ", " + ClipboardPassport.Trim(totalBytes) + " — данные идут");
            }

            // Файлы из Проводника (target.path задан) раскладываем непосредственно
            // в выбранную папку, без буфера обмена и без промежуточной папки пакета.
            if (directTarget)
                return await DownloadToTargetAsync(endpoint, id, manifest, targetPath, null, token);

            var dir = Path.Combine(_passport.InboxDir, id);
            Directory.CreateDirectory(dir);

            var saved = new List<string>();
            var text = "";
            byte[]? png = null;

            var data = manifest["data"] as JsonObject;

            if (data?["text"] is JsonObject textNode)
            {
                var active = textNode["active_format"]?.ToString() ?? "text/plain";
                if (textNode["variants"] is JsonArray variants)
                {
                    foreach (var variant in variants)
                    {
                        if (variant is JsonObject value && value["format"]?.ToString() == active)
                            text = value["value"]?.ToString() ?? "";
                    }
                }
            }

            // Файлы — по одному, с честным счётом. Один сбой не отменяет
            // остальные: в конце скажем, что именно не доехало.
            if (items is { Count: > 0 })
            {
                if (items.Count > 0) TransferStarted?.Invoke(where + " → клиент · паспорт получен");

                long done = 0;
                var failed = new List<string>();
                var number = 0;

                foreach (var entry in items)
                {
                    if (entry is not JsonObject item) continue;

                    var type = item["type"]?.ToString() ?? "file";
                    var path = item["path"]?.ToString() ?? "";
                    var name = item["name"]?.ToString() ?? Path.GetFileName(path);
                    var resId = item["res_id"]?.ToString() ?? "";
                    var size = ClipboardPassport.Long(item["size"]);

                    var target = SafePath(dir, path);
                    if (target is null)
                    {
                        failed.Add(name + " — путь недопустим");
                        continue;
                    }

                    if (type == "folder")
                    {
                        try { Directory.CreateDirectory(target); }
                        catch (Exception ex) { failed.Add(name + " — " + ex.Message); }

                        continue;
                    }

                    number++;
                    TransferProgress?.Invoke(new ClipboardTransfer(done, totalBytes, name,
                        number, items.Count, 0, size));

                    try
                    {
                        using var reply = await Client().GetAsync(
                            Url(endpoint, "/api/clipboard/res?packet=" + Uri.EscapeDataString(id) +
                                           "&res_id=" + Uri.EscapeDataString(resId)), token);

                        if (!reply.IsSuccessStatusCode)
                        {
                            failed.Add(name + " — сервер не отдал (" + (int)reply.StatusCode + ")");
                            continue;
                        }

                        var folder = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

                        await using (var to = new FileStream(target, FileMode.Create, FileAccess.Write,
                                         FileShare.None, 262144, true))
                        {
                            await reply.Content.CopyToAsync(to, token);
                        }

                        done += new FileInfo(target).Length;
                        saved.Add(target);
                    }
                    catch (Exception ex)
                    {
                        failed.Add(name + " — " + ex.Message);
                    }
                }

                if (failed.Count > 0)
                {
                    Log("не доехало " + failed.Count + " из " + items.Count + ": " +
                        string.Join("; ", failed.Take(5)));
                }

                // В буфер — верхние элементы копирования: папки и файлы как их видит человек.
                var top = TopLevel(saved, dir);
                _device.Write(top, "", null);

                var result = saved.Count == 0
                    ? ClipboardResult.Bad("ничего не принято: " + string.Join("; ", failed.Take(3)))
                    : ClipboardResult.Good("забрано файлов " + saved.Count + " из " + items.Count +
                                           (failed.Count > 0 ? " · не доехало " + failed.Count : ""));

                await DoneAsync(endpoint, id, saved.Count, 0, done, token);
                TransferFinished?.Invoke(result.Text);
                Log(result.Text + " (пакет " + id + ", направление " + direction + ")");

                return result;
            }

            if (data?["image"] is JsonObject image)
            {
                var resId = image["res_id"]?.ToString() ?? "";
                if (resId.Length > 0)
                {
                    using var reply = await Client().GetAsync(
                        Url(endpoint, "/api/clipboard/res?packet=" + Uri.EscapeDataString(id) +
                                       "&res_id=" + Uri.EscapeDataString(resId)), token);

                    if (reply.IsSuccessStatusCode) png = await reply.Content.ReadAsByteArrayAsync(token);
                }
            }

            _device.Write(saved, text, png);
            await DoneAsync(endpoint, id, saved.Count, 0, text.Length, token);

            Log("забрано с сервера: файлов " + saved.Count + (text.Length > 0 ? ", текст" : "") +
                (png is { Length: > 0 } ? ", картинка " + (png.Length / 1024) + " КБ" : ""));

            return ClipboardResult.Good("забрано: файлов " + saved.Count + (text.Length > 0 ? ", плюс текст" : ""));
        }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("забрать не удалось: " + ex.Message);
        }
    }

    /// Верхние элементы копирования: первый отрезок пути. Их и кладём в буфер,
    /// чтобы «Вставить» дало папку и файлы с настоящими именами, а не номер пакета.
    private static List<string> TopLevel(IEnumerable<string> saved, string root)
    {
        var tops = new List<string>();

        foreach (var file in saved)
        {
            var relative = Path.GetRelativePath(root, file);
            var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            var full = Path.Combine(root, first);

            if (!tops.Contains(full)) tops.Add(full);
        }

        return tops;
    }
    // ------------------------------------------------------------ просьбы службы

    public async Task<IReadOnlyList<ClipboardRequest>> FetchRequestsAsync(CancellationToken token = default)
    {
        var result = new List<ClipboardRequest>();
        var endpoint = _endpoint;
        if (endpoint is null) return result;

        try
        {
            using var reply = await Client().GetAsync(Url(endpoint, "/api/clipboard/requests"), token);
            if (!reply.IsSuccessStatusCode) return result;

            var node = JsonNode.Parse(await reply.Content.ReadAsStringAsync(token)) as JsonObject;
            if (node?["requests"] is not JsonArray list) return result;

            foreach (var entry in list)
            {
                if (entry is not JsonObject item) continue;

                var packet = item["packet"]?.ToString() ?? "";
                var res = item["res_id"]?.ToString() ?? "";
                if (packet.Length > 0 && res.Length > 0) result.Add(new ClipboardRequest(packet, res));
            }
        }
        catch (Exception ex)
        {
            Log("запросы — " + ex.Message);
        }

        return result;
    }

    public async Task<ClipboardResult> SendRequestedItemAsync(string packet, string res,
        IProgress<ClipboardTransfer>? progress = null, CancellationToken token = default)
    {
        var endpoint = _endpoint;
        if (endpoint is null) return ClipboardResult.Bad("пакет неизвестен — нет подключения");

        var part = _passport.Part(packet, res);
        if (part is null || part.Value.Source.Length == 0) return ClipboardResult.Bad("элемент неизвестен");

        var item = part.Value;

        // Папка в новом формате — только пустая (данных нет: её создаёт получатель).
        if (item.IsFolder) return ClipboardResult.Good("папка " + Path.GetFileName(item.Source) + " — без данных");

        var total = SizeOf(item.Source, false);

        try
        {
            await UploadItemAsync(endpoint, packet, item, total, progress, token);
        }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("отдать не удалось: " + ex.Message);
        }

        return ClipboardResult.Good("отдано: " + Path.GetFileName(item.Source));
    }

    public async Task CompleteRequestAsync(string packet, string res, CancellationToken token = default)
    {
        var endpoint = _endpoint;
        if (endpoint is null) return;

        try
        {
            using (var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/request/done"),
                       JsonBody(new JsonObject { ["packet"] = packet, ["res_id"] = res }), token))
            {
                if (!reply.IsSuccessStatusCode) return;
            }

            var known = _passport.Get(packet);
            if (known is null) return;

            var all = known.Value.Files.Count;
            var left = await CountLeftAsync(endpoint, packet, token);

            if (left == 0 && all > 0)
            {
                await StateAsync(endpoint, packet, "ready", "", token);
                Log("пакет готов: " + packet + " (все элементы отданы)");
            }
        }
        catch (Exception ex)
        {
            Log("запросы — " + ex.Message);
        }
    }

    private async Task<int> CountLeftAsync(ClipboardEndpoint endpoint, string packetId, CancellationToken token)
    {
        using var reply = await Client().GetAsync(Url(endpoint, "/api/clipboard/requests"), token);
        if (!reply.IsSuccessStatusCode) return 0;

        var node = JsonNode.Parse(await reply.Content.ReadAsStringAsync(token)) as JsonObject;
        if (node?["requests"] is not JsonArray list) return 0;

        return list.Count(entry => entry?["packet"]?.ToString() == packetId);
    }

    private async Task UploadItemAsync(ClipboardEndpoint endpoint, string packet, ClipboardFilePart part,
        long total, IProgress<ClipboardTransfer>? progress, CancellationToken token,
        int fileIndex = 0, int fileCount = 0, long overallTotal = 0, long overallBefore = 0)
    {
        // Один элемент — один файл. Никаких архивов: файл читается кусками,
        // поэтому и 5 МБ, и 500 МБ идут одним путём.
        var name = Path.GetFileName(part.Source);
        var reportTotal = overallTotal > 0 ? overallTotal : total;
        var reportBefore = overallTotal > 0 ? overallBefore : 0;
        progress?.Report(new ClipboardTransfer(reportBefore, reportTotal, name,
            fileIndex, fileCount, 0, total));

        var index = 0;
        long sent = 0;

        await using var stream = new FileStream(part.Source, FileMode.Open, FileAccess.Read, FileShare.Read,
            262144, true);

        var buffer = new byte[Chunk];

        while (true)
        {
            var length = await stream.ReadAsync(buffer.AsMemory(0, Chunk), token);
            if (length == 0) break;

            var slice = new byte[length];
            Array.Copy(buffer, slice, length);

            using var content = new ByteArrayContent(slice);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            var url = Url(endpoint, "/api/clipboard/chunk?packet=" + Uri.EscapeDataString(packet) +
                                   "&res_id=" + Uri.EscapeDataString(part.ResId) + "&index=" + index);

            using var reply = await Client().PostAsync(url, content, token);
            if (!reply.IsSuccessStatusCode)
                throw new InvalidOperationException("кусок не принят: " + await reply.Content.ReadAsStringAsync(token));

            sent += length;
            index++;
            progress?.Report(new ClipboardTransfer(reportBefore + sent, reportTotal, name,
                fileIndex, fileCount, sent, total));
        }
    }

    /// Текст и картинка уходят сразу, без кнопок и подтверждений (слежение).
    private async Task SendContentTrackedAsync()
    {
        Interlocked.Exchange(ref _sending, 1);

        try
        {
            var result = await SendClipboardAsync();
            Log(result.Text);
        }
        catch (Exception ex)
        {
            Log("отправка — " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _sending, 0);
        }
    }

    // ------------------------------------------------------------ мелочи

    private static bool IsLoopback(string server)
        => server.Contains("127.0.0.1", StringComparison.Ordinal) ||
           server.Contains("localhost", StringComparison.OrdinalIgnoreCase);

    private static string Url(ClipboardEndpoint endpoint, string path)
    {
        if (endpoint.Token.Length == 0) return endpoint.ServerBase + path;

        var tail = path.Contains('?') ? "&" : "?";
        return endpoint.ServerBase + path + tail + "key=" + Uri.EscapeDataString(endpoint.Token);
    }

    private static StringContent JsonBody(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private async Task<string?> StateAsync(ClipboardEndpoint endpoint, string id, string state, string error, CancellationToken token)
    {
        using var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/state"),
            JsonBody(new JsonObject { ["packet"] = id, ["state"] = state, ["target_path"] = "", ["error"] = error }), token);
        if (reply.IsSuccessStatusCode) return null;
        try { return await reply.Content.ReadAsStringAsync(token); }
        catch { return "служба отклонила состояние " + state; }
    }

    /// Итог вставки: путь, сколько файлов и папок легло, сколько байт.
    /// Служба пишет это в журнал — потом видно, что копирование закончилось.
    private async Task DoneAsync(ClipboardEndpoint endpoint, string id, int files, int folders, long bytes,
        CancellationToken token)
    {
        using var reply = await Client().PostAsync(Url(endpoint, "/api/clipboard/done"),
            JsonBody(new JsonObject
            {
                ["packet"] = id,
                ["state"] = "pasted",
                ["target_path"] = _passport.InboxDir,
                ["error"] = "",
                ["files"] = files,
                ["folders"] = folders,
                ["bytes"] = bytes
            }), token);
    }

    private static long SizeOf(string path, bool folder)
    {
        try
        {
            if (!folder) return new FileInfo(path).Length;

            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);
        }
        catch { return 0; }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// Красивый JSON без экранирования русских букв: человек должен читать файл глазами.
    private static System.Text.Json.JsonSerializerOptions Pretty() => new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string? SafePath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        if (relative.Contains("..", StringComparison.Ordinal)) return null;
        if (Path.IsPathRooted(relative)) return null;

        try
        {
            var clean = relative.Replace('/', '\\').TrimStart('\\');
            var full = Path.GetFullPath(Path.Combine(root, clean));
            return full.StartsWith(Path.GetFullPath(root) + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => StopWatching();
}
