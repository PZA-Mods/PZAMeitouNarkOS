// PZA's NarkOS: the drone's view inside the curved CRT ('drone feed'). Author: PZA. Licence: GPLv3 or later.
// The same way as 'cam' (CctvSession): the game camera is put where the drone is and CrtShader shows the picture inside the tube; no second
// camera exists to draw into a texture. The gimbal is not turned from here (that is the Foundry's full-screen feed): the view follows the
// drone and the spot it looks at. Q, power-off or a world change gives the camera back.
using System.Numerics;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public sealed class DroneSession : IRealtimeSession
{
    static readonly string[] s_modes = ["laser", "lock"];   // steering needs the mouse gimbal: the full-screen feed
    static readonly (int Grade, string Tag)[] s_flirModes = [(3, "WHOT"), (4, "BHOT"), (1, "EO")];

    readonly IDrone _drone;
    readonly bool _hadSaved;
    readonly Vector2 _savedPivot;
    readonly float _savedYaw, _savedPitch, _savedDist;
    readonly object? _savedFollow;
    int _mode;
    int _flir; // 0 = WHOT (White-Hot FLIR), 1 = BHOT (Black-Hot FLIR), 2 = EO (Optical B&W)
    float _zoom = 1f, _static = 1f;
    string _readout = "", _note = "";
    bool _signal, _done;

    public DroneSession(IDrone drone)
    {
        _drone = drone;
        drone.Feed(false);   // the full-screen feed would fight for the camera
        _savedFollow = HostAccess.SuspendFollow();
        _hadSaved = HostAccess.ReadCamera(out _savedPivot, out _savedYaw, out _savedPitch, out _savedDist);
        Apply();
    }

    public string Prompt => "drone> ";
    public bool Done => _done;
    public FrameBuffer? Frame => null;
    public bool IsCctv => !_done;
    public int CctvGrade => s_flirModes[_flir].Grade;
    public float CctvStatic => _signal ? _static : 0.92f;
    public string TopBar => _signal ? $" {_readout}  [{s_flirModes[_flir].Tag}] {_zoom:0.0}x" : " DRONE // NO SIGNAL";
    public string HudLine => _note.Length > 0 ? " " + _note : " [T] flir [F] fire [M] mode [Z/X] zoom [R] recall [Q]";

    public IEnumerable<Line> Start() => [new Line("DRONE FEED ACTIVE", Ink.Bright)];

    public IEnumerable<Line> Input(string line)
    {
        foreach (char c in line ?? "")
            if (OnKey(c)) break;
        return [];
    }

    public bool OnKey(char key)
    {
        switch (char.ToLowerInvariant(key))
        {
            case 'q': Close(); return true;
            case 't': _flir = (_flir + 1) % s_flirModes.Length; _note = $"FLIR: {s_flirModes[_flir].Tag}"; break;
            case 'f': _note = _drone.Fire(s_modes[_mode]); break;
            case 'm': _mode = (_mode + 1) % s_modes.Length; _note = _drone.Mode(s_modes[_mode]); break;
            case 'r': _note = _drone.Recall(); break;
            case 'z' or '+' or '=': _zoom = Math.Min(4f, _zoom + 0.5f); break;
            case 'x' or '-': _zoom = Math.Max(1f, _zoom - 0.5f); break;
        }
        return false;
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        if (_static > 0f) _static = MathF.Max(0f, _static - (float)Math.Min(dt, 0.1) * 2f);
        Apply();
    }

    void Apply()
    {
        _signal = _drone.Pose(out var eye, out var mark, out string readout) && DroneCamera.From(eye, mark, _zoom) is not null;
        if (!_signal) return;
        var c = DroneCamera.From(eye, mark, _zoom)!.Value;
        int line = readout.IndexOf('\n');
        _readout = line < 0 ? readout : readout[..line];
        HostAccess.ActiveCctvPose = new HostAccess.CctvPose(c.Pivot, c.Yaw, c.Pitch, c.Distance, c.TargetY);
        HostAccess.PlaceCamera(c.Pivot, c.Yaw, c.Pitch, c.Distance);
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
