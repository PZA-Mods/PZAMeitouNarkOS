// PZA's NarkOS: what the programs keep in the game's save. Author: PZA. Licence: GPLv3 or later.
// The user, 2026-12-06: "no way to exit the Ashland Trail mid game, or save your progress". A program (the trail) hands its state to term.save();
// the runner keeps the script's own Save() bytes here by program name, and the game's save writes them (ClockSystem is an IModSaveData: the bytes
// go into the Meitou save, so every save has its own journey). A new world starts empty. Read is hostile-safe: every size is capped and a bad
// stream is ignored whole.
using System.Text;

namespace PZA.NarkOS.Meitou;

public interface IProgramSaves
{
    byte[]? Get(string name);
    void Set(string name, byte[] data);
}

public sealed class NarkSave : IProgramSaves
{
    public static readonly NarkSave Current = new();
    public const int Format = 1, MaxBytes = 256 * 1024, MaxPrograms = 8, MaxName = 32;
    readonly Dictionary<string, byte[]> _data = new(StringComparer.Ordinal);
    readonly object _lock = new();

    public static bool GoodName(string? n) => !string.IsNullOrEmpty(n) && n.Length <= MaxName && n.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_' or '-');

    public byte[]? Get(string name)
    {
        lock (_lock) return _data.TryGetValue(name, out var b) ? b : null;
    }

    public void Set(string name, byte[] data)
    {
        if (!GoodName(name) || data is null || data.Length > MaxBytes) return;
        lock (_lock)
        {
            if (!_data.ContainsKey(name) && _data.Count >= MaxPrograms) return;
            _data[name] = data;
        }
    }

    public int Count { get { lock (_lock) return _data.Count; } }

    public void Clear() { lock (_lock) _data.Clear(); }

    public void Write(Stream stream)
    {
        lock (_lock)
        {
            using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            w.Write(Format);
            w.Write(_data.Count);
            foreach (var (name, bytes) in _data.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                w.Write(name);
                w.Write(bytes.Length);
                w.Write(bytes);
            }
        }
    }

    /// <summary>Read a stream Write made. Anything wrong (a wrong version, a size over the caps, a short stream) and the whole stream is ignored.</summary>
    public void Read(Stream stream)
    {
        var got = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Format) return;
            int n = r.ReadInt32();
            if (n < 0 || n > MaxPrograms) return;
            for (int i = 0; i < n; i++)
            {
                string name = r.ReadString();
                int len = r.ReadInt32();
                if (!GoodName(name) || len < 0 || len > MaxBytes) return;
                var bytes = r.ReadBytes(len);
                if (bytes.Length != len) return;
                got[name] = bytes;
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or ArgumentException or FormatException) { return; }
        lock (_lock)
        {
            _data.Clear();
            foreach (var kv in got) _data[kv.Key] = kv.Value;
        }
    }
}
