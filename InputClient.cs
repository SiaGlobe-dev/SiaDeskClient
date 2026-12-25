/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SiaDeskClient;

/// Управление удалённым ПК через WebSocket SiaDesk (/ws?key=<токен>).
/// Сервер пускает только роль admin; каждая строка — одна команда
/// (формат ровно как у браузерного клиента SiaDesk — /app.js):
///   m ax ay             — мышь (0..65535 по виртуальному столу)
///   d ax ay b           — кнопка вниз   (b: 1 левая, 2 правая, 3 средняя)
///   u ax ay b           — кнопка вверх
///   w steps             — колесо: ШАГИ, сервер сам умножает на 120 (+ вверх)
///   k vk down           — клавиша (VK, down: 1/0)
///   t codepoint         — напечатать символ Unicode
///   h vk1 vk2 …         — нажать комбинацию целиком
///   R                   — отпустить все модификаторы (Ctrl/Shift/Alt/Win)
public sealed class InputClient : IDisposable
{
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _send = new(1, 1);
    private bool _closed;

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    /// Выбранный монитор удалённого ПК: 0 — все, N — один.
    /// Когда смотрим один монитор, координаты нормированы внутри него — сервер
    /// пересчитывает их сам (поле mon в командах m/d/u).
    public int Monitor { get; set; }

    public async Task ConnectAsync(string host, int port, string token)
    {
        _closed = false;
        _cts = new CancellationTokenSource();
        _socket = new ClientWebSocket();
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);

        var url = "ws://" + host + ":" + port + "/ws?key=" + Uri.EscapeDataString(token);
        await _socket.ConnectAsync(new Uri(url), _cts.Token);
        Program.Log("ввод: канал управления подключён");
    }

    private async Task SendAsync(string line)
    {
        if (_closed || _socket is not { State: WebSocketState.Open }) return;

        await _send.WaitAsync();
        try
        {
            if (_socket is not { State: WebSocketState.Open }) return;
            var bytes = Encoding.UTF8.GetBytes(line);
            await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                _cts?.Token ?? CancellationToken.None);
        }
        catch { }
        finally { _send.Release(); }
    }

    /// Переместить курсор удалённого ПК.
    public void Move(int ax, int ay) => _ = SendAsync("m " + ax + " " + ay + Mon());

    /// Нажать/отпустить кнопку мыши: 1 — левая, 2 — правая, 3 — средняя.
    public void Button(int ax, int ay, int button, bool down)
    {
        // Клики видно в журнале: по нему проверяется, что ушло на самом деле.
        Program.Log("ввод: " + (down ? "нажата" : "отпущена") + " кнопка " + button + " в " + ax + "," + ay);
        _ = SendAsync((down ? "d " : "u ") + ax + " " + ay + " " + button + Mon());
    }

    /// Хвост команды с номером монитора (пусто для «все мониторы»).
    private string Mon() => Monitor > 0 ? " " + Monitor : "";

    /// Колесо: количество шагов (+ вверх). Сервер умножает на 120 сам.
    public void Wheel(int steps) => _ = SendAsync("w " + steps);

    /// Клавиша по виртуальному коду Windows (VK).
    public void Key(int vk, bool down) => _ = SendAsync("k " + vk + (down ? " 1" : " 0"));

    /// Напечатать символ (не зависит от раскладки удалённого ПК).
    public void Text(int codepoint) => _ = SendAsync("t " + codepoint);

    /// Горячая комбинация целиком.
    public void Hotkey(params int[] vks) => _ = SendAsync("h " + string.Join(' ', vks));

    /// Готовая команда по имени (RUNCTRLALTDEL, RUNALTTAB, RUNWIN …) —
    /// ровно в таком виде их принимает служба SiaDeskService.
    public void Named(string command) => _ = SendAsync(command);

    /// Отпустить модификаторы на удалённом ПК.
    public void Release() => _ = SendAsync("R");

    public void Dispose()
    {
        _closed = true;
        try { _cts?.Cancel(); } catch { }
        try { _socket?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _socket = null;
        _cts = null;
    }
}
