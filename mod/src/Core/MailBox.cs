// PZA's NarkOS: Outpost-to-outpost messaging & misrouted dead-drop packets (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
using System.Text;

namespace PZA.NarkOS.Core;

public sealed record MailPacket(string From, string To, string Subject, string[] Body, int MinTier = 1, bool BuiltIn = false);

public sealed class MailBox
{
    public const string SaveKey = "mail";
    public const int MaxMessages = 64, MaxField = 32, MaxBody = 220;
    const uint Magic = 0x4C49414D; // "MAIL"
    const byte Version = 1;

    static readonly MailPacket[] s_deadDrops =
    [
        new(
            "IYO_DESK_02",
            "SCRAPHOUSE_QUIN",
            "RE: Finch Draft #412 [ENCRYPTED]",
            [
                "DEAD-DROP // MISROUTED PACKET  (World's End -> BDC)",
                "",
                "Quin -- Finch's field crew pulled three intact plates",
                "from the Floodlands. Two mention Obedience by name and",
                "one links the Stobe crater directly to Chitrin.",
                "",
                "I swapped the crates before morning inventory. Keep the",
                "Ashlands scrap off public ledgers. If the fleshlings",
                "piece together the First Extinction, World's End burns.",
                "                                    -- IYO_DESK_02",
            ],
            MinTier: 2,
            BuiltIn: true),
        new(
            "SCRAPHOUSE_QUIN",
            "GREY_RELAY",
            "Blue-Phosphor Logic Boards",
            [
                "DEAD-DROP // MISROUTED PACKET  (BDC -> Spring)",
                "",
                "Still pulling working Second Empire blue-phosphor CRT",
                "driver boards out of the Ashlands rim. Half of them still",
                "carry Iyo's stripped Waystation ROM until you jump pins",
                "4 and 9. Pass a stack to the Tech Hunters if they pay.",
                "                                -- SCRAPHOUSE_QUIN",
            ],
            MinTier: 1,
            BuiltIn: true),
        new(
            "GREY_RELAY",
            "OUTPOST_NET",
            "Spring Relay: Arach Bounty Anomaly",
            [
                "DEAD-DROP // BROADCAST  (Spring -> Outpost Wire)",
                "",
                "Shek Kingdom & United Cities both still hold 100,000c on",
                "the Bugmaster. Holy Nation bounty board lists 0c and no",
                "warrant at all. Nobody who enters Arach with a map comes",
                "back with their teeth. Keep patrols clear of the crater.",
                "                                     -- GREY_RELAY",
            ],
            MinTier: 1,
            BuiltIn: true),
        new(
            "PRINCE_GURGLER",
            "OUTPOST_NET",
            "URGENT: 1,000,000 CAT FORTUNE",
            [
                "NARKONET PRIORITY WIRE  (Fishman Isle -> Outpost)",
                "",
                "hello i am a prince from gurgler island",
                "i am the heir to a million cat fortune",
                "",
                "my father King Gurgler's vault is sealed by Traders Guild",
                "bureaucrats. send 500 cats processing fee ('mail send",
                "gurgler 500') to unlock your 50% share of 1,000,000c!",
                "                              -- PRINCE_GURGLER",
            ],
            MinTier: 1,
            BuiltIn: true),
    ];

    readonly List<MailPacket> _sent = [];

    public int SentCount => _sent.Count;
    public int TotalCount => s_deadDrops.Length + _sent.Count;

    public void ClearSent() => _sent.Clear();

    /// <summary>Ingest an incoming player-to-player NarkoNet mail packet in multiplayer.</summary>
    public void IngestRemote(string from, string to, string body)
    {
        string fr = Sanitize(from, MaxField);
        string dest = Sanitize(to, MaxField).ToUpperInvariant();
        string b = Sanitize(body, MaxBody);
        if (fr.Length == 0 || dest.Length == 0 || b.Length == 0) return;
        if (_sent.Count >= MaxMessages) _sent.RemoveAt(0);
        _sent.Add(new MailPacket(fr, dest, Cut(b, 28), Wrap(b, Screen.Cols - 2), 1, false));
    }

    public IEnumerable<Line> Run(OperatorAuth auth, IReadOnlyList<string> args, Action? onChanged = null, Action<string, string, string>? onSendRemote = null)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        if (sub is "" or "list" or "ls")
            return ListAll(auth);
        if (sub == "read")
        {
            if (args.Count < 2 || !int.TryParse(args[1], out int idx) || idx < 1 || idx > TotalCount)
                return [new($"mail: specify packet 1..{TotalCount} ('mail read 1')", Ink.Inverse)];
            return ReadOne(auth, idx);
        }
        if (sub == "send")
        {
            if (args.Count < 3)
                return [new("usage: mail send <outpost> <message>", Ink.Dim)];
            string to = Sanitize(args[1], MaxField);
            string body = Sanitize(string.Join(" ", args.Skip(2)), MaxBody);
            if (to.Length == 0 || body.Length == 0)
                return [new("mail: recipient and message cannot be empty.", Ink.Inverse)];
            string from = Sanitize(auth.OperatorName, MaxField);
            if (from.Length == 0) from = "OUTPOST";
            if (_sent.Count >= MaxMessages) _sent.RemoveAt(0);
            _sent.Add(new MailPacket(from, to.ToUpperInvariant(), Cut(body, 28), Wrap(body, Screen.Cols - 2), 1, false));
            onSendRemote?.Invoke(to.ToUpperInvariant(), from, body);
            if (to.Contains("gurgler", StringComparison.OrdinalIgnoreCase) || to.Contains("prince", StringComparison.OrdinalIgnoreCase))
            {
                if (_sent.Count >= MaxMessages) _sent.RemoveAt(0);
                _sent.Add(new MailPacket(
                    "PRINCE_GURGLER",
                    from.ToUpperInvariant(),
                    "RE: 1,000,000 CAT FORTUNE",
                    [
                        "GLURK! GLURK! THANK YOU GENEROUS LAND-DWELLER!",
                        "UNFORTUNATELY KING GURGLER'S VAULT STILL NEEDS ONE MORE",
                        "500 CATS HARBOR TAX. PLEASE WIRE AGAIN IMMEDIATELY!",
                    ],
                    1,
                    false));
            }
            onChanged?.Invoke();
            return
            [
                new($"PACKET QUEUED -> {to.ToUpperInvariant()} (NarkoNet wire)", Ink.Bright),
                new($"  \"{Cut(body, 52)}\"", Ink.Normal),
            ];
        }
        if (sub == "clear")
        {
            int n = _sent.Count;
            _sent.Clear();
            if (n > 0) onChanged?.Invoke();
            return [new($"mail: cleared {n} outpost message(s); dead-drop archive retained.", Ink.Dim)];
        }
        if (int.TryParse(sub, out int quick) && quick >= 1 && quick <= TotalCount)
            return ReadOne(auth, quick);
        return [new("usage: mail | mail read <n> | mail send <to> <msg> | mail clear", Ink.Dim)];
    }

    IEnumerable<Line> ListAll(OperatorAuth auth)
    {
        var outp = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new($"NARKOS MAIL RELAY  //  {TotalCount} PACKET(S)  [TIER {auth.Tier}]", Ink.Bright),
            new("  #  FROM             TO               SUBJECT", Ink.Dim),
        };
        for (int i = 0; i < TotalCount; i++)
        {
            var p = GetAt(i);
            bool locked = p.MinTier > auth.Tier;
            string tag = locked ? "[ENC] " : (p.BuiltIn ? "[DD]  " : "[TX]  ");
            string subj = locked ? "ENCRYPTED (handshake_brother)" : p.Subject;
            outp.Add(new(
                Cut($"{i + 1,2} {tag}{Pad(p.From, 15)} {Pad(p.To, 14)} {subj}", Screen.Cols),
                locked ? Ink.Dim : (p.BuiltIn ? Ink.Normal : Ink.Bright)));
        }
        outp.Add(new("usage: mail read <n>  |  mail send <outpost> <msg>", Ink.Dim));
        return outp;
    }

    IEnumerable<Line> ReadOne(OperatorAuth auth, int oneBased)
    {
        var p = GetAt(oneBased - 1);
        if (p.MinTier > auth.Tier)
        {
            return
            [
                new($"PACKET #{oneBased} ({p.From} -> {p.To}) -- ENCRYPTED", Ink.Inverse),
                new("ERR_CEREBRAL_OVERFLOW: handshake_brother key required.", Ink.Bright),
                new("0x49 0x59 0x4F 0x5F 0x52 0x45 0x44 0x41 0x43 0x54 0x00", Ink.Dim),
                new("Authenticate as a Skeleton or slot an AI Core / CPU.", Ink.Dim),
            ];
        }
        var outp = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new(Cut($"PACKET #{oneBased}: {p.From} -> {p.To}", Screen.Cols), Ink.Bright),
            new(Cut($"SUBJECT: {p.Subject}", Screen.Cols), Ink.Normal),
            new(new string('-', Screen.Cols), Ink.Dim),
        };
        foreach (var line in p.Body)
            outp.Add(new(Cut(line, Screen.Cols), Ink.Normal));
        return outp;
    }

    MailPacket GetAt(int i) => i < s_deadDrops.Length ? s_deadDrops[i] : _sent[i - s_deadDrops.Length];

    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        int count = Math.Min(_sent.Count, MaxMessages);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            var p = _sent[i];
            w.Write(Sanitize(p.From, MaxField));
            w.Write(Sanitize(p.To, MaxField));
            w.Write(Sanitize(string.Join(" ", p.Body), MaxBody));
        }
        w.Flush();
        return ms.ToArray();
    }

    public bool LoadBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 9) return false;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            if (r.ReadUInt32() != Magic) return false;
            if (r.ReadByte() != Version) return false;
            int count = r.ReadInt32();
            if (count < 0 || count > MaxMessages) return false;
            var loaded = new List<MailPacket>(count);
            for (int i = 0; i < count; i++)
            {
                string from = Sanitize(r.ReadString(), MaxField);
                string to = Sanitize(r.ReadString(), MaxField);
                string body = Sanitize(r.ReadString(), MaxBody);
                if (from.Length == 0) from = "OUTPOST";
                if (to.Length == 0) to = "WIRE";
                loaded.Add(new MailPacket(from, to, Cut(body, 28), Wrap(body, Screen.Cols - 2), 1, false));
            }
            _sent.Clear();
            _sent.AddRange(loaded);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    static string Sanitize(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        foreach (char c in s)
        {
            if (sb.Length >= max) break;
            if (c >= ' ' && c <= '~') sb.Append(c);
            else if (c is '\t' or '\n' or '\r') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    static string[] Wrap(string s, int width)
    {
        if (s.Length <= width) return [s];
        var lines = new List<string>();
        int pos = 0;
        while (pos < s.Length)
        {
            int take = Math.Min(width, s.Length - pos);
            if (pos + take < s.Length)
            {
                int sp = s.LastIndexOf(' ', pos + take, take);
                if (sp > pos) take = sp - pos;
            }
            lines.Add(s.Substring(pos, take).TrimEnd());
            pos += take;
            while (pos < s.Length && s[pos] == ' ') pos++;
        }
        return lines.Count > 0 ? lines.ToArray() : [""];
    }

    static string Pad(string s, int n) => s.Length >= n ? s[..n] : s + new string(' ', n - s.Length);
    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
