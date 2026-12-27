// PZA's NarkOS: Virtual Filesystem ('pwd', 'cd', 'cat', 'write', 'rm', 'dir') persisted in NarkSave (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
// Gives NarkOS a genuine POSIX-style filesystem: writable /home, read-only /etc, live /var/log/plc.log & /dev/* virtual devices.
using System.Text;

namespace PZA.NarkOS.Core;

public sealed class NarkVfs
{
    public const string SaveKey = "vfs";
    public const int MaxUserFiles = 48, MaxPath = 48, MaxFileBytes = 1024;
    const uint Magic = 0x31534656; // "VFS1"
    const byte Version = 1;

    readonly Dictionary<string, string> _userFiles = new(StringComparer.OrdinalIgnoreCase);
    public string Cwd { get; private set; } = "/home";

    public NarkVfs()
    {
        _userFiles["/home/readme.txt"] = "Welcome to NarkOS /home.\nUse 'write <file> <text>' to save notes, 'cat <file>' to read, 'rm <file>' to delete.";
    }

    public int UserFileCount => _userFiles.Count;

    public string Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Cwd;
        string p = raw.Trim().Replace('\\', '/');
        if (!p.StartsWith('/')) p = (Cwd == "/" ? "/" : Cwd + "/") + p;
        var stack = new List<string>();
        foreach (var seg in p.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(seg);
        }
        return "/" + string.Join("/", stack);
    }

    public IEnumerable<Line> RunPwd() => [new(Cwd, Ink.Bright)];

    public IEnumerable<Line> RunCd(IReadOnlyList<string> args)
    {
        string target = args.Count == 0 ? "/home" : Resolve(args[0]);
        if (target is "/" or "/home" or "/etc" or "/var" or "/var/log" or "/dev")
        {
            Cwd = target;
            return [new(Cwd, Ink.Dim)];
        }
        return [new($"cd: no such directory '{target}' (/home, /etc, /var/log, /dev)", Ink.Inverse)];
    }

    public IEnumerable<Line> RunDir(IReadOnlyList<string> args)
    {
        string dir = args.Count == 0 ? Cwd : Resolve(args[0]);
        var outp = new List<Line> { new($"DIR {dir}", Ink.Bright) };
        if (dir == "/")
        {
            outp.Add(new("  home/   etc/   var/   dev/", Ink.Normal));
            return outp;
        }
        if (dir == "/etc")
        {
            outp.Add(new("  version   hostname   motd", Ink.Normal));
            return outp;
        }
        if (dir == "/var")
        {
            outp.Add(new("  log/", Ink.Normal));
            return outp;
        }
        if (dir == "/var/log")
        {
            outp.Add(new("  plc.log", Ink.Normal));
            return outp;
        }
        if (dir == "/dev")
        {
            outp.Add(new("  gates   alerts   auth", Ink.Normal));
            return outp;
        }
        if (dir == "/home")
        {
            if (_userFiles.Count == 0) outp.Add(new("  (empty)", Ink.Dim));
            else
            {
                foreach (var kv in _userFiles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string name = kv.Key.StartsWith("/home/", StringComparison.OrdinalIgnoreCase) ? kv.Key[6..] : kv.Key;
                    outp.Add(new($"  {name,-24} {kv.Value.Length,5} B", Ink.Normal));
                }
            }
            return outp;
        }
        return [new($"dir: unknown directory '{dir}'", Ink.Inverse)];
    }

    public IEnumerable<Line> RunCat(IReadOnlyList<string> args, Func<string, string?> readVirtual)
    {
        if (args.Count == 0) return [new("usage: cat <path>  (e.g. cat /dev/gates | cat readme.txt)", Ink.Dim)];
        string path = Resolve(args[0]);
        string? content = readVirtual(path);
        if (content is null && !_userFiles.TryGetValue(path, out content))
            return [new($"cat: '{path}' not found.", Ink.Inverse)];
        var lines = new List<Line>();
        foreach (var raw in content.Replace("\r", "").Split('\n'))
            lines.Add(new(raw.Length <= Screen.Cols ? raw : raw[..Screen.Cols], Ink.Normal));
        return lines;
    }

    public IEnumerable<Line> RunWrite(IReadOnlyList<string> args, Action? onChanged = null)
    {
        if (args.Count < 2) return [new("usage: write <file> <text>  (writes under /home/)", Ink.Dim)];
        string path = Resolve(args[0]);
        if (!path.StartsWith("/home/", StringComparison.OrdinalIgnoreCase) || path.Length > MaxPath)
            return [new("write: read-only filesystem (only /home/<name> is writable).", Ink.Inverse)];
        if (!_userFiles.ContainsKey(path) && _userFiles.Count >= MaxUserFiles)
            return [new($"write: /home full ({MaxUserFiles} files max).", Ink.Inverse)];
        string text = Clean(string.Join(" ", args.Skip(1)), MaxFileBytes);
        _userFiles[path] = text;
        onChanged?.Invoke();
        return [new($"wrote {text.Length} bytes -> {path}", Ink.Bright)];
    }

    public IEnumerable<Line> RunRm(IReadOnlyList<string> args, Action? onChanged = null)
    {
        if (args.Count == 0) return [new("usage: rm <file>", Ink.Dim)];
        string path = Resolve(args[0]);
        if (!path.StartsWith("/home/", StringComparison.OrdinalIgnoreCase))
            return [new("rm: read-only filesystem.", Ink.Inverse)];
        if (!_userFiles.Remove(path))
            return [new($"rm: '{path}' not found.", Ink.Inverse)];
        onChanged?.Invoke();
        return [new($"removed {path}", Ink.Dim)];
    }

    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(_userFiles.Count);
            foreach (var kv in _userFiles)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }
        }
        return ms.ToArray();
    }

    public void LoadBytes(byte[]? raw)
    {
        _userFiles.Clear();
        if (raw is null || raw.Length < 9)
        {
            _userFiles["/home/readme.txt"] = "Welcome to NarkOS /home.\nUse 'write <file> <text>' to save notes, 'cat <file>' to read, 'rm <file>' to delete.";
            return;
        }
        try
        {
            using var ms = new MemoryStream(raw, false);
            using var r = new BinaryReader(ms, Encoding.UTF8, false);
            if (r.ReadUInt32() != Magic || r.ReadByte() != Version) return;
            int n = r.ReadInt32();
            if (n < 0 || n > MaxUserFiles) return;
            for (int i = 0; i < n; i++)
            {
                string k = r.ReadString();
                string v = Clean(r.ReadString(), MaxFileBytes);
                if (k.StartsWith("/home/", StringComparison.OrdinalIgnoreCase) && k.Length <= MaxPath)
                    _userFiles[k] = v;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _userFiles.Clear(); }
    }

    static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        foreach (char c in s)
        {
            if (sb.Length >= max) break;
            if (c == '\n' || (c >= ' ' && c <= '~')) sb.Append(c);
        }
        return sb.ToString();
    }
}
