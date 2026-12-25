/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using SiaDeskClient.Models;
using SiaDeskClient.Services;
using SiaDeskClient.Ui;

namespace SiaDeskClient.ViewModels;

/// Строка списка команд удалённого ПК: подпись и готовая команда.
public sealed class SessionCommand
{
    public SessionCommand(string title, string name, Action<string> send)
    {
        Title = title;
        Name = name;
        Command = new RelayCommand(() => send(name));
    }

    public string Title { get; }
    public string Name { get; }
    public RelayCommand Command { get; }
}

/// Выбор монитора на панели: номер (0 — все) и подпись на кнопке.
public sealed record MonitorChoice(int Index, string Label);

/// Состояние окна сессии: вход на удалённый ПК, режим управления, мониторы и команды.
/// Кадры и ввод живут в отдельных сервисах; здесь — только то, что видно и нажимается.
/// Все формы сессии (связь, команды, квадраты, передача) — состояния этой модели:
/// окно только показывает их внутри себя, отдельные окна не открываются.
public sealed class SessionViewModel : ViewModelBase, IDisposable
{
    private readonly SessionRequest _request;
    private readonly IScreenService _screen;
    private readonly IClipboardService _clipboard;
    private readonly ILogger _log;
    private readonly Localizer _loc = Localizer.Instance;
    private string _localizedLanguage;
    private string? _statusKey;
    private object[] _statusArgs = Array.Empty<object>();
    private string? _headKey;
    private object[] _headArgs = Array.Empty<object>();
    private string? _hintKey;
    private object[] _hintArgs = Array.Empty<object>();

    private string _statusText = "";
    private bool _isConnecting;
    private bool _isConnected;
    private bool _canControl;
    private bool _controlOn;
    private bool _inputReady;
    private string _token = "";
    private int _monitor;
    private bool _busy;
    private string _readoutText = "";

    // Форма связи внутри окна.
    private bool _isStatusVisible;
    private string _statusHead = "";
    private string _statusHint = "";
    private bool _isStatusRetryVisible;

    // Форма команд внутри окна.
    private bool _isCommandsVisible;

    // Форма сетки квадратов внутри окна.
    private bool _isSquaresVisible;
    private int _squaresCols = 12;
    private int _squaresRows = 8;
    private int _squaresTolerance = 8;
    private bool _squaresMapOn;

    public SessionViewModel(SessionRequest request, IScreenService screen,
        IClipboardService clipboard, ILogger log, ClipboardViewModel? clipboardView = null)
    {
        _request = request;
        _screen = screen;
        _clipboard = clipboard;
        _log = log;
        _localizedLanguage = _loc.Language;
        Clipboard = clipboardView;

        // Какой монитор показывали в прошлый раз — помним по адресу.
        _monitor = ClientConfig.GetMonitor(request.Host, request.Port);

        RebuildCommands();

        RetryCommand = new AsyncRelayCommand(RetryAsync, log);
        ToggleControlCommand = new RelayCommand(ToggleControl, () => CanControl);
        ShowFilesCommand = new RelayCommand(() => FilesRequested?.Invoke());
        ShowSquaresCommand = new RelayCommand(OpenSquares);
        ShowCommandsCommand = new RelayCommand(OpenCommands);
        CloseCommandsCommand = new RelayCommand(() => IsCommandsVisible = false);
        CloseSquaresCommand = new RelayCommand(() => IsSquaresVisible = false);
        ApplySquaresCommand = new RelayCommand(ApplySquares);
        SelectMonitorCommand = new RelayCommand(SelectMonitorParameter);

        _loc.PropertyChanged += OnLocalizerChanged;
    }

    public string Host => _request.Host;

    /// Адрес для показа: при маске — 192.168.***.***.
    public string HostText => TileSettings.Mask ? Masking.Ip(_request.Host) : _request.Host;
    public int Port => _request.Port;
    public string DeviceName => _request.DeviceName;
    public string Access => _request.FullAccess ? "full" : "view";

    /// Токен сессии: им же пользуется буфер обмена (паспорт уходит на этот ПК).
    public string Token => _token;

    /// Модель буфера: форма передачи показывается внутри окна сессии.
    public ClipboardViewModel? Clipboard { get; }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// Подпись кадра и связи для панели окна: «host:port · 1920×1200 · связь есть».
    public string ReadoutText
    {
        get => _readoutText;
        set => Set(ref _readoutText, value);
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (!Set(ref _isConnecting, value)) return;
            Raise(nameof(IsIdle));
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!Set(ref _isConnected, value)) return;
            Raise(nameof(IsIdle));
        }
    }

    /// Ни вход не идёт, ни связь не установлена.
    public bool IsIdle => !_isConnecting && !_isConnected;

    /// Можно ли вообще управлять этим ПК (полный доступ в книге и роль admin).
    public bool CanControl
    {
        get => _canControl;
        private set
        {
            if (!Set(ref _canControl, value)) return;
            Raise(nameof(ControlTitle));
            ToggleControlCommand.RaiseCanExecuteChanged();
        }
    }

    /// Управление включено сейчас: выключить можно и при полном доступе (только смотреть).
    public bool ControlOn
    {
        get => _controlOn;
        set
        {
            if (!Set(ref _controlOn, value)) return;
            Raise(nameof(ControlTitle));
            ControlChanged?.Invoke();
        }
    }

    public string ControlTitle => _canControl && _controlOn
        ? _loc["session.control.on"]
        : _loc["session.control.view"];

    /// Канал ввода подключён и готов принимать команды (ставит вид).
    public bool InputReady
    {
        get => _inputReady;
        set
        {
            if (!Set(ref _inputReady, value)) return;
            ShowCommandsCommand.RaiseCanExecuteChanged();
        }
    }

    // ---------------------------------------------------------------- связь

    /// Форма связи внутри окна: показываем при входе, обрыве и ошибке.
    public bool IsStatusVisible
    {
        get => _isStatusVisible;
        private set => Set(ref _isStatusVisible, value);
    }

    public string StatusHead
    {
        get => _statusHead;
        private set => Set(ref _statusHead, value);
    }

    public string StatusHint
    {
        get => _statusHint;
        private set
        {
            if (!Set(ref _statusHint, value)) return;
            Raise(nameof(HasStatusHint));
        }
    }

    public bool HasStatusHint => _statusHint.Length > 0;

    public bool IsStatusRetryVisible
    {
        get => _isStatusRetryVisible;
        private set => Set(ref _isStatusRetryVisible, value);
    }

    public void ShowConnecting()
    {
        SetStatusHeadKey("session.form.connecting");
        SetStatusHintKey(
            "session.status.connecting_hint_fmt",
            HostText,
            string.IsNullOrWhiteSpace(DeviceName) ? _loc["session.pc_fallback"] : DeviceName);
        IsStatusRetryVisible = false;
        IsStatusVisible = true;
    }

    public void ShowLost(string reason)
    {
        SetStatusHeadKey("session.form.connection_lost");
        if (string.IsNullOrWhiteSpace(reason))
            SetStatusHintKey("session.form.reconnecting");
        else
            SetStatusHintLiteral(reason);
        IsStatusRetryVisible = false;
        IsStatusVisible = true;
    }

    /// Обрыв с подсказкой из словаря: при смене языка она пересчитается вместе с формой.
    public void ShowLostLocalized(string hintKey, params object[] args)
    {
        SetStatusHeadKey("session.form.connection_lost");
        SetStatusHintKey(hintKey, args);
        IsStatusRetryVisible = false;
        IsStatusVisible = true;
    }

    public void ShowError(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            SetStatusHeadKey("session.form.connect_failed");
        else if (_statusKey is not null && string.Equals(text, _statusText, StringComparison.Ordinal))
            SetStatusHeadKey(_statusKey, _statusArgs);
        else
            SetStatusHeadLiteral(text);

        SetStatusHintKey("session.form.connection_hint");
        IsStatusRetryVisible = true;
        IsStatusVisible = true;
    }

    public void HideStatus()
    {
        IsStatusVisible = false;
        IsStatusRetryVisible = false;
    }

    // ---------------------------------------------------------------- мониторы

    public ObservableCollection<MonitorInfo> Monitors { get; } = new();

    /// Кнопки выбора монитора на панели: «1», «2», … и «Все», когда мониторов больше одного.
    public ObservableCollection<MonitorChoice> MonitorButtons { get; } = new();

    public bool HasMonitors => Monitors.Count > 0;

    /// Номер выбранного монитора: 0 — все мониторы (режим расширения).
    public int Monitor
    {
        get => _monitor;
        private set
        {
            if (!Set(ref _monitor, value)) return;
            Raise(nameof(MonitorTitle));
        }
    }

    public string MonitorTitle
    {
        get
        {
            if (_monitor == 0) return _loc["session.monitor.all_title"];
            var found = Monitors.FirstOrDefault(m => m.Index == _monitor);
            return found is null ? _loc.Format("session.monitor.title_fmt", _monitor) : found.Title;
        }
    }

    // ---------------------------------------------------------------- команды и формы

    /// Команды удалённого ПК — кнопки внутри окна.
    public ObservableCollection<SessionCommand> Commands { get; } = new();

    public bool IsCommandsVisible
    {
        get => _isCommandsVisible;
        private set => Set(ref _isCommandsVisible, value);
    }

    public bool IsSquaresVisible
    {
        get => _isSquaresVisible;
        private set => Set(ref _isSquaresVisible, value);
    }

    public int SquaresCols
    {
        get => _squaresCols;
        set
        {
            if (!Set(ref _squaresCols, value)) return;
            ApplySquaresLive();
        }
    }

    public int SquaresRows
    {
        get => _squaresRows;
        set
        {
            if (!Set(ref _squaresRows, value)) return;
            ApplySquaresLive();
        }
    }

    public int SquaresTolerance
    {
        get => _squaresTolerance;
        set
        {
            if (!Set(ref _squaresTolerance, value)) return;
            ApplySquaresLive();
        }
    }

    public bool SquaresMapOn
    {
        get => _squaresMapOn;
        set
        {
            if (!Set(ref _squaresMapOn, value)) return;
            ApplySquaresLive();
        }
    }

    public AsyncRelayCommand RetryCommand { get; }
    public RelayCommand ToggleControlCommand { get; }
    public RelayCommand ShowFilesCommand { get; }
    public RelayCommand ShowSquaresCommand { get; }
    public RelayCommand ShowCommandsCommand { get; }
    public RelayCommand CloseCommandsCommand { get; }
    public RelayCommand CloseSquaresCommand { get; }
    public RelayCommand ApplySquaresCommand { get; }
    public RelayCommand SelectMonitorCommand { get; }

    public event Action? Connected;
    public event Action<string>? ConnectionFailed;

    /// Вид перестраивает кадры: сменился монитор или сетка квадратов.
    public event Action? MonitorChanged;
    public event Action? SquaresChanged;

    /// Вид меняет режим курсора и отпускает кнопки.
    public event Action? ControlChanged;

    /// Просьба открыть панель файлов (она живёт в окне сессии, а не в модели).
    public event Action? FilesRequested;

    /// Готовая команда для канала ввода: отправляет вид, у него есть сокет.
    public event Action<string>? NamedCommandRequested;

    /// Кнопка «Повторить»: вход и поток кадров начинаются заново (кадры — у вида).
    public event Action? RetryRequested;

    /// Вход и подготовка сессии. Поток кадров подключает View — ему нужен свой буфер.
    public async Task StartAsync()
    {
        if (_busy) return;
        _busy = true;

        try
        {
            // Пароля нет — форму на чёрном фоне не показываем: пароль задаётся в списке.
            if (_request.Password.Length == 0)
            {
                SetStatusTextKey("session.status.need_login");
                ConnectionFailed?.Invoke(StatusText);
                return;
            }

            IsConnecting = true;
            var address = HostText + (TileSettings.Mask ? "" : ":" + Port);
            SetStatusTextKey("session.status.connecting_fmt", address);

            var (token, role) = await _screen.LoginAsync(Host, Port, _request.Login, _request.Password, _request.DeviceKey);
            _token = token;

            if (token.Length == 0)
            {
                IsConnecting = false;
                SetStatusTextKey("session.status.login_failed");
                _log.Info("сессия " + Host + ": вход не выполнен");
                DetachClipboard();
                ConnectionFailed?.Invoke(StatusText);
                return;
            }

            _log.Info("сессия " + Host + ": вход выполнен, роль " + role);

            // Управлять можно, только если в книге полный доступ и на том ПК мы admin.
            CanControl = _request.FullAccess && role == "admin";
            ControlOn = CanControl;

            // Буфер обмена отправляет паспорт туда, куда подключены, с тем же токеном.
            AttachClipboard();

            await LoadMonitorsAsync();

            IsConnecting = false;
            IsConnected = true;
            SetStatusTextKey("session.status.connected_fmt", address);

            Connected?.Invoke();
        }
        catch (Exception ex)
        {
            IsConnecting = false;
            SetStatusTextKey("session.status.login_error_fmt", ex.Message);
            _log.Error("сессия " + Host + ": " + ex.Message, ex);
            ConnectionFailed?.Invoke(StatusText);
        }
        finally
        {
            _busy = false;
        }
    }

    /// Повтор входа: сам вход делает модель, поток кадров поднимает вид по событию.
    private Task RetryAsync()
    {
        RetryRequested?.Invoke();
        return Task.CompletedTask;
    }

    /// Взаимодействие с буфером обмена: адрес и токен живой сессии.
    public void AttachClipboard()
    {
        if (_token.Length == 0) return;

        _clipboard.Attach("http://" + Host + ":" + Port, _token);
    }

    public void DetachClipboard() => _clipboard.Detach();

    /// Кадр-основа для вида: сервис снимка знает адрес и токен, вид — только рисует.
    public Task<byte[]?> CaptureFrameAsync() => _screen.CaptureAsync(Host, Port, _token);

    private async Task LoadMonitorsAsync()
    {
        var list = await _screen.GetMonitorsAsync(Host, Port, _token);

        Monitors.Clear();
        foreach (var monitor in list) Monitors.Add(monitor);

        // Выбранного монитора больше нет (отключили) — возвращаемся ко «всем».
        if (_monitor > 0 && Monitors.All(m => m.Index != _monitor))
        {
            Monitor = 0;
            ClientConfig.SetMonitor(Host, Port, 0);
            _log.Info("мониторы: выбранного нет — режим «Все мониторы»");
        }

        // Один экран — это «монитор 1», а не «все»: так и показываем на панели.
        if (Monitors.Count == 1 && _monitor == 0) Monitor = Monitors[0].Index;

        RebuildMonitorButtons();

        Raise(nameof(MonitorTitle));
        Raise(nameof(HasMonitors));

        _log.Info("мониторы: найдено " + Monitors.Count);
    }

    private void RebuildMonitorButtons()
    {
        MonitorButtons.Clear();

        foreach (var monitor in Monitors)
            MonitorButtons.Add(new MonitorChoice(monitor.Index, monitor.Index.ToString()));

        // «Все» имеет смысл, только когда экранов действительно несколько.
        if (Monitors.Count > 1)
            MonitorButtons.Add(new MonitorChoice(0, _loc["session.monitor.all"]));
    }

    private void SelectMonitorParameter(object? parameter)
    {
        switch (parameter)
        {
            case int index:
                SelectMonitor(index);
                break;
            case MonitorChoice choice:
                SelectMonitor(choice.Index);
                break;
        }
    }

    /// Выбор монитора: 0 — все, иначе номер. Запоминаем, чтобы в следующий раз открыть его же.
    private void SelectMonitor(int index)
    {
        if (index == _monitor) return;

        Monitor = index;

        ClientConfig.SetMonitor(Host, Port, index);
        _log.Info("монитор: выбран " + (index == 0 ? "все" : index.ToString()));

        MonitorChanged?.Invoke();
    }

    private void ToggleControl()
    {
        if (!CanControl) return;

        ControlOn = !ControlOn;
        _log.Info("режим: " + ControlTitle);
    }

    /// Диагностика локального API: состояние режима без реального входа на удалённый ПК.
    public void SetControlStateForTest(bool canControl, bool controlOn)
    {
        CanControl = canControl;
        ControlOn = canControl && controlOn;
    }

    /// Форма сетки квадратов внутри окна: параметры хранит config.json.
    private void OpenSquares()
    {
        var squares = ClientConfig.GetSquares();

        SquaresCols = squares.Cols;
        SquaresRows = squares.Rows;
        SquaresTolerance = squares.Tol;
        SquaresMapOn = squares.Map;

        IsSquaresVisible = true;
    }

    private void ApplySquares()
    {
        ApplySquaresLive();
        IsSquaresVisible = false;
    }

    /// Применяем сразу: форма «Умные квадраты» не имеет кнопки «Применить».
    /// Любое изменение числа или чекбокса перестраивает карту в том же кадре.
    private void ApplySquaresLive()
    {
        if (!IsSquaresVisible) return;

        var cols = Math.Clamp(SquaresCols, 1, 64);
        var rows = Math.Clamp(SquaresRows, 1, 64);
        var tolerance = Math.Clamp(SquaresTolerance, 1, 64);

        ClientConfig.SetSquares(cols, rows, tolerance, SquaresMapOn);
        _log.Info("квадраты: сетка " + cols + "×" + rows +
                  ", допуск " + tolerance + ", карта " + (SquaresMapOn ? "вкл" : "выкл"));

        SquaresChanged?.Invoke();
    }

    /// Окно команд внутри окна сессии: открываем, только если канал ввода готов.
    private void OpenCommands()
    {
        if (_token.Length == 0)
        {
            SetStatusTextKey("session.status.commands_first");
            return;
        }

        if (!_inputReady)
        {
            SetStatusTextKey("session.status.input_unavailable");
            _log.Info("команды: канал управления не подключён");
            return;
        }

        IsCommandsVisible = true;
    }

    /// Выбор команды: подпись в статус, отправка — через вид (у него сокет).
    private void SendCommand(string command)
    {
        SetStatusTextKey("session.status.command_sent_fmt", command);
        _log.Info("команда: " + command);

        IsCommandsVisible = false;
        NamedCommandRequested?.Invoke(command);
    }

    /// Язык переключили — пересобираем подписи команд, кнопок мониторов и статусы.
    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        var language = _loc.Language;
        if (language == _localizedLanguage) return;
        _localizedLanguage = language;

        if (_statusKey is not null) StatusText = _loc.Format(_statusKey, _statusArgs);
        if (_headKey is not null) StatusHead = _loc.Format(_headKey, _headArgs);
        if (_hintKey is not null) StatusHint = _loc.Format(_hintKey, _hintArgs);

        RebuildCommands();
        RebuildMonitorButtons();

        Raise(nameof(ControlTitle));
        Raise(nameof(MonitorTitle));
        Raise(nameof(HasStatusHint));
    }

    private void RebuildCommands()
    {
        Commands.Clear();
        foreach (var item in SessionCommandCatalog.All)
            Commands.Add(new SessionCommand(item.Title, item.Command, SendCommand));
    }

    private void SetStatusTextKey(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        StatusText = _loc.Format(key, args);
    }

    private void SetStatusHeadKey(string key, params object[] args)
    {
        _headKey = key;
        _headArgs = args;
        StatusHead = _loc.Format(key, args);
    }

    private void SetStatusHeadLiteral(string text)
    {
        _headKey = null;
        _headArgs = Array.Empty<object>();
        StatusHead = text;
    }

    private void SetStatusHintKey(string key, params object[] args)
    {
        _hintKey = key;
        _hintArgs = args;
        StatusHint = _loc.Format(key, args);
    }

    private void SetStatusHintLiteral(string text)
    {
        _hintKey = null;
        _hintArgs = Array.Empty<object>();
        StatusHint = text;
    }

    /// Окно закрыто — снимаем подписку на общий словарь.
    public void Dispose() => _loc.PropertyChanged -= OnLocalizerChanged;
}

/// Набор команд удалённого ПК — те же имена, что понимает служба SiaDeskService.
public static class SessionCommandCatalog
{
    private static readonly (string Key, string Command)[] Entries =
    {
        ("session.commands.ctrl_alt_del", "RUNCTRLALTDEL"),
        ("session.commands.ctrl_a", "RUNCTRLA"),
        ("session.commands.ctrl_c", "RUNCTRLC"),
        ("session.commands.ctrl_v", "RUNCTRLV"),
        ("session.commands.ctrl_x", "RUNCTRLX"),
        ("session.commands.ctrl_insert", "RUNCTRLINSERT"),
        ("session.commands.shift_insert", "RUNSHIFTINSERT"),
        ("session.commands.ctrl_plus", "RUNCTRLPLUS"),
        ("session.commands.ctrl_minus", "RUNCTRLMINUS"),
        ("session.commands.alt_tab", "RUNALTTAB"),
        ("session.commands.win", "RUNWIN"),
        ("session.commands.win_d", "RUNWIND"),
        ("session.commands.ctrl_shift_esc", "RUNCTRLSHIFTESC"),
        ("session.commands.alt_f4", "RUNALTF4"),
        ("session.commands.tab", "RUNTAB"),
        ("session.commands.prtscr", "RUNPRTSCR"),
        ("session.commands.esc", "RUNESC")
    };

    public static IReadOnlyList<CommandItem> All =>
        Entries.Select(item => new CommandItem(Localizer.Instance[item.Key], item.Command)).ToList();
}
