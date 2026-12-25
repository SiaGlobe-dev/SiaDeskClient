/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using SiaDeskClient.Codec;

namespace SiaDeskClient;

/// Клиент тайлового потока SiaDesk (/tiles, WebSocket, dirty-rect).
///
/// Сервер шлёт двоичные сообщения (little-endian), формат один на всю экосистему:
///   [1] геометрия: u8=1, u16 W, u16 H, u16 плиткаW, u16 плиткаH   (9 байт)
///   [2] плитки:    u8=2, u16 count, count × (u16 x, u16 y, u16 w, u16 h, u32 len, JPEG)
///   [3] курсор:    u8=3, i32 x, i32 y, u8 видим, u8 тип          (11 байт;
///                  старый сервер шлёт 10 байт — тогда тип неизвестен)
///
/// Первый кадр сервер всегда отдаёт одной плиткой на весь экран (сравнивать ещё
/// не с чем), дальше — только изменившиеся квадраты сетки. Клиент их кладёт
/// поверх уже нарисованного кадра, поэтому картинка не мигает.
public sealed class TileStream : IDisposable
{
    /// Одна изменившаяся плитка: координаты в кадре и готовая картинка.
    public readonly record struct Tile(int X, int Y, int W, int H, byte[] Jpeg);

    /// Квадрат, который изменился в быстром потоке Lab (без картинки).
    public readonly record struct TileRect(int X, int Y, int W, int H);

    /// Декодированная плитка быстрого кодека Lab: координаты и готовая BGRA.
    public readonly record struct CodecTile(int X, int Y, int W, int H, byte[] Bgra);

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private volatile bool _finished;
    private ScreenDecoder? _decoder;
    private int _decoderWidth;
    private int _decoderHeight;

    /// Полный кадр BGRA из быстрого кодека Lab.
    public event Action<byte[], int, int>? RawFrame;

    /// Пришла геометрия кадра: ширина, высота, плитка по X, плитка по Y.
    public event Action<int, int, int, int>? Geometry;

    /// Пришли изменившиеся плитки.
    public event Action<List<Tile>>? Tiles;

    /// Пришли изменившиеся квадраты быстрого потока Lab.
    public event Action<List<TileRect>>? ChangedTiles;

    /// Пришли декодированные плитки быстрого кодека Lab (BGRA).
    public event Action<List<CodecTile>>? CodecTiles;

    /// Курсор удалённого ПК: x, y, видим, тип (0 — неизвестен/свой).
    public event Action<int, int, bool, byte>? Cursor;

    /// Поток закончился (сервер закрыл соединение или связь оборвалась).
    public event Action<string>? Closed;

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    /// Подключиться к /tiles. Сетку задаёт клиент, размер плитки считает сервер.
    public async Task ConnectAsync(string host, int port, string token,
        int cols, int rows, int tol, int fps, int quality, int monitor = 0, string codec = "jpeg")
    {
        _finished = false;
        _cts = new CancellationTokenSource();
        _socket = new ClientWebSocket();
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        _decoder = null;
        _decoderWidth = 0;
        _decoderHeight = 0;

        // Режим и масштаб задаём явно: тогда базовый кадр и плитки — один и тот же экран.
        var url = "ws://" + host + ":" + port + "/tiles" +
                  "?key=" + Uri.EscapeDataString(token) +
                  "&mode=high&scale=1.0&codec=" + Uri.EscapeDataString(codec) +
                  "&cols=" + cols + "&rows=" + rows +
                  "&tol=" + tol + "&minpix=1" +
                  "&fps=" + fps + "&quality=" + quality +
                  "&cursor=0" +
                  // 0 — весь виртуальный стол, N — один монитор (ТЗ 28.10.2026).
                  "&mon=" + monitor;

        await _socket.ConnectAsync(new Uri(url), _cts.Token);
        Program.Log("tiles: подключено, сетка " + cols + "×" + rows + ", допуск " + tol);

        _ = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var buffer = new byte[4 * 1024 * 1024];
        var message = new List<byte>(1 << 18);
        var reason = "сервер закрыл поток";

        try
        {
            while (!token.IsCancellationRequested && _socket is { State: WebSocketState.Open })
            {
                var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    reason = "сервер закрыл поток";
                    break;
                }

                message.AddRange(new ArraySegment<byte>(buffer, 0, result.Count));
                if (!result.EndOfMessage) continue;

                var frame = message.ToArray();
                message.Clear();
                Parse(frame);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { reason = ex.Message; }

        Finish(reason);
    }

    private void Finish(string reason)
    {
        if (_finished) return;
        _finished = true;
        Closed?.Invoke(reason);
    }

    private void Parse(byte[] frame)
    {
        if (frame.Length < 1) return;

        switch (frame[0])
        {
            // [1] геометрия кадра и плитки.
            case 1 when frame.Length >= 9:
            {
                var w = BitConverter.ToUInt16(frame, 1);
                var h = BitConverter.ToUInt16(frame, 3);
                var tw = BitConverter.ToUInt16(frame, 5);
                var th = BitConverter.ToUInt16(frame, 7);

                if (_decoder is null || _decoderWidth != w || _decoderHeight != h)
                {
                    _decoder = new ScreenDecoder(w, h);
                    _decoderWidth = w;
                    _decoderHeight = h;
                }

                Geometry?.Invoke(w, h, tw, th);
                return;
            }

            // [2] изменившиеся плитки.
            case 2 when frame.Length >= 3:
            {
                var count = BitConverter.ToUInt16(frame, 1);
                var offset = 3;
                var list = new List<Tile>(count);

                for (var i = 0; i < count; i++)
                {
                    if (frame.Length < offset + 12) break;

                    var x = BitConverter.ToUInt16(frame, offset);
                    var y = BitConverter.ToUInt16(frame, offset + 2);
                    var w = BitConverter.ToUInt16(frame, offset + 4);
                    var h = BitConverter.ToUInt16(frame, offset + 6);
                    var len = BitConverter.ToInt32(frame, offset + 8);
                    offset += 12;

                    if (len <= 0 || w <= 0 || h <= 0 || frame.Length < offset + len) break;

                    var jpeg = new byte[len];
                    Array.Copy(frame, offset, jpeg, 0, len);
                    offset += len;

                    list.Add(new Tile(x, y, w, h, jpeg));
                }

                if (list.Count > 0) Tiles?.Invoke(list);
                return;
            }

            // [4] полный кадр быстрого кодека Lab: w,h,len,packet.
            case 4 when frame.Length >= 9:
            {
                var width = BitConverter.ToUInt16(frame, 1);
                var height = BitConverter.ToUInt16(frame, 3);
                var length = BitConverter.ToInt32(frame, 5);
                if (width <= 0 || height <= 0 || length <= 0 || frame.Length < 9 + length)
                {
                    return;
                }

                if (_decoder is null || _decoderWidth != width || _decoderHeight != height)
                {
                    _decoder = new ScreenDecoder(width, height);
                    _decoderWidth = width;
                    _decoderHeight = height;
                }

                var packet = new byte[length];
                Array.Copy(frame, 9, packet, 0, length);
                var decoded = _decoder.Decode(packet);
                RawFrame?.Invoke((byte[])decoded.Bgra.Clone(), width, height);
                return;
            }

            // [5] квадраты, которые изменились (для подсветки).
            case 5 when frame.Length >= 3:
            {
                var count = BitConverter.ToUInt16(frame, 1);
                var offset = 3;
                var list = new List<TileRect>(count);
                for (var i = 0; i < count && frame.Length >= offset + 8; i++)
                {
                    list.Add(new TileRect(
                        BitConverter.ToUInt16(frame, offset),
                        BitConverter.ToUInt16(frame, offset + 2),
                        BitConverter.ToUInt16(frame, offset + 4),
                        BitConverter.ToUInt16(frame, offset + 6)));
                    offset += 8;
                }

                if (list.Count > 0) ChangedTiles?.Invoke(list);
                return;
            }

            // [6] плитки быстрого кодека Lab: count × (x,y,w,h,len,packet).
            case 6 when frame.Length >= 3:
            {
                var count = BitConverter.ToUInt16(frame, 1);
                var offset = 3;
                if (_decoder is null) return;

                _decoder.ClearChangedTiles();
                var list = new List<CodecTile>(count);
                for (var i = 0; i < count; i++)
                {
                    if (frame.Length < offset + 12) break;

                    var x = BitConverter.ToUInt16(frame, offset);
                    var y = BitConverter.ToUInt16(frame, offset + 2);
                    var w = BitConverter.ToUInt16(frame, offset + 4);
                    var h = BitConverter.ToUInt16(frame, offset + 6);
                    var len = BitConverter.ToInt32(frame, offset + 8);
                    offset += 12;

                    if (len <= 0 || w <= 0 || h <= 0 || frame.Length < offset + len) break;

                    var packet = new byte[len];
                    Array.Copy(frame, offset, packet, 0, len);
                    offset += len;

                    try
                    {
                        var piece = _decoder.DecodeTile(packet, x, y, w, h);
                        list.Add(new CodecTile(x, y, w, h, (byte[])piece.Bgra.Clone()));
                    }
                    catch (Exception ex)
                    {
                        Program.Log("codec tile: " + ex.Message);
                    }
                }

                if (list.Count > 0) CodecTiles?.Invoke(list);
                return;
            }

            // [3] курсор. Тип приходит десятым байтом (в старых серверах его нет).
            case 3 when frame.Length >= 10:
                Cursor?.Invoke(
                    BitConverter.ToInt32(frame, 1),
                    BitConverter.ToInt32(frame, 5),
                    frame[9] != 0,
                    frame.Length >= 11 ? frame[10] : (byte)0);
                return;
        }
    }

    public void Dispose()
    {
        _finished = true;
        try { _cts?.Cancel(); } catch { }
        try { _socket?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _socket = null;
        _cts = null;
    }
}
