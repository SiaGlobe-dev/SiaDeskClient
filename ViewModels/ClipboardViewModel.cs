/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;

namespace SiaDeskClient.ViewModels;

/// Буфер обмена как модель представления: две панели файлов (сервер и этот ПК),
/// журнал операций, ход передачи и команды. Ни одного окна и ни одной статической
/// переменной: окна буфера и проводника — только вид поверх этой модели.
public sealed class ClipboardViewModel : ViewModelBase
{
    private readonly IClipboardService _clipboard;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _ui;
    private readonly ILogger _log;
    private readonly Localizer _loc = Localizer.Instance;

    private ServerFs? _serverFs;
    private string _transferText = "";
    private string _progressText = "";
    private double _progress;
    private bool _isTransferring;
    private bool _isIndeterminate;
    private bool _transferVisible;
    private bool _overlayVisible;
    private string _transferDirection = "";

    private string _currentFileName = "";
    private int _fileIndex;
    private int _fileCount;
    private long _fileSent;
    private long _fileTotal;
    private long _totalSent;
    private long _totalBytes;
    private CancellationTokenSource? _transferCts;
    private int _transferGeneration;
    private Func<string>? _progressFormat;
    private Func<string>? _transferFormat;
    private string _localizedLanguage;
    private bool _inspectorVisible;
    private string _inspectorJson = "";
    private string _inspectorPassportId = "";
    private string _inspectorLastEvent = "";
    private string _stage2Text = "";
    private double _stage2Percent;
    private bool _stage2Busy;
    private bool _copiedVisible;
    private int _copiedGeneration;
    private bool _pendingPasteActive;
    private int _waitGeneration;
    private string _lastWaitCancelReason = "";
    private bool _lastWaitCancelHadPending;
    private string _waitingPassportId = "";

    /// Короткий отклик «Скопировано» в верхней панели окна сеанса: гаснет сам
    /// через 3 секунды, новое событие буфера отменяет прежний отсчёт.
    /// Подробности, прогресс и ошибки остаются в инспекторе и журнале.
    private const int CopiedNoticeSeconds = 3;

    public ClipboardViewModel(IClipboardService clipboard, IDialogService dialogs, IUiDispatcher ui, ILogger log)
    {
        _clipboard = clipboard;
        _dialogs = dialogs;
        _ui = ui;
        _log = log;
        _localizedLanguage = _loc.Language;
        _loc.PropertyChanged += OnLocalizerChanged;

        CopyToServerCommand = new AsyncRelayCommand(() => CopyToServerAsync(), log);
        CopyToClientCommand = new AsyncRelayCommand(() => CopyToClientAsync(), log);
        RefreshCommand = new RelayCommand(Refresh);
        CopyClipboardCommand = new AsyncRelayCommand(CopyClipboardAsync, log);
        SendFilesCommand = new AsyncRelayCommand(SendFilesAsync, log);
        SendFolderCommand = new AsyncRelayCommand(SendFolderAsync, log);
        FetchCommand = new AsyncRelayCommand(FetchAsync, log);
        CancelTransferCommand = new RelayCommand(CancelTransfer);
        CloseOverlayCommand = new RelayCommand(CloseOverlay);
        ToggleInspectorCommand = new RelayCommand(() => InspectorVisible = !InspectorVisible);
        ClearInspectorLogCommand = new RelayCommand(ClearInspectorLog);
        CancelPendingPasteCommand = new RelayCommand(CancelPendingPaste);

        _clipboard.Line += line => AddLog(line);
        _clipboard.PassportActivity += OnPassportActivity;
        _clipboard.PassportStateChanged += OnPassportStateChanged;
        // Этап 1: пришёл паспорт с другой стороны — показываем путь к JSON.
        _clipboard.PassportReceived += (_, _, text) => AddLog(text);
        _clipboard.TransferStarted += packet => BeginTransfer(packet);
        _clipboard.TransferProgress += transfer => ShowProgress(transfer);
        _clipboard.TransferFinished += text => FinishTransfer(text);

        PrepareClientPane();
        PrepareServerPane();

        // Слежение и опрос службы: без подключения они тихо ждут сессии.
        _clipboard.StartWatching();
    }

    // ---------------------------------------------------------------- панели

    /// Левая панель: папки и файлы СЕРВЕРА. Правая: этот ПК.
    public NavPane ServerPane { get; } = new()
    {
        TitleKey = "explorer.pane.server.title",
        SubtitleKey = "explorer.pane.server.subtitle"
    };

    public NavPane ClientPane { get; } = new()
    {
        TitleKey = "explorer.pane.client.title",
        SubtitleKey = "explorer.pane.client.subtitle"
    };

    public string ServerHint => _serverFs is null
        ? _loc["explorer.server.hint.not_connected"]
        : _loc.Format("explorer.server.hint.connected_fmt", _serverFs.Base);

    /// Язык переключили: обновляем подписи и форматы, состояние и команды не трогаем.
    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        var language = _loc.Language;
        if (language == _localizedLanguage) return;
        _localizedLanguage = language;

        Raise(nameof(ServerHint));
        Raise(nameof(EndpointText));
        Raise(nameof(FileCounter));
        Raise(nameof(FileVolume));
        Raise(nameof(TotalVolume));
        Raise(nameof(FilePercentText));
        Raise(nameof(TotalProgress));

        if (_progressFormat is not null) ProgressText = _progressFormat();
        if (_transferFormat is not null) TransferText = _transferFormat();
    }

    public bool IsServerConnected => _serverFs is not null;

    // ---------------------------------------------------------------- журнал и ход

    /// Журнал операций буфера: строки, новые сверху. В окне — ItemsControl.
    public ObservableCollection<string> Log { get; } = new();

    public string TransferText
    {
        get => _transferText;
        private set => Set(ref _transferText, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => Set(ref _progressText, value);
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (Set(ref _progress, value)) Raise(nameof(FilePercentText));
        }
    }

    public bool IsTransferring
    {
        get => _isTransferring;
        private set => Set(ref _isTransferring, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => Set(ref _isIndeterminate, value);
    }

    /// Окно передачи видно, пока идёт отдача файла по просьбе сервера.
    public bool TransferVisible
    {
        get => _transferVisible;
        private set => Set(ref _transferVisible, value);
    }

    /// Затемнение поверх экрана — только на время операции и закрывается всегда:
    /// либо сама по итогу, либо кнопкой «Отменить»/«Закрыть». Зависнуть не может.
    public bool OverlayVisible
    {
        get => _overlayVisible;
        private set => Set(ref _overlayVisible, value);
    }

    public string CurrentFileName
    {
        get => _currentFileName;
        private set => Set(ref _currentFileName, value);
    }

    public int FileIndex
    {
        get => _fileIndex;
        private set { if (Set(ref _fileIndex, value)) Raise(nameof(FileCounter)); }
    }

    public int FileCount
    {
        get => _fileCount;
        private set { if (Set(ref _fileCount, value)) Raise(nameof(FileCounter)); }
    }

    public long FileSent
    {
        get => _fileSent;
        private set { if (Set(ref _fileSent, value)) Raise(nameof(FileVolume)); }
    }

    public long FileTotal
    {
        get => _fileTotal;
        private set { if (Set(ref _fileTotal, value)) Raise(nameof(FileVolume)); }
    }

    public long TotalSent
    {
        get => _totalSent;
        private set { if (Set(ref _totalSent, value)) Raise(nameof(TotalVolume)); }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        private set { if (Set(ref _totalBytes, value)) Raise(nameof(TotalVolume)); }
    }

    public double TotalProgress
    {
        get => _totalBytes > 0 ? Math.Clamp(_totalSent * 100.0 / _totalBytes, 0, 100) : 0;
    }

    public string FileCounter => _fileCount > 0 ? $"{_fileIndex} / {_fileCount}" : "";
    public string FileVolume => _fileTotal > 0 ? $"{Mb(_fileSent)} / {Mb(_fileTotal)}" : "";
    public string TotalVolume => _totalBytes > 0 ? $"{Mb(_totalSent)} / {Mb(_totalBytes)}" : "";
    public string FilePercentText => Progress.ToString("0") + "%";

    private string Mb(long bytes) =>
        _loc.Format("explorer.unit.mb_fmt", (bytes / 1024.0 / 1024.0).ToString("0.0"));

    public string EndpointText => _clipboard.Endpoint is { } endpoint
        ? endpoint.ServerBase + (endpoint.Token.Length > 0 ? _loc["explorer.endpoint.signed_in"] : "")
        : _loc["explorer.server.not_connected"];

    // ---------------------------------------------------------------- команды

    public AsyncRelayCommand CopyToServerCommand { get; }
    public AsyncRelayCommand CopyToClientCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public AsyncRelayCommand CopyClipboardCommand { get; }
    public AsyncRelayCommand SendFilesCommand { get; }
    public AsyncRelayCommand SendFolderCommand { get; }
    public AsyncRelayCommand FetchCommand { get; }
    public RelayCommand CancelTransferCommand { get; }
    public RelayCommand CloseOverlayCommand { get; }
    public RelayCommand ToggleInspectorCommand { get; }
    public RelayCommand ClearInspectorLogCommand { get; }
    public RelayCommand CancelPendingPasteCommand { get; }

    // ---------------------------------------------------------------- инспектор буфера (этап 1)

    /// Встроенная панель инспектора справа поверх кадра; кадр остаётся доступен слева.
    public bool InspectorVisible
    {
        get => _inspectorVisible;
        set => Set(ref _inspectorVisible, value);
    }

    public string InspectorClientId => AppInfo.InstanceId;
    public string InspectorServerId => _clipboard.ConnectedServerInstanceId.Length > 0
        ? _clipboard.ConnectedServerInstanceId : "—";
    public string InspectorServiceId => _clipboard.ServiceInstanceId.Length > 0
        ? _clipboard.ServiceInstanceId : "—";
    public string InspectorPassportId => _inspectorPassportId;
    public string InspectorJson { get => _inspectorJson; private set => Set(ref _inspectorJson, value); }
    public string InspectorLastEvent { get => _inspectorLastEvent; private set => Set(ref _inspectorLastEvent, value); }
    public ObservableCollection<string> InspectorLog { get; } = new();

    /// Этап 2: текущая (или последняя) передача по вставленному JSON-паспорту.
    /// Текст виден в инспекторе буфера и его журнале.
    public string Stage2Text
    {
        get => _stage2Text;
        private set { if (Set(ref _stage2Text, value)) Raise(nameof(Stage2StatusVisible)); }
    }
    public double Stage2Percent { get => _stage2Percent; private set => Set(ref _stage2Percent, value); }
    public bool Stage2Busy
    {
        get => _stage2Busy;
        private set { if (Set(ref _stage2Busy, value)) Raise(nameof(Stage2BarVisible)); }
    }
    public bool Stage2StatusVisible => _stage2Text.Length > 0;
    public bool Stage2BarVisible => _stage2Busy;

    /// Короткое «Скопировано» в шапке окна сеанса (справа от кнопки команд).
    /// Взводится только после успешного обмена через буфер и только при
    /// подключённой службе; автоматически гаснет через CopiedNoticeSeconds.
    public bool CopiedVisible
    {
        get => _copiedVisible;
        private set => Set(ref _copiedVisible, value);
    }

    /// Ожидание вставки JSON-паспорта ещё активно — в инспекторе его можно отменить.
    public bool PendingPasteActive
    {
        get => _pendingPasteActive;
        private set => Set(ref _pendingPasteActive, value);
    }

    private void OnPassportActivity(PassportActivity activity)
    {
        var line = activity.At.ToString("HH:mm:ss.fff") + " · " + activity.Text;
        _ui.Post(() =>
        {
            InspectorLog.Insert(0, line);
            while (InspectorLog.Count > 500) InspectorLog.RemoveAt(InspectorLog.Count - 1);
            InspectorLastEvent = line;
            if (activity.PassportId.Length > 0) { _inspectorPassportId = activity.PassportId; Raise(nameof(InspectorPassportId)); }
            if (activity.Json.Length > 0) InspectorJson = activity.Json;
            if (activity.Kind.StartsWith("stage2-", StringComparison.Ordinal))
            {
                Stage2Text = activity.Text;
                Stage2Percent = Math.Clamp(activity.Percent, 0, 100);
                Stage2Busy = activity.Busy;
                if (activity.Kind == "stage2-wait") BeginWaitWatch(activity.PassportId);
                else EndWaitWatch();
                // Успешный итог обмена буфером — короткое «Скопировано» в шапке.
                // Ошибки и ход передачи остаются в Stage2Text, инспекторе и журнале.
                if (activity.Kind is "stage2-sent" or "stage2-done") ShowCopied();
                else ClearCopied();
            }
            else
            {
                // Исходящее копирование опубликовало паспорт — успех; любое другое
                // событие буфера (ошибка, приём, вставка) снимает прежний отклик.
                if (activity.Kind == "sent") ShowCopied();
                else ClearCopied();
            }
            Raise(nameof(InspectorServerId));
            Raise(nameof(InspectorServiceId));
        });
    }

    /// Показать короткое «Скопировано». Вне подключения (нет адреса службы)
    /// отклик не взводится: до сеанса и после него его нет.
    private void ShowCopied()
    {
        if (_clipboard.Endpoint is null) return;
        _copiedGeneration++;
        CopiedVisible = true;
        _ = HideCopiedAsync(_copiedGeneration);
    }

    private async Task HideCopiedAsync(int generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(CopiedNoticeSeconds)).ConfigureAwait(false);
        _ui.Post(() =>
        {
            // Новое копирование, ошибка или смена языка уже сменили поколение.
            if (generation != _copiedGeneration) return;
            CopiedVisible = false;
        });
    }

    /// Снять «Скопировано» сразу; старый таймер сам увидит смену поколения.
    private void ClearCopied()
    {
        _copiedGeneration++;
        CopiedVisible = false;
    }

    // ---------------------------------------------------------------- ожидание вставки

    /// stage2-wait: ждём вставки JSON-паспорта не дольше PendingPasteWaitSeconds.
    /// Раньше этим занималось отдельное нижнее окно; теперь только инспектор.
    private void BeginWaitWatch(string passportId)
    {
        _waitGeneration++;
        _waitingPassportId = passportId;
        PendingPasteActive = true;
        _ = ExpireWaitAsync(_waitGeneration, passportId);
    }

    /// Пришло следующее событие stage2 — ожидание уже не актуально (вставка принята).
    private void EndWaitWatch()
    {
        _waitGeneration++;
        _waitingPassportId = "";
        PendingPasteActive = false;
    }

    private async Task ExpireWaitAsync(int generation, string passportId)
    {
        await Task.Delay(TimeSpan.FromSeconds(ClipboardService.PendingPasteWaitSeconds)).ConfigureAwait(false);
        _ui.Post(() =>
        {
            if (generation != _waitGeneration || !PendingPasteActive) return;
            CancelPendingPasteCore("timeout", passportId);
        });
    }

    /// Кнопка инспектора «Отменить ожидание» — прежний крестик нижнего окна.
    private void CancelPendingPaste()
    {
        if (!PendingPasteActive) return;
        CancelPendingPasteCore("user", _waitingPassportId);
    }

    /// Закрываем ожидание и забываем отслеживаемый JSON, чтобы поздняя вставка
    /// уже не запускала передачу.
    /// Вызывается синхронно на UI-потоке; сервис под своим lock решает, кто победил.
    /// true — ожидание снято и текст инспектора обновлён; false — вставка уже
    /// принята сервисом, поэтому ждём фактические события этой передачи.
    private bool CancelPendingPasteCore(string reason, string? passportId)
    {
        string? expected = string.IsNullOrWhiteSpace(passportId) ? null : passportId;
        PasteCancelOutcome outcome = PasteCancelOutcome.None;
        try { outcome = _clipboard.CancelPendingPaste(reason, expected); }
        catch (Exception ex) { _log.Error("отмена ожидания вставки: ", ex); }
        if (outcome == PasteCancelOutcome.AlreadyAccepted)
        {
            // Гонку выиграла вставка: не показываем ложное «закрыто» и не сбрасываем
            // прогресс уже начатой передачи. Ждём stage2-progress этой передачи.
            _lastWaitCancelReason = "accepted";
            _lastWaitCancelHadPending = false;
            EndWaitWatch();
            return false;
        }
        _lastWaitCancelReason = reason;
        _lastWaitCancelHadPending = outcome == PasteCancelOutcome.Cancelled;
        EndWaitWatch();
        Stage2Busy = false;
        Stage2Percent = 0;
        Stage2Text = reason == "timeout"
            ? _loc.Format("stage2.wait_timeout_fmt", ClipboardService.PendingPasteWaitSeconds)
            : _loc["stage2.wait_closed"];
        return true;
    }

    /// Тестовый предпросмотр через локальный API с тем же токеном; индикатор и таймеры настоящие.
    public void TestStage2Activity(string kind, string text, int percent, bool busy, string passportId = "")
    {
        OnPassportActivity(new PassportActivity(
            DateTime.Now, kind, text, passportId, "", busy, 0, 0, percent, true));
    }

    private void OnPassportStateChanged()
    {
        _ui.Post(() =>
        {
            Raise(nameof(InspectorServerId));
            Raise(nameof(InspectorServiceId));
            if (_clipboard.Endpoint is null)
            {
                // Сеанс закончился — короткий отклик и ожидание не переживают подключение.
                ClearCopied();
                EndWaitWatch();
            }
        });
    }

    private void ClearInspectorLog()
    {
        InspectorLog.Clear();
        InspectorLastEvent = "";
    }

    /// Состояние встроенного инспектора для живой проверки через локальный API.
    public string InspectorStateJson()
    {
        var json = InspectorJson;
        return "{\"ok\":true,\"visible\":" + (InspectorVisible ? "true" : "false") +
               ",\"auto_send\":" + (_clipboard.AutoPassport ? "true" : "false") +
               ",\"client_instance_id\":\"" + JsonEscape(InspectorClientId) +
               "\",\"server_instance_id\":\"" + JsonEscape(InspectorServerId) +
               "\",\"service_instance_id\":\"" + JsonEscape(InspectorServiceId) +
               "\",\"passport_id\":\"" + JsonEscape(InspectorPassportId) +
               "\",\"log_count\":" + InspectorLog.Count +
               ",\"json_chars\":" + json.Length +
               ",\"json\":\"" + JsonEscape(json) +
               "\",\"last_event\":\"" + JsonEscape(InspectorLastEvent) +
               "\",\"stage2_text\":\"" + JsonEscape(Stage2Text) +
               "\",\"stage2_percent\":" + Stage2Percent.ToString("0", System.Globalization.CultureInfo.InvariantCulture) +
               ",\"stage2_busy\":" + (Stage2Busy ? "true" : "false") +
               ",\"stage2_visible\":" + (Stage2StatusVisible ? "true" : "false") +
               ",\"stage2_bar_visible\":" + (Stage2BarVisible ? "true" : "false") +
               ",\"copied_visible\":" + (CopiedVisible ? "true" : "false") +
               ",\"copied_text\":\"" + JsonEscape(_loc["session.copied"]) + "\"" +
               ",\"pending_paste\":" + (_clipboard.HasPendingPaste ? "true" : "false") +
               ",\"pending_paste_active\":" + (PendingPasteActive ? "true" : "false") +
               ",\"wait_cancel_reason\":\"" + JsonEscape(_lastWaitCancelReason) + "\"" +
               ",\"wait_cancel_had_pending\":" + (_lastWaitCancelHadPending ? "true" : "false") + "}";
    }

    private static string JsonEscape(string? text) => (text ?? "")
        .Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    public void LogLine(string text)
    {
        _log.Info(_loc.Format("explorer.log.buffer_prefix_fmt", text));
        AddLog(text);
    }

    /// Строка сервиса уже записана в журнал программы — здесь только показываем её.
    private void AddLog(string text)
    {
        var line = DateTime.Now.ToString("HH:mm:ss") + " · " + text;

        _ui.Post(() =>
        {
            Log.Insert(0, line);
            while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
        });
    }

    // ---------------------------------------------------------------- буфер

    /// «Копировать»: прочитать буфер Windows и собрать паспорт.
    private async Task CopyClipboardAsync()
    {
        // Этап 1: только лёгкий JSON-паспорт, без байтов файлов.
        var result = await _clipboard.PublishCurrentPassportAsync("manual");
        LogLine(result.Text);
    }

    private async Task SendFilesAsync()
    {
        var paths = await _dialogs.PickFilesAsync(_loc["explorer.dialog.pick_files"]);
        if (paths.Count == 0) return;

        LogLine(_loc.Format("explorer.log.sending_files_fmt", paths.Count));
        _transferCts?.Cancel();
        _transferCts = new CancellationTokenSource();
        var result = await _clipboard.SendPathsAsync(paths, ProgressOf(), _transferCts.Token);
        LogLine(result.Text);
    }

    private async Task SendFolderAsync()
    {
        var path = await _dialogs.PickFolderAsync(_loc["explorer.dialog.pick_folder"]);
        if (path.Length == 0) return;

        LogLine(_loc.Format("explorer.log.sending_folder_fmt", Path.GetFileName(path)));
        _transferCts?.Cancel();
        _transferCts = new CancellationTokenSource();
        var result = await _clipboard.SendPathsAsync(new[] { path }, ProgressOf(), _transferCts.Token);
        LogLine(result.Text);
    }

    private async Task FetchAsync()
    {
        var result = await _clipboard.FetchAsync();
        LogLine(result.Text);
    }

    private IProgress<ClipboardTransfer> ProgressOf(int generation = 0) => new Progress<ClipboardTransfer>(transfer =>
        _ui.Post(() =>
        {
            // Запоздавшие события прерванной/старого переноса не должны
            // возвращать скрытую полосу на экран.
            if (generation != 0 && (generation != _transferGeneration || !IsTransferring)) return;
            ApplyTransfer(transfer);
        }));

    private void ApplyTransfer(ClipboardTransfer transfer)
    {
        CurrentFileName = transfer.Name;
        FileIndex = transfer.FileIndex;
        FileCount = transfer.FileCount;
        FileSent = transfer.FileSent;
        FileTotal = transfer.FileTotal;
        TotalSent = transfer.Sent;
        TotalBytes = transfer.Total;
        IsIndeterminate = false;
        IsTransferring = true;
        TransferVisible = true;

        // Главный индикатор — общий прогресс пакета, а не процент одного файла:
        // на многомелких папках он иначе прыгает 0–100 на каждом элементе.
        var percent = transfer.Total > 0
            ? Math.Clamp(transfer.Sent * 100.0 / transfer.Total, 0, 100)
            : transfer.FileTotal > 0
                ? Math.Clamp(transfer.FileSent * 100.0 / transfer.FileTotal, 0, 100)
                : 0;
        Progress = percent;

        SetProgressText(() => Showing(transfer.Sent, transfer.Total, percent, transfer.Name));
        Raise(nameof(TotalProgress));
        Raise(nameof(FileCounter));
        Raise(nameof(FileVolume));
        Raise(nameof(TotalVolume));
        Raise(nameof(FilePercentText));
    }

    private string Showing(long sent, long total, double percent, string name)
        => _loc.Format("explorer.progress.sent_fmt", Mb(sent), Mb(total), percent.ToString("0")) +
           (name.Length > 0 ? " · " + name : "");

    /// Текст статуса — функция от состояния: при смене языка он пересоберётся,
    /// а литерал сервиса останется как есть.
    private void SetProgressText(Func<string> format)
    {
        _progressFormat = format;
        ProgressText = format();
    }

    private void SetTransferText(Func<string> format)
    {
        _transferFormat = format;
        TransferText = format();
    }

    private void SetProgressLiteral(string text)
    {
        _progressFormat = null;
        ProgressText = text;
    }

    private void SetTransferLiteral(string text)
    {
        _transferFormat = null;
        TransferText = text;
    }

    private void BeginTransfer(string packet)
    {
        _ui.Post(() =>
        {
            IsTransferring = true;
            IsIndeterminate = true;
            Progress = 0;
            CurrentFileName = packet;
            FileIndex = 0;
            FileCount = 0;
            FileSent = 0;
            FileTotal = 0;
            TotalSent = 0;
            TotalBytes = 0;
            SetProgressText(() => _loc.Format("explorer.progress.preparing_fmt", packet));
            SetTransferText(() => _loc["explorer.transfer.copying"]);
            TransferVisible = true;
            OverlayVisible = true;
        });
    }

    private void ShowProgress(ClipboardTransfer transfer)
    {
        _ui.Post(() => ApplyTransfer(transfer));
    }

    private void FinishTransfer(string text)
    {
        _ui.Post(() =>
        {
            Progress = 100;
            IsIndeterminate = false;
            SetProgressLiteral(text);
            SetTransferLiteral(text);
            OverlayVisible = false;

            // Сервис уже записал итог в журнал программы — здесь только показываем.
            AddLog(text);
        });

        _ = HideTransferLaterAsync();
    }

    private void CancelTransfer()
    {
        try { _transferCts?.Cancel(); } catch { }
        // Кнопка «Стоп» нажата пользователем: полоса исчезает сразу, а не
        // остаётся висеть с процентом и подписью «Копирование прервано».
        IsTransferring = false;
        IsIndeterminate = false;
        OverlayVisible = false;
        TransferVisible = false;
        SetTransferText(() => _loc["explorer.transfer.cancelled"]);
        SetProgressText(() => _loc["explorer.transfer.cancelled"]);
    }

    /// Закрыть затемнение вручную: операция может продолжаться, экран не должен держать.
    private void CloseOverlay()
    {
        OverlayVisible = false;
    }

    private async Task HideTransferLaterAsync()
    {
        var generation = _transferGeneration;
        try
        {
            await Task.Delay(1700);
        }
        catch
        {
            return;
        }

        _ui.Post(() =>
        {
            if (generation != _transferGeneration) return;
            IsTransferring = false;
            IsIndeterminate = false;
            OverlayVisible = false;
            TransferVisible = false;
        });
    }

    // ---------------------------------------------------------------- панель файлов

    /// Перечитать обе панели: сервер и этот ПК. Вызывается при каждом открытии,
    /// чтобы не показывать то, что уже удалили на другой стороне.
    public void Refresh()
    {
        var serverPath = ServerPane.PathText;
        var clientPath = ClientPane.PathText;

        PrepareServerPane();
        PrepareClientPane();

        if (clientPath.Length > 0) NavigateTo(ClientPane, clientPath);
        if (serverPath.Length > 0) NavigateTo(ServerPane, serverPath);

        LogLine(_loc.Format("explorer.log.refreshed_fmt", ServerPane.PathText, ClientPane.PathText));
    }

    /// Перечитать панели после копирования и сразу показать созданное на сервере:
    /// раскрываем целевую папку и те верхние папки, которые только что переносили.
    /// Так после отмены видны не только новая папка, но и уже принятые файлы в ней.
    private void RefreshAfterTransfer(CopyPlan plan)
    {
        Refresh();
        if (!plan.IsUpload) return;
        var target = ServerPane.Selected;
        if (target is null || !target.IsFolder) return;

        target.IsExpanded = true;
        var top = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan.Files)
        {
            var parts = file.Relative.Split('\\', 2);
            if (parts.Length == 2 && parts[0].Length > 0) top.Add(parts[0]);
        }
        foreach (var folder in plan.Folders)
        {
            var parts = folder.Split('\\', 2);
            if (parts[0].Length > 0) top.Add(parts[0]);
        }
        foreach (var child in target.Children)
            if (child.IsFolder && top.Contains(child.Name)) child.IsExpanded = true;
    }

    private void PrepareServerPane()
    {
        var endpoint = _clipboard.Endpoint;
        _serverFs = endpoint is null ? null : new ServerFs(endpoint.ServerBase, endpoint.Token);

        Raise(nameof(IsServerConnected));
        Raise(nameof(EndpointText));
        Raise(nameof(ServerHint));

        if (_serverFs is null)
        {
            ServerPane.LoadEmptyKey("explorer.server.not_connected");
            return;
        }

        var listing = Task.Run(() => _serverFs.List("")).GetAwaiter().GetResult();

        if (listing is null)
        {
            ServerPane.LoadEmptyKey("explorer.server.no_response");
            return;
        }

        var root = new NavNode
        {
            Name = _loc["explorer.root.server"],
            FullPath = "",
            IsFolder = true,
            IconKey = "drive",
            Preset = true
        };

        foreach (var drive in listing.Dirs) root.Children.Add(RemoteFolder(drive));

        ServerPane.LoadRoot(root, "explorer.root.server");
    }

    private void PrepareClientPane()
    {
        var root = new NavNode
        {
            Name = _loc["explorer.root.client"],
            FullPath = "",
            IsFolder = true,
            IconKey = "drive",
            Preset = true
        };

        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                root.Children.Add(new NavNode
                {
                    Name = drive.Name.TrimEnd('\\') + " " + drive.VolumeLabel.Trim(),
                    FullPath = drive.RootDirectory.FullName,
                    IsFolder = true,
                    IconKey = "drive",
                    HasChildren = true
                });
            }
        }
        catch (Exception ex)
        {
            LogLine(_loc.Format("explorer.log.drives_error_fmt", ex.Message));
        }

        ClientPane.LoadRoot(root, "explorer.root.client");
    }

    private NavNode RemoteFolder(ServerFs.Item item)
    {
        var node = new NavNode
        {
            Name = item.Name,
            FullPath = item.Path,
            IsFolder = true,
            IconKey = item.Path.Length <= 3 ? "drive" : "folder",
            HasChildren = true,
            ChildLoader = RemoteChildren,
            DateText = TimeOf(item.Modified)
        };

        // Заглушка даёт значок раскрытия: дерево иначе считает папку пустой,
        // пока она ещё не загружена по сети.
        node.Children.Add(NavNode.More());

        return node;
    }

    /// Дети удалённой папки: сначала папки, потом файлы.
    private List<NavNode> RemoteChildren(NavNode node)
    {
        if (_serverFs is null) return new();

        var listing = Task.Run(() => _serverFs.List(node.FullPath)).GetAwaiter().GetResult();
        if (listing is null) return new();

        var result = new List<NavNode>();

        foreach (var dir in listing.Dirs) result.Add(RemoteFolder(dir));

        foreach (var file in listing.Files)
        {
            result.Add(new NavNode
            {
                Name = file.Name,
                FullPath = file.Path,
                IsFolder = false,
                IconKey = "file",
                SizeText = NavNode.SizeOf(file.Size),
                DateText = TimeOf(file.Modified)
            });
        }

        return result;
    }

    private static string TimeOf(long unix)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        }
        catch
        {
            return "";
        }
    }

    // ---------------------------------------------------------------- перенос

    private async Task CopyToServerAsync()
    {
        if (_serverFs is null)
        {
            NotifyKey("explorer.server.not_connected");
            return;
        }

        var node = ClientPane.Selected;
        if (node is null || node.FullPath.Length == 0)
        {
            NotifyKey("explorer.select.right");
            return;
        }

        var target = ServerPane.TargetFolder;
        if (target.Length == 0)
        {
            NotifyKey("explorer.open.server_folder");
            return;
        }

        // Реальный перенос: паспорт с размерами и SHA-256, затем куски файлов.
        // target — выбранная папка на сервере; служба разложит файлы туда сама.
        var plan = FileCopy.PlanLocal(FileCopy.Machine(true), node.FullPath, target);
        await RunExplorerCopyAsync(plan, (progress, token) =>
            _clipboard.SendPathsAsync(new[] { node.FullPath }, progress, token,
                FileCopy.Machine(true), "", target));
    }

    private async Task CopyToClientAsync()
    {
        if (_serverFs is null)
        {
            NotifyKey("explorer.server.not_connected");
            return;
        }

        var node = ServerPane.Selected;
        if (node is null || node.FullPath.Length == 0)
        {
            NotifyKey("explorer.select.left");
            return;
        }

        var target = ClientPane.TargetFolder;
        if (target.Length == 0)
        {
            NotifyKey("explorer.open.client_folder");
            return;
        }

        // Сервер собирает манифест из своей папки (с размерами и SHA-256),
        // клиент потоково скачивает куски в выбранную локальную папку.
        var plan = FileCopy.PlanRemote(_serverFs, FileCopy.Machine(false), node.FullPath, target);
        await RunExplorerCopyAsync(plan, (progress, token) =>
            _clipboard.CopyServerPathAsync(node.FullPath, target, progress, token));
    }

    /// Общий ход копирования из Проводника: одна полоса, один текущий файл,
    /// честный итог и обновление обеих панелей после успеха.
    private async Task RunExplorerCopyAsync(CopyPlan plan,
        Func<IProgress<ClipboardTransfer>, CancellationToken, Task<ClipboardResult>> transfer)
    {
        var token = BeginCopy(plan);
        var generation = _transferGeneration;
        try
        {
            var result = await transfer(ProgressOf(generation), token);
            if (result.Ok)
            {
                var okText = "готово: " + plan.Count + " из " + plan.Count + " файлов, " +
                             FileCopy.Human(plan.Bytes);
                _ui.Post(() =>
                {
                    if (generation != _transferGeneration) return;
                    IsTransferring = false;
                    IsIndeterminate = false;
                    Progress = 100;
                    SetProgressLiteral(okText);
                    SetTransferLiteral(plan.Head + " · " + okText);
                    OverlayVisible = false;
                });
                LogLine(_loc.Format("explorer.log.copy_result_fmt", plan.Direction, plan.Target, okText));
                _ui.Post(() => { if (generation == _transferGeneration) RefreshAfterTransfer(plan); });
                // 100% и обновлённый список остаются на виду короткую паузу,
                // затем нижняя полоса убирается — рабочая область чистая.
                _ = HideTransferLaterAsync();
            }
            else
            {
                _ui.Post(() =>
                {
                    if (generation != _transferGeneration) return;
                    IsTransferring = false;
                    IsIndeterminate = false;
                    SetProgressLiteral(result.Text);
                    SetTransferLiteral(plan.Head + " · " + result.Text);
                    OverlayVisible = false;
                });
                LogLine(result.Text);
                // Часть файлов могла дойти до сервера до обрыва связи/ошибки:
                // показываем в панелях то, что уже реально создано на диске.
                _ui.Post(() => { if (generation == _transferGeneration) RefreshAfterTransfer(plan); });
            }
        }
        catch (OperationCanceledException)
        {
            _ui.Post(() =>
            {
                if (generation != _transferGeneration) return;
                IsTransferring = false;
                IsIndeterminate = false;
                TransferVisible = false;
                SetProgressLiteral(_loc["explorer.transfer.cancelled"]);
                SetTransferLiteral(_loc["explorer.transfer.cancelled"]);
                OverlayVisible = false;
            });
            // Сервер пишет файлы сразу в цель: после остановки перечитываем
            // панели, чтобы уже принятые файлы были видны без перезапуска.
            _ui.Post(() => { if (generation == _transferGeneration) RefreshAfterTransfer(plan); });
        }
        catch (Exception ex)
        {
            _ui.Post(() =>
            {
                if (generation != _transferGeneration) return;
                IsTransferring = false;
                IsIndeterminate = false;
                SetProgressLiteral(ex.Message);
                SetTransferLiteral(ex.Message);
                OverlayVisible = false;
            });
            LogLine(ex.Message);
            _ui.Post(() => { if (generation == _transferGeneration) RefreshAfterTransfer(plan); });
        }
    }

    /// Начало копирования: направление, откуда и куда видно ДО первого байта.
    /// Проводник показывает ход в своей нижней полосе — затемнять экран не нужно.
    private CancellationToken BeginCopy(CopyPlan plan)
    {
        _transferDirection = plan.Direction;
        _transferGeneration++;
        var generation = _transferGeneration;
        _transferCts?.Cancel();
        _transferCts = new CancellationTokenSource();

        _ui.Post(() =>
        {
            if (generation != _transferGeneration) return;
            IsTransferring = true;
            IsIndeterminate = false;
            Progress = 0;
            CurrentFileName = "";
            FileIndex = 0;
            FileCount = plan.Count;
            FileSent = 0;
            FileTotal = plan.Bytes;
            TotalSent = 0;
            TotalBytes = plan.Bytes;
            SetTransferLiteral(plan.Head);
            SetProgressText(() => _loc["explorer.progress.preparing_copy"]);
            TransferVisible = true;
            OverlayVisible = false;
        });

        LogLine(_loc.Format("explorer.log.copying_fmt", plan.Head));
        return _transferCts.Token;
    }

    /// Копирование без мышки — проверка через API. Выбирает те же пути в панелях
    /// и запускает тот же перенос, что и кнопка: проверяем живое поведение.
    /// Отвечает сразу; итог виден в /api/navigator/state.
    public string CopyByApi(string to, string from, string target)
    {
        if (_serverFs is null) return "{\"ok\":false,\"error\":\"сервер не подключён\"}";
        if (from.Length == 0 || target.Length == 0) return "{\"ok\":false,\"error\":\"нужны from и target\"}";

        var isFolder = Directory.Exists(from);
        if (!isFolder && !File.Exists(from))
            return "{\"ok\":false,\"error\":\"пути нет: " + Escape(from) + "\"}";

        var upload = to.StartsWith("server", StringComparison.OrdinalIgnoreCase);

        var node = new NavNode
        {
            Name = Path.GetFileName(from.TrimEnd('\\')),
            FullPath = from,
            IsFolder = isFolder,
            IconKey = isFolder ? "folder" : "file",
            Preset = true
        };

        var place = new NavNode
        {
            Name = target.TrimEnd('\\'),
            FullPath = target,
            IsFolder = true,
            IconKey = "folder",
            Preset = true
        };

        if (upload)
        {
            ClientPane.Selected = node;
            ServerPane.Selected = place;
            _ = CopyToServerAsync();
        }
        else
        {
            ServerPane.Selected = node;
            ClientPane.Selected = place;
            _ = CopyToClientAsync();
        }

        return "{\"ok\":true,\"direction\":\"" + FileCopy.Machine(upload) + "\"}";
    }

    private IProgress<CopyProgress> CopyProgress()
        => new Progress<CopyProgress>(step => _ui.Post(() => ApplyCopy(step)));

    /// Ход копирования: считаем только реально прошедшие байты.
    private void ApplyCopy(CopyProgress step)
    {
        var percent = step.Total > 0 ? step.Done * 100.0 / step.Total : 0.0;

        CurrentFileName = step.Name;
        FileIndex = step.Index;
        FileCount = step.Count;
        FileSent = step.Done;
        FileTotal = step.Total;
        TotalSent = step.Done;
        TotalBytes = step.Total;
        Progress = Math.Clamp(percent, 0, 100);
        SetProgressText(() => _loc.Format("explorer.progress.file_copy_fmt",
                               step.Index, step.Count, FileCopy.Human(step.Done), FileCopy.Human(step.Total)) +
                           (step.Name.Length > 0 ? " · " + step.Name : ""));

        Raise(nameof(TotalProgress));
        Raise(nameof(FileCounter));
        Raise(nameof(FileVolume));
        Raise(nameof(TotalVolume));
        Raise(nameof(FilePercentText));
    }

    /// Итог: честно, сколько прошло и что именно не удалось.
    private void FinishCopy(CopyPlan plan, CopyReport report)
    {
        foreach (var problem in report.Failures.Take(5))
            LogLine(_loc.Format("explorer.log.not_copied_fmt", problem));

        _ui.Post(() =>
        {
            IsTransferring = false;
            IsIndeterminate = false;
            Progress = report.Cancelled ? Progress : 100;
            SetProgressLiteral(report.Text);
            SetTransferLiteral(plan.Head + " · " + report.Text);
            OverlayVisible = false;
        });

        LogLine(_loc.Format("explorer.log.copy_result_fmt", plan.Direction, plan.Target, report.Text));
    }

    /// Начало копирования: направление и обе папки видно ДО первого байта.
    /// Сообщение вместо копирования (нет выбора, нет папки, нет связи).
    private void Notify(string text)
    {
        _ui.Post(() =>
        {
            SetTransferLiteral(text);
            SetProgressLiteral(text);
            TransferVisible = true;
            OverlayVisible = false;
        });

        LogLine(text);
    }

    /// Сообщение, собранное из ключа словаря: переживёт смену языка.
    private void NotifyKey(string key)
    {
        _ui.Post(() =>
        {
            SetTransferText(() => _loc[key]);
            SetProgressText(() => _loc[key]);
            TransferVisible = true;
            OverlayVisible = false;
        });

        LogLine(_loc[key]);
    }

    private void SetTransfer(double percent, string text, string name = "", int index = 0, int count = 0,
        long fileSent = 0, long fileTotal = 0, long totalSent = 0, long totalBytes = 0)
    {
        CurrentFileName = name;
        FileIndex = index;
        FileCount = count;
        FileSent = fileSent;
        FileTotal = fileTotal;
        TotalSent = totalSent;
        TotalBytes = totalBytes;
        Progress = Math.Clamp(percent, 0, 100);
        ProgressText = text;
        Raise(nameof(TotalProgress));
        Raise(nameof(FileCounter));
        Raise(nameof(FileVolume));
        Raise(nameof(TotalVolume));
        Raise(nameof(FilePercentText));
    }

    private static string ParentOf(string path)
    {
        try { return Path.GetDirectoryName(path) ?? ""; }
        catch { return ""; }
    }

    /// Открыть в панели тот же путь после обновления дерева.
    private static void NavigateTo(NavPane pane, string path)
    {
        var root = pane.Roots.FirstOrDefault();
        if (root is null || path.Length == 0) return;

        NavNode? node = null;

        foreach (var child in root.Children)
        {
            if (path.StartsWith(child.FullPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                node = child;
                break;
            }
        }

        node ??= root;
        var trail = new List<NavNode> { node };

        for (var guard = 0; guard < 40; guard++)
        {
            var current = node.FullPath.TrimEnd('\\');

            if (string.Equals(current, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) break;

            node.Reload();

            NavNode? next = null;

            foreach (var child in node.Children)
            {
                var childPath = child.FullPath.TrimEnd('\\');

                if (string.Equals(childPath, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    next = child;
                    break;
                }

                if (path.StartsWith(childPath + "\\", StringComparison.OrdinalIgnoreCase)) next = child;
            }

            if (next is null) break;

            node = next;
            trail.Add(node);
        }

        node.Reload();
        // В дереве одновременно выбран только конечный узел; все его родители
        // раскрыты. Reload ставит IsSelected промежуточным узлам — снимаем это,
        // иначе двусторонняя привязка TreeView откатывает выбор к предку.
        foreach (var item in trail)
        {
            item.IsExpanded = true;
            item.IsSelected = ReferenceEquals(item, node);
        }
        pane.Selected = node;
    }

    /// Перечитать папку в панели, чтобы сразу видеть скопированное.
    private void RefreshPane(NavPane pane, string folder)
    {
        if (folder.Length == 0) return;

        _ui.Post(() =>
        {
            var node = Find(pane.Roots.FirstOrDefault(), folder);
            if (node is null) return;

            node.Reload();
            pane.Selected = node;
        });
    }

    private static string Combine(string folder, string name) => folder.TrimEnd('\\') + "\\" + name;

    private static NavNode? Find(NavNode? node, string path)
    {
        if (node is null) return null;
        if (string.Equals(node.FullPath.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return node;

        foreach (var child in node.Children)
        {
            var found = Find(child, path);
            if (found is not null) return found;
        }

        return null;
    }

    // ---------------------------------------------------------------- проверка

    /// Открыть обе панели на заданных папках для живой проверки через API.
    public void OpenPanesForApi(string serverPath, string clientPath)
    {
        PrepareServerPane();
        PrepareClientPane();
        if (serverPath.Length > 0) NavigateTo(ServerPane, serverPath);
        if (clientPath.Length > 0) NavigateTo(ClientPane, clientPath);
    }

    /// Состояние панелей для проверки через API.
    public string StateJson()
    {
        return "{\"ok\":true" +
               ",\"connected\":" + (_serverFs is not null ? "true" : "false") +
               ",\"serverBase\":\"" + Escape(_serverFs?.Base ?? "") + "\"" +
               ",\"server\":{\"path\":\"" + Escape(ServerPane.PathText) + "\"" +
               ",\"nodes\":" + Count(ServerPane.Roots) +
               ",\"status\":\"" + Escape(ServerPane.StatusText) + "\"}" +
               ",\"client\":{\"path\":\"" + Escape(ClientPane.PathText) + "\"" +
               ",\"nodes\":" + Count(ClientPane.Roots) +
               ",\"status\":\"" + Escape(ClientPane.StatusText) + "\"}" +
               ",\"transfer\":{\"busy\":" + (IsTransferring ? "true" : "false") +
               ",\"visible\":" + (TransferVisible ? "true" : "false") +
               ",\"direction\":\"" + Escape(_transferDirection) + "\"" +
               ",\"percent\":" + Progress.ToString("0") +
               ",\"text\":\"" + Escape(TransferText) + "\"" +
               ",\"progress\":\"" + Escape(ProgressText) + "\"}}";
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "'");

    private static int Count(IEnumerable<NavNode> nodes)
    {
        var total = 0;

        foreach (var node in nodes) total += 1 + Count(node.Children);

        return total;
    }
}
