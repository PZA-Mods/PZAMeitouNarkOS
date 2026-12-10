// PZA's NarkOS: interactive 3D OBJ mesh turntable viewer ('view <name>'), game-free. Author: PZA. Licence: GPLv3 or later.
// Displays any PsxMesh loaded from mod/models/*.obj on the PSX CRT with Color CRT / Monochrome, affine texture, wireframe, and zoom controls.
using System.Numerics;

namespace PZA.NarkOS.Core;

public sealed class MeshViewer : IRealtimeSession
{
    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(320, 230) : null;
    readonly PsxRaster _raster = new() { FogStart = 4.5f, FogEnd = 14f };
    readonly PsxTexture _texPlate = PsxTexture.MakePlate();
    readonly PsxMesh _mesh;

    float _yaw;
    float _dist = 2.75f;
    bool _autoSpin = true;
    bool _done;
    string _banner = "";
    double _bannerTimer;

    public MeshViewer(PsxMesh mesh)
    {
        _mesh = mesh.Normalized();
        Render();
    }

    public string Prompt => "view> ";
    public bool Done => _done;
    public FrameBuffer? Frame => _done ? null : _fb;
    public RgbaBuffer? RgbaFrame => _done ? null : _rgba;

    public string HudLine
    {
        get
        {
            if (_bannerTimer > 0 && _banner.Length > 0) return _banner;
            return $" {_mesh.Name} ({_mesh.TriangleCount}tri) | JL spin WS zoom C col T tex F wire Q quit";
        }
    }

    public IEnumerable<Line> Start() =>
        [new Line($"VIEWING {_mesh.Name} ({_mesh.TriangleCount} triangles)", Ink.Bright)];

    public IEnumerable<Line> Input(string line)
    {
        foreach (char c in line ?? "")
            if (OnKey(c)) { _done = true; break; }
        return [];
    }

    public bool OnKey(char key)
    {
        switch (char.ToLowerInvariant(key))
        {
            case 'q': _done = true; return true;
            case 'j' or ',': _autoSpin = false; _yaw -= 0.22f; Render(); break;
            case 'l' or '.': _autoSpin = false; _yaw += 0.22f; Render(); break;
            case 'a': _autoSpin = !_autoSpin; Flash(_autoSpin ? " AUTO-SPIN: ON" : " AUTO-SPIN: OFF"); break;
            case 'w': _dist = Math.Clamp(_dist - 0.25f, 1.35f, 6.5f); Render(); break;
            case 's': _dist = Math.Clamp(_dist + 0.25f, 1.35f, 6.5f); Render(); break;
            case 'c': _fb.ColorMode = !_fb.ColorMode; if (_rgba is not null) _rgba.ColorMode = _fb.ColorMode; Flash(_fb.ColorMode ? " CRT: COLOR RGB" : " CRT: MONOCHROME"); Render(); break;
            case 't': _raster.TexturesEnabled = !_raster.TexturesEnabled; Flash(_raster.TexturesEnabled ? " AFFINE TEX: ON" : " AFFINE TEX: OFF"); Render(); break;
            case 'f': _raster.Wireframe = !_raster.Wireframe; Flash(_raster.Wireframe ? " WIREFRAME: ON" : " WIREFRAME: OFF"); Render(); break;
            case 'v': _raster.VertexSnap = !_raster.VertexSnap; Flash(_raster.VertexSnap ? " VERTEX SNAP: ON" : " VERTEX SNAP: OFF"); Render(); break;
        }
        return false;
    }

    void Flash(string text) { _banner = text; _bannerTimer = 1.4; }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (_done || !dragging) return;
        _autoSpin = false;
        _yaw += dx * 3.5f;
        Render();
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done) return;
        _autoSpin = !_autoSpin;
        Flash(_autoSpin ? " AUTO-SPIN: ON" : " AUTO-SPIN: OFF (DRAG TO SPIN)");
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        float fdt = (float)Math.Min(dt, 0.05);
        if (_bannerTimer > 0) _bannerTimer = Math.Max(0, _bannerTimer - fdt);
        if (_autoSpin)
        {
            _yaw += fdt * 0.85f;
            Render();
        }
    }

    public void Render()
    {
        _raster.Begin(_fb, new Vector3(0, 0.35f, -_dist), yaw: 0f, pitch: -0.12f, fovY: 1.0f, skyShade: 0, rgba: _rgba);
        // Subtle pedestal disc beneath the model
        _raster.Box(_fb, new Vector3(0, -1.08f, 0), new Vector3(0.95f, 0.08f, 0.95f), albedo: 0.55f, ramp: MatRamp.Stone);
        _mesh.Draw(_raster, _fb, Vector3.Zero, _yaw, scale: 1f, albedo: 0.95f, ramp: MatRamp.Steel, tex: _texPlate, doubleSided: true);
        if (_rgba is not null) _rgba.Commit();
        else _fb.Commit();
    }

    public void Close() => _done = true;
}
