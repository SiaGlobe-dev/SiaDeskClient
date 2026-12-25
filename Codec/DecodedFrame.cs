/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Codec;

public sealed class DecodedFrame
{
    public DecodedFrame(
        byte[] bgra,
        ChromaMode mode,
        bool keyframe,
        double decompressMs,
        double reconstructMs,
        double totalMs,
        int regionX = 0,
        int regionY = 0,
        int regionWidth = 0,
        int regionHeight = 0)
    {
        Bgra = bgra;
        Mode = mode;
        Keyframe = keyframe;
        DecompressMs = decompressMs;
        ReconstructMs = reconstructMs;
        TotalMs = totalMs;
        RegionX = regionX;
        RegionY = regionY;
        RegionWidth = regionWidth;
        RegionHeight = regionHeight;
    }

    public byte[] Bgra { get; }

    public ChromaMode Mode { get; }

    public bool Keyframe { get; }

    public double DecompressMs { get; }

    public double ReconstructMs { get; }

    public double TotalMs { get; }

    public int RegionX { get; }

    public int RegionY { get; }

    public int RegionWidth { get; }

    public int RegionHeight { get; }

    public bool IsRegion => RegionWidth > 0 && RegionHeight > 0;
}
