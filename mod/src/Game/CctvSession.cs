// PZA's NarkOS: live CCTV security camera feed ('cam') inside the curved CRT glass. Author: PZA. Licence: GPLv3 or later.
// Idea by Magnaderra & aaallleeeccc (2026-12-07): cycles Kenshi's camera across elevated security-cam angles around the active terminal
// or compound (plus any other built terminals on the network), rendered live at 60 FPS inside CrtShader with CCTV grading, scanlines,
// and channel-switch static bursts. Restores the player's exact camera pose on Q, power-off, or world change.
using System.Numerics;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public sealed class CctvSession : IRealtimeSession
{
    sealed record CamPreset(string Label, Vector2 PivotXz, float BaseYaw, float Pitch, float Distance, float? TargetY = null, bool Offline = false);

    readonly List<CamPreset> _cams = [];
    readonly bool _hadSaved;
    readonly Vector2 _savedPivot;
    readonly float _savedYaw, _savedPitch, _savedDist;
    readonly object? _savedFollow;

    int _index;
    int _grade;           // 0 night-vision green, 1 B&W CCTV, 2 washed color CCTV
    float _staticBurst = 1f;
    float _panOffset;     // clamped to ±0.85 rad (~±49 deg) so wall cams never spin 360° into the wall
    float _tiltOffset;    // clamped to -0.25 .. +0.55 rad
    float _zoom = 1f;     // 1.0x .. 3.0x optical zoom IN only (never pulls behind the mounted camera!)
    double _clock;
    double _cycleTimer;
    bool _autoCycle = true;
    bool _done;

    public CctvSession(Vector2? anchorXz = null, IReadOnlyList<TerminalView>? terminals = null)
    {
        _savedFollow = HostAccess.SuspendFollow();
        _hadSaved = HostAccess.ReadCamera(out _savedPivot, out _savedYaw, out _savedPitch, out _savedDist);
        var center = anchorXz ?? (_hadSaved ? _savedPivot : Vector2.Zero);

        // 0. Player-built NarkOS Security Cameras snapped to gate, wall & building light mounts come first (unlimited count)
        int num = 1;
        bool hasBuiltCams = false;
        foreach (var cam in TerminalSystem.Cameras
            .OrderBy(c => Vector2.DistanceSquared(new Vector2(c.Position.X, c.Position.Z), center)))
        {
            hasBuiltCams = true;
            // Camera meshes face -X away from the +X wall plate (matching vanilla wall_light1 / n-light mount node)
            var fwd3 = Vector3.Transform(-Vector3.UnitX, cam.Rotation);
            var fwd = new Vector2(fwd3.X, fwd3.Z);
            if (fwd.LengthSquared() < 1e-4f) fwd = -Vector2.UnitX;
            else fwd = Vector2.Normalize(fwd);
            // Place the eye just in front of the mounted camera housing, looking outward & slightly down at the approach
            const float dist = 62f, pitch = 0.34f;
            float horiz = dist * MathF.Cos(pitch);
            var pivot = new Vector2(cam.Position.X + fwd.X * (horiz + 8f), cam.Position.Z + fwd.Y * (horiz + 8f));
            float targetY = cam.Position.Y - dist * MathF.Sin(pitch);
            float yaw = MathF.Atan2(-fwd.X, -fwd.Y);
            string tag = cam.Name.Length > 16 ? cam.Name[..16].ToUpperInvariant() : cam.Name.ToUpperInvariant();
            _cams.Add(new($"CAM-{num:00} // {tag}", pivot, yaw, pitch, dist, targetY, cam.Offline));
            num++;
        }

        // 1. If no physical Security Cameras are built yet, fall back to actual outpost defensive gates + perimeter overwatch
        var used = new List<Vector2>();
        if (!hasBuiltCams)
        {
            foreach (var g in BaseControl.Gates.Where(g => g.IsGate)
                .OrderBy(g => Vector2.DistanceSquared(new Vector2(g.Position.X, g.Position.Z), center)))
            {
                if (num > 6) break;
                var gp = new Vector2(g.Position.X, g.Position.Z);
                if (used.Any(u => Vector2.DistanceSquared(u, gp) < 625f)) continue;
                used.Add(gp);
                var fwd = Vector3.Transform(Vector3.UnitZ, g.Rotation);
                float yaw = MathF.Atan2(fwd.X, fwd.Z) + 0.35f;
                string tag = g.Label.Length > 18 ? g.Label[..18].ToUpperInvariant() : g.Label.ToUpperInvariant();
                _cams.Add(new($"CAM-{num:00} // {tag}", gp, yaw, 0.56f, 210f));
                num++;
            }

            var fallbacks = new (string Name, Vector2 Off, float Yaw, float Pitch, float Dist)[]
            {
                ("PERIMETER NORTH", new(0f, -240f), 3.14f, 0.56f, 290f),
                ("EAST APPROACH",   new(260f, 40f), 4.71f, 0.50f, 320f),
                ("SOUTH COURTYARD", new(-60f, 220f), 0.15f, 0.62f, 270f),
                ("WEST OVERWATCH",  new(-280f, -40f), 1.57f, 0.70f, 360f),
            };
            for (int i = 0; i < fallbacks.Length && num <= 4; i++)
            {
                var f = fallbacks[i];
                _cams.Add(new($"CAM-{num:00} // {f.Name}", center + f.Off, f.Yaw, f.Pitch, f.Dist));
                num++;
            }
        }

        // 3. Only append remote-terminal fallback feeds when no physical cameras are built (offline tests)
        if (!hasBuiltCams && terminals is not null)
        {
            foreach (var t in terminals)
            {
                if (num > 9) break;
                var px = new Vector2(t.Position.X, t.Position.Z);
                if (Vector2.DistanceSquared(px, center) < 2500f) continue;
                _cams.Add(new($"CAM-{num:00} // {t.Name.ToUpperInvariant()}", px, 0.9f * num, 0.58f, 280f));
                num++;
            }
        }

        ApplyCamera();
    }

    public string Prompt => "cam> ";
    public bool Done => _done;
    public FrameBuffer? Frame => null;
    public bool IsCctv => !_done;
    public int CctvGrade => _grade;
    public float CctvStatic => (_cams.Count > 0 && _cams[_index].Offline) ? 0.92f : _staticBurst;
    public float Zoom => _zoom;
    public float TiltOffset => _tiltOffset;

    public string TopBar
    {
        get
        {
            bool offline = _cams.Count > 0 && _cams[_index].Offline;
            string status = offline ? "NO SIG" : (((int)(_clock * 2) & 1) == 0 ? "REC *" : "REC  ");
            string g = _grade switch { 0 => "NVG", 1 => "B&W", _ => "COL" };
            string label = _cams.Count > 0 ? _cams[_index].Label : "NO SIGNAL";
            string cnt = _cams.Count > 0 ? $"({_index + 1}/{_cams.Count})" : "";
            return $" {label,-24} {cnt,-6} {_zoom,3:0.0}x [{g}] {status}";
        }
    }

    public string HudLine => $" [WASD] aim [Z/X] zoom [N/P] cam [T] auto:{(_autoCycle ? "ON" : "OFF")} [C] [Q]";

    public IEnumerable<Line> Start() => [new Line($"CCTV FEED ACTIVE ({_cams.Count} channels)", Ink.Bright)];

    public IEnumerable<Line> Input(string line)
    {
        foreach (char c in line ?? "")
            if (OnKey(c)) { _done = true; break; }
        return [];
    }

    public bool OnKey(char key)
    {
        char k = char.ToLowerInvariant(key);
        if (k == 'q') { Close(); return true; }
        if (k is >= '1' and <= '9')
        {
            int idx = k - '1';
            if (idx < _cams.Count) SwitchTo(idx);
        }
        else if (k is 'n' or ' ') SwitchTo((_index + 1) % _cams.Count);
        else if (k == 'p') SwitchTo((_index + _cams.Count - 1) % _cams.Count);
        else if (k == 't') _autoCycle = !_autoCycle;
        else if (k == 'c') { _grade = (_grade + 1) % 3; _staticBurst = MathF.Max(_staticBurst, 0.35f); }
        else if (k is 'a' or ',') { _panOffset = Math.Clamp(_panOffset + 0.14f, -0.85f, 0.85f); _cycleTimer = 0; }
        else if (k is 'd' or '.') { _panOffset = Math.Clamp(_panOffset - 0.14f, -0.85f, 0.85f); _cycleTimer = 0; }
        else if (k == 'w') { _tiltOffset = Math.Clamp(_tiltOffset - 0.08f, -0.25f, 0.55f); _cycleTimer = 0; }
        else if (k == 's') { _tiltOffset = Math.Clamp(_tiltOffset + 0.08f, -0.25f, 0.55f); _cycleTimer = 0; }
        else if (k is 'z' or '+' or '=') { _zoom = Math.Clamp(_zoom + 0.25f, 1.0f, 3.0f); _cycleTimer = 0; }
        else if (k is 'x' or '-') { _zoom = Math.Clamp(_zoom - 0.25f, 1.0f, 3.0f); _cycleTimer = 0; }
        else if (k == 'r') { _panOffset = 0f; _tiltOffset = 0f; _zoom = 1f; _cycleTimer = 0; }
        return false;
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done || _cams.Count == 0) return;
        SwitchTo((_index + 1) % _cams.Count);
    }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (_done || !dragging) return;
        _panOffset = Math.Clamp(_panOffset - dx * 2.0f, -0.85f, 0.85f);
        _tiltOffset = Math.Clamp(_tiltOffset + dy * 1.2f, -0.25f, 0.55f);
        _cycleTimer = 0;
    }

    void SwitchTo(int idx)
    {
        _index = idx;
        _cycleTimer = 0;
        _panOffset = 0f;
        _tiltOffset = 0f;
        _zoom = 1f;
        _staticBurst = 1f;
        ApplyCamera();
    }

    void ApplyCamera()
    {
        if (_cams.Count == 0) return;
        var c = _cams[_index];
        float sweep = MathF.Sin((float)_clock * 0.45f) * 0.22f;
        float yaw = c.BaseYaw + sweep + _panOffset;
        float pitch = Math.Clamp(c.Pitch + _tiltOffset, 0.08f, 1.35f);
        float dist = Math.Clamp(c.Distance / _zoom, 20f, 650f);
        HostAccess.ActiveCctvPose = new HostAccess.CctvPose(c.PivotXz, yaw, pitch, dist, c.TargetY);
        HostAccess.PlaceCamera(c.PivotXz, yaw, pitch, dist);
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        dt = Math.Min(dt, 0.1);
        _clock += dt;
        if (_staticBurst > 0f) _staticBurst = MathF.Max(0f, _staticBurst - (float)dt * 3.4f);
        if (_autoCycle && _cams.Count > 1)
        {
            _cycleTimer += dt;
            if (_cycleTimer >= 6.5) SwitchTo((_index + 1) % _cams.Count);
        }
        ApplyCamera();
    }

    public void Close()
    {
        if (_done) return;
        _done = true;
        HostAccess.ActiveCctvPose = null;
        if (_hadSaved) HostAccess.PlaceCamera(_savedPivot, _savedYaw, _savedPitch, _savedDist);
        HostAccess.RestoreFollow(_savedFollow);
    }
}
