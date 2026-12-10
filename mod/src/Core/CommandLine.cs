// PZA's NarkOS: the shell's command-line parser, game-free (fuzz target "shell.parse"). Author: PZA. Licence: GPLv3 or later.
// Grammar (docs/design.md section 3.2):
//   line     := command (';' command)*            at most MaxLine characters, MaxCommands commands (empty ones are skipped)
//   command  := word (blank word)*                 the first word is the program's name: [a-z0-9._-], lower-cased
//   word     := ( plain | '"' quoted '"' | '\' any )+    at most MaxWord characters, MaxArgs words after the name
//   quoted   := ( any but '"' or '\' | '\"' | '\\' )*
//   '#' at the start of a word (outside quotes) comments out the rest of the line.
// Never throws: a bad line gives Ok = false, the error's key and the column it starts at. Control characters (below a space, tab excepted)
// are refused. Quote(words) writes a line that parses back to exactly those words (the round trip the fuzz harness checks).
namespace PZA.NarkOS.Core;

public sealed record Command(string Name, IReadOnlyList<string> Args);

public sealed record ParseResult(bool Ok, IReadOnlyList<Command> Commands, string? Error, int ErrorAt)
{
    public static ParseResult Fail(string error, int at) => new(false, [], error, at);
}

public static class CommandLine
{
    public const int MaxLine = 240, MaxCommands = 8, MaxArgs = 16, MaxWord = 64;

    public static ParseResult Parse(string? line)
    {
        line ??= "";
        if (line.Length > MaxLine) return ParseResult.Fail("err.too-long", MaxLine);
        var commands = new List<Command>();
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        bool inWord = false, quoted = false;
        int quoteAt = -1;

        ParseResult? EndWord(int at)
        {
            if (!inWord) return null;
            if (word.Length > MaxWord) return ParseResult.Fail("err.word-long", at);
            words.Add(word.ToString());
            word.Clear();
            inWord = false;
            if (words.Count > MaxArgs + 1) return ParseResult.Fail("err.too-many-args", at);
            return null;
        }

        ParseResult? EndCommand(int at)
        {
            if (EndWord(at) is { } bad) return bad;
            if (words.Count == 0) return null;
            string name = words[0].ToLowerInvariant();
            if (name.Length == 0) return ParseResult.Fail("err.bad-name", at);
            foreach (char c in name)
                if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '.' or '_' or '-'))
                    return ParseResult.Fail("err.bad-name", at);
            commands.Add(new Command(name, words.GetRange(1, words.Count - 1).ToArray()));
            words.Clear();
            if (commands.Count > MaxCommands) return ParseResult.Fail("err.too-many-commands", at);
            return null;
        }

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c < ' ' && c != '\t') return ParseResult.Fail("err.control", i);
            if (quoted)
            {
                if (c == '\\' && i + 1 < line.Length && (line[i + 1] == '"' || line[i + 1] == '\\'))
                {
                    word.Append(line[++i]);
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    word.Append(c);
                }
                if (word.Length > MaxWord) return ParseResult.Fail("err.word-long", i);
                continue;
            }
            switch (c)
            {
                case ' ' or '\t':
                    if (EndWord(i) is { } b1) return b1;
                    break;
                case ';':
                    if (EndCommand(i) is { } b2) return b2;
                    break;
                case '"':
                    quoted = true;
                    quoteAt = i;
                    inWord = true;
                    break;
                case '#' when !inWord:
                    i = line.Length;   // a comment: the rest of the line is ignored
                    break;
                case '\\':
                    if (i + 1 >= line.Length) return ParseResult.Fail("err.trailing-escape", i);
                    if (line[i + 1] < ' ' && line[i + 1] != '\t') return ParseResult.Fail("err.control", i + 1);
                    word.Append(line[++i]);
                    inWord = true;
                    break;
                default:
                    word.Append(c);
                    inWord = true;
                    break;
            }
            if (word.Length > MaxWord) return ParseResult.Fail("err.word-long", i);
        }
        if (quoted) return ParseResult.Fail("err.open-quote", quoteAt);
        if (EndCommand(line.Length) is { } b3) return b3;
        return new ParseResult(true, commands, null, -1);
    }

    /// <summary>A line that parses back to exactly these words (each one quoted when it needs it).</summary>
    public static string Quote(IReadOnlyList<string> words)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < words.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            string w = words[i];
            bool plain = w.Length > 0 && w[0] != '#';
            foreach (char c in w) if (c is ' ' or '\t' or ';' or '"' or '\\') { plain = false; break; }
            if (plain) { sb.Append(w); continue; }
            sb.Append('"');
            foreach (char c in w)
            {
                if (c is '"' or '\\') sb.Append('\\');
                sb.Append(c);
            }
            sb.Append('"');
        }
        return sb.ToString();
    }
}
