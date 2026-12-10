// PZA's NarkOS: the mod's pictures\*.npic files for 'show' (Core/Picture.cs has the format). Author: PZA. Licence: GPLv3 or later.
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class PictureFiles
{
    public const int MaxPictures = 96;

    /// <summary>Every good picture in folder\pictures, by file name without .npic (lower case); a bad one is logged and left out.</summary>
    public static Dictionary<string, Picture> Load(string folder, Action<string> log)
    {
        var all = new Dictionary<string, Picture>(StringComparer.Ordinal);
        string dir = Path.Combine(folder, "pictures");
        if (!Directory.Exists(dir)) return all;
        foreach (var file in Directory.EnumerateFiles(dir, "*.npic").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (all.Count >= MaxPictures) { log($"pictures: more than {MaxPictures}, the rest are not loaded"); break; }
            string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (name.Length is 0 or > Picture.MaxName || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) { log($"pictures: {name}: not a usable name"); continue; }
            try
            {
                if (new FileInfo(file).Length > Picture.MaxFileBytes) { log($"pictures: {name}: too big"); continue; }
                if (Picture.Parse(name, File.ReadAllBytes(file)) is { } p) all[name] = p;
                else log($"pictures: {name}: not a NarkOS picture (refused)");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"pictures: {name}: {e.GetType().Name}"); }
        }
        return all;
    }
}
