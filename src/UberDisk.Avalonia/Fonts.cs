using Avalonia.Platform;
using SkiaSharp;
using UberDisk.Render;

namespace UberDisk.Avalonia;

/// <summary>Gives the sunburst painter the bundled Inter, so the chart's text matches the UI on every OS.</summary>
internal static class Fonts
{
    public static void Load() =>
        SunburstPainter.SetTypefaces(Typeface("Inter-Regular.ttf"), Typeface("Inter-SemiBold.ttf"), Typeface("Inter-Bold.ttf"));

    private static SKTypeface Typeface(string file)
    {
        using var stream = AssetLoader.Open(new Uri("avares://UberDisk/Assets/Fonts/" + file));
        // Copied into memory: the typeface outlives the asset stream.
        using var data = SKData.Create(stream);
        return SKTypeface.FromData(data) ?? throw new InvalidOperationException("Can't read the font " + file);
    }
}
