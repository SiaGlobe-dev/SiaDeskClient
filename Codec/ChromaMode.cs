/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaDeskClient.Codec;

public enum ChromaMode : byte
{
    Mode444 = 0,
    Mode422 = 1,
    Mode420 = 2,
    Mode410 = 3
}

public static class ChromaModeExtensions
{
    public static (int StepX, int StepY) GetSteps(this ChromaMode mode) => mode switch
    {
        ChromaMode.Mode444 => (1, 1),
        ChromaMode.Mode422 => (2, 1),
        ChromaMode.Mode420 => (2, 2),
        ChromaMode.Mode410 => (4, 2),
        _ => (1, 1)
    };

    public static string GetLabel(this ChromaMode mode) => mode switch
    {
        ChromaMode.Mode444 => "4:4:4",
        ChromaMode.Mode422 => "4:2:2",
        ChromaMode.Mode420 => "4:2:0",
        ChromaMode.Mode410 => "4:1:0",
        _ => "?"
    };
}
