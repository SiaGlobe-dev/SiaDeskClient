/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient.Services;

/// Этап 1 буфера: только метаданные. Один активный JSON-паспорт, без очередей,
/// без скачивания файлов и без всплывающей формы. Полученный паспорт пишется
/// одним файлом <UnixTime>-<GUID>.json и этот настоящий файл кладётся в буфер
/// Windows — вставку выполняет сам Проводник (Ctrl+V / контекстное меню).
public sealed partial class ClipboardService
{
    public event Action<PassportActivity>? PassportActivity;
    public event Action? PassportStateChanged;

    private readonly string _instanceId = AppInfo.InstanceId;
    private readonly object _stage1Sync = new();
    private readonly object _stage1Outbox = new();

    private ClipboardSnapshot? _pendingPassportSnapshot;
    private string _pendingPassportTrigger = "auto";
    private int _stage1Publishing;
    private int _stage1Polling;

    private long _passportRevision;
    private string _serviceInstanceId = "";
    private string _serverInstanceId = "";
    private string _activePassportJson = "";
    private string _activePassportId = "";
    private string _lastReceivedPassportId = "";

    private string? _stagedPassportFile;
    private string? _trackedPassportFile;
    private string? _trackedPassportId;
    private long _trackedPassportGeneration;
    private long _passportGenerationCounter;
    private string _lastClaimedPassportId = "";
    private long _trackedSinceMs;
    private long _lastPasteScanMs;
    private volatile bool _autoPassport = true;

    /// Единый срок ожидания вставки для фонового watcher, UI-таймера и прогресса.
    public const int PendingPasteWaitSeconds = 20;

    public bool AutoPassport { get => _autoPassport; set => _autoPassport = value; }

    public string ActivePassportJson { get { lock (_stage1Sync) return _activePassportJson; } }
    public string ActivePassportId { get { lock (_stage1Sync) return _activePassportId; } }
    public bool HasPendingPaste { get { lock (_stage1Sync) return _trackedPassportFile is not null; } }

    /// Диагностический стенд для /api/stage2/toast-test?arm=1: отмечает существующий
    /// временный файл в служебной папке как ожидающий вставки. Активное реальное
    /// ожидание не перезаписывает; буфер Windows и передача не затрагиваются.
    internal bool ArmPendingPasteForTest(string id)
    {
        try
        {
            string path = Path.Combine(StageDir, "__toast-test-pending.json");
            File.WriteAllText(path, "{\"test\":true}", new UTF8Encoding(false));
            lock (_stage1Sync)
            {
                if (_trackedPassportFile is not null || _trackedPassportId is not null) return false;
                _trackedPassportFile = path;
                _trackedPassportId = id;
                _trackedPassportGeneration = ++_passportGenerationCounter;
                _trackedSinceMs = Environment.TickCount64;
                _lastPasteScanMs = 0;
                _stage2SeenTargets.Clear();
            }
            Log("тест: подготовлено ожидание вставки " + id);
            return true;
        }
        catch { return false; }
    }

    /// Ручное закрытие плашки ожидания или её 20-секундный таймаут. Забываем только
    /// ещё ожидающий паспорт: атомарно принятая вставка и активная передача этапа 2
    /// продолжают работать, а устаревший callback не может отменить новый паспорт.
    public PasteCancelOutcome CancelPendingPaste(string reason = "user", string? expectedPassportId = null)
    {
        string? id = null;
        PasteCancelOutcome outcome;
        lock (_stage1Sync)
        {
            bool awaiting = _trackedPassportFile is not null || _trackedPassportId is not null;
            if (awaiting && (expectedPassportId is null
                             || string.Equals(_trackedPassportId, expectedPassportId, StringComparison.Ordinal)))
            {
                id = _trackedPassportId;
                _trackedPassportFile = null;
                _trackedPassportId = null;
                _trackedPassportGeneration = 0;
                _trackedSinceMs = 0;
                _lastPasteScanMs = 0;
                _stage2SeenTargets.Clear();
                outcome = PasteCancelOutcome.Cancelled;
            }
            else if (expectedPassportId is not null
                     && string.Equals(_lastClaimedPassportId, expectedPassportId, StringComparison.Ordinal))
                outcome = PasteCancelOutcome.AlreadyAccepted;
            else
                outcome = PasteCancelOutcome.None;
        }

        if (outcome != PasteCancelOutcome.Cancelled)
        {
            Log("буфер: ожидание вставки уже не активно (" + reason + ", " + outcome + ")");
            return outcome;
        }

        string how = reason == "timeout" ? "истекло время ожидания" : "закрыто вручную";
        Log("буфер: ожидание вставки " + id + " отменено — " + how + "; вставка больше не запускает передачу");
        return outcome;
    }

    public string ConnectedServerInstanceId { get { lock (_stage1Sync) return _serverInstanceId; } }
    public string ServiceInstanceId { get { lock (_stage1Sync) return _serviceInstanceId; } }

    private static readonly Lazy<string> StageDirLazy = new(ResolveStageDir, LazyThreadSafetyMode.ExecutionAndPublication);

    /// Путь выбирается один раз, но сама папка проверяется и создаётся при каждом
    /// обращении. Её могут удалить во время работы (очистка, антивирус, пользователь):
    /// кэшировать только строку пути без CreateDirectory нельзя — приём навсегда
    /// начинал падать с «Could not find a part of the path».
    private static string StageDir
    {
        get
        {
            var dir = StageDirLazy.Value;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// Папка единственного принятого JSON. SiaPublish запускает GUI в пользовательской
    /// сессии, но с окружением своей службы: SpecialFolder.LocalApplicationData тогда
    /// указывает на недоступный systemprofile. Сначала используем папку рядом с
    /// программой (там же лежат её рабочие файлы и журнал), а LocalApplicationData —
    /// только как запасной путь для установки в read-only каталог.
    private static string ResolveStageDir()
    {
        var candidates = new List<string>();
        try { candidates.Add(Path.Combine(AppContext.BaseDirectory, "PassportActive")); } catch { }
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local))
                candidates.Add(Path.Combine(local, "SiaGlobe", "SiaDeskClient", "PassportActive"));
        }
        catch { }

        Exception? last = null;
        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch (Exception ex) { last = ex; }
        }
        throw new IOException("нет доступной для записи папки PassportActive", last);
    }

    private void RaisePassportState()
    {
        try { PassportStateChanged?.Invoke(); } catch { }
    }

    private void RaisePassportActivity(string kind, string text, string passportId = "", string json = "",
        bool busy = false, int done = 0, int total = 0, int percent = 0, bool external = false)
    {
        var item = new PassportActivity(DateTime.Now, kind, text, passportId, json, busy, done, total, percent, external);
        try { PassportActivity?.Invoke(item); } catch { }
    }

    /// Ручная команда «Копировать»: прочитать буфер Windows и отправить паспорт.
    public async Task<ClipboardResult> PublishCurrentPassportAsync(string trigger = "manual",
        CancellationToken token = default)
    {
        if (_device.HasMarker())
            return ClipboardResult.Good("в буфере уже файл SiaDesk (последний принятый паспорт) — новый не нужен");
        var snapshot = _device.Read();
        return await PublishSnapshotStage1Async(snapshot, trigger, token);
    }

    private async Task<ClipboardResult> PublishSnapshotStage1Async(ClipboardSnapshot snapshot, string trigger,
        CancellationToken token = default)
    {
        lock (_stage1Outbox)
        {
            _pendingPassportSnapshot = snapshot;
            _pendingPassportTrigger = trigger;
        }

        // Один отправитель за раз; если во время HTTP-запроса пришло новое
        // копирование — после него уйдёт только самый свежий снимок.
        if (Interlocked.Exchange(ref _stage1Publishing, 1) != 0)
            return ClipboardResult.Good("паспорт поставлен в очередь на отправку");

        ClipboardResult last = ClipboardResult.Good("в буфере пусто");
        try
        {
            while (true)
            {
                ClipboardSnapshot snap;
                string trig;
                lock (_stage1Outbox)
                {
                    if (_pendingPassportSnapshot is null) break;
                    snap = _pendingPassportSnapshot.Value;
                    trig = _pendingPassportTrigger;
                    _pendingPassportSnapshot = null;
                }

                last = await PublishSnapshotCoreAsync(snap, trig, token);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _stage1Publishing, 0);
        }

        return last;
    }

    private static string DescribeSnapshot(ClipboardSnapshot snapshot)
    {
        if (snapshot.Files.Count > 0)
        {
            var names = snapshot.Files.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).Take(4).ToList();
            return "файлы/папки (" + snapshot.Files.Count + "): " + string.Join(", ", names) +
                   (snapshot.Files.Count > names.Count ? " …" : "");
        }
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(snapshot.Text))
            parts.Add("текст " + snapshot.Text.Length + " знаков");
        if (snapshot.Png is { Length: > 0 } png)
            parts.Add("картинка PNG " + png.Length + " байт");
        return parts.Count > 0 ? string.Join(", ", parts) : "пусто";
    }

    private static string PassageSummary(JsonObject passport)
    {
        var totals = passport["totals"] as JsonObject;
        long N(string k)
        {
            try
            {
                if (totals?[k] is not JsonValue v) return 0;
                if (v.TryGetValue<long>(out var big)) return big;
                if (v.TryGetValue<int>(out var small)) return small;
            }
            catch { }
            return 0;
        }
        return "файлов " + N("files") + ", папок " + N("folders") +
               (N("texts") + N("images") > 0 ? ", текст/картинка" : "") +
               ", " + N("bytes") + " байт";
    }

    private async Task<ClipboardResult> PublishSnapshotCoreAsync(ClipboardSnapshot snapshot, string trigger,
        CancellationToken token)
    {
        var described = DescribeSnapshot(snapshot);
        if (described == "пусто") return ClipboardResult.Bad("в буфере Windows пусто — копировать нечего");
        RaisePassportActivity("observed", "В буфере Windows: " + described);

        var endpoint = _endpoint;
        if (endpoint is null)
        {
            var offline = "нет подключения — паспорт сформирован локально, но не отправлен";
            Log("буфер: " + offline);
            RaisePassportActivity("offline", offline);
            return ClipboardResult.Bad(offline);
        }

        var passport = Stage1PassportBuilder.Build(snapshot, "client", AppInfo.InstanceId,
            "SiaDeskClient " + AppInfo.Version);
        var id = Stage1PassportBuilder.SafePassportId(passport);
        var pretty = Stage1PassportBuilder.Pretty(passport);

        // Новый исходящий паспорт заменяет старый активный: убираем прежний
        // принятый staging-файл, чтобы на диске не копились старые JSON.
        ClearReceivedStage();
        try { _passport.Write(passport); } catch { } // PASSPORT.JSON всегда последний, без накоплений.

        try
        {
            using var reply = await Client().PostAsync(Url(endpoint, "/api/passport/publish"), JsonBody(passport), token);
            var body = await reply.Content.ReadAsStringAsync(token);
            if (!reply.IsSuccessStatusCode)
            {
                var error = "служба не приняла JSON-паспорт: " + body;
                Log("буфер: " + error);
                RaisePassportActivity("error", error, id, pretty);
                return ClipboardResult.Bad(error);
            }

            var answer = JsonNode.Parse(body) as JsonObject;
            var revision = answer?["revision"]?.GetValue<long>() ?? 0;
            var serviceId = answer?["service_instance_id"]?.ToString() ?? "";
            lock (_stage1Sync)
            {
                if (_serviceInstanceId.Length > 0 && serviceId.Length > 0 && _serviceInstanceId != serviceId)
                    _passportRevision = 0;
                if (serviceId.Length > 0) _serviceInstanceId = serviceId;
                if (revision > _passportRevision) _passportRevision = revision;
                _activePassportId = id;
                _activePassportJson = pretty;
            }
            RaisePassportState();
            // Исходники для этапа 2 держим только в памяти до запроса получателя.
            // Байты по-прежнему не уходят при копировании — только по факту вставки.
            RememberStage2Sources(id, snapshot, passport);

            var text = "JSON-паспорт " + id + " сформирован и отправлен на сервер · " + PassageSummary(passport) +
                       " · " + pretty.Length + " символов · ревизия " + revision +
                       (trigger == "auto" ? " · условие: буфер Windows" : " · условие: " + trigger);
            Log("буфер: " + text);
            RaisePassportActivity("sent", text, id, pretty);
            return ClipboardResult.Good(text);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var error = "отправка JSON-паспорта: " + ex.Message;
            Log("буфер: " + error);
            RaisePassportActivity("error", error, id, pretty);
            return ClipboardResult.Bad(error);
        }
    }

    private async Task<ClipboardResult> PollStage1Async()
    {
        if (Interlocked.Exchange(ref _stage1Polling, 1) != 0) return ClipboardResult.Good("опрос уже идёт");
        try
        {
            var endpoint = _endpoint;
            if (endpoint is null) return ClipboardResult.Bad("нет подключения");

            var url = Url(endpoint, "/api/passport/current?role=client&instance=" + Uri.EscapeDataString(_instanceId));
            using var reply = await Client().GetAsync(url);
            if (!reply.IsSuccessStatusCode) return ClipboardResult.Bad("служба не ответила на опрос паспорта");
            var answer = JsonNode.Parse(await reply.Content.ReadAsStringAsync()) as JsonObject;
            if (answer is null) return ClipboardResult.Bad("пустой ответ службы");

            var serviceId = answer["service_instance_id"]?.ToString() ?? "";
            var serverId = answer["peers"]?["server"]?["instance_id"]?.ToString() ?? "";
            var revision = answer["revision"]?.GetValue<long>() ?? 0;
            var active = answer["active"]?.GetValue<bool>() ?? false;
            var passport = answer["passport"] as JsonObject;

            JsonObject? incoming = null;
            string incomingId = "";
            var changed = false;
            lock (_stage1Sync)
            {
                if (_serviceInstanceId.Length > 0 && serviceId.Length > 0 && _serviceInstanceId != serviceId)
                    _passportRevision = 0;
                if (_serviceInstanceId != serviceId) { _serviceInstanceId = serviceId; changed = true; }
                if (_serverInstanceId != serverId) { _serverInstanceId = serverId; changed = true; }

                if (active && passport is not null && revision > _passportRevision)
                {
                    _passportRevision = revision;
                    var sender = passport["sender_instance_id"]?.ToString() ?? "";
                    var recipient = passport["recipient"]?["role"]?.ToString() ?? "";
                    if (sender != _instanceId && recipient == "client" && sender.Length > 0)
                    {
                        var id = Stage1PassportBuilder.SafePassportId(passport);
                        if (id.Length > 0 && id != _lastReceivedPassportId)
                        {
                            _lastReceivedPassportId = id;
                            incoming = passport;
                            incomingId = id;
                        }
                    }
                }
            }

            if (changed) RaisePassportState();
            if (incoming is not null)
            {
                var error = ReceiveStage1Passport(incoming, incomingId);
                if (error.Length > 0)
                {
                    Log("буфер: " + error);
                    RaisePassportActivity("error", error, incomingId);
                    return ClipboardResult.Bad(error);
                }
            }

            TrackStage1Paste();
            return ClipboardResult.Good("паспорт опрошен");
        }
        catch (Exception ex)
        {
            return ClipboardResult.Bad("опрос паспорта: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _stage1Polling, 0);
        }
    }

    private string ReceiveStage1Passport(JsonObject passport, string id)
    {
        try
        {
            var pretty = Stage1PassportBuilder.Pretty(passport);
            var dir = StageDir;
            var path = Path.Combine(dir, id + ".json");

            // В папке активного PASSPORT всегда только один файл — последний.
            foreach (var old in Directory.GetFiles(dir))
            {
                try { if (!old.Equals(path, StringComparison.OrdinalIgnoreCase)) File.Delete(old); } catch { }
            }

            File.WriteAllText(path, pretty, new UTF8Encoding(false));
            try { _passport.Write(passport); } catch { } // PASSPORT.JSON — последний полученный.

            var placed = _device.Write(new[] { path }, "", null);
            if (!placed)
                return "не удалось положить JSON-файл в буфер Windows (буфер занят) — повторите копирование";

            var sender = passport["sender"] as JsonObject;
            var from = sender?["pc"]?.ToString() ?? "сервер";
            lock (_stage1Sync)
            {
                _activePassportJson = pretty;
                _activePassportId = id;
                if (sender?["instance_id"]?.ToString() is { Length: > 0 } sid) _serverInstanceId = sid;
                _stagedPassportFile = path;
                _trackedPassportFile = path;
                _trackedPassportId = id;
                _trackedPassportGeneration = ++_passportGenerationCounter;
                _lastClaimedPassportId = "";
                _trackedSinceMs = Environment.TickCount64;
                _lastPasteScanMs = 0;
                _stage2SeenTargets.Clear();
            }
            RaisePassportState();

            var summary = PassageSummary(passport);
            var text = "JSON-паспорт " + id + " получен от сервера «" + from + "» · " + summary +
                       " · сохранён: " + path + " · файл " + id + ".json положен в буфер Windows — вставьте (Ctrl+V) в нужную папку";
            Log("буфер: " + text);
            RaisePassportActivity("received", text, id, pretty);
            if (!Stage2HasFilePayload(passport))
            {
                // Текст/картинка: не ждём папки — сразу запрашиваем реальные байты
                // и восстанавливаем их в системном буфере Windows для Ctrl+V.
                lock (_stage1Sync) { _trackedPassportFile = null; _trackedPassportId = null; _trackedPassportGeneration = 0; }
                _ = Task.Run(() => Stage2ReceiveAsync(id, pretty, "", true));
            }
            else
            {
                // Это входящие файлы/папки с сервера: то же состояние увидит внешнее
                // всплывающее окно, даже если главное окно клиента свёрнуто.
                RaisePassportActivity("stage2-wait", "Ожидание вставки JSON-паспорта " + id + ".json в целевую папку…", id, pretty, external: true);
            }
            return "";
        }
        catch (Exception ex)
        {
            return "приём JSON-паспорта: " + ex.Message;
        }
    }

    private void ClearReceivedStage()
    {
        lock (_stage1Sync)
        {
            _trackedPassportFile = null;
            _trackedPassportId = null;
            _trackedPassportGeneration = 0;
            _lastClaimedPassportId = "";
            _stage2SeenTargets.Clear();
        }
        try
        {
            var dir = StageDir;
            foreach (var old in Directory.GetFiles(dir))
            {
                try { File.Delete(old); } catch { }
            }
        }
        catch { }
    }

    /// Проверяем только факт появления <id>.json в реальной папке открытого
    /// Проводника или на Рабочем столе. Открытие контекстного меню ничего не
    /// создаёт и не может вызвать ложное событие «вставлено».
    private void TrackStage1Paste()
    {
        string? file;
        string? id;
        long generation;
        long trackedSince;
        lock (_stage1Sync)
        {
            file = _trackedPassportFile;
            id = _trackedPassportId;
            generation = _trackedPassportGeneration;
            trackedSince = _trackedSinceMs;
        }
        if (file is null || id is null || generation == 0) return;

        var now = Environment.TickCount64;
        // Срок ожидания един для фонового watcher, UI-таймера и полосы прогресса.
        // Даже если UI-поток задержался, поздняя вставка после 20 секунд не принимается.
        if (now - trackedSince > PendingPasteWaitSeconds * 1000L)
        {
            bool expired = false;
            lock (_stage1Sync)
            {
                if (_trackedPassportGeneration == generation && _trackedPassportId == id)
                {
                    _trackedPassportFile = null;
                    _trackedPassportId = null;
                    _trackedPassportGeneration = 0;
                    _trackedSinceMs = 0;
                    _lastPasteScanMs = 0;
                    _stage2SeenTargets.Clear();
                    expired = true;
                }
            }
            if (expired)
                Log("буфер: ожидание вставки " + id + " истекло — " + PendingPasteWaitSeconds + " секунд; вставка больше не запускает передачу");
            return;
        }
        lock (_stage1Sync)
        {
            if (_trackedPassportGeneration != generation) return;
            if (now - _lastPasteScanMs < 450) return;
            _lastPasteScanMs = now;
        }

        var fileName = Path.GetFileName(file);
        var stageRoot = Path.GetFullPath(StageDir).TrimEnd('\\');
        var expectedLength = new FileInfo(file).Length;

        foreach (var folder in OpenFolders())
        {
            try
            {
                var full = Path.GetFullPath(folder).TrimEnd('\\');
                if (full.Equals(stageRoot, StringComparison.OrdinalIgnoreCase)) continue;
                var candidate = Path.Combine(folder, fileName);
                if (!File.Exists(candidate)) continue;
                var signature = File.GetLastWriteTimeUtc(candidate).Ticks ^ File.GetCreationTimeUtc(candidate).Ticks;
                lock (_stage1Sync)
                {
                    if (_trackedPassportGeneration != generation || _trackedPassportId != id || _trackedPassportFile != file) return;
                    if (_stage2SeenTargets.TryGetValue(candidate, out var previous) && previous == signature) continue;
                }
                if (new FileInfo(candidate).Length != expectedLength) continue;
                if (new FileInfo(file).Length != expectedLength) continue;
                if (File.ReadAllBytes(candidate).AsSpan().SequenceEqual(File.ReadAllBytes(file)) == false) continue;

                string activeJson;
                lock (_stage1Sync)
                {
                    // Атомарный claim: либо эта вставка забирает ожидание и запускает
                    // передачу, либо крестик/таймаут уже снял ожидание — тогда выходим.
                    if (_trackedPassportGeneration != generation || _trackedPassportId != id || _trackedPassportFile != file) return;
                    // Файл-паспорт остаётся в цели. Помним сигнатуру этой вставки,
                    // чтобы не запускать повторный цикл на каждом тике, но заметить
                    // новую вставку в другую папку или перезапись файла.
                    _stage2SeenTargets[candidate] = signature;
                    _trackedPassportFile = null;
                    _trackedPassportId = null;
                    _trackedPassportGeneration = 0;
                    _trackedSinceMs = 0;
                    _lastPasteScanMs = 0;
                    _lastClaimedPassportId = id;
                    activeJson = _activePassportJson;
                }
                var text = "JSON-файл " + fileName + " вставлен в целевую папку: " + folder;
                Log("буфер: " + text);
                RaisePassportActivity("pasted", text, id, activeJson);
                _ = Task.Run(() => Stage2ReceiveAsync(id, activeJson, folder, false));
                return;
            }
            catch
            {
                // Папка могла закрыться во время сканирования — проверим в следующий раз.
            }
        }
    }

    private static IEnumerable<string> OpenFolders()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (desktop.Length > 0 && Directory.Exists(desktop)) result.Add(desktop);
        }
        catch { }

        object? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            shell = type is null ? null : Activator.CreateInstance(type);
            if (shell is null) return result;

            dynamic dynamicShell = shell;
            foreach (var window in dynamicShell.Windows())
            {
                try
                {
                    dynamic w = window;
                    string? path = w.Document?.Folder?.Self?.Path;
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) result.Add(path);
                }
                catch { }
            }
        }
        catch
        {
            // COM недоступен — остаётся Рабочий стол.
        }
        finally
        {
            if (shell is not null) try { Marshal.FinalReleaseComObject(shell); } catch { }
        }
        return result;
    }
}
