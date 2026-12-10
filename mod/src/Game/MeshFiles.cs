// PZA's NarkOS: loads Wavefront .obj models from mod/models/ into PsxMesh instances for 'view' and 3D programs. Author: PZA. Licence: GPLv3 or later.
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class MeshFiles
{
    public const int MaxModels = 64;

    public static Dictionary<string, PsxMesh> Load(string folder, Action<string> log)
    {
        var map = new Dictionary<string, PsxMesh>(StringComparer.OrdinalIgnoreCase);
        string dir = Path.Combine(folder, "models");
        if (!Directory.Exists(dir)) return map;
        int n = 0;
        foreach (var file in Directory.GetFiles(dir, "*.obj").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (++n > MaxModels) { log($"models: more than {MaxModels}, the rest are not loaded"); break; }
            string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (name.Length == 0 || name.Length > PsxMesh.MaxName) continue;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > PsxMesh.MaxFileBytes) { log($"models: {name}.obj is larger than {PsxMesh.MaxFileBytes} bytes (skipped)"); continue; }
                string text = File.ReadAllText(file);
                if (PsxMesh.ParseObj(name, text) is { } mesh) map[name] = mesh;
                else log($"models: {name}.obj had no valid triangles (skipped)");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log($"models: {name}.obj failed to load ({e.GetType().Name})");
            }
        }
        return map;
    }
}
