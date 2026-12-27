// PZA's NarkOS: NarkoNet outpost IRC/radio chat & multiplayer relay (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
using System.Text;

namespace PZA.NarkOS.Core;

public sealed record NarkoChatLine(string Channel, string From, string Text, long Seq);

/// <summary>Outpost-to-outpost NarkoNet IRC/chat log (works in single-player with ambient relays and syncs live in Meitou MP).</summary>
public sealed class NarkoNetHub
{
    public const int MaxMessages = 64, MaxChannel = 20, MaxFrom = 24, MaxText = 180;
    public static readonly string[] DefaultChannels = ["#outpost", "#traders", "#ashlands", "#gurgler"];

    readonly List<NarkoChatLine> _lines = [];
    long _nextSeq = 1;
    public string ActiveChannel { get; private set; } = "#outpost";

    public NarkoNetHub()
    {
        SeedAmbient();
    }

    public IReadOnlyList<NarkoChatLine> AllLines => _lines;

    void SeedAmbient()
    {
        if (_lines.Count > 0) return;
        AddLocal("#outpost", "RELAY_04", "NarkoNet uplink online. Type 'chat <msg>' to transmit.");
        AddLocal("#traders", "HUB_WIRE", "Caravan sighting: Traders Guild northbound out of Squin.");
        AddLocal("#ashlands", "IYO_DESK_02", "[CARRIER NOISE] -- sector 04 telemetry nominal.");
        AddLocal("#gurgler", "PRINCE_GURGLER", "hello i am a prince from gurgler island (check 'mail'!)");
    }

    public NarkoChatLine AddLocal(string channel, string from, string text)
    {
        string ch = CleanChannel(channel);
        string fr = Clean(from, MaxFrom);
        if (fr.Length == 0) fr = "OUTPOST";
        string tx = Clean(text, MaxText);
        if (tx.Length == 0) tx = "...";
        var line = new NarkoChatLine(ch, fr, tx, _nextSeq++);
        if (_lines.Count >= MaxMessages) _lines.RemoveAt(0);
        _lines.Add(line);
        return line;
    }

    /// <summary>Merge server-broadcast NarkoNet chat lines in multiplayer without duplicating already-seen messages.</summary>
    public void IngestRemote(IReadOnlyList<NarkoChatLine>? remote)
    {
        if (remote is null || remote.Count == 0) return;
        for (int i = 0; i < remote.Count; i++)
        {
            var r = remote[i];
            if (r is null || string.IsNullOrWhiteSpace(r.Text)) continue;
            bool dup = false;
            for (int k = 0; k < _lines.Count; k++)
            {
                var ex = _lines[k];
                if (ex.Seq == r.Seq && ex.Channel == r.Channel && ex.From == r.From && ex.Text == r.Text)
                {
                    dup = true;
                    break;
                }
            }
            if (!dup)
            {
                if (_lines.Count >= MaxMessages) _lines.RemoveAt(0);
                _lines.Add(r);
                if (r.Seq >= _nextSeq) _nextSeq = r.Seq + 1;
            }
        }
    }

    public IEnumerable<Line> RunCommand(OperatorAuth auth, IReadOnlyList<string> args, Action<string, string, string>? broadcast = null, bool isMultiplayer = false)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        if (sub is "" or "log" or "ls")
            return RenderChannel(args.Count > 1 ? CleanChannel(args[1]) : ActiveChannel, isMultiplayer);

        if (sub is "channels" or "chans" or "list")
        {
            var outp = new List<Line>
            {
                new(new string('-', Screen.Cols), Ink.Dim),
                new($"NARKONET CHANNELS  //  ACTIVE: {ActiveChannel}", Ink.Bright),
            };
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in DefaultChannels) counts[d] = 0;
            foreach (var l in _lines) counts[l.Channel] = counts.TryGetValue(l.Channel, out int c) ? c + 1 : 1;
            foreach (var kv in counts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                string mark = kv.Key.Equals(ActiveChannel, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
                outp.Add(new($" {mark} {kv.Key,-14} ({kv.Value} msg)", mark == "*" ? Ink.Bright : Ink.Normal));
            }
            outp.Add(new("usage: chat join <#chan> | chat <message> | chat clear", Ink.Dim));
            return outp;
        }

        if (sub is "join" or "j")
        {
            if (args.Count < 2) return [new("usage: chat join <#channel>", Ink.Dim)];
            ActiveChannel = CleanChannel(args[1]);
            return RenderChannel(ActiveChannel, isMultiplayer);
        }

        if (sub == "clear")
        {
            _lines.RemoveAll(l => l.Channel.Equals(ActiveChannel, StringComparison.OrdinalIgnoreCase));
            return [new($"narkonet: cleared {ActiveChannel}.", Ink.Dim)];
        }

        // Everything else (or 'chat say <msg>') transmits a live message to the active channel!
        string msg = sub is "say" or "send"
            ? Clean(string.Join(" ", args.Skip(1)), MaxText)
            : Clean(string.Join(" ", args), MaxText);
        if (msg.Length == 0)
            return [new("usage: chat <message>  |  chat join <#chan>  |  chat channels", Ink.Dim)];

        string from = Clean(auth.OperatorName, MaxFrom);
        if (from.Length == 0) from = "OUTPOST";
        AddLocal(ActiveChannel, from, msg);
        broadcast?.Invoke(ActiveChannel, from, msg);

        // Easter egg: talking in #gurgler gets a Fishman Prince reply!
        if (ActiveChannel.Equals("#gurgler", StringComparison.OrdinalIgnoreCase))
            AddLocal("#gurgler", "PRINCE_GURGLER", "GLURK! WIRE 500 CATS FEE TO UNLOCK 1,000,000 CAT FORTUNE!");

        return RenderChannel(ActiveChannel, isMultiplayer);
    }

    IEnumerable<Line> RenderChannel(string channel, bool isMultiplayer)
    {
        var outp = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new(Cut($"NARKONET IRC // {channel}  [{(isMultiplayer ? "MP LIVE" : "LOCAL RELAY")}]", Screen.Cols), Ink.Bright),
        };
        var matching = _lines.Where(l => l.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)).TakeLast(12).ToList();
        if (matching.Count == 0)
        {
            outp.Add(new("  (no traffic on this frequency yet)", Ink.Dim));
        }
        else
        {
            foreach (var m in matching)
            {
                string line = $"<{Cut(m.From, 12)}> {m.Text}";
                outp.Add(new(Cut(line, Screen.Cols), Ink.Normal));
            }
        }
        outp.Add(new("chat <msg> | chat join <#chan> | chat channels", Ink.Dim));
        return outp;
    }

    public static string CleanChannel(string? raw)
    {
        string s = Clean(raw, MaxChannel).ToLowerInvariant().Replace(" ", "");
        if (s.Length == 0) return "#outpost";
        return s[0] == '#' ? s : "#" + s;
    }

    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        foreach (char c in s)
        {
            if (sb.Length >= max) break;
            if (c >= ' ' && c <= '~') sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
