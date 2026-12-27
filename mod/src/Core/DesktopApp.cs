// PZA's NarkOS: Clickable 4x3 blue-phosphor App Launcher / Desktop ('desk' / 'menu' / 'apps') on the 320x230 CRT (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
namespace PZA.NarkOS.Core;

public sealed record DesktopTile(string Label, string Command, char Hotkey, string Icon);

public sealed class DesktopSession : IRealtimeSession, IMapPick
{
    public static readonly DesktopTile[] Tiles =
    [
        new("MAP 3D",   "map3d",     '1', "map"),
        new("RADAR",    "tacmap",    '2', "radar"),
        new("TAPES",    "play",      '3', "tape"),
        new("ARCHIVE",  "archive",   '4', "archive"),
        new("MAIL",     "mail",      '5', "mail"),
        new("LEDGER",   "ledger",    '6', "ledger"),
        new("WAR",      "war",       '7', "war"),
        new("ROSTER",   "roster",    '8', "roster"),
        new("FLAK",     "flak",      '9', "flak"),
        new("FOUNDRY",  "foundry",   'f', "foundry"),
        new("RUIN 3D",  "ruin",      '0', "ruin"),
        new("IRON MRCH","ironmarch", 'a', "sword"),
    ];

    /// <summary>Clean 1:1 parity tile set for browser/WASM builds (zero dead or fake-demo tiles).</summary>
    public static readonly DesktopTile[] WebTiles =
    [
        new("TAPES",     "play",      '1', "tape"),
        new("ARCHIVE",   "archive",   '2', "archive"),
        new("MAIL",      "mail",      '3', "mail"),
        new("NARKONET",  "chat",      '4', "chat"),
        new("CATWIRE",   "catwire",   '5', "bank"),
        new("FILES",     "dir",       '6', "files"),
        new("RUIN 3D",   "ruin",      '7', "ruin"),
        new("IRON MRCH", "ironmarch", '8', "sword"),
    ];

    /// <summary>Build a smart in-game 4x3 desktop grid: always includes core NarkOS apps (including NARKONET, CATWIRE, PLC)
    /// and only shows sibling-mod tiles (FOUNDRY, LEDGER, WAR, ROSTER, FLAK) that are actually loaded.</summary>
    public static DesktopTile[] BuildGameTiles(bool hasSupplyLines, bool hasDustlife, bool hasServiceRecord, bool hasFoundry)
    {
        var raw = new List<(string Label, string Cmd, string Icon)>
        {
            ("MAP 3D",    "map3d",     "map"),
            ("RADAR",     "tacmap",    "radar"),
            ("TAPES",     "play",      "tape"),
            ("ARCHIVE",   "archive",   "archive"),
            ("MAIL",      "mail",      "mail"),
            ("NARKONET",  "chat",      "chat"),
            ("CATWIRE",   "catwire",   "bank"),
            ("PLC",       "plc",       "plc"),
            ("RUIN 3D",   "ruin",      "ruin"),
            ("IRON MRCH", "ironmarch", "sword"),
        };
        if (hasFoundry && raw.Count < 12)       raw.Add(("FOUNDRY", "foundry", "foundry"));
        if (hasSupplyLines && raw.Count < 12)   raw.Add(("LEDGER",  "ledger",  "ledger"));
        if (hasDustlife && raw.Count < 12)      raw.Add(("WAR",     "war",     "war"));
        if (hasServiceRecord && raw.Count < 12) raw.Add(("ROSTER",  "roster",  "roster"));
        if (hasFoundry && raw.Count < 12)       raw.Add(("FLAK",    "flak",    "flak"));
        if (raw.Count < 12)                     raw.Add(("FILES",   "dir",     "files"));

        const string keys = "1234567890af";
        var res = new DesktopTile[Math.Min(raw.Count, 12)];
        for (int i = 0; i < res.Length; i++)
            res[i] = new DesktopTile(raw[i].Label, raw[i].Cmd, keys[i], raw[i].Icon);
        return res;
    }

    const int Cols = 4, Rows = 3;
    const int GridX = 12, GridY = 26, TileW = 70, TileH = 56, GapX = 5, GapY = 5;

    readonly DesktopTile[] _tiles;
    readonly Func<OperatorAuth> _getAuth;
    readonly Action<string> _launch;
    readonly Func<float> _curve;
    readonly FrameBuffer _fb = new() { ColorMode = true };
    readonly RgbaBuffer _rgba = new(320, 230) { ColorMode = true };

    int _selected;
    int _hovered = -1;
    float _hoverU = -1f, _hoverV = -1f;
    double _time;
    bool _done;

    public DesktopSession(Func<OperatorAuth> getAuth, Action<string> launch, Func<float>? curve = null)
        : this(getAuth, launch, curve, null) { }

    public DesktopSession(Func<OperatorAuth> getAuth, Action<string> launch, Func<float>? curve, DesktopTile[]? tiles)
    {
        _tiles = tiles is { Length: > 0 } ? tiles.Take(Cols * Rows).ToArray() : Tiles;
        _getAuth = getAuth;
        _launch = launch;
        _curve = curve ?? (() => 0.11f);
        Render();
    }

    public string Prompt => "desk> ";
    public bool Done => _done;
    public bool LargeScreen => false;
    public FrameBuffer Frame => _fb;
    public RgbaBuffer? RgbaFrame => RgbaBuffer.Enabled ? _rgba : null;
    public int SelectedIndex => _selected;
    public int HoveredIndex => _hovered;
    public string HudLine => "CLICK ICON OR 1-9/0/A/F  |  WASD+ENTER  |  [Q] SHELL";

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];

    public void Hover(float u, float v)
    {
        _hoverU = u;
        _hoverV = v;
        int hit = HitTile(u, v, _tiles.Length);
        if (hit != _hovered)
        {
            _hovered = hit;
            if (hit >= 0) _selected = hit;
            Render();
        }
    }

    public void ShiftClick(float u, float v) => TriggerAt(HitTile(u, v, _tiles.Length));

    public void OnMouseClick(float gx, float gy)
    {
        int hit = _hovered;
        if (hit < 0 && CrtMap.FrameAt(gx, gy, _curve()) is { } at)
            hit = HitTile(at.U, at.V, _tiles.Length);
        if (hit < 0 && gx is >= -1f and <= 1f && gy is >= -1f and <= 1f)
            hit = HitTile((gx + 1f) * 0.5f, (gy + 1f) * 0.5f, _tiles.Length);
        TriggerAt(hit);
    }

    public bool OnKey(char c)
    {
        char k = char.ToLowerInvariant(c);
        if (k == 'q') { _done = true; return true; }
        if (k is '\r' or '\n' or ' ') { TriggerAt(_selected); return false; }
        int len = _tiles.Length;
        switch (k)
        {
            case 'w' or 'i': _selected = (_selected - Cols + len * 4) % len; Render(); return false;
            case 's' or 'k': _selected = (_selected + Cols) % len; Render(); return false;
            case 'j': _selected = (_selected - 1 + len) % len; Render(); return false;
            case 'l': _selected = (_selected + 1) % len; Render(); return false;
        }
        for (int i = 0; i < len; i++)
            if (_tiles[i].Hotkey == k) { TriggerAt(i); return false; }
        return false;
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0) return;
        _time += Math.Min(dt, 0.25);
        Render();
    }

    public void Close() => _done = true;

    void TriggerAt(int index)
    {
        if (index < 0 || index >= _tiles.Length) return;
        _selected = index;
        _done = true;
        _launch(_tiles[index].Command);
    }

    public static int HitTile(float u, float v) => HitTile(u, v, Tiles.Length);

    public static int HitTile(float u, float v, int count)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v) || u < 0f || u > 1f || v < 0f || v > 1f) return -1;
        int px = (int)(u * 320f);
        int py = (int)(v * 230f);
        int n = Math.Min(count, Cols * Rows);
        for (int i = 0; i < n; i++)
        {
            int col = i % Cols, row = i / Cols;
            int x0 = GridX + col * (TileW + GapX);
            int y0 = GridY + row * (TileH + GapY);
            if (px >= x0 && px < x0 + TileW && py >= y0 && py < y0 + TileH)
                return i;
        }
        return -1;
    }

    void Render()
    {
        if (!RgbaBuffer.Enabled) { _fb.Clear(2); _fb.Commit(); return; }
        var auth = _getAuth();
        _rgba.Clear(14, 24, 78); // Old-world blue phosphor desktop

        // Top OS bar
        FillRect(0, 0, 320, 20, 22, 40, 122);
        FillRect(0, 19, 320, 1, 130, 200, 255);
        DrawText(8, 6, "NARKOS DESKTOP", 230, 245, 255);
        string tier = auth.Tier >= 2 ? "TIER 2 [BROTHER]" : "TIER 1 [FLESH]";
        DrawText(320 - 8 - tier.Length * 6, 6, tier, auth.Tier >= 2 ? (byte)110 : (byte)185, auth.Tier >= 2 ? (byte)255 : (byte)210, auth.Tier >= 2 ? (byte)170 : (byte)255);

        // Clickable app tiles (up to 4x3)
        for (int i = 0; i < _tiles.Length; i++)
        {
            var t = _tiles[i];
            int col = i % Cols, row = i / Cols;
            int x0 = GridX + col * (TileW + GapX);
            int y0 = GridY + row * (TileH + GapY);
            bool hi = i == _selected || i == _hovered;

            byte bgR = hi ? (byte)42 : (byte)22;
            byte bgG = hi ? (byte)76 : (byte)38;
            byte bgB = hi ? (byte)175 : (byte)114;
            FillRect(x0, y0, TileW, TileH, bgR, bgG, bgB);
            DrawBox(x0, y0, TileW, TileH, hi ? (byte)120 : (byte)80, hi ? (byte)255 : (byte)135, hi ? (byte)185 : (byte)220);

            // Hotkey badge top-left
            DrawText(x0 + 4, y0 + 3, char.ToUpperInvariant(t.Hotkey).ToString(), hi ? (byte)130 : (byte)110, hi ? (byte)255 : (byte)170, hi ? (byte)180 : (byte)230);

            // Pixel-art app glyph centred in tile
            DrawGlyph(t.Icon, x0 + TileW / 2, y0 + 23, hi, auth.Tier >= 2);

            // Label centred at bottom of tile
            int lw = t.Label.Length * 6;
            int lx = x0 + Math.Max(2, (TileW - lw) / 2);
            DrawText(lx, y0 + TileH - 11, t.Label, hi ? (byte)255 : (byte)205, hi ? (byte)255 : (byte)230, 255);
        }

        // Bottom info strip
        var cur = _tiles[Math.Clamp(_selected, 0, _tiles.Length - 1)];
        FillRect(0, 210, 320, 20, 18, 32, 98);
        FillRect(0, 210, 320, 1, 90, 150, 230);
        DrawText(8, 216, $"RUN: {cur.Command}   (OP: {Cut(auth.OperatorName.ToUpperInvariant(), 14)})", 150, 230, 255);

        _rgba.Commit();
    }

    void DrawGlyph(string kind, int cx, int cy, bool hi, bool tier2)
    {
        byte r = hi ? (byte)140 : (byte)155;
        byte g = hi ? (byte)255 : (byte)215;
        byte b = hi ? (byte)195 : (byte)255;
        switch (kind)
        {
            case "map":
                DrawBox(cx - 12, cy - 8, 24, 16, r, g, b);
                Line(cx - 10, cy + 5, cx - 3, cy - 4, r, g, b);
                Line(cx - 3, cy - 4, cx + 2, cy + 2, r, g, b);
                Line(cx + 2, cy + 2, cx + 7, cy - 5, r, g, b);
                Line(cx + 7, cy - 5, cx + 10, cy + 5, r, g, b);
                break;
            case "radar":
                Circle(cx, cy, 9, r, g, b);
                Circle(cx, cy, 4, r, g, b);
                Line(cx, cy, cx + 7, cy - 5, 110, 255, 165);
                break;
            case "tape":
                DrawBox(cx - 12, cy - 7, 24, 14, r, g, b);
                Circle(cx - 5, cy, 3, 120, 255, 180);
                Circle(cx + 5, cy, 3, 120, 255, 180);
                Line(cx - 5, cy + 4, cx + 5, cy + 4, r, g, b);
                break;
            case "archive":
                FillRect(cx - 11, cy - 8, 9, 3, tier2 ? (byte)110 : r, tier2 ? (byte)255 : g, tier2 ? (byte)175 : b);
                DrawBox(cx - 11, cy - 5, 22, 13, tier2 ? (byte)110 : r, tier2 ? (byte)255 : g, tier2 ? (byte)175 : b);
                Line(cx - 7, cy, cx + 7, cy, r, g, b);
                Line(cx - 7, cy + 3, cx + 4, cy + 3, r, g, b);
                break;
            case "mail":
                DrawBox(cx - 12, cy - 7, 24, 14, r, g, b);
                Line(cx - 11, cy - 6, cx, cy + 1, r, g, b);
                Line(cx + 11, cy - 6, cx, cy + 1, r, g, b);
                break;
            case "ledger":
                FillRect(cx - 9, cy + 1, 4, 7, r, g, b);
                FillRect(cx - 2, cy - 4, 4, 12, 120, 255, 180);
                FillRect(cx + 5, cy - 8, 4, 16, r, g, b);
                break;
            case "war":
                Line(cx - 8, cy + 8, cx + 8, cy - 8, 255, 140, 110);
                Line(cx + 8, cy + 8, cx - 8, cy - 8, 255, 140, 110);
                Circle(cx, cy, 3, 255, 220, 120);
                break;
            case "roster":
                DrawBox(cx - 9, cy - 8, 18, 16, r, g, b);
                Circle(cx, cy - 3, 3, r, g, b);
                Line(cx - 5, cy + 4, cx + 5, cy + 4, r, g, b);
                break;
            case "flak":
                Circle(cx, cy, 8, r, g, b);
                Line(cx - 11, cy, cx + 11, cy, 120, 255, 180);
                Line(cx, cy - 11, cx, cy + 11, 120, 255, 180);
                break;
            case "foundry":
                DrawBox(cx - 11, cy - 7, 22, 14, 110, 255, 175);
                Line(cx - 8, cy + 4, cx + 8, cy + 4, r, g, b);
                FillRect(cx - 5, cy - 2, 10, 5, r, g, b);
                Line(cx + 2, cy - 2, cx + 10, cy - 6, 255, 185, 95);
                break;
            case "ruin":
                DrawBox(cx - 10, cy - 8, 20, 16, r, g, b);
                DrawBox(cx - 5, cy - 3, 10, 11, 120, 255, 180);
                Line(cx - 10, cy - 8, cx - 5, cy - 3, r, g, b);
                Line(cx + 10, cy - 8, cx + 5, cy - 3, r, g, b);
                break;
            case "sword":
                Line(cx - 7, cy + 7, cx + 7, cy - 7, 255, 230, 120);
                Line(cx - 6, cy + 7, cx + 8, cy - 7, 255, 230, 120);
                Line(cx - 6, cy + 2, cx - 2, cy + 6, r, g, b);
                break;
            case "chat":
                DrawBox(cx - 11, cy - 7, 22, 12, r, g, b);
                Line(cx - 6, cy + 5, cx - 9, cy + 9, r, g, b);
                Line(cx - 9, cy + 9, cx - 2, cy + 5, r, g, b);
                Line(cx - 7, cy - 2, cx + 7, cy - 2, 120, 255, 180);
                Line(cx - 7, cy + 1, cx + 3, cy + 1, r, g, b);
                break;
            case "bank":
                Circle(cx, cy, 8, 255, 220, 120);
                DrawText(cx - 2, cy - 4, "C", 255, 235, 150);
                break;
            case "files":
                FillRect(cx - 11, cy - 7, 8, 3, r, g, b);
                DrawBox(cx - 11, cy - 4, 22, 12, r, g, b);
                Line(cx - 7, cy + 1, cx + 7, cy + 1, 120, 255, 180);
                break;
            case "plc":
                DrawBox(cx - 7, cy - 6, 14, 12, r, g, b);
                FillRect(cx - 3, cy - 2, 6, 4, 120, 255, 180);
                Line(cx - 11, cy - 3, cx - 7, cy - 3, r, g, b);
                Line(cx - 11, cy + 3, cx - 7, cy + 3, r, g, b);
                Line(cx + 7, cy - 3, cx + 11, cy - 3, 255, 210, 110);
                Line(cx + 7, cy + 3, cx + 11, cy + 3, 255, 210, 110);
                break;
            default: // cam
                DrawBox(cx - 10, cy - 6, 16, 12, r, g, b);
                Circle(cx - 2, cy, 3, 120, 255, 180);
                Line(cx + 6, cy - 3, cx + 11, cy - 6, r, g, b);
                Line(cx + 6, cy + 3, cx + 11, cy + 6, r, g, b);
                Line(cx + 11, cy - 6, cx + 11, cy + 6, r, g, b);
                break;
        }
    }

    void FillRect(int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
                _rgba.SetPixel(x, y, r, g, b);
    }

    void DrawBox(int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (int x = x0; x < x0 + w; x++) { _rgba.SetPixel(x, y0, r, g, b); _rgba.SetPixel(x, y0 + h - 1, r, g, b); }
        for (int y = y0; y < y0 + h; y++) { _rgba.SetPixel(x0, y, r, g, b); _rgba.SetPixel(x0 + w - 1, y, r, g, b); }
    }

    void Circle(int cx, int cy, int rad, byte r, byte g, byte b)
    {
        int steps = Math.Max(16, rad * 6);
        for (int i = 0; i < steps; i++)
        {
            double a = i * (Math.PI * 2.0 / steps);
            _rgba.SetPixel(cx + (int)Math.Round(Math.Cos(a) * rad), cy + (int)Math.Round(Math.Sin(a) * rad), r, g, b);
        }
    }

    void Line(int x0, int y0, int x1, int y1, byte r, byte g, byte b)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            _rgba.SetPixel(x0, y0, r, g, b);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    void DrawText(int x0, int y0, string text, byte r, byte g, byte b)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int ch = text[i];
            int cx = x0 + i * 6;
            if (cx + 5 >= _rgba.Width) break;
            for (int row = 0; row < Font.Height; row++)
                for (int col = 0; col < Font.Width; col++)
                    if (Font.Lit(ch, col, row))
                        _rgba.SetPixel(cx + col, y0 + row, r, g, b);
        }
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
