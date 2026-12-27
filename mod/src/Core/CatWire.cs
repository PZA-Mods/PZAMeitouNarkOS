// PZA's NarkOS: CATWIRE.EXE — NarkoNet cat-transfer & clearinghouse terminal (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
// Integrates with live faction cats / SupplyLines / external banking mods when present, and persists wire receipts in NarkSave.
using System.Text;

namespace PZA.NarkOS.Core;

public sealed record CatWireEntry(string From, string To, int Amount, int Fee, string Note);

public sealed class CatWireLedger
{
    public const string SaveKey = "catwire";
    public const int MaxEntries = 48, MaxField = 24, MaxNote = 64;
    const uint Magic = 0x57544143; // "CATW"
    const byte Version = 1;

    readonly List<CatWireEntry> _entries = [];
    public IReadOnlyList<CatWireEntry> Entries => _entries;

    public void Clear() => _entries.Clear();

    public IEnumerable<Line> Run(
        OperatorAuth auth,
        IReadOnlyList<string> args,
        Func<int?> getBalance,
        Func<string, int, int, (bool Ok, string Msg)>? executeTransfer = null,
        Action? onChanged = null,
        Action<string, string>? onGurglerScam = null)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        int? bal = getBalance();

        if (sub is "" or "status" or "bal" or "balance")
        {
            var outp = new List<Line>
            {
                new(new string('-', Screen.Cols), Ink.Dim),
                new("CATWIRE.EXE  //  NARKONET CLEARINGHOUSE v1.0", Ink.Bright),
                new(Cut($"  OPERATOR:  {auth.OperatorName,-18}  FEE: 2% Traders Guild", Screen.Cols), Ink.Normal),
                new(bal is { } c
                    ? $"  TREASURY:  {c:N0} cats  [LINKED]"
                    : "  TREASURY:  (offline / demo balance)", bal is not null ? Ink.Bright : Ink.Dim),
                new($"  LEDGER:    {_entries.Count} wire transfer(s) recorded", Ink.Dim),
            };
            foreach (var e in _entries.TakeLast(4))
                outp.Add(new(Cut($"  -> {e.To,-12} {e.Amount,8:N0}c (+{e.Fee}c) {e.Note}", Screen.Cols), Ink.Normal));
            outp.Add(new("usage: catwire wire <to> <cats> | catwire ledger | clear", Ink.Dim));
            return outp;
        }

        if (sub is "ledger" or "history" or "log" or "ls")
        {
            var outp = new List<Line>
            {
                new(new string('-', Screen.Cols), Ink.Dim),
                new($"CATWIRE LEDGER  //  {_entries.Count} TRANSFER(S)", Ink.Bright),
            };
            if (_entries.Count == 0) outp.Add(new("  (no wire transfers recorded yet)", Ink.Dim));
            else
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    outp.Add(new(Cut($"  #{i + 1,-2} {e.From} -> {e.To}  {e.Amount:N0}c (fee {e.Fee}c)", Screen.Cols), Ink.Normal));
                }
            }
            return outp;
        }

        if (sub == "clear")
        {
            int n = _entries.Count;
            _entries.Clear();
            if (n > 0) onChanged?.Invoke();
            return [new($"catwire: cleared {n} local ledger receipt(s).", Ink.Dim)];
        }

        if (sub is "wire" or "send" or "pay")
        {
            if (args.Count < 3 || !int.TryParse(args[2], out int amount) || amount <= 0 || amount > 10_000_000)
                return [new("usage: catwire wire <recipient> <amount>  (e.g. catwire wire quin 500)", Ink.Dim)];

            string to = Clean(args[1], MaxField).ToUpperInvariant();
            if (to.Length == 0) return [new("catwire: recipient cannot be empty.", Ink.Inverse)];
            string from = Clean(auth.OperatorName, MaxField);
            if (from.Length == 0) from = "OUTPOST";

            int fee = Math.Max(1, (int)Math.Round(amount * 0.02));
            int total = amount + fee;
            if (bal is { } have && have < total)
                return [new($"CATWIRE REFUSED: need {total:N0}c ({amount:N0}c + {fee:N0}c fee), have {have:N0}c.", Ink.Inverse)];

            string note = "CLEARED";
            if (executeTransfer is not null)
            {
                var (ok, msg) = executeTransfer(to, amount, fee);
                if (!ok) return [new(Cut($"CATWIRE REFUSED: {msg}", Screen.Cols), Ink.Inverse)];
                if (!string.IsNullOrWhiteSpace(msg)) note = Clean(msg, MaxNote);
            }

            if (_entries.Count >= MaxEntries) _entries.RemoveAt(0);
            _entries.Add(new CatWireEntry(from, to, amount, fee, note));
            onChanged?.Invoke();

            bool gurgler = to.Contains("GURGLER", StringComparison.OrdinalIgnoreCase) || to.Contains("PRINCE", StringComparison.OrdinalIgnoreCase);
            if (gurgler) onGurglerScam?.Invoke(from, amount.ToString());

            var res = new List<Line>
            {
                new($"CATWIRE SENT: {amount:N0}c -> {to} (fee {fee:N0}c)", Ink.Bright),
                new(Cut($"  STATUS: {note}", Screen.Cols), Ink.Normal),
            };
            if (gurgler)
                res.Add(new("  [FISHMAN ISLE RECEIPT: GLURK! TREASURY STILL LOCKED!]", Ink.Inverse));
            return res;
        }

        return [new("usage: catwire | catwire wire <to> <cats> | catwire ledger", Ink.Dim)];
    }

    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(_entries.Count);
            foreach (var e in _entries)
            {
                w.Write(e.From);
                w.Write(e.To);
                w.Write(e.Amount);
                w.Write(e.Fee);
                w.Write(e.Note);
            }
        }
        return ms.ToArray();
    }

    public void LoadBytes(byte[]? raw)
    {
        _entries.Clear();
        if (raw is null || raw.Length < 9) return;
        try
        {
            using var ms = new MemoryStream(raw, false);
            using var r = new BinaryReader(ms, Encoding.UTF8, false);
            if (r.ReadUInt32() != Magic || r.ReadByte() != Version) return;
            int n = r.ReadInt32();
            if (n < 0 || n > MaxEntries) return;
            for (int i = 0; i < n; i++)
            {
                string fr = Clean(r.ReadString(), MaxField);
                string to = Clean(r.ReadString(), MaxField);
                int amt = r.ReadInt32();
                int fee = r.ReadInt32();
                string note = Clean(r.ReadString(), MaxNote);
                if (amt > 0 && fee >= 0 && to.Length > 0)
                    _entries.Add(new CatWireEntry(fr.Length > 0 ? fr : "OUTPOST", to, amt, fee, note));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _entries.Clear(); }
    }

    static string Clean(string? s, int max)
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
