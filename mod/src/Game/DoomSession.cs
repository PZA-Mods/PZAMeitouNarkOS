// PZA's NarkOS: Managed Doom host session ('doom [wad]'), running real Doom inside the NarkOS CRT. Author: PZA. Licence: GPLv3 or later.
// Powered by ManagedDoom.Core (sinshu/managed-doom, GPL-2.0-or-later; Copyright Id Software, Inc. & Nobuaki Tanaka) with zero Silk/OpenAL deps.
// Loads any .wad placed in mods\PZANarkOS\wads\ (e.g. freedoom1.wad, doom1.wad, doom.wad, doom2.wad). Renders 320x200 RGBA (ready for
// Meitou's PostTexture PR #2120) and quantizes to NarkOS's 160x115 16-color / 16-shade FrameBuffer on stock Meitou.
using ManagedDoom;
using ManagedDoom.UserInput;
using ManagedDoom.Video;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public sealed class DoomSession : IRealtimeSession, IDisposable
{
    const double TicStep = 1.0 / 35.0;
    const int DoomW = 320, DoomH = 200;

    static readonly string[] s_preferredWads = ["doom1.wad", "freedoom1.wad", "doom.wad", "doom2.wad", "freedoom2.wad"];

    // Nearest-colour lookup targets matching CrtShader's PAL16 (0..15)
    static readonly (int R, int G, int B)[] s_pal16 =
    [
        (5, 5, 8),
        (61, 33, 20), (117, 69, 38), (178, 122, 69), (224, 189, 128),
        (36, 43, 51), (74, 89, 102), (128, 145, 161), (194, 209, 219),
        (20, 115, 133), (51, 217, 235), (191, 255, 255),
        (115, 20, 20), (235, 46, 36), (255, 158, 56),
        (255, 255, 245),
    ];

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer _rgba = new(DoomW, DoomH);
    readonly GameContent _content;
    readonly NarkDoomVideo _video;
    readonly NarkDoomInput _input;
    readonly Doom _doom;
    readonly string _wadName;
    double _accum;
    bool _done;
    string _banner = "";
    double _bannerTimer;

    /// <summary>Find a .wad file in modFolder\wads\, or null if none exist.</summary>
    public static string? FindWad(string modFolder, string? requested = null)
    {
        string dir = Path.Combine(modFolder, "wads");
        if (!Directory.Exists(dir)) return null;
        if (!string.IsNullOrWhiteSpace(requested))
        {
            string clean = Path.GetFileName(requested);
            if (!clean.EndsWith(".wad", StringComparison.OrdinalIgnoreCase)) clean += ".wad";
            string exact = Path.Combine(dir, clean);
            if (File.Exists(exact)) return exact;
            return null;
        }
        foreach (var pref in s_preferredWads)
        {
            string p = Path.Combine(dir, pref);
            if (File.Exists(p)) return p;
        }
        return Directory.GetFiles(dir, "*.wad").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    public DoomSession(string wadPath)
    {
        _wadName = Path.GetFileName(wadPath);
        var args = new CommandLineArgs(["-iwad", wadPath]);
        var config = new Config
        {
            video_highresolution = false,
            video_gamescreensize = 7,
            video_gammacorrection = 2,
        };
        _content = new GameContent(args);
        _video = new NarkDoomVideo(config, _content, _fb, _rgba);
        _input = new NarkDoomInput();
        _doom = new Doom(args, config, _content, _video, null, null, _input);
        _doom.NewGame(GameSkill.Medium, 1, 1);
        _doom.Update();
        _video.Render(_doom, Fixed.Zero);
    }

    public string Prompt => "doom> ";
    public bool Done => _done;
    public FrameBuffer? Frame => _done ? null : _fb;
    public RgbaBuffer? RgbaFrame => _done ? null : _rgba;

    public string HudLine => _bannerTimer > 0 && _banner.Length > 0
        ? _banner
        : $" DOOM ({_wadName}) | WASD JL | F fire E use C {(_fb.ColorMode ? "mono" : "col")} Q quit";

    public IEnumerable<Line> Start() => [new Line($"MANAGED DOOM // {_wadName}", Ink.Bright)];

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
            case 'w': _input.FwdTics = 7; break;
            case 's': _input.FwdTics = -7; break;
            case 'a': _input.StrafeTics = -6; break;
            case 'd': _input.StrafeTics = 6; break;
            case 'j' or ',': _input.TurnTics = 3; break;
            case 'l' or '.': _input.TurnTics = -3; break;
            case 'f' or ' ': _input.FireTics = 4; break;
            case 'e': _input.UseTics = 3; break;
            case '1': _input.Weapon = 1; break;
            case '2': _input.Weapon = 2; break;
            case '3': _input.Weapon = 3; break;
            case '4': _input.Weapon = 4; break;
            case '5': _input.Weapon = 5; break;
            case '6': _input.Weapon = 6; break;
            case '7': _input.Weapon = 7; break;
            case 'm': _doom.PostEvent(new DoomEvent(EventType.KeyDown, DoomKey.Tab)); _doom.PostEvent(new DoomEvent(EventType.KeyUp, DoomKey.Tab)); break;
            case 'n': _doom.NewGame(GameSkill.Medium, 1, 1); Flash(" DOOM: NEW GAME E1M1"); break;
            case 'c':
                _fb.ColorMode = !_fb.ColorMode;
                _rgba.ColorMode = _fb.ColorMode;
                Flash(_fb.ColorMode ? " CRT: COLOR RGB" : " CRT: PHOSPHOR MONOCHROME");
                _video.Render(_doom, Fixed.Zero);
                break;
        }
        return false;
    }

    void Flash(string text) { _banner = text; _bannerTimer = 1.5; }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done) return;
        _input.FireTics = 4;
    }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (_done) return;
        _input.MouseTurnAccum -= dx * 3600f;
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        dt = Math.Min(dt, 0.1);
        if (_bannerTimer > 0) _bannerTimer = Math.Max(0, _bannerTimer - dt);
        _accum += dt;
        int steps = 0;
        while (_accum >= TicStep && steps < 4)
        {
            _accum -= TicStep;
            if (_doom.Update() == UpdateResult.Completed) { _done = true; return; }
            steps++;
        }
        if (steps > 0)
            _video.Render(_doom, Fixed.FromDouble(_accum / TicStep));
    }

    public void Close()
    {
        _done = true;
        Dispose();
    }

    public void Dispose() => _content.Dispose();

    sealed class NarkDoomVideo(Config config, GameContent content, FrameBuffer fb, RgbaBuffer rgba) : IVideo
    {
        readonly Renderer _renderer = new(config, content);
        readonly byte[] _colMajorRgba = new byte[4 * DoomW * DoomH];

        public int MaxWindowSize => _renderer.MaxWindowSize;
        public int WindowSize { get => _renderer.WindowSize; set => _renderer.WindowSize = value; }
        public bool DisplayMessage { get => _renderer.DisplayMessage; set => _renderer.DisplayMessage = value; }
        public int MaxGammaCorrectionLevel => _renderer.MaxGammaCorrectionLevel;
        public int GammaCorrectionLevel { get => _renderer.GammaCorrectionLevel; set => _renderer.GammaCorrectionLevel = value; }
        public int WipeBandCount => _renderer.WipeBandCount;
        public int WipeHeight => _renderer.WipeHeight;
        public bool HasFocus() => true;
        public void InitializeWipe() => _renderer.InitializeWipe();

        public void Render(Doom doom, Fixed frameFrac)
        {
            _renderer.Render(doom, _colMajorRgba, frameFrac);
            if (NarkOSMod.HasPostTextures())
            {
                // Native 320x200 full 256-color Doom -> PostTexture RGBA8 (row-major transpose)
                var dst = rgba.RawBytes;
                for (int y = 0; y < DoomH; y++)
                {
                    int rowBase = y * DoomW * 4;
                    for (int x = 0; x < DoomW; x++)
                    {
                        int src = 4 * (x * DoomH + y);
                        int d = rowBase + x * 4;
                        dst[d] = _colMajorRgba[src];
                        dst[d + 1] = _colMajorRgba[src + 1];
                        dst[d + 2] = _colMajorRgba[src + 2];
                        dst[d + 3] = 255;
                    }
                }
                // Crisp center aiming crosshair in Doom's 3D viewport (above status bar)
                const int rcx = DoomW / 2, rcy = 84;
                rgba.SetPixel(rcx, rcy, 255, 255, 255);
                rgba.SetPixel(rcx - 3, rcy, 60, 230, 240); rgba.SetPixel(rcx + 3, rcy, 60, 230, 240);
                rgba.SetPixel(rcx, rcy - 3, 60, 230, 240); rgba.SetPixel(rcx, rcy + 3, 60, 230, 240);
                rgba.Commit();
                return;
            }

            bool color = fb.ColorMode;
            // Downsample Doom's 320x200 column-major RGBA into NarkOS's 160x115 FrameBuffer (centred vertically with 7px letterbox top/bottom)
            fb.Clear(0);
            const int dstTop = (FrameBuffer.Height - 100) / 2;   // 7
            for (int y = 0; y < 100; y++)
            {
                int sy = y * 2;
                int dy = dstTop + y;
                for (int x = 0; x < FrameBuffer.Width; x++)
                {
                    int sx = x * 2;
                    int off = 4 * (sx * DoomH + sy);
                    int r = _colMajorRgba[off];
                    int g = _colMajorRgba[off + 1];
                    int b = _colMajorRgba[off + 2];
                    fb[x, dy] = color ? NearestPal16(r, g, b) : (byte)(((r * 77 + g * 150 + b * 29) >> 8) * 15 / 255);
                }
            }
            // Tiny center aiming dot in Doom's 3D viewport (above status bar) to help line up vertical auto-aim
            int cx = FrameBuffer.Width / 2, cy = dstTop + 42;
            fb[cx, cy] = 15;
            fb[cx - 2, cy] = 10; fb[cx + 2, cy] = 10;
            fb[cx, cy - 2] = 10; fb[cx, cy + 2] = 10;
            fb.Commit();
        }

        static byte NearestPal16(int r, int g, int b)
        {
            int best = 0, bestDist = int.MaxValue;
            for (int i = 0; i < s_pal16.Length; i++)
            {
                int dr = r - s_pal16[i].R, dg = g - s_pal16[i].G, db = b - s_pal16[i].B;
                int d = dr * dr * 2 + dg * dg * 3 + db * db;
                if (d < bestDist) { bestDist = d; best = i; }
            }
            return (byte)best;
        }
    }

    sealed class NarkDoomInput : IUserInput
    {
        public int FwdTics, StrafeTics, TurnTics, FireTics, UseTics, Weapon;
        public float MouseTurnAccum;
        public int MaxMouseSensitivity => 10;
        public int MouseSensitivity { get; set; } = 5;

        public void BuildTicCmd(TicCmd cmd)
        {
            cmd.Clear();
            if (FwdTics > 0) { cmd.ForwardMove = 50; FwdTics--; }
            else if (FwdTics < 0) { cmd.ForwardMove = -50; FwdTics++; }
            if (StrafeTics > 0) { cmd.SideMove = 40; StrafeTics--; }
            else if (StrafeTics < 0) { cmd.SideMove = -40; StrafeTics++; }
            int turn = 0;
            if (TurnTics > 0) { turn += 480; TurnTics--; }
            else if (TurnTics < 0) { turn -= 480; TurnTics++; }
            if (MathF.Abs(MouseTurnAccum) >= 1f)
            {
                int mt = Math.Clamp((int)MouseTurnAccum, -1024, 1024);
                turn += mt;
                MouseTurnAccum = 0f;
            }
            cmd.AngleTurn = (short)Math.Clamp(turn, -1600, 1600);
            if (FireTics > 0) { cmd.Buttons |= TicCmdButtons.Attack; FireTics--; }
            if (UseTics > 0) { cmd.Buttons |= TicCmdButtons.Use; UseTics--; }
            if (Weapon is >= 1 and <= 7)
            {
                cmd.Buttons |= TicCmdButtons.Change;
                cmd.Buttons |= (byte)((Weapon - 1) << TicCmdButtons.WeaponShift);
                Weapon = 0;
            }
        }

        public void Reset() { FwdTics = StrafeTics = TurnTics = FireTics = UseTics = Weapon = 0; MouseTurnAccum = 0f; }
        public void GrabMouse() { }
        public void ReleaseMouse() { }
    }
}
