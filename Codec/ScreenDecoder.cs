/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
namespace SiaDeskClient.Codec;

/// <summary>
/// Обратный кодек: пакет → XOR-дельта → YCoCg-R → BGRA для WriteableBitmap.
/// Буферы плана и вывода живут между кадрами; реконструкция идёт unsafe-указателями.
/// </summary>
public sealed class ScreenDecoder
{
    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _output;
    private readonly byte[] _planar;
    private int _planarLength;
    private ChromaMode? _previousMode;
    private ScreenDecoder? _regionDecoder;

    // Тайловая сетка: у каждого таила (tx, ty) свой ScreenDecoder с отдельной
    // XOR-историей. _changedTiles — тайлы, декодированные в последнем кадре
    // (для Debug Overlay).
    private readonly Dictionary<(int Tx, int Ty), ScreenDecoder> _tileDecoders = new();
    private readonly List<(int Tx, int Ty, int W, int H, bool Keyframe)> _changedTiles = new();

    public ScreenDecoder(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException("Размер кадра должен быть положительным.");
        }

        _width = width;
        _height = height;
        int pixels = width * height;
        _output = new byte[pixels * 4];
        // Максимальный план — 4:4:4: яркость плюс две плоские хромы.
        _planar = new byte[pixels * 3];
        _planarLength = 0;
    }

    public void Reset()
    {
        _planarLength = 0;
        _previousMode = null;
    }

    /// <summary>Накопленный полный кадр BGRA после последнего Decode/DecodeTile.</summary>
    public byte[] Output => _output;

    /// <summary>
    /// Полный кадр приходит через основной декодер. После него план региона
    /// больше не соответствует состоянию серверного кодера — следующий
    /// region-пакет должен начаться с чистой XOR-истории.
    /// </summary>
    public void ResetRegion() => _regionDecoder = null;

    /// <summary>
    /// Тайловая сетка: сбрасывает все тайловые декодеры. Вызывается после
    /// полного кадра или при смене размера тайла.
    /// </summary>
    public void ResetTiles()
    {
        _tileDecoders.Clear();
        _changedTiles.Clear();
    }

    /// <summary>
    /// Тайлы, декодированные в последнем кадре: (tx, ty, w, h, isKeyframe).
    /// Используется Debug Overlay для обводки только пришедших тайлов.
    /// </summary>
    public IReadOnlyList<(int Tx, int Ty, int W, int H, bool Keyframe)> ChangedTiles => _changedTiles;

    /// <summary>
    /// Очищает список изменённых тайлов перед次の кадром.
    /// </summary>
    public void ClearChangedTiles() => _changedTiles.Clear();

    /// <summary>
    /// Region Update: декодирует пакет подкадра и накладывает его на накопленный
    /// полный BGRA по координатам (x, y). Размер региона меняется от кадра к кадру,
    /// поэтому внутренний декодер пересоздаётся только при смене размера. Пакеты
    /// одного размера — XOR-дельты: состояние плана живёт между вызовами, ключевой
    /// кадр обрабатывается флагом внутри Decode().
    /// </summary>
    public DecodedFrame DecodeRegion(byte[] packet, int x, int y, int regionWidth, int regionHeight)
    {
        if (packet == null || packet.Length < 6)
        {
            throw new InvalidDataException("Пакет региона слишком короткий.");
        }

        if (x < 0 || y < 0 || regionWidth <= 0 || regionHeight <= 0 ||
            x + regionWidth > _width || y + regionHeight > _height)
        {
            throw new InvalidDataException(
                $"Регион {regionWidth}×{regionHeight} @ ({x},{y}) выходит за границы кадра {_width}×{_height}.");
        }

        bool packetKeyframe = packet[1] == 1;
        if (_regionDecoder == null ||
            _regionDecoder._width != regionWidth ||
            _regionDecoder._height != regionHeight)
        {
            // Размер изменился: у сервера тоже новый кодер, план начинается с нуля.
            _regionDecoder = new ScreenDecoder(regionWidth, regionHeight);
        }
        else if (packetKeyframe)
        {
            // Ключевой пакет при том же размере: XOR-дельта к старому плану
            // была бы неверной и дала бы «бирюзовый» мусор вместо кадра.
            _regionDecoder.Reset();
        }

        DecodedFrame piece = _regionDecoder.Decode(packet);

        int rowBytes = regionWidth * 4;
        for (int row = 0; row < regionHeight; row++)
        {
            Buffer.BlockCopy(
                piece.Bgra,
                row * rowBytes,
                _output,
                ((y + row) * _width + x) * 4,
                rowBytes);
        }

        return new DecodedFrame(
            _output,
            piece.Mode,
            piece.Keyframe,
            piece.DecompressMs,
            piece.ReconstructMs,
            piece.TotalMs,
            x,
            y,
            regionWidth,
            regionHeight);
    }

    /// <summary>
    /// Тайловая сетка: декодирует один тайл из сетевого пакета и накладывает его
    /// на накопленный полный BGRA по координатам (tx, ty). Каждый тайл имеет
    /// свой ScreenDecoder с отдельной XOR-историей, поэтому пакеты одного тайла
    /// — дельты relative к прошлому кадру этого же тайла, а первый пакет для
    /// тайла — ключевой.
    /// </summary>
    public DecodedFrame DecodeTile(byte[] packet, int tx, int ty, int tileWidth, int tileHeight)
    {
        if (packet == null || packet.Length < 6)
        {
            throw new InvalidDataException("Пакет тайла слишком короткий.");
        }

        if (tx < 0 || ty < 0 || tileWidth <= 0 || tileHeight <= 0 ||
            tx + tileWidth > _width || ty + tileHeight > _height)
        {
            throw new InvalidDataException(
                $"Тайл {tileWidth}×{tileHeight} @ ({tx},{ty}) выходит за границы кадра {_width}×{_height}.");
        }

        bool packetKeyframe = packet[1] == 1;
        var key = (tx, ty);
        if (!_tileDecoders.TryGetValue(key, out var tileDecoder) ||
            tileDecoder._width != tileWidth ||
            tileDecoder._height != tileHeight)
        {
            // Новый тайл или сменился размер: план начинается с нуля.
            tileDecoder = new ScreenDecoder(tileWidth, tileHeight);
            _tileDecoders[key] = tileDecoder;
        }
        else if (packetKeyframe)
        {
            tileDecoder.Reset();
        }

        DecodedFrame piece = tileDecoder.Decode(packet);

        int rowBytes = tileWidth * 4;
        for (int row = 0; row < tileHeight; row++)
        {
            Buffer.BlockCopy(
                piece.Bgra,
                row * rowBytes,
                _output,
                ((ty + row) * _width + tx) * 4,
                rowBytes);
        }

        _changedTiles.Add((tx, ty, tileWidth, tileHeight, piece.Keyframe));
        return piece;
    }

    public unsafe DecodedFrame Decode(byte[] packet)
    {
        if (packet == null || packet.Length < 6)
        {
            throw new InvalidDataException("Пакет кодека слишком короткий.");
        }

        var totalWatch = Stopwatch.StartNew();
        var watch = Stopwatch.StartNew();

        var mode = (ChromaMode)packet[0];
        if (!Enum.IsDefined(mode))
        {
            throw new InvalidDataException($"Неизвестный режим цветности: {packet[0]}.");
        }

        bool isKeyframe = packet[1] == 1;
        byte[] delta = Lz4Block.Decompress(packet, 2);
        double decompressMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();

        int length = delta.Length;
        if (length > _planar.Length)
        {
            throw new InvalidDataException("План кадра больше ожидаемого.");
        }

        bool reset = isKeyframe || _previousMode != mode || _planarLength != length;
        if (reset)
        {
            // Ключевой кадр: копируем в существующий буфер, без выделения заново.
            Buffer.BlockCopy(delta, 0, _planar, 0, length);
        }
        else
        {
            fixed (byte* previous = _planar)
            fixed (byte* changes = delta)
            {
                int i = 0;
                for (; i + 8 <= length; i += 8)
                {
                    ulong value = *(ulong*)(previous + i) ^ *(ulong*)(changes + i);
                    *(ulong*)(previous + i) = value;
                }
                for (; i < length; i++)
                {
                    previous[i] ^= changes[i];
                }
            }
        }

        _planarLength = length;
        _previousMode = mode;

        int pixels = _width * _height;
        var (stepX, stepY) = mode.GetSteps();
        int chromaStride = (_width + stepX - 1) / stepX;
        int chromaOffset = pixels;

        fixed (byte* planar = _planar)
        fixed (byte* output = _output)
        {
            for (int y = 0; y < _height; y++)
            {
                int cy = y / stepY;
                byte* lumaRow = planar + y * _width;
                byte* chromaRow = planar + chromaOffset + cy * chromaStride * 2;
                byte* outRow = output + y * _width * 4;
                byte* chroma = chromaRow;

                for (int x = 0; x < _width; x++)
                {
                    if (x > 0 && (x & (stepX - 1)) == 0)
                    {
                        chroma += 2;
                    }

                    int luma = lumaRow[x];
                    int co = (chroma[0] - 128) << 1;
                    int cg = (chroma[1] - 128) << 1;

                    int temporary = luma - (cg >> 1);
                    int g = cg + temporary;
                    int b = temporary - (co >> 1);
                    int r = b + co;

                    byte* dst = outRow + x * 4;
                    dst[0] = b < 0 ? (byte)0 : b > 255 ? (byte)255 : (byte)b;
                    dst[1] = g < 0 ? (byte)0 : g > 255 ? (byte)255 : (byte)g;
                    dst[2] = r < 0 ? (byte)0 : r > 255 ? (byte)255 : (byte)r;
                    dst[3] = 255;
                }
            }
        }

        double reconstructMs = watch.Elapsed.TotalMilliseconds;
        totalWatch.Stop();

        return new DecodedFrame(
            _output,
            mode,
            isKeyframe,
            decompressMs,
            reconstructMs,
            totalWatch.Elapsed.TotalMilliseconds);
    }
}
