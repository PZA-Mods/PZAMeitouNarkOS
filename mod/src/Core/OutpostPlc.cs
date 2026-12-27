// PZA's NarkOS: Outpost Redstone ('plc') — programmable background gate/alarm/curfew automation rules (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
using System.Text;

namespace PZA.NarkOS.Core;

public enum PlcTrigger : byte { ContactNear = 0, AllClear = 1, Dusk = 2, Dawn = 3 }
public enum PlcAction : byte { CloseGates = 0, OpenGates = 1, LockGates = 2, UnlockGates = 3, Alarm = 4 }

public sealed class PlcRule
{
    public int Id;
    public bool Enabled = true;
    public PlcTrigger Trigger;
    public float Param; // metres for ContactNear (e.g. 45m), hour for Dusk/Dawn (e.g. 20 / 6)
    public PlcAction Action;
    public double LastFiredSec = -9999;
    public bool WasActive;
}

/// <summary>Programmable Logic Controller ("Outpost Redstone") evaluated at ~1 Hz against live outpost sensors.</summary>
public sealed class OutpostPlc
{
    public const string SaveKey = "plc";
    public const int MaxRules = 16, MaxLog = 32;
    const uint Magic = 0x31434C50; // "PLC1"
    const byte Version = 1;

    readonly List<PlcRule> _rules = [];
    readonly List<string> _log = [];
    int _nextId = 1;

    public IReadOnlyList<PlcRule> Rules => _rules;
    public IReadOnlyList<string> LogLines => _log;

    public void Clear() { _rules.Clear(); _log.Clear(); _nextId = 1; }

    public int AddRule(PlcTrigger trigger, float param, PlcAction action, bool enabled = true)
    {
        if (_rules.Count >= MaxRules) return -1;
        var r = new PlcRule { Id = _nextId++, Enabled = enabled, Trigger = trigger, Param = param, Action = action };
        _rules.Add(r);
        return r.Id;
    }

    public void LoadDefensePreset()
    {
        _rules.Clear();
        _nextId = 1;
        AddRule(PlcTrigger.ContactNear, 45f, PlcAction.CloseGates);
        AddRule(PlcTrigger.ContactNear, 45f, PlcAction.Alarm);
        AddRule(PlcTrigger.Dusk, 20f, PlcAction.LockGates);
        AddRule(PlcTrigger.Dawn, 6f, PlcAction.OpenGates);
    }

    /// <summary>Evaluate all enabled rules on rising edge with 15s cooldown. Invokes onFire(rule, summary) when a rule fires.</summary>
    public int Evaluate(double nowSec, double gameHour, float? nearestContactM, int contactCount, Action<PlcAction, string> onFire)
    {
        if (!double.IsFinite(nowSec)) return 0;
        double hourOfDay = double.IsFinite(gameHour) ? ((gameHour % 24.0) + 24.0) % 24.0 : 12.0;
        int fired = 0;

        for (int i = 0; i < _rules.Count; i++)
        {
            var r = _rules[i];
            if (!r.Enabled) { r.WasActive = false; continue; }

            bool active = r.Trigger switch
            {
                PlcTrigger.ContactNear => contactCount > 0 && nearestContactM is { } d && d <= r.Param,
                PlcTrigger.AllClear    => contactCount == 0,
                PlcTrigger.Dusk        => hourOfDay >= r.Param && hourOfDay < r.Param + 1.0,
                PlcTrigger.Dawn        => hourOfDay >= r.Param && hourOfDay < r.Param + 1.0,
                _ => false,
            };

            if (active && !r.WasActive && (nowSec - r.LastFiredSec) >= 15.0)
            {
                r.LastFiredSec = nowSec;
                string desc = $"PLC #{r.Id}: {FmtTrigger(r)} -> {FmtAction(r.Action)}";
                if (_log.Count >= MaxLog) _log.RemoveAt(0);
                _log.Add(desc);
                onFire(r.Action, desc);
                fired++;
            }
            r.WasActive = active;
        }
        return fired;
    }

    public IEnumerable<Line> RunCommand(IReadOnlyList<string> args, Action? onChanged = null)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        if (sub is "" or "list" or "ls" or "status")
        {
            var outp = new List<Line>
            {
                new(new string('-', Screen.Cols), Ink.Dim),
                new($"OUTPOST PLC (REDSTONE)  //  {_rules.Count} RULE(S)", Ink.Bright),
            };
            if (_rules.Count == 0)
            {
                outp.Add(new("  (no rules -- try 'plc preset defense')", Ink.Dim));
            }
            else
            {
                foreach (var r in _rules)
                {
                    string st = r.Enabled ? "[ON ]" : "[OFF]";
                    outp.Add(new(Cut($"  #{r.Id,-2} {st} IF {FmtTrigger(r),-16} -> {FmtAction(r.Action)}", Screen.Cols),
                        r.Enabled ? Ink.Normal : Ink.Dim));
                }
            }
            if (_log.Count > 0)
            {
                outp.Add(new("  RECENT TRIGGERS:", Ink.Bright));
                foreach (var l in _log.TakeLast(3))
                    outp.Add(new(Cut("    " + l, Screen.Cols), Ink.Dim));
            }
            outp.Add(new("plc preset defense | plc add <trig> <act> | on/off/rm <id>", Ink.Dim));
            return outp;
        }

        if (sub == "preset")
        {
            LoadDefensePreset();
            onChanged?.Invoke();
            return
            [
                new("PLC: loaded DEFENSE preset (4 outpost automation rules).", Ink.Bright),
                new("  contact <45m -> close gates + alarm; dusk -> lock; dawn -> open", Ink.Normal),
            ];
        }

        if (sub == "add")
        {
            // plc add contact 45 close_gates  |  plc add dusk lock_gates  |  plc add clear open_gates
            if (args.Count < 3)
                return [new("usage: plc add <contact <m>|clear|dusk|dawn> <close_gates|open_gates|lock_gates|alarm>", Ink.Dim)];
            string tStr = args[1].ToLowerInvariant();
            PlcTrigger trig;
            float param;
            int actIdx = 2;
            if (tStr is "contact" or "hostile" or "raid")
            {
                trig = PlcTrigger.ContactNear;
                if (args.Count >= 4 && float.TryParse(args[2], out float m) && m is >= 5f and <= 300f)
                { param = m; actIdx = 3; }
                else { param = 45f; actIdx = 2; }
            }
            else if (tStr == "clear") { trig = PlcTrigger.AllClear; param = 0f; }
            else if (tStr == "dusk") { trig = PlcTrigger.Dusk; param = 20f; }
            else if (tStr == "dawn") { trig = PlcTrigger.Dawn; param = 6f; }
            else return [new($"plc: unknown trigger '{tStr}' (contact, clear, dusk, dawn)", Ink.Inverse)];

            if (actIdx >= args.Count || !TryParseAction(args[actIdx], out var act))
                return [new("plc: unknown action (close_gates, open_gates, lock_gates, unlock_gates, alarm)", Ink.Inverse)];

            int id = AddRule(trig, param, act);
            if (id < 0) return [new($"plc: max {MaxRules} rules reached.", Ink.Inverse)];
            onChanged?.Invoke();
            var r = _rules[^1];
            return [new($"PLC ADDED #{id}: IF {FmtTrigger(r)} -> {FmtAction(r.Action)}", Ink.Bright)];
        }

        if (sub is "on" or "enable" or "off" or "disable" or "rm" or "del")
        {
            if (args.Count < 2 || !int.TryParse(args[1], out int id))
                return [new($"usage: plc {sub} <id>", Ink.Dim)];
            int idx = _rules.FindIndex(r => r.Id == id);
            if (idx < 0) return [new($"plc: unknown rule #{id}", Ink.Inverse)];
            if (sub is "rm" or "del")
            {
                _rules.RemoveAt(idx);
                onChanged?.Invoke();
                return [new($"plc: removed rule #{id}.", Ink.Dim)];
            }
            _rules[idx].Enabled = sub is "on" or "enable";
            onChanged?.Invoke();
            return [new($"plc: rule #{id} is now {(_rules[idx].Enabled ? "ON" : "OFF")}.", Ink.Bright)];
        }

        if (sub == "clear")
        {
            int n = _rules.Count;
            Clear();
            if (n > 0) onChanged?.Invoke();
            return [new($"plc: cleared {n} rule(s).", Ink.Dim)];
        }

        return [new("usage: plc | plc preset defense | plc add ... | plc on/off/rm <id>", Ink.Dim)];
    }

    static bool TryParseAction(string s, out PlcAction act)
    {
        switch (s.Trim().ToLowerInvariant())
        {
            case "close" or "close_gates" or "closegates": act = PlcAction.CloseGates; return true;
            case "open" or "open_gates" or "opengates": act = PlcAction.OpenGates; return true;
            case "lock" or "lock_gates" or "lockgates": act = PlcAction.LockGates; return true;
            case "unlock" or "unlock_gates" or "unlockgates": act = PlcAction.UnlockGates; return true;
            case "alarm" or "beep" or "alert": act = PlcAction.Alarm; return true;
            default: act = default; return false;
        }
    }

    public static string FmtTrigger(PlcRule r) => r.Trigger switch
    {
        PlcTrigger.ContactNear => $"contact < {r.Param:0}m",
        PlcTrigger.AllClear    => "perimeter clear",
        PlcTrigger.Dusk        => $"dusk ({r.Param:00}:00)",
        PlcTrigger.Dawn        => $"dawn ({r.Param:00}:00)",
        _ => "?",
    };

    public static string FmtAction(PlcAction a) => a switch
    {
        PlcAction.CloseGates  => "CLOSE GATES",
        PlcAction.OpenGates   => "OPEN GATES",
        PlcAction.LockGates   => "LOCK GATES",
        PlcAction.UnlockGates => "UNLOCK GATES",
        PlcAction.Alarm       => "SOUND ALARM",
        _ => "?",
    };

    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(_rules.Count);
            foreach (var r in _rules)
            {
                w.Write(r.Id);
                w.Write(r.Enabled);
                w.Write((byte)r.Trigger);
                w.Write(r.Param);
                w.Write((byte)r.Action);
            }
        }
        return ms.ToArray();
    }

    public void LoadBytes(byte[]? raw)
    {
        Clear();
        if (raw is null || raw.Length < 9) return;
        try
        {
            using var ms = new MemoryStream(raw, false);
            using var r = new BinaryReader(ms, Encoding.UTF8, false);
            if (r.ReadUInt32() != Magic || r.ReadByte() != Version) return;
            int n = r.ReadInt32();
            if (n < 0 || n > MaxRules) return;
            for (int i = 0; i < n; i++)
            {
                int id = r.ReadInt32();
                bool en = r.ReadBoolean();
                byte tr = r.ReadByte();
                float pm = r.ReadSingle();
                byte ac = r.ReadByte();
                if (tr > 3 || ac > 4 || !float.IsFinite(pm)) continue;
                _rules.Add(new PlcRule { Id = id > 0 ? id : _nextId++, Enabled = en, Trigger = (PlcTrigger)tr, Param = pm, Action = (PlcAction)ac });
                if (id >= _nextId) _nextId = id + 1;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Clear(); }
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
