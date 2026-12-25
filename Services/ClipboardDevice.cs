/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media.Imaging;

namespace SiaDeskClient.Services;

/// Содержимое буфера Windows на один момент: файлы, текст и картинка (PNG).
public readonly record struct ClipboardSnapshot(IReadOnlyList<string> Files, string Text, byte[]? Png);

/// Буфер обмена Windows за интерфейсом: сервис буфера не знает про WinAPI,
/// а тесты подставляют своё содержимое и не трогают настоящий буфер.
public interface IClipboardDevice
{
    ClipboardSnapshot Read();

    /// Положить в буфер. false — буфер занят другой программой.
    bool Write(IReadOnlyList<string> files, string text, byte[]? png);

    /// Стоит ли в буфере метка SiaDesk (значит, содержимое положила сама программа).
    bool HasMarker();

    /// Номер изменения буфера: по нему видно, что содержимое поменяли.
    long SequenceNumber();
}

/// Настоящий буфер Windows. Форматы те же, что были в клиенте: CF_HDROP, CF_UNICODETEXT,
/// PNG и CF_DIB, плюс метка SiaDeskFileMarker от петли «положили → отправили обратно».
public sealed class WindowsClipboardDevice : IClipboardDevice
{
    private const uint CF_HDROP = 15;
    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct DropFiles
    {
        public uint PFiles;
        public int PtX;
        public int PtY;
        public int Fnc;
        public int FWide;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder? file, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    public bool HasMarker()
    {
        try
        {
            var format = RegisterClipboardFormatW("SiaDeskFileMarker");
            return format != 0 && IsClipboardFormatAvailable(format);
        }
        catch
        {
            return false;
        }
    }

    public long SequenceNumber()
    {
        try { return GetClipboardSequenceNumber(); }
        catch { return 0; }
    }

    public ClipboardSnapshot Read()
    {
        var files = new List<string>();
        var text = "";
        byte[]? png = null;

        if (!OpenClipboard(IntPtr.Zero)) return new ClipboardSnapshot(files, text, null);

        try
        {
            if (IsClipboardFormatAvailable(CF_HDROP))
            {
                var drop = GetClipboardData(CF_HDROP);
                if (drop != IntPtr.Zero)
                {
                    var count = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
                    for (uint i = 0; i < count; i++)
                    {
                        var size = DragQueryFileW(drop, i, null, 0) + 1;
                        var builder = new StringBuilder((int)size);
                        if (DragQueryFileW(drop, i, builder, size) > 0) files.Add(builder.ToString());
                    }
                }
            }

            if (IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                var handle = GetClipboardData(CF_UNICODETEXT);
                if (handle != IntPtr.Zero)
                {
                    var pointer = GlobalLock(handle);
                    if (pointer != IntPtr.Zero)
                    {
                        text = Marshal.PtrToStringUni(pointer) ?? "";
                        GlobalUnlock(handle);
                    }
                }
            }

            // Картинка: сначала формат PNG (его кладут браузеры), иначе CF_DIB (Paint, Проводник).
            var pngFormat = RegisterClipboardFormatW("PNG");
            if (pngFormat != 0 && IsClipboardFormatAvailable(pngFormat))
            {
                var handle = GetClipboardData(pngFormat);
                if (handle != IntPtr.Zero) png = BytesOf(handle);
            }

            if (png is null && IsClipboardFormatAvailable(CF_DIB))
            {
                var handle = GetClipboardData(CF_DIB);
                if (handle != IntPtr.Zero) png = DibToPng(BytesOf(handle));
            }
        }
        finally
        {
            CloseClipboard();
        }

        return new ClipboardSnapshot(files, text, png);
    }

    public bool Write(IReadOnlyList<string> files, string text, byte[]? png)
    {
        if (!OpenClipboard(IntPtr.Zero)) return false;

        try
        {
            EmptyClipboard();

            if (files.Count > 0) SetFiles(files);
            if (!string.IsNullOrEmpty(text)) SetBytes(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"));

            // Картинку кладём двумя форматами: PNG (браузеры, Word) и обычный CF_DIB —
            // его понимают все программы, включая Paint, «Ножницы» и мессенджеры.
            var pngFormat = RegisterClipboardFormatW("PNG");
            if (png is { Length: > 0 } && pngFormat != 0) SetBytes(pngFormat, png);

            var dib = PngToDib(png);
            if (dib is not null) SetBytes(CF_DIB, dib);

            // Метка «это положила сама программа»: без неё слежение сочтёт вставку
            // копированием человека и отправит картинку обратно (петля).
            var marker = RegisterClipboardFormatW("SiaDeskFileMarker");
            if (marker != 0) SetBytes(marker, new byte[] { 1, 0, 0, 0 });

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// PNG → CF_DIB (32 бита, строки снизу вверх). Одного PNG для вставки мало:
    /// часть программ ищет в буфере именно CF_DIB.
    private static byte[]? PngToDib(byte[]? png)
    {
        if (png is not { Length: > 0 }) return null;

        try
        {
            using var input = new MemoryStream(png);
            using var bitmap = new Bitmap(input);

            var width = bitmap.PixelSize.Width;
            var height = bitmap.PixelSize.Height;
            if (width <= 0 || height <= 0) return null;

            var stride = width * 4;
            var size = stride * height;

            var pixels = Marshal.AllocHGlobal(size);

            try
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(0, 0, width, height), pixels, size, stride);

                var dib = new byte[40 + size];

                BitConverter.GetBytes(40).CopyTo(dib, 0);              // biSize
                BitConverter.GetBytes(width).CopyTo(dib, 4);           // biWidth
                BitConverter.GetBytes(height).CopyTo(dib, 8);          // biHeight (снизу вверх)
                BitConverter.GetBytes((short)1).CopyTo(dib, 12);       // biPlanes
                BitConverter.GetBytes((short)32).CopyTo(dib, 14);      // biBitCount
                BitConverter.GetBytes(size).CopyTo(dib, 20);           // biSizeImage

                for (var y = 0; y < height; y++)
                {
                    var source = pixels + (height - 1 - y) * stride;
                    Marshal.Copy(source, dib, 40 + y * stride, stride);
                }

                return dib;
            }
            finally
            {
                Marshal.FreeHGlobal(pixels);
            }
        }
        catch
        {
            return null;
        }
    }

    /// Байты из памяти буфера обмена (картинка целиком).
    private static byte[]? BytesOf(IntPtr handle)
    {
        try
        {
            var size = GlobalSize(handle);
            if (size == 0) return null;

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) return null;

            try
            {
                var data = new byte[(int)size];
                Marshal.Copy(pointer, data, 0, data.Length);
                return data;
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        catch
        {
            return null;
        }
    }

    /// CF_DIB → PNG: приклеиваем заголовок файла BMP и просим Avalonia перекодировать.
    private static byte[]? DibToPng(byte[]? dib)
    {
        if (dib is null || dib.Length < 40) return null;

        try
        {
            var headerSize = BitConverter.ToInt32(dib, 0);
            var bits = BitConverter.ToUInt16(dib, 14);
            var compression = BitConverter.ToInt32(dib, 16);
            var palette = bits <= 8 ? (1 << bits) * 4 : 0;
            // CF_DIB с BI_BITFIELDS хранит три маски после 40-байтного заголовка;
            // они часть пиксельного смещения. Иначе BMP читался со сдвигом,
            // декодер молча падал, и картинка не попадала в паспорт.
            var masks = headerSize == 40
                ? compression == 3 ? 12 : compression == 6 ? 16 : 0
                : 0;
            var offset = 14 + headerSize + masks + palette;
            if (offset > 14 + dib.Length) return null;

            var file = new byte[14 + dib.Length];
            file[0] = (byte)'B';
            file[1] = (byte)'M';
            BitConverter.GetBytes(file.Length).CopyTo(file, 2);
            BitConverter.GetBytes(offset).CopyTo(file, 10);
            Array.Copy(dib, 0, file, 14, dib.Length);

            using var input = new MemoryStream(file);
            using var bitmap = new Bitmap(input);
            using var output = new MemoryStream();
            bitmap.Save(output, new PngBitmapEncoderOptions());
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static void SetFiles(IReadOnlyList<string> files)
    {
        var bytes = new List<byte>();
        foreach (var file in files) bytes.AddRange(Encoding.Unicode.GetBytes(file + "\0"));
        bytes.AddRange(new byte[] { 0, 0 });

        var header = Marshal.SizeOf<DropFiles>();
        var size = header + bytes.Count;

        var memory = GlobalAlloc(0x0002, (UIntPtr)(uint)size);
        if (memory == IntPtr.Zero) return;

        var pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero) return;

        for (var i = 0; i < size; i++) Marshal.WriteByte(pointer, i, 0);

        Marshal.StructureToPtr(new DropFiles { PFiles = (uint)header, FWide = 1 }, pointer, false);
        Marshal.Copy(bytes.ToArray(), 0, pointer + header, bytes.Count);

        GlobalUnlock(memory);
        SetClipboardData(CF_HDROP, memory);
    }

    private static void SetBytes(uint format, byte[] data)
    {
        var memory = GlobalAlloc(0x0002, (UIntPtr)(uint)data.Length);
        if (memory == IntPtr.Zero) return;

        var pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero) return;

        Marshal.Copy(data, 0, pointer, data.Length);
        GlobalUnlock(memory);
        SetClipboardData(format, memory);
    }
}
