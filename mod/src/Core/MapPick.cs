// PZA's NarkOS: coordinates off the CRT map (the user, 2026-12-13: Shift+click a spot to get its coordinates, as PZA's Map Coordinates does
// on Meitou's map). Game-free. Author: PZA. Licence: GPLv3 or later.
using System.Globalization;
using System.Numerics;

namespace PZA.NarkOS.Core;

/// <summary>A program whose picture has places: the pointer's place in the framebuffer is u, v (0..1 across and down it; outside: none).</summary>
public interface IMapPick
{
    void Hover(float u, float v);
    /// <summary>A Shift+click: take the spot under it.</summary>
    void ShiftClick(float u, float v);
}

public static class MapPick
{
    /// <summary>"X, Z" in whole world units, as Map Coordinates copies it and 'strike target' reads it.</summary>
    public static string Format(Vector2 world) => string.Create(CultureInfo.InvariantCulture, $"{Whole(world.X)}, {Whole(world.Y)}");

    static int Whole(float v) => (int)MathF.Round(float.IsFinite(v) ? v : 0f, MidpointRounding.AwayFromZero);
}
