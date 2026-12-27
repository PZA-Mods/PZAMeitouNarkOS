// PZA's NarkOS: the admin console command's words, game-free (multiplayer-howto.md section 9). Author: PZA. Licence: GPLv3 or later.
namespace PZA.NarkOS.Core;

public static class AdminText
{
    public const string Key = "narkos";
    public const string Usage = "help | status | terminals | cameras | gates | on | off | reset [--yes] | reload";
    public const int MaxAdminsFile = 64 * 1024, MaxWords = 4, MaxWord = 32;

    static readonly string[] s_read = ["help", "status"];
    static readonly string[] s_admin = ["terminals", "cameras", "gates", "on", "off", "reset", "reload"];

    /// <summary>Whether anyone may run it (it only reads what this machine already has).</summary>
    public static bool IsReadOnly(string sub) => s_read.Contains(sub);
    public static bool IsAdminOnly(string sub) => s_admin.Contains(sub);

    /// <summary>The words as typed, lower case; none is "help". Null when it is no command of ours (too long, unknown, stray words).</summary>
    public static string[]? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return ["help"];
        if (args.Count > MaxWords || args.Any(a => a is null || a.Length > MaxWord)) return null;
        string[] words = [.. args.Select(a => a.ToLowerInvariant())];
        if (!IsReadOnly(words[0]) && !IsAdminOnly(words[0])) return null;
        if (words.Length == 1) return words;
        return words[0] == "reset" && words.Length == 2 && words[1] == "--yes" ? words : null;
    }

    /// <summary>pza-admins.txt: one identity a line; '#' starts a comment.</summary>
    public static HashSet<string> Admins(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            int hash = raw.IndexOf('#');
            string id = (hash < 0 ? raw : raw[..hash]).Trim().TrimStart('﻿');
            if (id.Length is > 0 and <= 128) set.Add(id);
        }
        return set;
    }
}
