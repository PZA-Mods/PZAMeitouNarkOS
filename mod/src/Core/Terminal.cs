// PZA's NarkOS: one terminal session, game-free: power, the boot, the shell, the demo typist and the sound cues. Author: PZA. Licence: GPLv3 or later.
// The game side calls Advance(dt) once a frame (or per world tick while a clip is filmed), then Draw / Tube for the CRT pass, and plays Cues.
namespace PZA.NarkOS.Core;

public enum Power { Off, Booting, On, ShuttingDown }

public sealed class Terminal
{
    public const double MaxStep = 0.1;          // a long frame never skips the storyboard (cap)
    public const double ShutdownSeconds = 0.45; // the picture collapses to a line and a dot
    public const double DemoCharsPerSecond = 14, DemoLinePause = 1.6;

    readonly Func<BootPlan> _plan;
    BootPlan _boot;
    readonly Queue<string> _demo = new();
    double _demoWait;
    string _demoTyping = "";
    int _demoTyped;
    double _demoClock;
    readonly List<string> _cues = [];

    public Shell Shell { get; }
    public Power Power { get; private set; } = Power.Off;
    /// <summary>Seconds since the power switch (booting), or since the shutdown started.</summary>
    public double Clock { get; private set; }
    public double Blink { get; private set; }

    public Terminal(Shell shell, Func<BootPlan> plan)
    {
        Shell = shell;
        _plan = plan;
        _boot = plan();
    }

    public BootPlan Boot => _boot;

    /// <summary>Sound cues since the last call ("power", "hum", "key", "enter", "beep", "off"): the game side plays them.</summary>
    public IReadOnlyList<string> TakeCues()
    {
        if (_cues.Count == 0) return [];
        var c = _cues.ToArray();
        _cues.Clear();
        return c;
    }

    /// <summary>A sound cue from outside (the keyboard window's keys).</summary>
    public void Cue(string cue)
    {
        if (_cues.Count < 64) _cues.Add(cue);
    }

    public void PowerOn()
    {
        _boot = _plan();
        Power = Power.Booting;
        Clock = 0;
        _cues.Add("power");
    }

    public void PowerOff()
    {
        Shell.CloseSession();   // a game never outlives the switch
        if (Power == Power.Off) return;
        Shell.StopWatch();
        Shell.CloseMenu();
        Power = Power.ShuttingDown;
        Clock = 0;
        _demo.Clear();
        _demoTyping = "";
        _cues.Add("off");
    }

    /// <summary>Skip to the shell (a key during the POST, as on a real machine).</summary>
    public void SkipBoot()
    {
        if (Power != Power.Booting) return;
        Clock = Math.Max(Clock, _boot.ShellAt);
    }

    /// <summary>Queue lines for the demo typist: typed out at DemoCharsPerSecond once the shell is up (the headless clip, the debug demo).</summary>
    public void Demo(params string[] lines)
    {
        _demo.Clear();
        foreach (var l in lines.Take(16)) _demo.Enqueue(l ?? "");
        _demoWait = 0.8;
    }

    public bool DemoBusy => _demo.Count > 0 || _demoTyping.Length > 0;

    public void Advance(double dt)
    {
        if (!double.IsFinite(dt) || dt < 0) dt = 0;
        dt = Math.Min(dt, MaxStep);
        Blink += dt;
        if (Blink > 1e6) Blink = 0;
        switch (Power)
        {
            case Power.Booting:
            {
                double before = Clock;
                Clock += dt;
                if (before < BootPlan.OpenAt && Clock >= BootPlan.OpenAt) _cues.Add("hum");
                if (before < _boot.LogoAt && Clock >= _boot.LogoAt && _boot.LogoAt > BootPlan.PostAt) _cues.Add("beep");
                if (Clock >= _boot.ShellAt)
                {
                    Power = Power.On;
                    Shell.Welcome();
                }
                break;
            }
            case Power.ShuttingDown:
                Clock += dt;
                if (Clock >= ShutdownSeconds) { Power = Power.Off; Clock = 0; }
                break;
            case Power.On:
                Shell.TickWatch(dt);
                Shell.TickSession(dt);
                RunDemo(dt);
                if (Shell.Request is { } req)
                {
                    Shell.Request = null;
                    if (req == "reboot") PowerOn();
                    else PowerOff();
                }
                break;
        }
    }

    void RunDemo(double dt)
    {
        if (_demoTyping.Length == 0)
        {
            if (_demo.Count == 0) return;
            _demoWait -= dt;
            if (_demoWait > 0) return;
            _demoTyping = _demo.Dequeue();
            _demoTyped = 0;
            _demoClock = 0;
            if (_demoTyping.Length == 0) { Shell.Enter(); _cues.Add("enter"); _demoWait = DemoLinePause; }
            return;
        }
        _demoClock += dt;
        int want = Math.Min(_demoTyping.Length, (int)(_demoClock * DemoCharsPerSecond));
        while (_demoTyped < want)
        {
            Shell.Type(_demoTyping[_demoTyped++]);
            _cues.Add("key");
        }
        if (_demoTyped >= _demoTyping.Length && _demoClock * DemoCharsPerSecond >= _demoTyping.Length + 4)
        {
            Shell.Enter();
            _cues.Add("enter");
            _demoTyping = "";
            _demoWait = DemoLinePause;
        }
    }

    /// <summary>The tube's state now.</summary>
    public Tube Tube()
    {
        switch (Power)
        {
            case Power.Off:
                return new Tube(BootPhase.Off, 0, 0, 0, 0, 0, false);
            case Power.Booting:
                return _boot.TubeAt(Clock);
            case Power.ShuttingDown:
            {
                // the reverse of the power-on: the picture squeezes to a line (0..60%), the line shrinks to a dot (60..100%)
                double f = Math.Clamp(Clock / ShutdownSeconds, 0, 1);
                float open = (float)Math.Max(0, 1 - f / 0.6);
                float width = f < 0.6 ? 1f : (float)Math.Max(0, 1 - (f - 0.6) / 0.4);
                return new Tube(open > 0 ? BootPhase.Open : BootPhase.Line, width, open, (float)(f < 0.6 ? f * 0.6 : 0.36), 0, open, false);
            }
            default:
                return new Tube(BootPhase.Shell, 1, 1, 0, 0, 1, true);
        }
    }

    public void Draw(Screen s)
    {
        bool cursor = (Blink % 1.0) < 0.55;
        switch (Power)
        {
            case Power.Booting:
                _boot.Draw(s, Clock);
                break;
            case Power.On:
            case Power.ShuttingDown:
                Shell.Draw(s, cursor && Power == Power.On);
                break;
            default:
                s.Clear();
                break;
        }
    }
}
