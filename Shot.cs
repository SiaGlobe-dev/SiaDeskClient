/* MIT License · Copyright (c) 2026 Elena Me, SiaGlobe, SiaPLC. Source: http://siaplc.ru · Part of SIA GLOBE Ecosystem. · MANIFEST-CODE-MIT */
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SiaDeskClient;

/// Снимок окна средствами Windows: PrintWindow рисует и клиентскую часть, и нашу панель.
/// Сохраняем в BMP — без сторонних библиотек и пакетов.
internal static class Shot
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr hDc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hDc, IntPtr hbmp, uint start, uint lines,
        byte[] bits, ref BITMAPINFOHEADER header, uint usage);

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr source, int srcX, int srcY, uint mode);

    /// Снимок с экрана: PrintWindow не рисует окна на Skia (получается один цвет),
    /// поэтому берём ту часть экрана, где стоит окно.
    public static bool CaptureScreen(IntPtr hWnd, string path)
    {
        ShowWindow(hWnd, 9);          // SW_RESTORE
        SetForegroundWindow(hWnd);

        System.Threading.Thread.Sleep(250);

        if (!GetWindowRect(hWnd, out var rect)) return false;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var previous = SelectObject(memoryDc, bitmap);

        try
        {
            const uint SRCCOPY = 0x00CC0020;

            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, rect.Left, rect.Top, SRCCOPY)) return false;

            var header = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var lines = GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref header, 0);
            if (lines == 0) return false;

            WriteBmp(path, pixels, width, height, stride);
            return true;
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static bool Capture(IntPtr hWnd, string path)
    {
        if (!GetWindowRect(hWnd, out var rect)) return false;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;

        var windowDc = GetWindowDC(hWnd);
        if (windowDc == IntPtr.Zero) return false;

        var memoryDc = CreateCompatibleDC(windowDc);
        var bitmap = CreateCompatibleBitmap(windowDc, width, height);
        var previous = SelectObject(memoryDc, bitmap);

        try
        {
            // 2 = PW_RENDERFULLCONTENT: рисует и то, что окно рисует само.
            PrintWindow(hWnd, memoryDc, 2);

            var header = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,   // сверху вниз
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var lines = GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref header, 0);
            if (lines == 0) return false;

            WriteBmp(path, pixels, width, height, stride);
            return true;
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(hWnd, windowDc);
        }
    }

    private static void WriteBmp(string path, byte[] pixels, int width, int height, int stride)
    {
        var fileSize = 14 + 40 + pixels.Length;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0x4D42);   // BM
        writer.Write(fileSize);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(14 + 40);          // смещение до пикселей

        writer.Write(40);               // размер заголовка
        writer.Write(width);
        writer.Write(-height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixels.Length);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        writer.Write(pixels);
    }
}
