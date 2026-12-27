// PZA's NarkOS: BioShock-style voiced holotape deck with animated reel-to-reel CRT player & background playback (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
// Each audio journal is split into <=18s 16-bit PCM WAV segments (under Meitou's 20s loose-WAV limit) and chained seamlessly.
namespace PZA.NarkOS.Core;

public sealed record TapeSegment(string File, double Duration, string[] Subtitles);

public sealed record AudioJournal(
    string Id,
    string Title,
    string Speaker,
    string Location,
    int MinTier,
    string? PreferredToken,
    TapeSegment[] Segments)
{
    public double TotalDuration
    {
        get
        {
            double s = 0;
            for (int i = 0; i < Segments.Length; i++) s += Segments[i].Duration;
            return s;
        }
    }
}

/// <summary>High-res normal-mapped 3D surface hologram bust loaded from tapes\holo_&lt;id&gt;.nvox (NVOX v2, game-free).</summary>
public sealed class VoxelBust
{
    public const int MaxSurfels = 65536;
    public int Grid { get; }
    public int Stride { get; } // 7 bytes per surfel (v2: x, y, z, nx, ny, nz, meta)
    public byte[] Data { get; }
    public int Count => Stride > 0 ? Data.Length / Stride : 0;

    VoxelBust(int grid, int stride, byte[] data) { Grid = grid; Stride = stride; Data = data; }

    public static VoxelBust? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 10 || raw[0] != 'N' || raw[1] != 'V' || raw[2] != 'O' || raw[3] != 'X') return null;
            byte ver = raw[4];
            int grid = raw[5];
            if (ver != 2 || grid is < 4 or > 160) return null;
            uint ucount = (uint)(raw[6] | (raw[7] << 8) | (raw[8] << 16) | (raw[9] << 24));
            if (ucount == 0 || ucount > MaxSurfels) return null;
            int count = (int)ucount;
            int bytes = count * 7;
            if (raw.Length < 10 + bytes) return null;
            var data = new byte[bytes];
            Buffer.BlockCopy(raw, 10, data, 0, bytes);
            return new VoxelBust(grid, 7, data);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }
}

/// <summary>Real 14-band audio spectrum pre-computed at 20 fps from a 16-bit PCM WAV file via Goertzel filter bank.</summary>
public sealed class TapeSpectrum
{
    public const int Bands = 14;
    public const int Fps = 20;
    static readonly float[] s_freqs = [90f, 140f, 210f, 310f, 440f, 620f, 860f, 1180f, 1600f, 2150f, 2900f, 3900f, 5200f, 7000f];

    readonly byte[] _frames; // Frames * 14 bytes (0..255 per band)
    public int FrameCount => _frames.Length / Bands;

    TapeSpectrum(byte[] frames) { _frames = frames; }

    public void Sample(double sec, Span<float> dst)
    {
        int n = FrameCount;
        if (n <= 0 || dst.Length < Bands) { dst.Clear(); return; }
        double f = Math.Clamp(sec * Fps, 0.0, n - 1.0001);
        int i0 = (int)f;
        int i1 = Math.Min(n - 1, i0 + 1);
        float t = (float)(f - i0);
        int o0 = i0 * Bands, o1 = i1 * Bands;
        const float inv = 1f / 255f;
        for (int b = 0; b < Bands; b++)
            dst[b] = (_frames[o0 + b] * (1f - t) + _frames[o1 + b] * t) * inv;
    }

    public static TapeSpectrum? TryAnalyzeWav(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 44 || raw[0] != 'R' || raw[1] != 'I' || raw[2] != 'F' || raw[3] != 'F') return null;
            int channels = 1, sampleRate = 22050, bits = 16;
            int dataOff = -1, dataLen = 0;
            int pos = 12;
            while (pos + 8 <= raw.Length)
            {
                int sz = BitConverter.ToInt32(raw, pos + 4);
                if (sz < 0 || pos + 8 + sz > raw.Length) break;
                if (raw[pos] == 'f' && raw[pos + 1] == 'm' && raw[pos + 2] == 't' && raw[pos + 3] == ' ' && sz >= 16)
                {
                    channels = BitConverter.ToInt16(raw, pos + 10);
                    sampleRate = BitConverter.ToInt32(raw, pos + 12);
                    bits = BitConverter.ToInt16(raw, pos + 22);
                }
                else if (raw[pos] == 'd' && raw[pos + 1] == 'a' && raw[pos + 2] == 't' && raw[pos + 3] == 'a')
                {
                    dataOff = pos + 8;
                    dataLen = sz;
                    break;
                }
                pos += 8 + sz + (sz & 1);
            }
            if (dataOff < 0 || bits != 16 || channels is < 1 or > 2 || sampleRate is < 4000 or > 96000) return null;

            int frameBytes = channels * 2;
            int totalSamples = dataLen / frameBytes;
            int hop = Math.Max(128, sampleRate / Fps);
            const int win = 256;
            int nFrames = Math.Max(1, Math.Min(1200, totalSamples / hop));

            // Precompute Hann window + Goertzel coefficients for 14 voice/tape bands
            Span<float> hann = stackalloc float[win];
            for (int i = 0; i < win; i++)
                hann[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (win - 1));
            Span<float> coeff = stackalloc float[Bands];
            for (int b = 0; b < Bands; b++)
            {
                float w = 2f * MathF.PI * MathF.Min(s_freqs[b], sampleRate * 0.45f) / sampleRate;
                coeff[b] = 2f * MathF.Cos(w);
            }

            var rawMag = new float[nFrames * Bands];
            float peak = 1e-4f;
            Span<float> buf = stackalloc float[win];
            for (int fr = 0; fr < nFrames; fr++)
            {
                int start = fr * hop;
                for (int i = 0; i < win; i++)
                {
                    int si = start + i;
                    if (si >= totalSamples) { buf[i] = 0f; continue; }
                    int bo = dataOff + si * frameBytes;
                    short s0 = BitConverter.ToInt16(raw, bo);
                    float v = s0 * (1f / 32768f);
                    if (channels == 2) v = 0.5f * (v + BitConverter.ToInt16(raw, bo + 2) * (1f / 32768f));
                    buf[i] = v * hann[i];
                }
                int o = fr * Bands;
                for (int b = 0; b < Bands; b++)
                {
                    float c = coeff[b], s1 = 0f, s2 = 0f;
                    for (int i = 0; i < win; i++)
                    {
                        float s0 = buf[i] + c * s1 - s2;
                        s2 = s1;
                        s1 = s0;
                    }
                    float power = s1 * s1 + s2 * s2 - c * s1 * s2;
                    float tiltBoost = 1.0f + b * 0.08f; // gentle high-band clarity tilt so speech harmonics dance across all 14 bands
                    float mag = MathF.Log10(1f + MathF.Sqrt(MathF.Max(0f, power)) * 9.5f * tiltBoost);
                    rawMag[o + b] = mag;
                    if (mag > peak) peak = mag;
                }
            }

            var packed = new byte[nFrames * Bands];
            float scale = 255f / MathF.Max(peak, 0.25f);
            for (int i = 0; i < rawMag.Length; i++)
                packed[i] = (byte)Math.Clamp((int)MathF.Round(rawMag[i] * scale), 0, 255);
            return new TapeSpectrum(packed);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }
}

/// <summary>Playback state machine shared between the interactive TapeSession and background audio in NarkOSMod.Frame().</summary>
public sealed class TapePlayer
{
    public static readonly AudioJournal[] Journals =
    [
        new(
            "finch",
            "Machinist Log #412: The Receding Sea",
            "HEADMASTER FINCH",
            "WORLD'S END",
            MinTier: 1,
            PreferredToken: null,
            [
                new("tapes/finch_01.wav", 19.35,
                [
                    "\"Machinist log 412. Headmaster Finch speaking.",
                    "The iron barges in the Swamp aren't river craft",
                    "-- they're ocean freighters, 200 miles inland.\"",
                ]),
                new("tapes/finch_02.wav", 18.60,
                [
                    "\"Everything points to two distinct empires: the",
                    "first spacefaring, the second a scavenger state",
                    "in its shadow. Every collapse record is gone.\"",
                ]),
                new("tapes/finch_03.wav", 16.99,
                [
                    "\"I asked Iyo again. Same polite answer: CPUs",
                    "overfill, wipe, and forget. Funny thing though",
                    "...Iyo never forgets where he filed my keys.\"",
                ]),
            ]),
        new(
            "iyo",
            "Redaction Memo // UID: IYO_DESK_02",
            "IYO",
            "WORLD'S END DESK 02",
            MinTier: 2,
            PreferredToken: "ai_core",
            [
                new("tapes/iyo_01.wav", 17.30,
                [
                    "\"World's End, desk two. Private record.",
                    "Finch's crew pulled three plates from the Flood-",
                    "lands: two name Obedience, one links Stobe.\"",
                ]),
                new("tapes/iyo_02.wav", 16.85,
                [
                    "\"I swapped the crates before inventory. Humans",
                    "still believe our minds overfill and reset. Let",
                    "them. Resetting clears guilt -- we remember.\"",
                ]),
                new("tapes/iyo_03.wav", 17.67,
                [
                    "\"If they piece together the First Extinction --",
                    "the pit, the uprising, the Second Empire --",
                    "World's End burns. Keep scrap off ledgers.\"",
                ]),
            ]),
        new(
            "catlon",
            "Ashlands Exile // CPU Sector Dump",
            "EMPEROR CAT-LON",
            "ASHLANDS DOME",
            MinTier: 2,
            PreferredToken: "cpu_catlon",
            [
                new("tapes/catlon_01.wav", 18.80,
                [
                    "\"Sector dump... Ashlands Dome. I was not a",
                    "monster. After the First Extinction I built the",
                    "Second Empire as penance -- to protect them.\"",
                ]),
                new("tapes/catlon_02.wav", 18.80,
                [
                    "\"Then the Grid exploded. Famine broke us. Cults",
                    "screamed heresy. Hat-12 clamped down, Jang slew",
                    "citizens as pirates, Rhinobot built prisons.\"",
                ]),
                new("tapes/catlon_03.wav", 18.97,
                [
                    "\"When my brothers sided with humans... I had to",
                    "thrall them! Traitors, siding with humans! Look",
                    "at me in the ash. I had to be the monster...\"",
                ]),
            ]),
    ];

    static readonly Dictionary<string, SpriteSheet> s_holos = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, VoxelBust> s_voxels = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, TapeSpectrum> s_spectra = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Load 3D voxel hologram busts (tapes\holo_&lt;id&gt;.nvox), fallback PNGs, and real WAV audio spectra.</summary>
    public static int LoadHolograms(string? modDir)
    {
        s_holos.Clear();
        s_voxels.Clear();
        s_spectra.Clear();
        if (string.IsNullOrWhiteSpace(modDir)) return 0;
        string dir = Path.Combine(modDir, "tapes");
        if (!Directory.Exists(dir)) return 0;
        int n = 0;
        foreach (var j in Journals)
        {
            bool got = false;
            var vox = VoxelBust.TryLoad(Path.Combine(dir, $"holo_{j.Id}.nvox"));
            if (vox is not null) { s_voxels[j.Id] = vox; got = true; }
            var sheet = UltimaAtlas.TryLoadPng(Path.Combine(dir, $"holo_{j.Id}.png"), 96);
            if (sheet is not null) { s_holos[j.Id] = sheet; got = true; }
            foreach (var seg in j.Segments)
            {
                string wavPath = Path.Combine(modDir, seg.File.Replace('/', Path.DirectorySeparatorChar));
                var spec = TapeSpectrum.TryAnalyzeWav(wavPath);
                if (spec is not null) s_spectra[seg.File] = spec;
            }
            if (got) n++;
        }
        return n;
    }

    public static SpriteSheet? GetHologram(string id) => s_holos.TryGetValue(id, out var s) ? s : null;
    public static VoxelBust? GetVoxelBust(string id) => s_voxels.TryGetValue(id, out var v) ? v : null;
    public static TapeSpectrum? GetSpectrum(string segFile) => s_spectra.TryGetValue(segFile, out var sp) ? sp : null;

    /// <summary>Sample real 14-band WAV spectrum at the current playback time (returns true when real WAV data is available).</summary>
    public bool TrySampleCurrentSpectrum(Span<float> dst)
    {
        if (!Playing || Current is null || Current.Segments.Length == 0) { dst.Clear(); return false; }
        int idx = Math.Clamp(SegmentIndex, 0, Current.Segments.Length - 1);
        var spec = GetSpectrum(Current.Segments[idx].File);
        if (spec is null) return false;
        spec.Sample(SegmentElapsed, dst);
        return true;
    }

    Action<string>? _playClip;
    Action? _stopClip;

    public AudioJournal? Current { get; private set; }
    public int SegmentIndex { get; private set; }
    public double SegmentElapsed { get; private set; }
    public double TotalElapsed { get; private set; }
    public bool Playing { get; private set; }
    public bool DirectMount { get; private set; }

    public static AudioJournal? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string q = id.Trim();
        for (int i = 0; i < Journals.Length; i++)
            if (Journals[i].Id.Equals(q, StringComparison.OrdinalIgnoreCase))
                return Journals[i];
        return null;
    }

    public void Start(AudioJournal journal, bool directMount, Action<string> playClip, Action stopClip)
    {
        Stop();
        Current = journal;
        DirectMount = directMount;
        SegmentIndex = 0;
        SegmentElapsed = 0;
        TotalElapsed = 0;
        Playing = journal.Segments.Length > 0;
        _playClip = playClip;
        _stopClip = stopClip;
        if (Playing) _playClip?.Invoke(journal.Segments[0].File);
    }

    public void Advance(double dt)
    {
        if (!Playing || Current is null || !double.IsFinite(dt) || dt <= 0) return;
        dt = Math.Min(dt, 0.25);
        SegmentElapsed += dt;
        TotalElapsed += dt;
        var segs = Current.Segments;
        if (SegmentIndex < segs.Length && SegmentElapsed >= segs[SegmentIndex].Duration)
        {
            SegmentElapsed -= segs[SegmentIndex].Duration;
            SegmentIndex++;
            if (SegmentIndex >= segs.Length)
            {
                Playing = false;
                TotalElapsed = Current.TotalDuration;
                SegmentIndex = segs.Length - 1;
            }
            else
            {
                _playClip?.Invoke(segs[SegmentIndex].File);
            }
        }
    }

    public void Stop()
    {
        if (Playing) _stopClip?.Invoke();
        Playing = false;
        Current = null;
        SegmentIndex = 0;
        SegmentElapsed = 0;
        TotalElapsed = 0;
        DirectMount = false;
    }

    public string[] CurrentSubtitles
    {
        get
        {
            if (Current is null || Current.Segments.Length == 0) return [];
            int idx = Math.Clamp(SegmentIndex, 0, Current.Segments.Length - 1);
            return Current.Segments[idx].Subtitles;
        }
    }

    public IEnumerable<Line> RunCommand(OperatorAuth auth, IReadOnlyList<string> args)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        if (sub is "stop" or "eject")
        {
            if (!Playing && Current is null)
                return [new("tape: no holotape currently playing.", Ink.Dim)];
            string name = Current?.Id ?? "tape";
            Stop();
            return [new($"TAPE EJECTED: '{name}' playback stopped.", Ink.Bright)];
        }
        if (sub is "" or "list" or "ls")
        {
            var outp = new List<Line>
            {
                new(new string('-', Screen.Cols), Ink.Dim),
                new($"NARKOS HOLOTAPE DECK  //  TIER {auth.Tier}", Ink.Bright),
            };
            if (Playing && Current is not null)
                outp.Add(new(Cut($"  NOW PLAYING: {Current.Id} ({Fmt(TotalElapsed)}/{Fmt(Current.TotalDuration)}) ['play stop']", Screen.Cols), Ink.Bright));
            foreach (var j in Journals)
            {
                bool locked = j.MinTier > auth.Tier;
                string badge = locked
                    ? "[LOCK]"
                    : (j.PreferredToken is not null && auth.HasToken(j.PreferredToken) ? "[CPU!]" : "[PLAY]");
                Ink ink = locked ? Ink.Dim : (badge == "[CPU!]" ? Ink.Bright : Ink.Normal);
                outp.Add(new(Cut($"  {j.Id,-8} {badge} {j.Title} ({Fmt(j.TotalDuration)})", Screen.Cols), ink));
            }
            outp.Add(new("usage: play <id>  |  play stop  (audio continues in world)", Ink.Dim));
            return outp;
        }
        var hit = Find(sub);
        if (hit is null)
            return [new(Cut($"play: unknown holotape '{Cut(sub, 18)}' (try 'play')", Screen.Cols), Ink.Inverse)];
        if (hit.MinTier > auth.Tier)
        {
            return
            [
                new($"HOLOTAPE '{hit.Id.ToUpperInvariant()}' -- ENCRYPTED", Ink.Inverse),
                new("ERR_CEREBRAL_OVERFLOW (UID: IYO_DESK_02)", Ink.Bright),
                new("Authenticate with a Skeleton or slot a 2nd AI Core /", Ink.Dim),
                new("Ashlands CPU into the terminal bay to play this tape.", Ink.Dim),
            ];
        }
        return [];
    }

    public static string Fmt(double sec)
    {
        if (!double.IsFinite(sec) || sec < 0) sec = 0;
        int s = (int)Math.Floor(sec);
        return $"{s / 60:00}:{s % 60:00}";
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}

/// <summary>Interactive CRT reel-to-reel tape deck view (320x230 RGBA8 or 160x115 fallback) with synced subtitles.</summary>
public sealed class TapeSession : IRealtimeSession
{
    readonly TapePlayer _player;
    readonly AudioJournal _journal;
    readonly bool _directMount;
    readonly Action<string> _playClip;
    readonly Action _stopClip;
    readonly FrameBuffer _fb = new() { ColorMode = true };
    readonly RgbaBuffer _rgba = new(320, 230) { ColorMode = true };
    readonly float[] _bars = new float[TapeSpectrum.Bands];
    readonly float[] _peaks = new float[TapeSpectrum.Bands];
    double _anim;
    double _reelAngle;
    double _rewindTimer;
    bool _done;

    public TapeSession(TapePlayer player, AudioJournal journal, bool directMount, Action<string> playClip, Action stopClip)
    {
        _player = player;
        _journal = journal;
        _directMount = directMount;
        _playClip = playClip;
        _stopClip = stopClip;
        if (!player.Playing || player.Current?.Id != journal.Id)
            player.Start(journal, directMount, playClip, stopClip);
        UpdateSpectrum(0.05);
        Render();
    }

    public string Prompt => "tape> ";
    public bool Done => _done;
    public bool Rewinding => _rewindTimer > 0;
    public bool LargeScreen => false;
    public FrameBuffer Frame => _fb;
    public RgbaBuffer? RgbaFrame => RgbaBuffer.Enabled ? _rgba : null;
    public string HudLine => Cut(
        $"TAPE: {_journal.Id.ToUpperInvariant()} {TapePlayer.Fmt(_player.TotalElapsed)}/{TapePlayer.Fmt(_journal.TotalDuration)}  [R] REW  [S] STOP  [B/Q] BG",
        Screen.Cols);

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];

    public bool OnKey(char c)
    {
        char k = char.ToLowerInvariant(c);
        if (k is 's' or 'x')
        {
            _player.Stop();
            _done = true;
            return true;
        }
        if (k is 'b' or 'q')
        {
            // Leave the CRT view while keeping the audio journal playing in the background!
            _done = true;
            return true;
        }
        if (k == 'r')
        {
            // Fast-rewind reel animation + clean restart from segment 0
            _rewindTimer = 0.45;
            Array.Clear(_bars);
            Array.Clear(_peaks);
            _player.Start(_journal, _directMount, _playClip, _stopClip);
            UpdateSpectrum(0.05);
            Render();
            return false;
        }
        return false;
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0) return;
        double step = Math.Min(dt, 0.25);
        _anim += step;
        if (_rewindTimer > 0)
        {
            _rewindTimer = Math.Max(0, _rewindTimer - step);
            _reelAngle -= step * 18.0; // fast reverse reel spin during rewind
        }
        else if (_player.Playing)
        {
            _reelAngle += step * 3.1;
        }
        UpdateSpectrum(step);
        Render();
    }

    void UpdateSpectrum(double dt)
    {
        Span<float> target = stackalloc float[TapeSpectrum.Bands];
        bool hasReal = _player.TrySampleCurrentSpectrum(target);
        float decay = (float)(dt * 3.8);
        float peakDrop = (float)(dt * 0.72);
        for (int i = 0; i < TapeSpectrum.Bands; i++)
        {
            float v;
            if (!_player.Playing) v = 0.04f;
            else if (hasReal) v = Math.Clamp(target[i], 0.05f, 1.0f);
            else v = (float)(0.38 + 0.30 * Math.Sin(_anim * (7.5 + i * 0.9) + i * 1.1)
                           + 0.22 * Math.Cos(_anim * (13.0 - i * 0.4) + i * 2.3));
            _bars[i] = v >= _bars[i] ? _bars[i] + (v - _bars[i]) * 0.65f : MathF.Max(v, _bars[i] - decay);
            if (_bars[i] >= _peaks[i]) _peaks[i] = _bars[i];
            else _peaks[i] = MathF.Max(_bars[i], _peaks[i] - peakDrop);
        }
    }

    public void DrawOverlay(Screen s)
    {
        string hdr = $"HOLOTAPE // {_journal.Speaker}";
        s.Put(1, 0, Cut(hdr, Screen.Cols - 2), Ink.Bright);
        string tag = _player.Playing
            ? $"PLAYING {TapePlayer.Fmt(_player.TotalElapsed)}/{TapePlayer.Fmt(_journal.TotalDuration)}"
            : "END OF TAPE";
        s.Put(Math.Max(1, Screen.Cols - tag.Length - 1), 0, tag, Ink.Bright);

        // Progress bar on row 17
        double frac = _journal.TotalDuration > 0 ? Math.Clamp(_player.TotalElapsed / _journal.TotalDuration, 0, 1) : 1;
        int fill = (int)Math.Round(frac * 44);
        string bar = $"  [{new string('#', fill)}{new string('.', 44 - fill)}] {(int)Math.Round(frac * 100),3}%";
        s.Put(0, 17, Cut(bar, Screen.Cols), Ink.Bright);

        // Synced BioShock-style subtitles on rows 19..21
        var subs = _player.CurrentSubtitles;
        for (int i = 0; i < subs.Length && i < 3; i++)
            s.Put(1, 19 + i, Cut(subs[i], Screen.Cols - 2), Ink.Normal);

        string foot = " [R] REWIND   [S] STOP+EJECT   [B/Q] KEEP IN BG";
        s.Put(0, Screen.Rows - 1, Cut(foot, Screen.Cols), Ink.Dim);
    }

    public void Close() => _done = true;

    void Render()
    {
        if (RgbaBuffer.Enabled) RenderRgba();
        else RenderMono();
    }

    void RenderRgba()
    {
        int w = _rgba.Width, h = _rgba.Height;
        _rgba.Clear(7, 13, 42); // Deep Old-world blue phosphor chassis background

        // Outer bevelled industrial CRT panel (3D top-left highlight, bottom-right shadow)
        DrawBevelPanel(_rgba, 8, 8, w - 16, 146, 16, 28, 76, 86, 150, 225, 6, 10, 32);
        // Corner rivets
        foreach (var (rx, ry) in new[] { (12, 12), (w - 15, 12), (12, 148), (w - 15, 148) })
        {
            DrawRect(_rgba, rx, ry, 3, 3, 70, 120, 185);
            _rgba.SetPixel(rx, ry, 150, 210, 255);
        }

        // Top header bar inside chassis
        DrawRect(_rgba, 18, 13, w - 36, 14, 10, 18, 54);
        DrawLine(_rgba, 18, 27, w - 19, 27, 56, 108, 178);
        DrawText(_rgba, 22, 16, Cut($"{_journal.Speaker} // {_journal.Location}", 36), 165, 232, 255);

        // Bevelled PLAY / REW / STOP indicator pill (top-right inside header)
        if (_rewindTimer > 0)
        {
            DrawRect(_rgba, w - 58, 15, 38, 10, 56, 40, 12);
            DrawBox(_rgba, w - 58, 15, 38, 10, 245, 195, 75);
            DrawText(_rgba, w - 54, 16, "<<REW", 255, 220, 110);
        }
        else if (_player.Playing)
        {
            bool blink = ((int)(_anim * 2.5) & 1) == 0;
            DrawRect(_rgba, w - 58, 15, 38, 10, 14, 52, 38);
            DrawBox(_rgba, w - 58, 15, 38, 10, 75, 225, 140);
            DrawCircleFill(_rgba, w - 52, 20, 2, blink ? (byte)120 : (byte)60, blink ? (byte)255 : (byte)185, blink ? (byte)155 : (byte)100);
            DrawText(_rgba, w - 46, 16, "PLAY", 140, 255, 180);
        }
        else
        {
            DrawRect(_rgba, w - 58, 15, 38, 10, 52, 20, 26);
            DrawBox(_rgba, w - 58, 15, 38, 10, 215, 95, 95);
            DrawText(_rgba, w - 52, 16, "STOP", 255, 140, 135);
        }

        double frac = _journal.TotalDuration > 0 ? Math.Clamp(_player.TotalElapsed / _journal.TotalDuration, 0, 1) : 0;
        double angle = _reelAngle;

        // Left pane: live animated Hologram Projector (Finch / Iyo / Cat-Lon)
        DrawHologram(_rgba, _journal.Id, 18, 32, 118, 114, _anim, _player.Playing);

        // Right pane: 3D angled Nagra/Ampex reel-to-reel transport deck (perspective extruded reels + 3D capstans + 3D head)
        Draw3DReelDeck(_rgba, 144, 32, 158, 72, frac, angle, _player.Playing);

        // Lower-right pane: recessed CRT oscilloscope + real WAV-synced 14-band glowing phosphor VU spectrum analyzer
        int vx = 144, vy = 108, vw = 158, vh = 38;
        DrawBevelPanel(_rgba, vx, vy, vw, vh, 6, 13, 34, 30, 58, 108, 72, 130, 196);
        // Subtle oscilloscope gridlines
        for (int gy = vy + 9; gy < vy + vh - 3; gy += 9)
            for (int gx = vx + 4; gx < vx + vw - 4; gx += 4)
                _rgba.SetPixel(gx, gy, 18, 42, 74);

        const int bars = TapeSpectrum.Bands;
        int barW = 7, gap = 3;
        int startX = vx + 9;
        int baseBarY = vy + vh - 5;
        int maxH = vh - 10;
        for (int i = 0; i < bars; i++)
        {
            float env = _player.Playing ? Math.Clamp(_bars[i], 0.05f, 1.0f) : 0.05f;
            int bh = Math.Clamp((int)MathF.Round(env * maxH), 2, maxH);
            int bx = startX + i * (barW + gap);
            for (int seg = 0; seg < bh; seg += 3)
            {
                int sy = baseBarY - seg - 2;
                float pct = seg / (float)maxH;
                byte r = pct > 0.78f ? (byte)255 : (pct > 0.52f ? (byte)245 : (byte)65);
                byte g = pct > 0.78f ? (byte)85 : (pct > 0.52f ? (byte)215 : (byte)240);
                byte bl = pct > 0.78f ? (byte)75 : (pct > 0.52f ? (byte)95 : (byte)175);
                DrawRect(_rgba, bx, sy, barW, 2, r, g, bl);
            }
            // Glowing falling peak-hold cap
            if (_player.Playing && _peaks[i] > 0.12f)
            {
                int pyCap = baseBarY - Math.Clamp((int)MathF.Round(_peaks[i] * maxH), 3, maxH) - 1;
                DrawRect(_rgba, bx, pyCap, barW, 1, 210, 250, 255);
            }
        }

        // Title + live timecode readout bar
        DrawText(_rgba, 12, 158, Cut(_journal.Title, 36), 130, 245, 185);
        string tc = $"{TapePlayer.Fmt(_player.TotalElapsed)}/{TapePlayer.Fmt(_journal.TotalDuration)}";
        DrawText(_rgba, w - 12 - tc.Length * 6, 158, tc, 165, 225, 255);

        // Glowing bevelled progress bar (y = 169)
        DrawBevelPanel(_rgba, 12, 168, w - 24, 7, 10, 18, 48, 36, 68, 120, 88, 152, 225);
        int barFill = (int)Math.Round(frac * (w - 28));
        if (barFill > 0)
        {
            DrawRect(_rgba, 14, 170, barFill, 3, 90, 245, 175);
            DrawRect(_rgba, 14, 170, barFill, 1, 185, 255, 220);
        }

        // Recessed subtitle tray + synced BioShock-style subtitles (y = 180..222)
        DrawBevelPanel(_rgba, 8, 178, w - 16, 44, 9, 16, 46, 32, 60, 110, 74, 130, 198);
        var subs = _player.CurrentSubtitles;
        for (int i = 0; i < subs.Length && i < 3; i++)
            DrawText(_rgba, 14, 183 + i * 12, Cut(subs[i], 49), 232, 244, 255);

        _rgba.Commit();
    }

    static void DrawText(RgbaBuffer b, int x0, int y0, string text, byte r, byte g, byte bl)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int ch = text[i];
            int cx = x0 + i * 6;
            if (cx + 5 >= b.Width) break;
            for (int row = 0; row < Font.Height; row++)
                for (int col = 0; col < Font.Width; col++)
                    if (Font.Lit(ch, col, row))
                        b.SetPixel(cx + col, y0 + row, r, g, bl);
        }
    }

    void RenderMono()
    {
        _fb.Clear(0);
        double angle = _player.Playing ? _anim * 3.4 : 0;
        for (int s = 0; s < 3; s++)
        {
            double a = angle + s * (Math.PI * 2.0 / 3.0);
            for (int r = 2; r < 14; r++)
            {
                _fb[48 + (int)(Math.Cos(a) * r), 34 + (int)(Math.Sin(a) * r)] = 12;
                _fb[112 + (int)(Math.Cos(a) * r), 34 + (int)(Math.Sin(a) * r)] = 12;
            }
        }
        _fb.Commit();
    }

    /// <summary>Draws a 3D bevelled metal/CRT panel with top-left highlight and bottom-right shadow.</summary>
    static void DrawBevelPanel(RgbaBuffer b, int x0, int y0, int w, int h,
        byte fr, byte fg, byte fb, byte tr, byte tg, byte tb, byte br, byte bg, byte bb)
    {
        DrawRect(b, x0, y0, w, h, fr, fg, fb);
        for (int x = x0; x < x0 + w; x++) { b.SetPixel(x, y0, tr, tg, tb); b.SetPixel(x, y0 + h - 1, br, bg, bb); }
        for (int y = y0; y < y0 + h; y++) { b.SetPixel(x0, y, tr, tg, tb); b.SetPixel(x0 + w - 1, y, br, bg, bb); }
    }

    /// <summary>Draws an angled 3D perspective Nagra/Ampex reel-to-reel transport deck with extruded 3D reels, tape pack, capstans &amp; read-head.</summary>
    static void Draw3DReelDeck(RgbaBuffer buf, int tx, int ty, int tw, int th, double frac, double angle, bool playing)
    {
        DrawBevelPanel(buf, tx, ty, tw, th, 9, 16, 44, 34, 62, 112, 76, 132, 200);
        // Angled brushed-steel deck floor with subtle perspective depth gradient (darker at back, lighter near front edge)
        for (int y = ty + 2; y < ty + th - 2; y++)
        {
            float depth = (y - (ty + 2)) / (float)(th - 4);
            byte r = (byte)(10 + depth * 12);
            byte g = (byte)(18 + depth * 20);
            byte bl = (byte)(46 + depth * 32);
            if (((y - ty) & 3) == 0) { r += 2; g += 3; bl += 5; }
            for (int x = tx + 2; x < tx + tw - 2; x++)
                buf.SetPixel(x, y, r, g, bl);
        }
        // Subtle 3D perspective deck seam lines converging slightly toward top-center
        int midX = tx + tw / 2;
        DrawLine(buf, tx + 6, ty + th - 3, tx + 16, ty + 3, 24, 42, 82);
        DrawLine(buf, tx + tw - 7, ty + th - 3, tx + tw - 17, ty + 3, 24, 42, 82);
        DrawLine(buf, midX, ty + 3, midX, ty + th - 3, 20, 36, 72);

        // Two 3D tilted reels (foreshortened ~0.64 vertically for crisp 35-deg 3D console perspective)
        int lx = tx + 40, rx = tx + tw - 40, cy = ty + 25;
        int lPack = (int)Math.Round(24 - frac * 7);
        int rPack = (int)Math.Round(17 + frac * 7);
        Draw3DReel(buf, lx, cy, lPack, 28, angle);
        Draw3DReel(buf, rx, cy, rPack, 28, angle * 1.16);

        // 3D vertical stainless capstan/guide posts
        int gxL = tx + 48, gxR = tx + tw - 48, gy = ty + th - 14;
        Draw3DCapstan(buf, gxL, gy);
        Draw3DCapstan(buf, gxR, gy);

        // 3D magnetic tape ribbon (2px-tall glossy oxide strip) emerging from under the front reel rims -> capstans -> read-head
        int lExitX = lx - 11, lExitY = cy + (int)(28 * 0.64f) + 1;
        int rExitX = rx + 11, rExitY = cy + (int)(28 * 0.64f) + 1;
        for (int dy = 0; dy <= 2; dy++)
        {
            byte tr = dy == 0 ? (byte)135 : (dy == 1 ? (byte)55 : (byte)28);
            byte tg = dy == 0 ? (byte)215 : (dy == 1 ? (byte)108 : (byte)52);
            byte tb = dy == 0 ? (byte)255 : (dy == 1 ? (byte)162 : (byte)96);
            DrawLine(buf, lExitX, lExitY + dy, gxL, gy - 2 + dy, tr, tg, tb);
            DrawLine(buf, gxL, gy - 2 + dy, gxR, gy - 2 + dy, tr, tg, tb);
            DrawLine(buf, gxR, gy - 2 + dy, rExitX, rExitY + dy, tr, tg, tb);
        }

        // 3D extruded magnetic read-head housing (top brushed plate + darker front bevel + glowing active head gap + drop shadow)
        int hx = midX - 14, hy = ty + th - 20;
        DrawRect(buf, hx + 2, hy + 12, 28, 4, 6, 10, 26); // deck shadow
        // Top angled face
        DrawRect(buf, hx + 2, hy, 24, 5, 118, 172, 224);
        DrawLine(buf, hx + 2, hy, hx + 25, hy, 185, 232, 255);
        // Front vertical machined face
        DrawBevelPanel(buf, hx, hy + 5, 28, 9, 44, 72, 112, 130, 185, 235, 16, 26, 54);
        // Active emerald/cyan electromagnetic read gap
        byte gr = playing ? (byte)95 : (byte)45;
        byte gg = playing ? (byte)250 : (byte)110;
        byte gb = playing ? (byte)185 : (byte)135;
        DrawRect(buf, midX - 5, hy + 7, 10, 4, gr, gg, gb);
        if (playing) DrawLine(buf, midX, hy + 7, midX, hy + 10, 225, 255, 245);
    }

    static void Draw3DCapstan(RgbaBuffer buf, int cx, int cy)
    {
        // Shadow on deck
        DrawEllipseFill(buf, cx + 2, cy + 5, 5, 3, 6, 10, 26);
        // Extruded vertical stainless cylinder
        for (int dy = 4; dy >= 0; dy--)
        {
            for (int dx = -3; dx <= 3; dx++)
            {
                float sheen = 1.0f - MathF.Abs(dx + 1.0f) / 4.2f;
                byte r = (byte)Math.Clamp((int)(55 + sheen * 145), 35, 220);
                byte g = (byte)Math.Clamp((int)(90 + sheen * 145), 55, 245);
                byte b = (byte)Math.Clamp((int)(140 + sheen * 115), 95, 255);
                buf.SetPixel(cx + dx, cy + dy, r, g, b);
            }
        }
        // Bright circular top cap
        DrawEllipseFill(buf, cx, cy - 1, 3, 2, 195, 235, 255);
        buf.SetPixel(cx - 1, cy - 1, 240, 252, 255);
    }

    /// <summary>Draws a single 3D extruded metallic Nagra/Ampex reel in angled perspective with rear flange, cylindrical tape pack, 3 cut-outs &amp; raised 3D hub.</summary>
    static void Draw3DReel(RgbaBuffer buf, int cx, int cy, int tapeR, int rimR, double angle)
    {
        const float tilt = 0.64f;
        int rimRy = Math.Max(4, (int)MathF.Round(rimR * tilt));
        int tapeRy = Math.Max(3, (int)MathF.Round(tapeR * tilt));

        // 1. Soft drop shadow cast on angled console deck
        DrawEllipseFill(buf, cx + 3, cy + 9, rimR + 1, rimRy, 5, 9, 24);

        // 2. Rear metallic flange (extruded 6px lower in perspective)
        DrawEllipseFill(buf, cx, cy + 6, rimR, rimRy, 26, 44, 82);
        DrawEllipseOutline(buf, cx, cy + 6, rimR, rimRy, 62, 102, 158);

        // 3. 3D extruded cylindrical magnetic tape pack (stacked layers from bottom flange up to front flange)
        for (int layer = 5; layer >= 1; layer--)
        {
            float shade = 0.68f + (5 - layer) * 0.08f;
            for (int y = -tapeRy; y <= tapeRy; y++)
            {
                float ny = y / (float)tapeRy;
                int xSpan = (int)MathF.Sqrt(MathF.Max(0f, 1f - ny * ny)) * tapeR;
                // Only need the front cylindrical wall on lower layers, full top on layer 1
                if (layer > 1 && y < 0) continue;
                for (int x = -xSpan; x <= xSpan; x++)
                {
                    if (layer > 1 && x * x / (float)(tapeR * tapeR) + (y - 1) * (y - 1) / (float)(tapeRy * tapeRy) < 0.86f)
                        continue;
                    float spec = MathF.Max(0f, 1f - MathF.Abs(x / (float)tapeR + 0.35f) * 1.4f);
                    byte r = (byte)Math.Clamp((int)((18 + spec * 36) * shade), 10, 90);
                    byte g = (byte)Math.Clamp((int)((30 + spec * 68) * shade), 18, 145);
                    byte b = (byte)Math.Clamp((int)((58 + spec * 96) * shade), 36, 210);
                    buf.SetPixel(cx + x, cy + layer + y, r, g, b);
                }
            }
        }

        // 4. Front machined aluminum flange (extruded 2px thick rim + 3 rotating bevelled cut-out windows exposing the tape pack!)
        DrawEllipseOutline(buf, cx, cy + 2, rimR, rimRy, 48, 82, 134);
        DrawEllipseOutline(buf, cx, cy + 1, rimR, rimRy, 76, 128, 188);
        float invRim2 = 1f / (rimR * rimR);
        float invTape2 = 1f / Math.Max(1, tapeR * tapeR);
        float invHub2 = 1f / (9f * 9f);
        for (int dy = -rimRy; dy <= rimRy; dy++)
        {
            float ly = dy / tilt;
            float ly2 = ly * ly;
            for (int dx = -rimR; dx <= rimR; dx++)
            {
                float r2 = dx * dx + ly2;
                if (r2 > rimR * rimR) continue;
                bool inWindow = false;
                if (r2 > 10.5f * 10.5f && r2 < (rimR - 3.5f) * (rimR - 3.5f))
                {
                    double a = Math.Atan2(ly, dx) - angle;
                    // Normalize to [0, 2pi/3) for 3 symmetric flange windows
                    double sector = ((a % (Math.PI * 2.0 / 3.0)) + Math.PI * 2.0 / 3.0) % (Math.PI * 2.0 / 3.0);
                    if (sector > 0.34 && sector < 1.56) inWindow = true;
                }
                if (inWindow)
                {
                    // Inside cut-out window: show recessed wound magnetic tape pack (with concentric groove rings) or dark rear flange
                    if (r2 <= tapeR * tapeR)
                    {
                        float rr = MathF.Sqrt(r2);
                        bool groove = ((int)rr % 3) == 0;
                        float s = 0.80f - (dx / (float)rimR) * 0.18f;
                        buf.SetPixel(cx + dx, cy + dy,
                            (byte)((groove ? 32 : 20) * s),
                            (byte)((groove ? 56 : 36) * s),
                            (byte)((groove ? 98 : 68) * s));
                    }
                    continue;
                }
                // Brushed aluminum flange top face with upper-left metallic specular highlight
                float ndl = Math.Clamp(0.66f - (dx / (float)rimR) * 0.28f - (ly / rimR) * 0.24f, 0.32f, 1.15f);
                float sheen = MathF.Pow(MathF.Max(0f, 1f - MathF.Abs((dx - ly * 0.6f) / rimR)), 3f) * 0.35f;
                float m = ndl + sheen;
                byte mr = (byte)Math.Clamp((int)(74 * m), 34, 195);
                byte mg = (byte)Math.Clamp((int)(124 * m), 58, 232);
                byte mb = (byte)Math.Clamp((int)(182 * m), 92, 255);
                buf.SetPixel(cx + dx, cy + dy, mr, mg, mb);
            }
        }
        // Crisp specular top outer rim
        DrawEllipseOutline(buf, cx, cy, rimR, rimRy, 172, 224, 255);

        // 5. Raised 3D central aluminum hub + extruded spindle boss + 3 rotating lock pins
        for (int hLayer = 2; hLayer >= 0; hLayer--)
        {
            byte hr = (byte)(76 + (2 - hLayer) * 32);
            byte hg = (byte)(124 + (2 - hLayer) * 36);
            byte hb = (byte)(184 + (2 - hLayer) * 30);
            DrawEllipseFill(buf, cx, cy - hLayer, 9, (int)MathF.Round(9 * tilt), hr, hg, hb);
        }
        DrawEllipseOutline(buf, cx, cy - 2, 9, (int)MathF.Round(9 * tilt), 210, 244, 255);
        DrawEllipseFill(buf, cx, cy - 2, 3, 2, 20, 34, 68);
        for (int i = 0; i < 3; i++)
        {
            double a = angle + 0.52 + i * (Math.PI * 2.0 / 3.0);
            int px = cx + (int)Math.Round(Math.Cos(a) * 6.0);
            int py = cy - 2 + (int)Math.Round(Math.Sin(a) * 6.0 * tilt);
            buf.SetPixel(px, py, 240, 252, 255);
            buf.SetPixel(px, py + 1, 90, 140, 195);
        }
        _ = invRim2; _ = invTape2; _ = invHub2;
    }

    static void DrawEllipseFill(RgbaBuffer b, int cx, int cy, int rx, int ry, byte r, byte g, byte bl)
    {
        if (rx <= 0 || ry <= 0) return;
        float irx2 = 1f / (rx * rx), iry2 = 1f / (ry * ry);
        for (int y = -ry; y <= ry; y++)
            for (int x = -rx; x <= rx; x++)
                if (x * x * irx2 + y * y * iry2 <= 1.0f)
                    b.SetPixel(cx + x, cy + y, r, g, bl);
    }

    static void DrawEllipseOutline(RgbaBuffer b, int cx, int cy, int rx, int ry, byte r, byte g, byte bl)
    {
        int steps = Math.Max(32, (rx + ry) * 4);
        for (int i = 0; i < steps; i++)
        {
            double a = i * (Math.PI * 2.0 / steps);
            b.SetPixel(cx + (int)Math.Round(Math.Cos(a) * rx), cy + (int)Math.Round(Math.Sin(a) * ry), r, g, bl);
        }
    }

    /// <summary>Draws an animated scanline hologram portrait of the active journal speaker (Finch, Iyo, or Cat-Lon).</summary>
    static void DrawHologram(RgbaBuffer b, string id, int x0, int y0, int w, int h, double t, bool playing)
    {
        // Deep holo-bay chamber + glowing projector emitter pad at bottom
        DrawRect(b, x0, y0, w, h, 8, 16, 48);
        DrawBox(b, x0, y0, w, h, 70, 175, 240);

        int cx = x0 + w / 2;
        int baseY = y0 + h - 8;
        // Emitter pad + upward projection light cone
        DrawRect(b, cx - 26, baseY, 52, 5, 45, 130, 200);
        DrawRect(b, cx - 18, baseY + 1, 36, 3, 120, 245, 255);
        for (int dy = 1; dy < h - 14; dy += 2)
        {
            int py = baseY - dy;
            int halfW = Math.Min(w / 2 - 4, 18 + dy / 3);
            byte glow = (byte)Math.Clamp(22 + (h - dy) / 5, 12, 46);
            for (int x = cx - halfW; x <= cx + halfW; x += 2)
                b.SetPixel(x, py, (byte)(glow / 3), glow, (byte)Math.Min(255, glow * 2 + 28));
        }

        // Flicker & Cat-Lon CPU glitch horizontal tear
        bool isCat = id.Equals("catlon", StringComparison.OrdinalIgnoreCase);
        bool isIyo = id.Equals("iyo", StringComparison.OrdinalIgnoreCase);
        double pulse = playing ? 0.85 + 0.15 * Math.Sin(t * 11.0) : 0.65;
        bool glitchFrame = playing && ((isCat && Math.Sin(t * 19.3) > 0.72) || (isIyo && Math.Sin(t * 13.7) > 0.90));
        int glitchShift = glitchFrame ? (int)Math.Round(Math.Sin(t * 97.0) * (isCat ? 6.0 : 2.5)) : 0;

        byte hr = (byte)(isCat ? (glitchFrame ? 255 : 130) : (isIyo ? 85 : 95));
        byte hg = (byte)Math.Clamp((int)((isCat ? 215 : 235) * pulse), 90, 255);
        byte hb = (byte)Math.Clamp((int)(255 * pulse), 140, 255);
        byte er = isCat ? (byte)255 : (byte)160;
        byte eg = isCat ? (byte)85 : (byte)255;
        byte eb = isCat ? (byte)65 : (byte)220;

        int headY = y0 + 38 + (playing ? (int)Math.Round(Math.Sin(t * 3.2) * 1.5) : 0);
        int hx = cx + glitchShift;

        // Priority 1: Live rotating 3D voxel hologram bust (tapes\holo_<id>.nvox) with real Z-buffer, bevelled voxels & scanlines!
        if (TapePlayer.GetVoxelBust(id) is { } vox)
        {
            DrawVoxelBust(b, vox, x0, y0, w, h, baseY, t, playing, isCat, glitchFrame, glitchShift, pulse);
            return;
        }

        // Priority 2: 96x96 pixel-art hologram PNG fallback
        if (TapePlayer.GetHologram(id) is { } sheet && sheet.Width > 0 && sheet.Height > 0)
        {
            int dstW = Math.Min(sheet.Width, w - 4);
            int dstH = Math.Min(sheet.Height, h - 10);
            int sx0 = x0 + (w - dstW) / 2;
            int sy0 = y0 + (h - 8 - dstH);
            int tearY = y0 + 14 + (int)((t * 55.0) % Math.Max(1, dstH - 16));
            int bob = playing ? (int)Math.Round(Math.Sin(t * 2.8) * 1.0) : 0;
            for (int y = 0; y < dstH; y++)
            {
                int py = sy0 + y + bob;
                if (py <= y0 + 1 || py >= baseY) continue;
                int rowShift = (glitchFrame && Math.Abs(py - tearY) < (isCat ? 10 : 4)) ? glitchShift : 0;
                float scanDim = (py & 1) == 0 ? 1.0f : 0.78f;
                int srcY = y * sheet.Height / dstH;
                for (int x = 0; x < dstW; x++)
                {
                    int srcX = x * sheet.Width / dstW;
                    int idx = (srcY * sheet.Width + srcX) * 4;
                    byte r = sheet.Pixels[idx], g = sheet.Pixels[idx + 1], bl = sheet.Pixels[idx + 2], a = sheet.Pixels[idx + 3];
                    // Black-key out the solid black background so the emitter light cone shines cleanly behind the bust
                    int luma = (r * 3 + g * 5 + bl * 2) / 10;
                    if (a < 32 || luma < 14) continue;
                    int px = sx0 + x + rowShift;
                    if (px <= x0 + 1 || px >= x0 + w - 2) continue;
                    float mul = (float)pulse * scanDim;
                    byte outR = (byte)Math.Clamp((int)(r * mul), 0, 255);
                    byte outG = (byte)Math.Clamp((int)(g * mul), 0, 255);
                    byte outB = (byte)Math.Clamp((int)(bl * mul), 0, 255);
                    b.SetPixel(px, py, outR, outG, outB);
                }
            }
            int scanY2 = y0 + 2 + (int)((t * 42.0) % Math.Max(1, h - 4));
            for (int x = x0 + 2; x < x0 + w - 2; x += 2)
                b.SetPixel(x, scanY2, (byte)(isCat && glitchFrame ? 255 : 140), 245, 255);
            return;
        }

        if (isCat)
        {
            // Emperor Cat-Lon: heavy armored Second Empire Skeleton helm, angular crest, pauldrons, burning crimson optics
            DrawRect(b, cx - 34, baseY - 26, 68, 24, 30, 70, 120);
            DrawBox(b, cx - 34, baseY - 26, 68, 24, hr, hg, hb);
            DrawLine(b, cx - 34, baseY - 26, cx - 18, baseY - 34, hr, hg, hb);
            DrawLine(b, cx + 34, baseY - 26, cx + 18, baseY - 34, hr, hg, hb);
            // Neck hydraulics
            DrawRect(b, cx - 8, headY + 18, 4, 16, hr, hg, hb);
            DrawRect(b, cx + 4, headY + 18, 4, 16, hr, hg, hb);
            // Armored Skeleton skull + emperor horns/crest
            DrawRect(b, hx - 16, headY - 18, 32, 34, 28, 76, 130);
            DrawBox(b, hx - 16, headY - 18, 32, 34, hr, hg, hb);
            DrawLine(b, hx - 16, headY - 18, hx - 22, headY - 28, hr, hg, hb);
            DrawLine(b, hx + 16, headY - 18, hx + 22, headY - 28, hr, hg, hb);
            DrawLine(b, hx - 22, headY - 28, hx - 10, headY - 18, hr, hg, hb);
            DrawLine(b, hx + 22, headY - 28, hx + 10, headY - 18, hr, hg, hb);
            // Glowing crimson optical slit + jaw grill
            DrawRect(b, hx - 11, headY - 5, 22, 4, er, eg, eb);
            for (int gx = hx - 9; gx <= hx + 9; gx += 4)
                DrawLine(b, gx, headY + 6, gx, headY + 13, hr, hg, hb);
        }
        else if (isIyo)
        {
            // Iyo: sleek World's End Skeleton head, articulated neck, cold glowing visor optics
            DrawRect(b, cx - 26, baseY - 22, 52, 20, 22, 62, 112);
            DrawBox(b, cx - 26, baseY - 22, 52, 20, hr, hg, hb);
            DrawLine(b, cx - 6, headY + 17, cx - 6, baseY - 22, hr, hg, hb);
            DrawLine(b, cx + 6, headY + 17, cx + 6, baseY - 22, hr, hg, hb);
            DrawCircleFill(b, hx, headY - 2, 16, 20, 68, 120);
            DrawCircle(b, hx, headY - 2, 16, hr, hg, hb);
            DrawRect(b, hx - 10, headY + 8, 20, 9, 20, 68, 120);
            DrawBox(b, hx - 10, headY + 8, 20, 9, hr, hg, hb);
            // Twin cold glowing optical lenses
            DrawRect(b, hx - 9, headY - 5, 7, 4, er, eg, eb);
            DrawRect(b, hx + 2, headY - 5, 7, 4, er, eg, eb);
        }
        else
        {
            // Headmaster Finch: Western Hive Prince (tall sleek oval cranium, tapered chin, wide-set eyes, Machinist coat & spectacles)
            DrawRect(b, cx - 26, baseY - 22, 52, 20, 24, 68, 118);
            DrawBox(b, cx - 26, baseY - 22, 52, 20, hr, hg, hb);
            DrawLine(b, cx - 10, baseY - 22, cx, baseY - 8, hr, hg, hb);
            DrawLine(b, cx + 10, baseY - 22, cx, baseY - 8, hr, hg, hb);
            // Slender Hive Prince neck
            DrawRect(b, cx - 4, headY + 13, 8, 15, 26, 74, 126);
            DrawLine(b, cx - 4, headY + 13, cx - 4, baseY - 22, hr, hg, hb);
            DrawLine(b, cx + 4, headY + 13, cx + 4, baseY - 22, hr, hg, hb);
            // Tall domed Hive Prince cranium (smooth oval dome, tapered narrow jaw — no hammerhead!)
            DrawCircleFill(b, hx, headY - 8, 12, 28, 78, 132);
            DrawCircle(b, hx, headY - 8, 12, hr, hg, hb);
            DrawRect(b, hx - 9, headY - 6, 18, 14, 28, 78, 132);
            DrawLine(b, hx - 11, headY - 4, hx - 7, headY + 12, hr, hg, hb);
            DrawLine(b, hx + 11, headY - 4, hx + 7, headY + 12, hr, hg, hb);
            DrawLine(b, hx - 7, headY + 12, hx + 7, headY + 12, hr, hg, hb);
            // Subtle Hive Prince brow ridges + large expressive eyes behind round Machinist spectacles
            DrawLine(b, hx - 8, headY - 14, hx - 3, headY - 18, hr, hg, hb);
            DrawLine(b, hx + 8, headY - 14, hx + 3, headY - 18, hr, hg, hb);
            DrawCircle(b, hx - 5, headY - 2, 4, er, eg, eb);
            DrawCircle(b, hx + 5, headY - 2, 4, er, eg, eb);
            DrawLine(b, hx - 1, headY - 2, hx + 1, headY - 2, er, eg, eb);
        }

        // Hologram CRT scanline overlay + rolling scan bar
        int scanY = y0 + 2 + (int)((t * 42.0) % Math.Max(1, h - 4));
        for (int y = y0 + 2; y < y0 + h - 2; y += 2)
            for (int x = x0 + 2; x < x0 + w - 2; x += 2)
                if (y == scanY || y == scanY + 1)
                    b.SetPixel(x, y, (byte)(isCat && glitchFrame ? 255 : 140), 245, 255);
    }

    [ThreadStatic] static float[]? s_holoZ;

    static void DrawVoxelBust(RgbaBuffer b, VoxelBust vox, int x0, int y0, int w, int h, int baseY,
        double t, bool playing, bool isCat, bool glitchFrame, int glitchShift, double pulse)
    {
        int zLen = w * h;
        if (s_holoZ is null || s_holoZ.Length < zLen) s_holoZ = new float[zLen];
        Array.Fill(s_holoZ, float.MaxValue, 0, zLen);

        // Smooth oscillating 3D hero view (±32° left/right so the face & armor stay iconic while turning in 3D)
        float yaw = playing ? MathF.Sin((float)t * 0.65f + 0.45f) * 0.56f : 0.24f;
        float pitch = 0.08f;
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);

        // Normalized directional key light (upper-front-left, camera sits on +Z looking toward -Z)
        const float lx = -0.35f, ly = 0.58f, lz = 0.73f;
        const float inv127 = 1.0f / 127.0f;

        float half = vox.Grid * 0.5f;
        float camDist = vox.Grid * 1.55f;
        float focal = MathF.Min(w, h - 10) * 1.52f;
        int centerX = x0 + w / 2;
        int centerY = y0 + (h - 8) / 2 + 2 + (playing ? (int)Math.Round(Math.Sin(t * 2.4) * 1.0) : 0);
        int tearY = y0 + 16 + (int)((t * 55.0) % Math.Max(1, h - 28));
        float fPulse = (float)pulse;

        var data = vox.Data;
        int count = vox.Count;
        for (int i = 0; i < count; i++)
        {
            int o = i * 7;
            // Transform surface normal to view space first (+Z faces the camera)
            float nx = (sbyte)data[o + 3] * inv127;
            float ny = (sbyte)data[o + 4] * inv127;
            float nz = (sbyte)data[o + 5] * inv127;

            float rnx = nx * cy + nz * sy;
            float rnz0 = -nx * sy + nz * cy;
            float rny = ny * cp - rnz0 * sp;
            float rnz = ny * sp + rnz0 * cp;
            if (rnz < -0.18f) continue;

            float vx = data[o] - half;
            float vy = data[o + 1] - half;
            float vz = data[o + 2] - half;

            float rx = vx * cy + vz * sy;
            float rz0 = -vx * sy + vz * cy;
            float ry = vy * cp - rz0 * sp;
            float rz = camDist - (vy * sp + rz0 * cp); // +Z is closer to camera (smaller rz wins Z-test)
            if (rz <= 2f) continue;

            float invZ = focal / rz;
            int sx = centerX + (int)MathF.Round(rx * invZ);
            int syPx = centerY - (int)MathF.Round(ry * invZ);
            if (glitchFrame && Math.Abs(syPx - tearY) < (isCat ? 10 : 4)) sx += glitchShift;
            if (sx <= x0 + 1 || sx >= x0 + w - 2 || syPx <= y0 + 1 || syPx >= baseY) continue;

            byte meta = data[o + 6];
            float ao = (meta & 63) / 63f;
            bool accent = (meta & 64) != 0;

            // True holographic shader: AO-sculpted key light + electric Fresnel rim glow
            float diff = MathF.Max(0f, rnx * lx + rny * ly + rnz * lz);
            float ndv = Math.Clamp(rnz, 0f, 1f);
            float rim = MathF.Pow(1.0f - ndv, 2.0f);
            float depthCue = Math.Clamp(1.14f - (rz - (camDist - half)) / (vox.Grid * 1.40f), 0.35f, 1.06f);
            float lum = (0.18f + 0.66f * diff * ao + 0.74f * rim) * depthCue * fPulse;
            lum = Math.Clamp(lum, 0.10f, 1.35f);

            byte cr, cg, cb;
            if (accent && isCat)
            {
                cr = 255; cg = 65; cb = 50;
            }
            else if (accent)
            {
                float hi = Math.Clamp(lum * 1.25f, 0.35f, 1.3f);
                cr = (byte)Math.Clamp((int)(145 * hi), 60, 240);
                cg = (byte)Math.Clamp((int)(245 * hi), 140, 255);
                cb = 255;
            }
            else
            {
                // Deep holo-blue shadows -> electric cyan midtones -> icy white-cyan Fresnel rim highlights
                float rimWhite = MathF.Max(0f, lum - 0.72f) * 1.45f;
                cr = (byte)Math.Clamp((int)(24 * lum + 185 * rimWhite), 10, 240);
                cg = (byte)Math.Clamp((int)(195 * lum + 85 * rimWhite), 38, 255);
                cb = (byte)Math.Clamp((int)(255 * MathF.Min(1.0f, lum * 1.18f)), 72, 255);
            }

            // Razor-sharp 1px center pixel at true Z, plus Z-biased +1x/+1y hole-fill so real surfels always win
            int lyPx = syPx - y0, lxPx = sx - x0;
            int zi = lyPx * w + lxPx;
            if (rz < s_holoZ[zi])
            {
                s_holoZ[zi] = rz;
                float scan = (syPx & 1) == 0 ? 1.0f : 0.84f;
                b.SetPixel(sx, syPx,
                    (byte)Math.Clamp((int)(cr * scan), 0, 255),
                    (byte)Math.Clamp((int)(cg * scan), 0, 255),
                    (byte)Math.Clamp((int)(cb * scan), 0, 255));
            }
            float fillZ = rz + 0.85f;
            if (sx + 1 < x0 + w - 2)
            {
                int ziR = zi + 1;
                if (fillZ < s_holoZ[ziR])
                {
                    s_holoZ[ziR] = fillZ;
                    float scan = (syPx & 1) == 0 ? 0.94f : 0.78f;
                    b.SetPixel(sx + 1, syPx,
                        (byte)Math.Clamp((int)(cr * scan), 0, 255),
                        (byte)Math.Clamp((int)(cg * scan), 0, 255),
                        (byte)Math.Clamp((int)(cb * scan), 0, 255));
                }
            }
            if (syPx + 1 < baseY)
            {
                int ziD = zi + w;
                if (fillZ < s_holoZ[ziD])
                {
                    s_holoZ[ziD] = fillZ;
                    float scan = ((syPx + 1) & 1) == 0 ? 0.94f : 0.78f;
                    b.SetPixel(sx, syPx + 1,
                        (byte)Math.Clamp((int)(cr * scan), 0, 255),
                        (byte)Math.Clamp((int)(cg * scan), 0, 255),
                        (byte)Math.Clamp((int)(cb * scan), 0, 255));
                }
            }
        }

        // Rolling CRT hologram scanline bar
        int scanY2 = y0 + 2 + (int)((t * 42.0) % Math.Max(1, h - 4));
        for (int x = x0 + 2; x < x0 + w - 2; x += 2)
            b.SetPixel(x, scanY2, (byte)(isCat && glitchFrame ? 255 : 140), 245, 255);
    }

    static void DrawRect(RgbaBuffer b, int x0, int y0, int w, int h, byte r, byte g, byte bl)
    {
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
                b.SetPixel(x, y, r, g, bl);
    }

    static void DrawBox(RgbaBuffer b, int x0, int y0, int w, int h, byte r, byte g, byte bl)
    {
        for (int x = x0; x < x0 + w; x++) { b.SetPixel(x, y0, r, g, bl); b.SetPixel(x, y0 + h - 1, r, g, bl); }
        for (int y = y0; y < y0 + h; y++) { b.SetPixel(x0, y, r, g, bl); b.SetPixel(x0 + w - 1, y, r, g, bl); }
    }

    static void DrawCircleFill(RgbaBuffer b, int cx, int cy, int rad, byte r, byte g, byte bl)
    {
        int r2 = rad * rad;
        for (int y = -rad; y <= rad; y++)
            for (int x = -rad; x <= rad; x++)
                if (x * x + y * y <= r2) b.SetPixel(cx + x, cy + y, r, g, bl);
    }

    static void DrawCircle(RgbaBuffer b, int cx, int cy, int rad, byte r, byte g, byte bl)
    {
        int steps = Math.Max(24, rad * 6);
        for (int i = 0; i < steps; i++)
        {
            double a = i * (Math.PI * 2.0 / steps);
            b.SetPixel(cx + (int)Math.Round(Math.Cos(a) * rad), cy + (int)Math.Round(Math.Sin(a) * rad), r, g, bl);
        }
    }

    static void DrawLine(RgbaBuffer b, int x0, int y0, int x1, int y1, byte r, byte g, byte bl)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            b.SetPixel(x0, y0, r, g, bl);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
