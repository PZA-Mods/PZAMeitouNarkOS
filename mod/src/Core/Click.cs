// PZA's NarkOS: the mouse on the CRT, game-free. Author: PZA. Licence: GPLv3 or later.
// User 2026-12-05: "my mouse should work on all the items on the terminal". A click on the glass is turned into a text cell the way the CRT
// shader draws it (CrtMap: the same barrel curve and margins, so a click lands on the letter it hits); the shell then runs what was clicked
// (Shell.Click): a row of an open menu runs that row, its footer's n / p / q page and leave, a program's or a built-in's name anywhere on the
// screen (help, ls, an old prompt line) runs it. Hidden programs never run from a click.
namespace PZA.NarkOS.Core;

public static class CrtMap
{
    /// <summary>The text margins of the glass (CrtShader's MARGIN): keep them in step.</summary>
    public const float MarginX = 0.085f, MarginY = 0.055f;

    /// <summary>The text cell under a point of the glass, (gx, gy) each -1..1 across the glass, y down (screen pixels' way); k the barrel
    /// curvature (0 for flat glass). Null off the text area or for a value that is not a number.</summary>
    public static (int Col, int Row)? CellAt(float gx, float gy, float k)
    {
        if (TextAt(gx, gy, k) is not { } t) return null;
        int col = Math.Clamp((int)(t.X * Screen.Cols), 0, Screen.Cols - 1), row = Math.Clamp((int)(t.Y * Screen.Rows), 0, Screen.Rows - 1);
        return (col, row);
    }

    /// <summary>The point of the glass as a place in the framebuffer (0..1 across and down it), or null off the text area. The frame sits
    /// FrameBuffer.Left, Top text pixels in, Width x Height at Scale.</summary>
    public static (float U, float V)? FrameAt(float gx, float gy, float k)
    {
        if (TextAt(gx, gy, k) is not { } t) return null;
        float u = (t.X * Screen.Cols * 6 - FrameBuffer.Left) / (FrameBuffer.Width * FrameBuffer.Scale);
        float v = (t.Y * Screen.Rows * 10 - FrameBuffer.Top) / (FrameBuffer.Height * FrameBuffer.Scale);
        return u is >= 0f and < 1f && v is >= 0f and < 1f ? (u, v) : null;
    }

    static (float X, float Y)? TextAt(float gx, float gy, float k)
    {
        if (!float.IsFinite(gx) || !float.IsFinite(gy) || !float.IsFinite(k) || MathF.Abs(gx) > 1f || MathF.Abs(gy) > 1f) return null;
        k = Math.Clamp(k, 0f, 1f);
        // the shader: g in -1..1 with y up, c = g (1 + k |g|^2) / (1 + k / 2), t = c (1, -1) / 2 + 1/2 (y 0 the top row)
        float yUp = -gy;
        float r2 = gx * gx + yUp * yUp;
        float cx = gx * (1f + k * r2) / (1f + k * 0.5f), cy = yUp * (1f + k * r2) / (1f + k * 0.5f);
        float tx = cx * 0.5f + 0.5f, ty = -cy * 0.5f + 0.5f;
        tx = (tx - MarginX) / (1f - 2f * MarginX);
        ty = (ty - MarginY) / (1f - 2f * MarginY);
        if (tx < 0f || tx >= 1f || ty < 0f || ty >= 1f) return null;
        return (tx, ty);
    }
}

public sealed partial class Shell
{
    public long Clicks { get; private set; }

    static bool WordChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-';

    /// <summary>The word (a program name's letters) under column <paramref name="col"/> of <paramref name="line"/>, "" on a space.</summary>
    public static string WordAt(string line, int col)
    {
        if (string.IsNullOrEmpty(line) || col < 0 || col >= line.Length || !WordChar(line[col])) return "";
        int a = col, b = col;
        while (a > 0 && WordChar(line[a - 1])) a--;
        while (b + 1 < line.Length && WordChar(line[b + 1])) b++;
        return line[a..(b + 1)];
    }

    bool Clickable(string name) => name.Length > 0 && (IsBuiltIn(name) || _programs.TryGetValue(name, out var p) && !p.Hidden);

    /// <summary>Inside a session (a game): what a click on column <paramref name="col"/> of <paramref name="line"/> types. A line with [Enter] in it
    /// types an empty line (continue); a numbered option ("1  Fight    2  Run") types its number: the option's marker is a one or two digit
    /// number (or a lone q: "q  Save and quit"), two spaces and a word, at the start of the line or after three spaces, and its reach is up to the next marker; the words done,
    /// again, q and quit type themselves. Null when nothing there is clickable (a number in a sentence is not an option).</summary>
    public static string? SessionPick(string? line, int col)
    {
        if (string.IsNullOrEmpty(line) || col < 0 || col >= line.Length) return null;
        if (line.Contains("[Enter]", StringComparison.Ordinal)) return "";
        var marks = new List<(int At, string Key)>();
        for (int i = 0; i < line.Length; i++)
        {
            bool qRow = line[i] == 'q';
            if (!(qRow || char.IsAsciiDigit(line[i])) || (i > 0 && char.IsAsciiDigit(line[i - 1]))) continue;
            int e = i + 1;
            if (!qRow && e < line.Length && char.IsAsciiDigit(line[e])) e++;
            if (e + 2 >= line.Length || line[e] != ' ' || line[e + 1] != ' ' || line[e + 2] == ' ') continue;
            int lead = 0;
            while (i - lead - 1 >= 0 && line[i - lead - 1] == ' ') lead++;
            if (i - lead != 0 && lead < 3) continue;
            marks.Add((i, line[i..e]));
        }
        for (int k = 0; k < marks.Count; k++)
        {
            int to = k + 1 < marks.Count ? marks[k + 1].At : line.Length;
            if (col >= marks[k].At && col < to) return marks[k].Key;
        }
        string word = WordAt(line, col).ToLowerInvariant();
        return word is "done" or "again" or "q" or "quit" ? word : null;
    }

    /// <summary>A click on cell (col, row) of the drawn screen <paramref name="s"/>: runs what is there and returns what it ran (the line
    /// as typed), or null when nothing there is clickable. The status bar and the prompt line do nothing.</summary>
    public string? Click(Screen s, int col, int row)
    {
        if (s is null || row <= 0 || row >= Screen.Rows - 1 || col < 0 || col >= Screen.Cols) return null;
        string line = s.Text().Split('\n')[row];
        if (ActiveSession is not null)
        {
            if (SessionPick(line, col) is not { } sp) return null;
            Clicks++;
            Submit(sp);
            return sp;
        }
        string word = WordAt(line, col);
        string? pick = null;
        if (ActiveMenu is { } menu)
        {
            // a menu row: "  12 Label  [state]" (the key right-aligned in four columns, then a space)
            string key = line.Length > 4 && line[4] == ' ' ? line[..4].Trim() : "";
            if (key.Length > 0 && menu.HasKey(key)) pick = key;
            else if (word is "n" or "p" or "q") pick = word;
            if (pick is null) return null;
        }
        else
        {
            if (Clickable(word)) pick = word;
            else if (line.StartsWith("  ", StringComparison.Ordinal) && Clickable(WordAt(line, 2))) pick = WordAt(line, 2);   // help's "  name  about"
            if (pick is null) return null;
        }
        Clicks++;
        Submit(pick);
        return pick;
    }
}
