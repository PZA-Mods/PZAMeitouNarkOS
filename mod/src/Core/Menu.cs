// PZA's NarkOS: a paged menu inside the shell (the hidden maintenance program), game-free (fuzz target shell.run). Author: PZA. Licence:
// GPLv3 or later. The user (2026-12-05): "once im in maint i cant choose anything and it doesn't really all fit on screen". While a menu is
// open the prompt is its name, the screen shows one page of numbered rows, and a typed line is an answer to the menu:
//   <key> [text]   run that row (its key: 12, t3)        Enter or n / p   the next / previous page
//   find <word>    only the rows with the word            find             every row again           q   leave the menu
// The row's answer stays under the page; the page is drawn again (a tool's state after its switch).
namespace PZA.NarkOS.Core;

public sealed record MenuItem(string Key, string Label, string State);

public sealed class Menu(string name, Func<IReadOnlyList<MenuItem>> items, Func<MenuItem, string, string> run)
{
    public const int PageRows = Screen.Rows - 6;   // status bar, title, footer, answer, prompt, a blank
    public string Name { get; } = name;
    public int Page { get; private set; }
    public string Filter { get; private set; } = "";
    public string Answer { get; private set; } = "";
    public long Runs { get; private set; }

    List<MenuItem> Shown()
    {
        var all = items() ?? [];
        if (Filter.Length == 0) return [.. all];
        return [.. all.Where(i => i.Label.Contains(Filter, StringComparison.OrdinalIgnoreCase) || i.Key.Equals(Filter, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>A row with this key is on the current page (a click on it runs it).</summary>
    public bool HasKey(string key) => Shown().Skip(Page * PageRows).Take(PageRows).Any(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public int Pages(int count) => Math.Max(1, (count + PageRows - 1) / PageRows);

    /// <summary>One typed line. False when the menu closes.</summary>
    public bool Answer_(string line)
    {
        line = (line ?? "").Trim();
        var shown = Shown();
        int pages = Pages(shown.Count);
        string word = line.Split(' ', 2)[0];
        string rest = line.Length > word.Length ? line[(word.Length + 1)..].Trim() : "";
        switch (word.ToLowerInvariant())
        {
            case "" or "n": Page = (Page + 1) % pages; Answer = ""; return true;
            case "p": Page = (Page - 1 + pages) % pages; Answer = ""; return true;
            case "q" or "quit" or "exit": return false;
            case "find":
                Filter = rest.Length > 40 ? rest[..40] : rest;
                Page = 0;
                Answer = Shown().Count == 0 ? $"nothing with '{Filter}'" : "";
                return true;
        }
        var item = items().FirstOrDefault(i => i.Key.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (item is null) { Answer = $"no row '{(word.Length > 20 ? word[..20] : word)}' (type its number, or q)"; return true; }
        Runs++;
        string a;
        try { a = run(item, rest) ?? "done"; }
        catch (Exception e) when (e is not OutOfMemoryException) { a = "failed (" + e.GetType().Name + ")"; }
        Answer = (item.Label.Length > 24 ? item.Label[..24] + "..." : item.Label) + ": " + a;   // the answer must show (a long label hid it)
        return true;
    }

    /// <summary>The page as lines, each at most the screen's width.</summary>
    public IReadOnlyList<Line> Lines()
    {
        var shown = Shown();
        int pages = Pages(shown.Count);
        if (Page >= pages) Page = pages - 1;
        var outp = new List<Line> { new(Fit($"{Name.ToUpperInvariant()}{(Filter.Length > 0 ? "  find: " + Filter : "")}   page {Page + 1}/{pages}"), Ink.Bright) };
        foreach (var i in shown.Skip(Page * PageRows).Take(PageRows))
            outp.Add(new(Fit($"{i.Key,4} {i.Label}" + (i.State.Length > 0 ? $"  [{i.State}]" : "")), i.Key.StartsWith('t') ? Ink.Dim : Ink.Normal));
        outp.Add(new("", Ink.Normal));
        outp.Add(new(Fit("number runs it, Enter / n / p pages, find <word>, q leaves"), Ink.Dim));
        if (Answer.Length > 0) outp.Add(new(Fit(Answer), Ink.Inverse));
        return outp;
    }

    static string Fit(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in s ?? "") { if (sb.Length >= Screen.Cols) break; sb.Append(c < ' ' ? ' ' : c); }
        return sb.ToString();
    }
}
