/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SiaDeskClient.Ui;
using SiaDeskClient.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace SiaDeskClient;

/// Экран подключения: разметка — в SessionView.axaml, здесь только кадры и ввод.
///
/// Картинка собирается «умными квадратами»: сервер шлёт только изменившиеся плитки,
/// клиент кладёт их поверх уже нарисованного кадра. Сверху — карта квадратов (SquaresMap).
/// В code-behind остаётся работа с WriteableBitmap, пересчёт координат мыши и вызовы
/// InputClient: всё состояние (вход, роль, режим, мониторы, формы связи/команд/квадратов)
/// живёт в SessionViewModel, окно показывает формы внутри себя.
public sealed partial class SessionView : UserControl
{
    private readonly SessionViewModel _vm;
    private readonly Localizer _loc = Localizer.Instance;
    private readonly string _host;
    private readonly int _port;

    private readonly Image _screen;
    private readonly SquaresMap _map;
    private readonly Canvas _cursorLayer;
    private readonly Path _cursorArrow;
    private readonly DispatcherTimer _tick;
    private readonly DispatcherTimer _moveFlush;

    private TileStream? _tiles;
    private InputClient? _input;
    private WriteableBitmap? _wb;
    private byte[] _row = new byte[1 << 16];

// Сетка умных квадратов: по умолчанию «Крупная сетка 12 × 8», дальше — из config.json.
    private int _cols = 12;
    private int _rows = 8;
    private int _tol = 8;
    private bool _mapOn;
    private bool _started;
    private bool _closing;
    private bool _connecting;
    private bool _inputConnecting;

    private int _monitor;
    private StandardCursorType _cursorType = StandardCursorType.Arrow;
    private int _cursorX;
    private int _cursorY;
    private bool _cursorVisible;
    private byte _cursorKind = 1;

    private long _lastMoveMs;
    private int _pendingAx = -1;
    private int _pendingAy;
    private int _lastAx = -1;
    private int _lastAy;
    private double _wheelSteps;
    private readonly HashSet<int> _pressedButtons = new();
    private readonly HashSet<int> _keysDown = new();

    private long _bytesPerSecond;
    private long _blocksPerSecond;

    /// <summary>Живые подписи разметки и подсказки на текущем языке.</summary>
    public Localizer Loc => _loc;

    public SessionView(SessionViewModel session)
    {
        AvaloniaXamlLoader.Load(this);

        _vm = session;
        _host = session.Host;
        _port = session.Port;
        _monitor = session.Monitor;

        DataContext = session;

        _screen = this.FindControl<Image>("Screen")
                  ?? throw new InvalidOperationException("в SessionView.axaml нет кадра Screen");
        _map = this.FindControl<SquaresMap>("Map")
               ?? throw new InvalidOperationException("в SessionView.axaml нет карты квадратов");
        _cursorLayer = this.FindControl<Canvas>("CursorLayer")
                       ?? throw new InvalidOperationException("в SessionView.axaml нет слоя курсора");
        _cursorArrow = this.FindControl<Path>("CursorArrow")
                       ?? throw new InvalidOperationException("в SessionView.axaml нет стрелки курсора");

        // Сетка квадратов — из конфига: что настроили в прошлый раз, с тем и входим.
        var squares = ClientConfig.GetSquares();
        _cols = squares.Cols;
        _rows = squares.Rows;
        _tol = squares.Tol;
        _map.Mode = _screen.Stretch;
        _mapOn = squares.Map;

        _map.IsVisible = _mapOn;

        // Состояние экрана меняется в модели — вид перестраивает кадры и курсор.
        _vm.MonitorChanged += () => _ = ApplyMonitorAsync();
        _vm.SquaresChanged += () => _ = ApplySquaresAsync();
        StreamSettings.Changed += OnStreamChanged;
        _vm.ControlChanged += OnControlChanged;
        _vm.NamedCommandRequested += command => _input?.Named(command);
        _vm.RetryRequested += Retry;
        _loc.PropertyChanged += OnLocalizerChanged;

        // Хвост движения: не чаще ~60 раз в секунду, но последняя точка не теряется.
        _moveFlush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _moveFlush.Tick += (_, _) => FlushMove();
        _moveFlush.Start();

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => UpdateReadouts();
        _tick.Start();
        UpdateReadouts();

        AttachedToVisualTree += async (_, _) =>
        {
            if (!_started) await StartAsync();
        };
        DetachedFromVisualTree += (_, _) => StopAll();
    }

    /// Повторить подключение: кнопка на форме связи и команда «Повторить».
    public void Retry()
    {
        _started = false;
        _ = StartAsync();
    }

    // ===================== вход и поток =====================

    private async Task StartAsync()
    {
        if (_started || _closing) return;
        _started = true;

        _vm.ShowConnecting();

        await _vm.StartAsync();

        if (_vm.Token.Length == 0)
        {
            _started = false;
            _vm.ShowError(_vm.StatusText);
            return;
        }

        _monitor = _vm.Monitor;

        if (_vm.CanControl) await ConnectInputAsync();

        await SeedAsync();
        await ConnectLoopAsync();
    }

    /// Базовый кадр: мгновенная картинка до прихода первой плитки.
    /// Дальше всё рисуют плитки, поэтому сбой здесь не смертелен.
    private async Task SeedAsync()
    {
        try
        {
            var bytes = await _vm.CaptureFrameAsync();
            if (bytes is null || bytes.Length == 0) return;

            using var ms = new MemoryStream(bytes);
            using var frame = new Bitmap(ms);

            EnsureBitmap(frame.PixelSize);
            Blit(frame, 0, 0);
            _screen.InvalidateVisual();
            Program.Log("viewer: базовый кадр " + frame.PixelSize.Width + "×" + frame.PixelSize.Height);
        }
        catch (Exception ex) { Program.Log("seed: " + ex.Message); }
    }

    /// Подключение с повторами: связь может пропасть (сон ПК, перезапуск сервера).
    private async Task ConnectLoopAsync()
    {
        if (_connecting || _closing) return;
        _connecting = true;

        try
        {
            var attempt = 0;
            while (!_closing)
            {
                try
                {
                    await ConnectOnceAsync();
                    _vm.HideStatus();
                    return;
                }
                catch (Exception ex)
                {
                    attempt++;
                    Program.Log("tiles: попытка " + attempt + " не удалась: " + ex.Message);

                    _vm.ShowLostLocalized("session.status.reconnect_attempt_fmt", _host, attempt);

                    await Task.Delay(2000);
                    if (_closing) return;

                    // Раз в три попытки входим заново: старый токен мог истечь.
                    if (attempt % 3 == 0)
                    {
                        await _vm.StartAsync();

                        if (_vm.Token.Length > 0)
                        {
                            _monitor = _vm.Monitor;

                            if (_vm.CanControl && _input is null) await ConnectInputAsync();
                        }
                    }
                }
            }
        }
        finally { _connecting = false; }
    }

    private async Task ConnectOnceAsync()
    {
        _tiles?.Dispose();
        _tiles = null;
        _map.Clear();

        var stream = new TileStream();
        stream.Geometry += OnGeometry;
        stream.Tiles += OnTiles;
        stream.RawFrame += OnRawFrame;
        stream.ChangedTiles += OnChangedTiles;
        stream.CodecTiles += OnCodecTiles;
        stream.Cursor += OnCursor;
        stream.Closed += reason => OnStreamClosed(stream, reason);

        try
        {
            await stream.ConnectAsync(_host, _port, _vm.Token, _cols, _rows, _tol,
                StreamSettings.Fps, StreamSettings.Quality, _monitor, "lab");
            _tiles = stream;

            // Сервер мог перезапуститься (выход пользователя, перезагрузка):
            // старый канал ввода после этого «живой» только на вид — мышь молчит.
            // Поэтому после каждого подключения открываем ввод заново.
            ResetInput();
            EnsureInput();
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private void OnStreamClosed(TileStream stream, string reason)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(stream, _tiles)) return;

            _tiles = null;
            stream.Dispose();
            _map.Clear();
            _vm.ShowLostLocalized("session.form.reconnecting");
            _ = ConnectLoopAsync();
        });
    }

    // ===================== приём кадров =====================

    private void OnGeometry(int width, int height, int tileW, int tileH)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;

            EnsureBitmap(new PixelSize(width, height));
            _map.SetFrame(width, height, tileW, tileH);
            Program.Log("viewer: геометрия " + width + "×" + height + ", плитка " + tileW + "×" + tileH);
            UpdateReadouts();
        });
    }

    private async void OnPreset64Click(object? sender, RoutedEventArgs e) => await ApplyGridPresetAsync(64);

    private async void OnPreset32Click(object? sender, RoutedEventArgs e) => await ApplyGridPresetAsync(32);

    private async Task ApplyGridPresetAsync(int size)
    {
        if (_map.SrcWidth <= 0 || _map.SrcHeight <= 0) return;

        _cols = Math.Max(1, (_map.SrcWidth + size - 1) / size);
        _rows = Math.Max(1, (_map.SrcHeight + size - 1) / size);
        _map.SetFrame(_map.SrcWidth, _map.SrcHeight, size, size);
        Program.Log($"сетка Lab: {size}×{size}, квадратов {_cols}×{_rows}");

        var old = _tiles;
        _tiles = null;
        old?.Dispose();
        _map.Clear();

        await ConnectLoopAsync();
    }

    private void OnChangedTiles(List<TileStream.TileRect> tiles)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !_mapOn) return;
            foreach (var tile in tiles)
            {
                _map.Mark(tile.X, tile.Y, tile.W, tile.H);
            }
        });
    }

    /// Настройки потока/квадратов поменяли в «Доп настройках» — переподключаем поток.
    private void OnStreamChanged() => _ = ApplySquaresAsync();

    private void OnRawFrame(byte[] bgra, int width, int height)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing || bgra.Length < width * height * 4) return;

            EnsureBitmap(new PixelSize(width, height));
            if (_wb is null) return;

            try
            {
                var rowBytes = width * 4;
                using var frame = _wb.Lock();
                for (var row = 0; row < height; row++)
                {
                    Marshal.Copy(
                        bgra,
                        row * rowBytes,
                        IntPtr.Add(frame.Address, row * frame.RowBytes),
                        rowBytes);
                }

                _bytesPerSecond += bgra.Length;
                _blocksPerSecond++;
                _screen.InvalidateVisual();
                UpdateReadouts();
            }
            catch (Exception ex) { Program.Log("raw frame: " + ex.Message); }
        });
    }

    private void OnCodecTiles(List<TileStream.CodecTile> tiles)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;

            foreach (var tile in tiles)
            {
                // Размер кадра задаёт геометрия, поэтому плитка не пересоздаёт его.
                if (_wb is null) continue;
                BlitRaw(tile.Bgra, tile.X, tile.Y, tile.W, tile.H);
                _map.Mark(tile.X, tile.Y, tile.W, tile.H);
                _bytesPerSecond += tile.Bgra.Length;
            }

            _blocksPerSecond += tiles.Count;
            _screen.InvalidateVisual();
        });
    }

    private void OnTiles(List<TileStream.Tile> tiles)
    {
        // Разбор пачки и рисование — в потоке интерфейса: WriteableBitmap любит один хозяин.
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;

            foreach (var tile in tiles)
            {
                var bitmap = TryDecode(tile.Jpeg);
                if (bitmap is null) continue;

                try
                {
                    // Размер кадра задаёт геометрия. Плитка никогда не должна его
                    // пересоздавать — иначе от полного кадра остаётся чёрный экран.
                    if (_wb is null) EnsureBitmap(new PixelSize(tile.X + tile.W, tile.Y + tile.H));
                    Blit(bitmap, tile.X, tile.Y);
                }
                finally { bitmap.Dispose(); }

                _map.Mark(tile.X, tile.Y, tile.W, tile.H);
                _bytesPerSecond += tile.Jpeg.Length;
            }

            _blocksPerSecond += tiles.Count;
            _screen.InvalidateVisual();
        });
    }

    private static Bitmap? TryDecode(byte[] jpeg)
    {
        try { return new Bitmap(new MemoryStream(jpeg)); }
        catch (Exception ex) { Program.Log("tile decode: " + ex.Message); return null; }
    }

    /// Кадр нужного размера. При смене разрешения удалённого экрана создаётся заново.
    private void EnsureBitmap(PixelSize size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (_wb is not null && _wb.PixelSize == size) return;

        _wb = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        _screen.Source = _wb;
    }

    /// Положить картинку плитки в кадр по её координатам.
    private void Blit(Bitmap source, int x, int y)
    {
        if (_wb is null) return;

        var w = source.PixelSize.Width;
        var h = source.PixelSize.Height;
        if (w <= 0 || h <= 0) return;

        var stride = w * 4;
        var size = stride * h;
        var buffer = Marshal.AllocHGlobal(size);

        try
        {
            source.CopyPixels(new PixelRect(0, 0, w, h), buffer, size, stride);

            using var frame = _wb.Lock();
            var dstW = _wb.PixelSize.Width;
            var dstH = _wb.PixelSize.Height;
            var copyW = Math.Min(w, Math.Max(0, dstW - x));
            var copyH = Math.Min(h, Math.Max(0, dstH - y));
            if (copyW <= 0 || copyH <= 0) return;

            var bytes = copyW * 4;
            if (_row.Length < bytes) _row = new byte[bytes];

            for (var row = 0; row < copyH; row++)
            {
                Marshal.Copy(IntPtr.Add(buffer, row * stride), _row, 0, bytes);
                Marshal.Copy(_row, 0, IntPtr.Add(frame.Address, (y + row) * frame.RowBytes + x * 4), bytes);
            }
        }
        catch (Exception ex) { Program.Log("blit: " + ex.Message); }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// Положить сырой BGRA-прямоугольник в кадр по его координатам (кодек Lab).
    private void BlitRaw(byte[] bgra, int x, int y, int w, int h)
    {
        if (_wb is null) return;

        try
        {
            using var frame = _wb.Lock();
            var dstW = _wb.PixelSize.Width;
            var dstH = _wb.PixelSize.Height;
            var copyW = Math.Min(w, Math.Max(0, dstW - x));
            var copyH = Math.Min(h, Math.Max(0, dstH - y));
            if (copyW <= 0 || copyH <= 0) return;

            var rowBytes = w * 4;
            var bytes = copyW * 4;

            for (var row = 0; row < copyH; row++)
            {
                Marshal.Copy(bgra, row * rowBytes, IntPtr.Add(frame.Address, (y + row) * frame.RowBytes + x * 4), bytes);
            }
        }
        catch (Exception ex) { Program.Log("blit raw: " + ex.Message); }
    }

    // ===================== курсор удалённого ПК =====================

    /// Сервер шлёт позицию, видимость и ТИП курсора.
    /// Управляем — меняем вид системного курсора (он и так под рукой).
    /// Смотрим — рисуем чужой курсор сами: иначе его не видно совсем.
    private void OnCursor(int x, int y, bool visible, byte kind)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;

            _cursorX = x;
            _cursorY = y;
            _cursorVisible = visible;
            _cursorKind = kind;
            ApplyCursor();
        });
    }

    /// Показать курсор так, как он выглядит на том ПК.
    private void ApplyCursor()
    {
        if (ControlActive())
        {
            // Управляем: системный курсор нужной формы — этого достаточно.
            _cursorLayer.IsVisible = false;

            var type = CursorTypeOf(_cursorKind);
            if (type != _cursorType)
            {
                _cursorType = type;
                _screen.Cursor = new Cursor(type);
            }

            return;
        }

        // Смотрим: рисуем курсор там, где он на удалённом экране.
        if (!_cursorVisible || !FrameToControl(_cursorX, _cursorY, out var px, out var py))
        {
            _cursorLayer.IsVisible = false;
            if (_cursorType != StandardCursorType.Arrow)
            {
                _cursorType = StandardCursorType.Arrow;
                _screen.Cursor = new Cursor(StandardCursorType.Arrow);
            }

            return;
        }

        var area = _screen.Bounds;
        if (_map.SrcWidth <= 1 || _map.SrcHeight <= 1) return;

        var scale = Math.Min(area.Width / _map.SrcWidth, area.Height / _map.SrcHeight);
        var size = Math.Clamp(scale, 0.8, 1.6);
        _cursorArrow.RenderTransform = new ScaleTransform(size, size);
        _cursorArrow.RenderTransformOrigin = RelativePoint.TopLeft;

        Canvas.SetLeft(_cursorArrow, px);
        Canvas.SetTop(_cursorArrow, py);
        _cursorLayer.IsVisible = true;

        // Свой курсор НЕ прячем: в режиме просмотра не двигается только удалённая мышь,
        // а наша остаётся обычной стрелкой на этом ПК.
        if (_cursorType != StandardCursorType.Arrow)
        {
            _cursorType = StandardCursorType.Arrow;
            _screen.Cursor = new Cursor(StandardCursorType.Arrow);
        }
    }

    /// Пиксель удалённого кадра → точка на нашем окне (обратное к ToRemote).
    private bool FrameToControl(int fx, int fy, out double px, out double py)
    {
        px = py = 0;

        var area = _screen.Bounds;
        if (area.Width < 2 || area.Height < 2) return false;
        if (_map.SrcWidth <= 1 || _map.SrcHeight <= 1) return false;

        // Растянутый кадр (Fill) считается по своей оси: масштабы по X и Y разные.
        var fit = SquaresMap.Map(area, _map.SrcWidth, _map.SrcHeight, _screen.Stretch);
        if (fit.Sx <= 0 || fit.Sy <= 0) return false;

        px = fit.Left + fx * fit.Sx;
        py = fit.Top + fy * fit.Sy;
        return true;
    }

    /// Код типа с сервера → курсор Avalonia (код совпадает с IDC_* Windows).
    private static StandardCursorType CursorTypeOf(byte kind) => kind switch
    {
        2 => StandardCursorType.Ibeam,
        3 => StandardCursorType.Hand,
        4 => StandardCursorType.Wait,
        5 => StandardCursorType.AppStarting,
        6 => StandardCursorType.Cross,
        7 => StandardCursorType.SizeNorthSouth,
        8 => StandardCursorType.SizeWestEast,
        9 => StandardCursorType.TopLeftCorner,
        10 => StandardCursorType.TopRightCorner,
        11 => StandardCursorType.SizeAll,
        12 => StandardCursorType.No,
        13 => StandardCursorType.Help,
        14 => StandardCursorType.UpArrow,
        _ => StandardCursorType.Arrow
    };

    // ===================== мышь =====================

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!ControlActive()) return;
        if (!ToRemote(e.GetPosition(_screen), out var ax, out var ay)) return;
        ThrottledMove(ax, ay);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();   // клавиатура должна работать сразу после клика по экрану
        if (!ControlActive()) return;

        var button = ButtonOf(e.GetCurrentPoint(_screen).Properties.PointerUpdateKind);
        if (button == 0) return;
        if (!ToRemote(e.GetPosition(_screen), out var ax, out var ay)) return;

        _lastAx = ax;
        _lastAy = ay;
        _pressedButtons.Add(button);
        EnsureInput();
        _input?.Button(ax, ay, button, true);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ControlActive()) return;

        var button = ButtonOf(e.GetCurrentPoint(_screen).Properties.PointerUpdateKind);
        if (button == 0) return;

        // Отпускаем даже если курсор уехал за край картинки: иначе кнопка
        // на том ПК останется нажатой и следующий клик сработает как двойной.
        if (ToRemote(e.GetPosition(_screen), out var ax, out var ay))
        {
            _lastAx = ax;
            _lastAy = ay;
        }
        else
        {
            ax = _lastAx;
            ay = _lastAy;
        }

        if (ax < 0) return;
        _pressedButtons.Remove(button);
        _input?.Button(ax, ay, button, false);
        e.Handled = true;
    }

    private void OnPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!ControlActive()) return;

        // Сервер ждёт ШАГИ (сам умножает на 120), поэтому копим доли щелчка.
        _wheelSteps += e.Delta.Y;
        var steps = (int)_wheelSteps;
        if (steps == 0) return;
        _wheelSteps -= steps;

        EnsureInput();
        _input?.Wheel(steps);
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => ReleaseButtons();

    private static int ButtonOf(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => 1,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => 2,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => 3,
        _ => 0
    };

    /// Движение шлём не чаще ~60 раз в секунду: последняя точка не теряется.
    private void ThrottledMove(int ax, int ay)
    {
        _lastAx = ax;
        _lastAy = ay;

        var now = Environment.TickCount64;
        if (now - _lastMoveMs < 16)
        {
            _pendingAx = ax;
            _pendingAy = ay;
            return;
        }

        _lastMoveMs = now;
        _pendingAx = -1;
        EnsureInput();
        _input?.Move(ax, ay);
    }

    private void FlushMove()
    {
        if (_pendingAx < 0) return;

        var ax = _pendingAx;
        var ay = _pendingAy;
        _pendingAx = -1;

        if (!ControlActive()) return;
        _input?.Move(ax, ay);
    }

    /// Отпустить кнопки, которые мы действительно нажимали (захват или связь потерялись).
    private void ReleaseButtons()
    {
        if (_input is null || _lastAx < 0 || _pressedButtons.Count == 0) return;

        foreach (var b in _pressedButtons) _input.Button(_lastAx, _lastAy, b, false);
        _pressedButtons.Clear();
    }

    // ===================== клавиатура =====================

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ControlActive() || IsTypingInUi()) return;

        // С Ctrl/Alt/Win идут коды клавиш (чтобы работали комбинации), иначе — символ.
        var combo = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        var symbol = SymbolCode(e);

        EnsureInput();

        // Символ отправляем ПЕРВЫМ: буквы вроде «Ж» живут на клавише «;»,
        // для которой нет VK, — раньше они терялись на проверке vk == 0.
        if (symbol > 0 && !combo)
        {
            _input?.Text(symbol);
            e.Handled = true;
            return;
        }

        var vk = Vk(e.Key);
        if (vk == 0) return;

        _keysDown.Add(vk);
        _input?.Key(vk, true);
        e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (!ControlActive()) return;

        var vk = Vk(e.Key);
        if (vk == 0) return;
        if (_keysDown.Remove(vk)) _input?.Key(vk, false);
        e.Handled = true;
    }

    /// Ушли из окна — отпускаем модификаторы, иначе на том ПК «залипнет» Ctrl.
    private void OnViewerLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_keysDown.Count == 0) return;
        _keysDown.Clear();
        _input?.Release();
    }

    /// Ввод в собственных полях программы (логин) на тот ПК не отправляем.
    private bool IsTypingInUi()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        return focused is TextBox or ComboBox or NumericUpDown;
    }

    /// Печатный символ из события (не зависит от раскладки), либо 0.
    private static int SymbolCode(KeyEventArgs e)
    {
        var text = e.KeySymbol;
        if (string.IsNullOrEmpty(text)) return 0;

        var code = char.ConvertToUtf32(text, 0);
        return code >= 0x20 && code != 0x7F ? code : 0;
    }

    /// Клавиша Avalonia → виртуальный код Windows (VK).
    private static int Vk(Key key) => key switch
    {
        Key.A => 0x41, Key.B => 0x42, Key.C => 0x43, Key.D => 0x44, Key.E => 0x45,
        Key.F => 0x46, Key.G => 0x47, Key.H => 0x48, Key.I => 0x49, Key.J => 0x4A,
        Key.K => 0x4B, Key.L => 0x4C, Key.M => 0x4D, Key.N => 0x4E, Key.O => 0x4F,
        Key.P => 0x50, Key.Q => 0x51, Key.R => 0x52, Key.S => 0x53, Key.T => 0x54,
        Key.U => 0x55, Key.V => 0x56, Key.W => 0x57, Key.X => 0x58, Key.Y => 0x59,
        Key.Z => 0x5A,

        Key.D0 => 0x30, Key.D1 => 0x31, Key.D2 => 0x32, Key.D3 => 0x33, Key.D4 => 0x34,
        Key.D5 => 0x35, Key.D6 => 0x36, Key.D7 => 0x37, Key.D8 => 0x38, Key.D9 => 0x39,

        Key.NumPad0 => 0x60, Key.NumPad1 => 0x61, Key.NumPad2 => 0x62, Key.NumPad3 => 0x63,
        Key.NumPad4 => 0x64, Key.NumPad5 => 0x65, Key.NumPad6 => 0x66, Key.NumPad7 => 0x67,
        Key.NumPad8 => 0x68, Key.NumPad9 => 0x69,

        Key.F1 => 0x70, Key.F2 => 0x71, Key.F3 => 0x72, Key.F4 => 0x73, Key.F5 => 0x74,
        Key.F6 => 0x75, Key.F7 => 0x76, Key.F8 => 0x77, Key.F9 => 0x78, Key.F10 => 0x79,
        Key.F11 => 0x7A, Key.F12 => 0x7B,

        Key.Enter => 0x0D, Key.Tab => 0x09, Key.Escape => 0x1B, Key.Back => 0x08,
        Key.Delete => 0x2E, Key.Insert => 0x2D, Key.Home => 0x24, Key.End => 0x23,
        Key.PageUp => 0x21, Key.PageDown => 0x22,
        Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28,
        Key.Space => 0x20, Key.CapsLock => 0x14, Key.PrintScreen => 0x2C,

        Key.LeftShift => 0xA0, Key.RightShift => 0xA1,
        Key.LeftCtrl => 0xA2, Key.RightCtrl => 0xA3,
        Key.LeftAlt => 0xA4, Key.RightAlt => 0xA5,
        Key.LWin => 0x5B, Key.RWin => 0x5C,

        Key.OemSemicolon => 0xBA, Key.OemPlus => 0xBB, Key.OemMinus => 0xBD, Key.OemComma => 0xBC,
        Key.OemPeriod => 0xBE, Key.OemQuestion => 0xBF, Key.OemTilde => 0xC0,
        Key.OemOpenBrackets => 0xDB, Key.OemPipe => 0xDC, Key.OemCloseBrackets => 0xDD,
        Key.OemQuotes => 0xDE, Key.OemBackslash => 0xE2,

        Key.Multiply => 0x6A, Key.Add => 0x6B, Key.Subtract => 0x6D,
        Key.Decimal => 0x6E, Key.Divide => 0x6F,

        _ => 0
    };

    /// Точка окна → координаты удалённого стола 0..65535 (сервер ждёт именно их).
    private bool ToRemote(Point local, out int ax, out int ay)
    {
        ax = ay = 0;

        // Область берём у самой картинки: карта может быть выключена и иметь нулевой размер.
        if (!SquaresMap.MapPoint(local, _screen.Bounds, _map.SrcWidth, _map.SrcHeight, _screen.Stretch, out var fx, out var fy))
            return false;

        var w = _map.SrcWidth;
        var h = _map.SrcHeight;
        if (w <= 1 || h <= 1) return false;

        ax = (int)Math.Round(fx * 65535.0 / (w - 1));
        ay = (int)Math.Round(fy * 65535.0 / (h - 1));
        return true;
    }

    /// Пересоздать канал ввода: после переподключения к серверу старый сокет
    /// остаётся «подключённым» только на вид, и мышь с клавиатурой молчат.
    private void ResetInput()
    {
        try { _input?.Dispose(); } catch { }
        _input = null;

        _pressedButtons.Clear();
        _keysDown.Clear();
        _vm.InputReady = false;

        Program.Log("ввод: канал пересоздан (переподключение)");
    }

    private void EnsureInput()
    {
        if (_closing || !_vm.CanControl || _vm.Token.Length == 0) return;
        if (_input is { IsConnected: true } || _inputConnecting) return;
        _ = ConnectInputAsync();
    }

    private async Task ConnectInputAsync()
    {
        if (_closing || _inputConnecting || _vm.Token.Length == 0) return;
        _inputConnecting = true;

        try
        {
            _input?.Dispose();
            _input = null;

            var input = new InputClient();
            await input.ConnectAsync(_host, _port, _vm.Token);
            _input = input;
            input.Monitor = _monitor;
            _vm.InputReady = true;
            Program.Log("ввод: управление готово");
        }
        catch (Exception ex)
        {
            _vm.InputReady = false;
            Program.Log("ввод: не подключилось: " + ex.Message);
        }
        finally { _inputConnecting = false; }
    }

    // ===================== реакция на модель =====================

    /// Режим управления переключили: отпускаем нажатое и меняем курсор.
    private void OnControlChanged()
    {
        if (!_vm.ControlOn)
        {
            try
            {
                ReleaseButtons();
                _input?.Release();
            }
            catch { }
        }

        ApplyCursor();
    }

    /// Растянут ли кадр по ширине окна: false — пропорции сохранены (Uniform).
    public bool StretchWide { get; private set; }

    /// Растянуть кадр по ширине окна или вернуть сохранение пропорций.
    /// Кадр всё равно приходит целиком — меняется только то, как он лёг в окно.
    public void SetStretchWide(bool wide)
    {
        StretchWide = wide;
        _screen.Stretch = wide ? Avalonia.Media.Stretch.Fill : Avalonia.Media.Stretch.Uniform;
        _map.Mode = _screen.Stretch;
        _map.InvalidateVisual();
        _screen.InvalidateVisual();
        Program.Log(wide ? "кадр: растянут по ширине окна" : "кадр: пропорции сохранены");
    }
    /// Сменился монитор: запомнить, отдать вводу и перестроить поток.
    private async Task ApplyMonitorAsync()
    {
        if (_closing) return;

        _monitor = _vm.Monitor;
        if (_input is not null) _input.Monitor = _monitor;

        // Перестраиваем картинку на лету. Просто Dispose себя не переподключит:
        // он не поднимает событие Closed, поэтому зовём подключение сами.
        var old = _tiles;
        _tiles = null;
        old?.Dispose();
        _map.Clear();

        Program.Log("мониторы: переподключаю поток под новый кадр");

        await ConnectLoopAsync();
    }

    /// Сменилась сетка квадратов: запомнить и перестроить поток под новую сетку.
    private async Task ApplySquaresAsync()
    {
        if (_closing) return;

        var squares = ClientConfig.GetSquares();
        _cols = squares.Cols;
        _rows = squares.Rows;
        _tol = squares.Tol;

        SetMapVisible(squares.Map);
        UpdateReadouts();

        if (_vm.Token.Length == 0) return;

        var old = _tiles;
        _tiles = null;
        old?.Dispose();
        _map.Clear();

        await ConnectLoopAsync();
    }

    private void SetMapVisible(bool on)
    {
        _mapOn = on;
        _map.IsVisible = on;
        if (!on) _map.Clear();
    }

    // ===================== подписи для панели =====================

    private bool ControlActive() => _vm.CanControl && _vm.ControlOn && !_closing && _vm.Token.Length > 0;

    private void OnLocalizerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closing) return;
        Dispatcher.UIThread.Post(UpdateReadouts);
    }

    private void UpdateReadouts()
    {
        var w = _wb?.PixelSize.Width ?? 0;
        var h = _wb?.PixelSize.Height ?? 0;
        var link = _loc[_tiles is not null ? "session.readout.link_on" : "session.readout.link_off"];

        _vm.ReadoutText = _host + ":" + _port + (w > 0 ? " · " + w + "×" + h : "") + " · " + link;

        _blocksPerSecond = 0;
        _bytesPerSecond = 0;
    }

    // ===================== остановка =====================

    private void StopAll()
    {
        if (_closing) return;
        _closing = true;

        StreamSettings.Changed -= OnStreamChanged;
        _loc.PropertyChanged -= OnLocalizerChanged;

        // Ушли из подключения — паспорта больше некуда отправлять.
        _vm.DetachClipboard();
        _vm.InputReady = false;
        _vm.HideStatus();

        _tick.Stop();
        _moveFlush.Stop();

        // Уходим из просмотра — на том ПК не должно остаться нажатых кнопок.
        try
        {
            ReleaseButtons();
            _input?.Release();
        }
        catch { }

        try { _tiles?.Dispose(); } catch { }
        try { _input?.Dispose(); } catch { }
        _tiles = null;
        _input = null;
        _map.Clear();
    }
}
