// UX5 (#243): the wording of everything a person reads, as docs/specs/terms.md writes it down.
//
// WordingTests scans the string literals of the studio, the clip editor and the editor kit, and the
// texts of every Params.def and Presets.txt, for the forms terms.md bans: British spellings, "Ok", a hyphen
// for a minus, a unit glued to its number, a space before % or \u00B0, three dots for an
// ellipsis, the old names of things (MIDI learn, Select None, Sequence editor, Generator) and the names
// in banned-names.txt.
//
// Every rule is a hard failure (UX51 deleted the baseline): the test lists each violation with its line.
// A line that really needs a banned form carries "wording-ok" in a comment (C#) or in the line (Params.def).
//
// DocsNameNoProducts is not a ratchet: docs/** and FORK.md name no product, brand or maker (outside code
// spans), except the lines banned-names.txt allows.

using System.Text;
using System.Text.RegularExpressions;

namespace ReBuzz.Studio.Tests.Ux
{
    [TestFixture]
    public class WordingTests
    {
        // ------------------------------------------------------------------ the rules

        const string Units = "dBFS|dBTP|dB|kHz|Hz|ms|LUFS|BPM";
        const string Nbsp = " ";

        // The stems of the British -ise spellings: each is matched with its endings only, so "organism" and
        // "optimism" are not caught.
        static readonly string[] IseStems =
        {
            "normalis", "maximis", "minimis", "quantis", "optimis", "synchronis", "initialis", "customis", "organis",
            "equalis", "summaris", "recognis", "visualis", "specialis", "stabilis", "localis", "authoris", "realis",
            "categoris", "prioritis", "utilis", "harmonis", "capitalis", "finalis", "digitis", "randomis",
        };

        static readonly string British =
            @"(?i)\b(?:(?:" + string.Join("|", IseStems) + @")(?:e|ed|es|er|ers|ing|ation|ations)" +
            @"|colour(?:s|ed|ing|ful)?|centr(?:e|es|ed|ing)|behaviour(?:s|al)?|favourite(?:s)?|neighbour(?:s|ing)?|licence(?:s|d)?" +
            @"|cancelled|cancelling|labelled|modelling|grey(?:s|ed|er)?|catalogue(?:s)?|metre(?:s)?|analys(?:e|ed|es|ing)|whilst)\b";

        sealed class Rule
        {
            public string Name; public Regex Pattern; public string Write;
        }

        static readonly Rule[] Rules =
        {
            new Rule { Name = "british", Pattern = new Regex(British), Write = "the American spelling (terms.md section 3)" },
            new Rule { Name = "midi-case", Pattern = new Regex(@"\bMidi (?=\w)"), Write = "MIDI (capitals)" },
            new Rule { Name = "ok-case", Pattern = new Regex(@"\bOk\b"), Write = "OK" },
            new Rule { Name = "ascii-minus", Pattern = new Regex(@"(?:^|[\s(\[/,;:±])-(?=\d)"), Write = "a minus sign (U+2212): −" },
            new Rule { Name = "unit-glued", Pattern = new Regex(@"(?<![\w#])\d+(?:[.,]\d+)?(?:" + Units + @")\b|\}(?:" + Units + @")\b"), Write = "a space (the formatter writes a no-break space) between the number and the unit" },
            new Rule { Name = "percent-space", Pattern = new Regex(@"(?<![\w#])\d+(?:[.,]\d+)?[ \u00A0][%\u00B0]|\}[ \u00A0][%\u00B0]"), Write = "no space before % or \u00B0" },
            new Rule { Name = "ascii-ellipsis", Pattern = new Regex(@"\.\.\."), Write = "… (one character)" },
            new Rule
            {
                Name = "term",
                Pattern = new Regex(@"(?i)\bMIDI learn\b|\bMIDI Map Mode\b|\bBind to MIDI Controller\b|\bSelect None\b|\bUnselect All\b|\bsequence (?:editor|tab|view)\b|(?-i)\bGenerators?\b|(?-i)\bMidi [A-Z]"),
                Write = "the glossary's word (terms.md section 6)",
            },
        };

        // ------------------------------------------------------------------ the names

        sealed class Banned
        {
            public List<string> Names = new List<string>();
            public Regex Pattern;
            // path -> names allowed there
            public Dictionary<string, HashSet<string>> Allow = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        }

        static Banned LoadBanned()
        {
            var b = new Banned();
            foreach (var raw in File.ReadAllLines(Path.Combine(Here(), "banned-names.txt")))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("allow ", StringComparison.Ordinal))
                {
                    var rest = line.Substring(6);
                    int hash = rest.IndexOf('#');
                    if (hash >= 0) rest = rest.Substring(0, hash);
                    rest = rest.Trim();
                    int sp = rest.IndexOf(' ');
                    Assert.That(sp, Is.GreaterThan(0), "banned-names.txt: an allow line is 'allow <path> <name>': " + raw);
                    var path = rest.Substring(0, sp);
                    var name = rest.Substring(sp + 1).Trim();
                    if (!b.Allow.TryGetValue(path, out var set)) b.Allow[path] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(name);
                    continue;
                }
                b.Names.Add(line);
            }
            Assert.That(b.Names, Is.Not.Empty, "banned-names.txt lists no names");
            b.Pattern = new Regex(@"(?<!\w)(?:" + string.Join("|", b.Names.OrderByDescending(n => n.Length).Select(Regex.Escape)) + @")(?!\w)");
            return b;
        }

        static string Here()
        {
            return Path.Combine(RepoRoot(), "ReBuzz.Studio.Tests", "Ux");
        }

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            Assert.Inconclusive("the repository isn't beside the tests");
            return null;
        }

        // ------------------------------------------------------------------ the violations

        sealed class Violation
        {
            public string File; public int Line; public string Rule; public string Text;
            public override string ToString() => $"{File}:{Line} [{Rule}] {Shorten(Text)}";
        }

        static string Shorten(string s)
        {
            s = s.Replace(" ", "<nbsp>").Replace("\n", "\\n");
            return s.Length <= 90 ? "\"" + s + "\"" : "\"" + s.Substring(0, 87) + "...\"";
        }

        static void Check(string file, int line, string text, Banned banned, List<Violation> into)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var rule in Rules)
                if (rule.Pattern.IsMatch(text))
                    into.Add(new Violation { File = file, Line = line, Rule = rule.Name, Text = text });
            foreach (Match m in banned.Pattern.Matches(text))
            {
                if (banned.Allow.TryGetValue(file, out var ok) && ok.Contains(m.Value)) continue;
                into.Add(new Violation { File = file, Line = line, Rule = "banned-name", Text = text });
                break;
            }
        }

        // ------------------------------------------------------------------ C# string literals

        /// <summary>The text of every string literal of a C# source, with the line it starts on, leaving out comments
        /// and the literals on a line whose comment says "wording-ok". An interpolation hole reads as "{}".</summary>
        internal static List<(int Line, string Text)> Literals(string src)
        {
            var found = new List<(int, string)>();
            var okLines = new HashSet<int>();
            int i = 0, line = 1, n = src.Length;
            while (i < n)
            {
                char c = src[i];
                if (c == '\n') { line++; i++; continue; }
                if (c == '/' && i + 1 < n && src[i + 1] == '/')
                {
                    int e = src.IndexOf('\n', i);
                    if (e < 0) e = n;
                    if (src.IndexOf("wording-ok", i, e - i, StringComparison.Ordinal) >= 0) okLines.Add(line);
                    i = e;
                    continue;
                }
                if (c == '/' && i + 1 < n && src[i + 1] == '*')
                {
                    int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (e < 0) e = n - 2;
                    for (int k = i; k < e; k++) if (src[k] == '\n') line++;
                    if (src.IndexOf("wording-ok", i, Math.Max(0, e - i), StringComparison.Ordinal) >= 0) okLines.Add(line);
                    i = e + 2;
                    continue;
                }
                if (c == '\'')
                {
                    i++;
                    if (i < n && src[i] == '\\') i += 2; else i++;
                    while (i < n && src[i] != '\'' && src[i] != '\n') i++;
                    i++;
                    continue;
                }
                if (c == '"' || ((c == '$' || c == '@') && StartsString(src, i)))
                {
                    int startLine = line;
                    var text = ReadString(src, ref i, ref line);
                    found.Add((startLine, text));
                    continue;
                }
                i++;
            }
            return found.Where(f => !okLines.Contains(f.Item1)).ToList();
        }

        static bool StartsString(string s, int i)
        {
            int k = i;
            while (k < s.Length && (s[k] == '$' || s[k] == '@')) k++;
            return k < s.Length && s[k] == '"' && k - i <= 3;
        }

        static string ReadString(string s, ref int i, ref int line)
        {
            int n = s.Length;
            int dollars = 0; bool verbatim = false;
            while (i < n && (s[i] == '$' || s[i] == '@')) { if (s[i] == '$') dollars++; else verbatim = true; i++; }
            int quotes = 0;
            while (i < n && s[i] == '"') { quotes++; i++; }
            var sb = new StringBuilder();
            if (quotes == 2) return "";                       // ""
            if (quotes >= 3)                                  // a raw string: up to the same run of quotes
            {
                var close = new string('"', quotes);
                int e = s.IndexOf(close, i, StringComparison.Ordinal);
                if (e < 0) e = n;
                for (int k = i; k < e; k++) if (s[k] == '\n') line++;
                var raw = s.Substring(i, e - i);
                i = Math.Min(n, e + quotes);
                return raw;
            }
            while (i < n)
            {
                char c = s[i];
                if (c == '\n') { line++; sb.Append(c); i++; continue; }
                if (c == '"')
                {
                    if (verbatim && i + 1 < n && s[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                    i++;
                    break;
                }
                if (dollars > 0 && c == '{')
                {
                    if (i + 1 < n && s[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
                    int depth = 1; i++;
                    while (i < n && depth > 0)
                    {
                        char h = s[i];
                        if (h == '\n') line++;
                        if (h == '"')
                        {
                            i++;
                            while (i < n && s[i] != '"') { if (s[i] == '\\') i++; if (i < n && s[i] == '\n') line++; i++; }
                        }
                        else if (h == '{') depth++;
                        else if (h == '}') depth--;
                        i++;
                    }
                    sb.Append("{}");
                    continue;
                }
                if (dollars > 0 && c == '}' && i + 1 < n && s[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
                if (!verbatim && c == '\\' && i + 1 < n)
                {
                    char e = s[i + 1];
                    i += 2;
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': break;
                        case '0': sb.Append('\0'); break;
                        case 'u':
                            if (i + 4 <= n && int.TryParse(s.AsSpan(i, 4), System.Globalization.NumberStyles.HexNumber, null, out int u)) { sb.Append((char)u); i += 4; }
                            break;
                        case 'x':
                            { int len = 0; while (len < 4 && i + len < n && Uri.IsHexDigit(s[i + len])) len++;
                              if (len > 0 && int.TryParse(s.AsSpan(i, len), System.Globalization.NumberStyles.HexNumber, null, out int x)) { sb.Append((char)x); i += len; } }
                            break;
                        default: sb.Append(e); break;
                    }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ Params.def and Presets.txt

        /// <summary>The texts of a Params.def a person reads: the quoted names, the group names, the choices of an
        /// enum, the description after "|" and the summary, how and sound lines.</summary>
        internal static List<(int Line, string Text)> ParamsDefTexts(string[] lines)
        {
            var found = new List<(int, string)>();
            for (int k = 0; k < lines.Length; k++)
            {
                var raw = lines[k];
                var t = raw.Trim();
                if (t.Length == 0 || t[0] == '#' || raw.Contains("wording-ok")) continue;
                int no = k + 1;
                bool indented = raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t');
                if (indented)
                {
                    foreach (var key in new[] { "how ", "sound " })
                        if (t.StartsWith(key, StringComparison.Ordinal)) found.Add((no, t.Substring(key.Length)));
                    continue;
                }
                if (t.StartsWith("summary ", StringComparison.Ordinal)) { found.Add((no, t.Substring(8))); continue; }
                if (t.StartsWith("group ", StringComparison.Ordinal)) { found.Add((no, t.Substring(6).Trim().Trim('"'))); continue; }
                string rest = t;
                int pipe = FindPipe(t);
                if (pipe >= 0) { found.Add((no, t.Substring(pipe + 1).Trim())); rest = t.Substring(0, pipe); }
                foreach (Match m in Regex.Matches(rest, "\"([^\"]*)\"")) found.Add((no, m.Groups[1].Value));
                int en = rest.IndexOf(" enum ", StringComparison.Ordinal);
                if (en >= 0)
                    foreach (var choice in rest.Substring(en + 6).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        found.Add((no, choice.Replace('_', ' ')));
            }
            return found;
        }

        static int FindPipe(string t)
        {
            bool quoted = false;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == '"') quoted = !quoted;
                else if (t[i] == '|' && !quoted) return i;
            }
            return -1;
        }

        internal static List<(int Line, string Text)> PresetTexts(string[] lines)
        {
            var found = new List<(int, string)>();
            for (int k = 0; k < lines.Length; k++)
            {
                var t = lines[k].Trim();
                if (t.Length == 0 || t[0] == '#' || t.Contains("wording-ok")) continue;
                if (t.StartsWith("preset ", StringComparison.Ordinal) || t.StartsWith("machine ", StringComparison.Ordinal))
                    foreach (Match m in Regex.Matches(t, "\"([^\"]*)\"")) found.Add((k + 1, m.Groups[1].Value));
            }
            return found;
        }

        // ------------------------------------------------------------------ the scan

        static readonly string[] SourceRoots =
        {
            "ReBuzz.Studio",
            "ModernPatternEditor/Avalonia",
            "Machines/NeoBuzz.Editor",
            "Machines/NeoBuzz.Editor.Avalonia",
        };

        static IEnumerable<string> CsFiles(string root)
        {
            foreach (var rel in SourceRoots)
            {
                var dir = Path.Combine(root, rel);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    var r = Path.GetRelativePath(root, f).Replace('\\', '/');
                    if (r.Contains("/bin/") || r.Contains("/obj/")) continue;
                    yield return f;
                }
            }
        }

        static List<Violation> ScanAll(string root, Banned banned)
        {
            var all = new List<Violation>();
            foreach (var f in CsFiles(root).OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                foreach (var (line, text) in Literals(File.ReadAllText(f)))
                    Check(rel, line, text, banned, all);
            }
            var machines = Path.Combine(root, "Machines");
            if (Directory.Exists(machines))
                foreach (var dir in Directory.GetDirectories(machines).OrderBy(d => d, StringComparer.Ordinal))
                {
                    var def = Path.Combine(dir, "Params.def");
                    if (File.Exists(def))
                    {
                        var rel = Path.GetRelativePath(root, def).Replace('\\', '/');
                        foreach (var (line, text) in ParamsDefTexts(File.ReadAllLines(def))) Check(rel, line, text, banned, all);
                    }
                    var prs = Path.Combine(dir, "Presets.txt");
                    if (File.Exists(prs))
                    {
                        var rel = Path.GetRelativePath(root, prs).Replace('\\', '/');
                        foreach (var (line, text) in PresetTexts(File.ReadAllLines(prs))) Check(rel, line, text, banned, all);
                    }
                }
            return all;
        }

        // ------------------------------------------------------------------ UX58: Title Case labels and American spelling in the machines

        // The calls of a machine editor that put a caption on screen, and which arguments hold it (0-based): the label of a bound control,
        // the title of a panel, the text of a button, the caption of a meter.
        static readonly Dictionary<string, int[]> CaptionCalls = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            ["ParamKnob"] = new[] { 2 }, ["ParamChoice"] = new[] { 2 }, ["ParamDropdown"] = new[] { 2 }, ["Knob"] = new[] { 2 }, ["SmallKnob"] = new[] { 2 },
            ["Section"] = new[] { 0 }, ["S"] = new[] { 0 }, ["MakeEnv"] = new[] { 0 }, ["MakeLfo"] = new[] { 0 }, ["Osc"] = new[] { 0 }, ["Stage"] = new[] { 0 },
            ["Strip"] = new[] { 0 }, ["PulseStrip"] = new[] { 0 }, ["Box"] = new[] { 0 }, ["Meter"] = new[] { 0 }, ["ActionButton"] = new[] { 0 },
            ["ChoiceStrip"] = new[] { 0 }, ["TimingDropdown"] = new[] { 0 },
        };

        // Named exceptions (file, caption): a caption that is right and that the formatter would change. Keep this list short.
        static readonly HashSet<string> CaseExceptions = new HashSet<string>(StringComparer.Ordinal)
        {
        };

        // Words an editor caption or a `label` line never carries, in lower case or with a capital first letter (HF, SC and IR are standards): the
        // abbreviations the audit found unreadable (machines.md section 4). XO, LM and HM are written out too.
        static readonly HashSet<string> Cryptic = new HashSet<string>(StringComparer.Ordinal)
        {
            "amt", "att", "dec", "dest", "rel", "sens", "vel", "sc", "transp", "whl", "crv", "dep", "xover", "thresh", "reso", "hf", "ir", "xo", "lm", "hm",
        };

        // Parameter names that stay British because songs, presets and MIDI maps find the parameter by them (the editor and the Device panel show the
        // American label): file, then the name.
        static readonly HashSet<string> BritishNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "Machines/NeoLooper/Params.def|Quantise",
        };

        static string BlankComments(string src)
        {
            var sb = new StringBuilder(src.Length);
            int i = 0, n = src.Length;
            while (i < n)
            {
                char c = src[i];
                if (c == '/' && i + 1 < n && src[i + 1] == '/')
                {
                    int e = src.IndexOf('\n', i);
                    if (e < 0) e = n;
                    sb.Append(' ', e - i);
                    i = e;
                    continue;
                }
                if (c == '/' && i + 1 < n && src[i + 1] == '*')
                {
                    int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    e = e < 0 ? n : e + 2;
                    for (int k = i; k < e; k++) sb.Append(src[k] == '\n' ? '\n' : ' ');
                    i = e;
                    continue;
                }
                if (c == '\'')
                {
                    int e = i + 1;
                    if (e < n && src[e] == '\\') e += 2; else e++;
                    while (e < n && src[e] != '\'' && src[e] != '\n') e++;
                    e = Math.Min(n, e + 1);
                    sb.Append(src, i, e - i);
                    i = e;
                    continue;
                }
                if (c == '"' || ((c == '$' || c == '@') && StartsString(src, i)))
                {
                    int e = i;
                    while (e < n && src[e] != '"') e++;
                    bool verbatim = src.IndexOf('@', i, e - i) >= 0;
                    e++;
                    while (e < n)
                    {
                        if (src[e] == '\\' && !verbatim) { e += 2; continue; }
                        if (src[e] == '"')
                        {
                            if (verbatim && e + 1 < n && src[e + 1] == '"') { e += 2; continue; }
                            break;
                        }
                        e++;
                    }
                    e = Math.Min(n, e + 1);
                    sb.Append(src, i, e - i);
                    i = e;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>The arguments of the call whose "(" is at <paramref name="open"/>, as (start, end) spans of the source; strings, characters and nesting are skipped.</summary>
        static List<(int Start, int End)> SplitArgs(string s, int open)
        {
            var args = new List<(int, int)>();
            int depth = 0, start = open + 1, n = s.Length;
            for (int i = open; i < n; i++)
            {
                char c = s[i];
                if (c == '"' || ((c == '$' || c == '@') && StartsString(s, i)))
                {
                    int e = i;
                    while (e < n && s[e] != '"') e++;
                    bool verbatim = s.IndexOf('@', i, e - i) >= 0;
                    e++;
                    while (e < n)
                    {
                        if (s[e] == '\\' && !verbatim) { e += 2; continue; }
                        if (s[e] == '"')
                        {
                            if (verbatim && e + 1 < n && s[e + 1] == '"') { e += 2; continue; }
                            break;
                        }
                        e++;
                    }
                    i = e;
                    continue;
                }
                if (c == '\'')
                {
                    int e = i + 1;
                    if (e < n && s[e] == '\\') e += 2; else e++;
                    while (e < n && s[e] != '\'' && s[e] != '\n') e++;
                    i = e;
                    continue;
                }
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}')
                {
                    depth--;
                    if (depth == 0) { args.Add((start, i)); return args; }
                }
                else if (c == ',' && depth == 1) { args.Add((start, i)); start = i + 1; }
            }
            return args;
        }

        static readonly Regex CallStart = new Regex(@"\b([A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.Compiled);
        static readonly Regex PlainLiteral = new Regex("^\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*$", RegexOptions.Compiled);

        /// <summary>The captions a machine editor's source puts on screen: the plain string literals at the argument positions of <see cref="CaptionCalls"/>.</summary>
        internal static List<(int Line, string Call, string Text)> Captions(string src)
        {
            var found = new List<(int, string, string)>();
            var clean = BlankComments(src);
            foreach (Match m in CallStart.Matches(clean))
            {
                if (!CaptionCalls.TryGetValue(m.Groups[1].Value, out var positions)) continue;
                var args = SplitArgs(clean, m.Index + m.Length - 1);
                foreach (int p in positions)
                {
                    if (p >= args.Count) continue;
                    var lit = PlainLiteral.Match(clean.Substring(args[p].Start, args[p].End - args[p].Start));
                    if (!lit.Success) continue;
                    int line = 1;
                    for (int k = 0; k < args[p].Start; k++) if (clean[k] == '\n') line++;
                    found.Add((line, m.Groups[1].Value, Regex.Unescape(lit.Groups[1].Value)));
                }
            }
            return found;
        }

        /// <summary>The machine editors' sources: every `*Editor*.cs` directly in a machine's folder.</summary>
        static IEnumerable<string> MachineEditorFiles(string root)
        {
            var machines = Path.Combine(root, "Machines");
            if (!Directory.Exists(machines)) yield break;
            foreach (var dir in Directory.GetDirectories(machines).OrderBy(d => d, StringComparer.Ordinal))
                foreach (var f in Directory.GetFiles(dir, "*Editor*.cs").OrderBy(f => f, StringComparer.Ordinal))
                    yield return f;
        }

        /// <summary>The `label` and `group` lines of a Params.def: what an editor and the Device panel put on a control or a panel.</summary>
        internal static List<(int Line, string Kind, string Text)> ParamsDefLabels(string[] lines)
        {
            var found = new List<(int, string, string)>();
            for (int k = 0; k < lines.Length; k++)
            {
                var raw = lines[k];
                var t = raw.Trim();
                if (t.Length == 0 || t[0] == '#') continue;
                bool indented = raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t');
                if (indented && t.StartsWith("label ", StringComparison.Ordinal)) found.Add((k + 1, "label", t.Substring(6).Trim()));
                else if (!indented && t.StartsWith("group ", StringComparison.Ordinal)) found.Add((k + 1, "group", t.Substring(6).Trim().Trim('"')));
            }
            return found;
        }

        static bool HasCryptic(string text, out string word)
        {
            foreach (var w in Regex.Split(text, @"[^A-Za-z]+"))
            {
                if (w.Length < 2) continue;
                bool allCaps = w == w.ToUpperInvariant();
                if (allCaps ? w == "XO" || w == "LM" || w == "HM" : Cryptic.Contains(w.ToLowerInvariant())) { word = w; return true; }
            }
            word = null;
            return false;
        }

        [Test]
        public void EveryEditorCaptionAndEveryParamsDefLabelIsTitleCaseAndReadable()
        {
            var root = RepoRoot();
            var report = new List<string>();
            foreach (var f in MachineEditorFiles(root))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                foreach (var (line, call, text) in Captions(File.ReadAllText(f)))
                {
                    if (text.Length == 0 || !char.IsLetter(text[0]) || CaseExceptions.Contains(rel + "|" + text)) continue;
                    if (!NeoBuzz.Editor.LabelCase.IsTitleCase(text)) report.Add($"{rel}:{line} {call}(\"{text}\"): write \"{NeoBuzz.Editor.LabelCase.Format(text)}\"");
                    else if (HasCryptic(text, out var w)) report.Add($"{rel}:{line} {call}(\"{text}\"): \"{w}\" is cryptic, write it out");
                }
            }
            var machines = Path.Combine(root, "Machines");
            foreach (var dir in Directory.GetDirectories(machines).OrderBy(d => d, StringComparer.Ordinal))
            {
                var def = Path.Combine(dir, "Params.def");
                if (!File.Exists(def)) continue;
                var rel = Path.GetRelativePath(root, def).Replace('\\', '/');
                foreach (var (line, kind, text) in ParamsDefLabels(File.ReadAllLines(def)))
                {
                    if (CaseExceptions.Contains(rel + "|" + text)) continue;
                    if (!NeoBuzz.Editor.LabelCase.IsTitleCase(text)) report.Add($"{rel}:{line} {kind} \"{text}\": write \"{NeoBuzz.Editor.LabelCase.Format(text)}\"");
                    else if (HasCryptic(text, out var w)) report.Add($"{rel}:{line} {kind} \"{text}\": \"{w}\" is cryptic, write it out");
                }
            }
            Assert.That(report, Is.Empty, "Captions and labels are Title Case with no cryptic abbreviation (docs/specs/machines.md section 4, terms.md section 2):\n" + string.Join("\n", report.Take(80)));
        }

        [Test]
        public void TheDevicePanelLabelOfEveryParameterNameIsTitleCaseAndReadable()
        {
            // A parameter name keeps its case and its abbreviations for songs, presets and the agent; the Device panel writes it through the one formatter,
            // which makes it Title Case and writes the abbreviations out. A name whose label still reads cryptic needs a `label` line.
            var root = RepoRoot();
            var report = new List<string>();
            foreach (var dir in Directory.GetDirectories(Path.Combine(root, "Machines")).OrderBy(d => d, StringComparer.Ordinal))
            {
                var def = Path.Combine(dir, "Params.def");
                if (!File.Exists(def)) continue;
                var rel = Path.GetRelativePath(root, def).Replace('\\', '/');
                var lines = File.ReadAllLines(def);
                for (int k = 0; k < lines.Length; k++)
                {
                    var m = Regex.Match(lines[k], "^[A-Za-z0-9_]+\\s+\"([^\"]*)\"");
                    if (!m.Success) continue;
                    string shown = NeoBuzz.Editor.LabelCase.Format(m.Groups[1].Value);
                    if (NeoBuzz.Editor.LabelCase.Format(shown) != shown) report.Add($"{rel}:{k + 1} \"{m.Groups[1].Value}\" -> \"{shown}\" is not stable");
                    if (HasCryptic(shown, out var w)) report.Add($"{rel}:{k + 1} \"{m.Groups[1].Value}\" reads \"{shown}\": write \"{w}\" out");
                }
            }
            Assert.That(report, Is.Empty, string.Join("\n", report.Take(60)));
        }

        [Test]
        public void MachineEditorsAndParamsDefTextsAreAmericanEnglish()
        {
            // The scan above scans the studio and the kit; this one is hard for the machines: editor literals, and every Params.def text
            // (names, groups, choices, descriptions, how, sound, summary, label). A parameter name that songs, presets and maps find it by is a named exception.
            var root = RepoRoot();
            var british = Rules.First(r => r.Name == "british").Pattern;
            var report = new List<string>();
            foreach (var f in MachineEditorFiles(root))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                foreach (var (line, text) in Literals(File.ReadAllText(f)))
                    if (british.IsMatch(text)) report.Add($"{rel}:{line} \"{Shorten(text)}\"");
            }
            foreach (var dir in Directory.GetDirectories(Path.Combine(root, "Machines")).OrderBy(d => d, StringComparer.Ordinal))
            {
                var def = Path.Combine(dir, "Params.def");
                if (!File.Exists(def)) continue;
                var rel = Path.GetRelativePath(root, def).Replace('\\', '/');
                var lines = File.ReadAllLines(def);
                var texts = ParamsDefTexts(lines).Concat(ParamsDefLabels(lines).Select(l => (l.Line, l.Text)));
                foreach (var (line, text) in texts)
                {
                    var m = british.Match(text);
                    if (m.Success && !BritishNames.Contains(rel + "|" + m.Value)) report.Add($"{rel}:{line} \"{Shorten(text)}\" ({m.Value})");
                }
            }
            Assert.That(report, Is.Empty, "British spellings in a machine's editor or Params.def (terms.md section 3):\n" + string.Join("\n", report.Take(60)));
        }

        [TestCase("new ParamKnob(ctx, P.A, \"Vib depth\", 40)", "ParamKnob|Vib depth")]
        [TestCase("new Section(\"Tube preamp\", Accent, x) // \"not read\"", "Section|Tube preamp")]
        [TestCase("var s = S(\"Osc \" + n, c);", "")]
        [TestCase("new Meter(\"Output (true peak)\", () => peak(\"x,y\"), c)", "Meter|Output (true peak)")]
        [TestCase("Log(\"nothing here\")", "")]
        public void TheCaptionScannerReadsTheCallsOfTheKit(string code, string expected)
        {
            var found = Captions(code).Select(c => c.Call + "|" + c.Text).ToArray();
            Assert.That(found, Is.EqualTo(expected.Length == 0 ? new string[0] : new[] { expected }));
        }

        // ------------------------------------------------------------------ the tests

        [Test]
        public void NoWordingViolationsInTheStudioTheEditorsAndTheMachineTexts()
        {
            var root = RepoRoot();
            var banned = LoadBanned();
            var all = ScanAll(root, banned);
            var report = new List<string>();
            foreach (var g in all.GroupBy(v => (v.File, v.Rule)).OrderBy(g => g.Key.File, StringComparer.Ordinal).ThenBy(g => g.Key.Rule, StringComparer.Ordinal))
            {
                var rule = Rules.FirstOrDefault(r => r.Name == g.Key.Rule);
                report.Add($"{g.Key.File}: {g.Count()} {g.Key.Rule} - write {(rule != null ? rule.Write : "none: describe it")}");
                foreach (var v in g.Take(12)) report.Add("    " + v);
                if (g.Count() > 12) report.Add($"    ... and {g.Count() - 12} more");
            }
            Assert.That(report, Is.Empty,
                "Wording violations (docs/specs/terms.md). Fix them, or put 'wording-ok' in a comment on a line that really needs the form:\n" + string.Join("\n", report));

            TestContext.Out.WriteLine($"{all.Count} violations");
        }

        [Test]
        public void DocsNameNoProducts()
        {
            var root = RepoRoot();
            var banned = LoadBanned();
            var files = new List<string>();
            var docs = Path.Combine(root, "docs");
            if (Directory.Exists(docs)) files.AddRange(Directory.EnumerateFiles(docs, "*.md", SearchOption.AllDirectories));
            var fork = Path.Combine(root, "FORK.md");
            if (File.Exists(fork)) files.Add(fork);
            var report = new List<string>();
            foreach (var f in files.OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                bool fence = false;
                int no = 0;
                foreach (var raw in File.ReadLines(f))
                {
                    no++;
                    if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal)) { fence = !fence; continue; }
                    if (fence) continue;
                    var text = Regex.Replace(raw, "`[^`]*`", "");
                    foreach (Match m in banned.Pattern.Matches(text))
                    {
                        if (banned.Allow.TryGetValue(rel, out var ok) && ok.Contains(m.Value)) continue;
                        report.Add($"{rel}:{no}: {m.Value}");
                    }
                }
            }
            Assert.That(report, Is.Empty,
                "Docs name a product, brand or maker (banned-names.txt, terms.md section 7). Describe it by what it is:\n" + string.Join("\n", report.Take(60)) + (report.Count > 60 ? $"\n... and {report.Count - 60} more" : ""));
        }

        // ------------------------------------------------------------------ CR27: names in the studio and the agent's text

        // Third-party names a person reads in the studio: the network tempo sync is "Tempo Sync over the Network", not the product's name, and the
        // plug-in formats are named on the Plug-ins page only (owner's decision D3). The credits of the About window are the other place.
        static readonly Regex UiProductNames = new Regex(@"\bLink\b|\bReBuzzLink\b|\bCLAP\b|\bVST3?\b|\.vst3\b|\.clap\b");

        static readonly Dictionary<string, string> UiNameFiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ReBuzz.Studio/Shell/Preferences/PluginsPage.cs"] = "the Plug-ins page names the two formats it scans for",
            ["ReBuzz.Studio/Shell/AboutWindow.cs"] = "the credits",
            ["ReBuzz.Studio/Views/Notes/SongNotesView.cs"] = "Link is the hyperlink tool of the Song notes",
        };

        [Test]
        public void TheStudioNamesNeitherTheSyncProductNorThePlugInFormatsOutsideThePlugInsPage()
        {
            var root = RepoRoot();
            var report = new List<string>();
            foreach (var f in CsFiles(root).OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                if (UiNameFiles.ContainsKey(rel)) continue;
                foreach (var (line, text) in Literals(File.ReadAllText(f)))
                {
                    if (Regex.IsMatch(text, @"^[\w.]+$")) continue;   // a key or a tag, not text a person reads
                    if (UiProductNames.IsMatch(text)) report.Add($"{rel}:{line}: {Shorten(text)}");
                }
            }
            Assert.That(report, Is.Empty, "The studio's text names a product or a plug-in format. Write \"Tempo Sync over the Network\" (Preferences' wording), or name the format on the Plug-ins page only:\n" + string.Join("\n", report));
        }

        [Test]
        public void ThePlugInsPageStillNamesItsTwoFormats()
        {
            var text = File.ReadAllText(Path.Combine(RepoRoot(), "ReBuzz.Studio", "Shell", "Preferences", "PluginsPage.cs"));
            Assert.That(text, Does.Contain("CLAP and VST3"));
        }

        // The words an agent reads: the tool descriptions and argument texts (ReBuzz.Agent and ReBuzz/Agent) and every guide. A guide's code spans are
        // names the tools and songs know (arguments, parameters), so they are left out, and so are the parameter names a table row starts with.
        static readonly string[] AgentTextRoots = { "ReBuzz.Agent", "ReBuzz/Agent" };

        // The older argument and field names that stay as aliases (the American names are the ones the tools describe), and a name of the protocol.
        static readonly HashSet<string> AgentOldNames = new HashSet<string>(StringComparer.Ordinal) { "maximised", "colour", "notifications/cancelled" };

        // CR27 sweeps the files of its brief; the files below hold the same findings outside those paths and wait for a task that may change them
        // (reported on #331). Remove a file from this list when it is clean; the test also fails for a listed file that already is.
        static readonly HashSet<string> AgentTextPending = new HashSet<string>(StringComparer.Ordinal)
        {
            "ReBuzz.Agent/Browser/BrowserCollections.cs", "ReBuzz.Agent/Guides/MachineCatalog.cs", "ReBuzz.Agent/Guides/Prompts.cs",
            "ReBuzz.Agent/Mcp/McpServer.cs", "ReBuzz.Agent/Product.cs", "ReBuzz/Agent/AudioClipTools.cs", "ReBuzz/Agent/LiveTools.cs",
            "ReBuzz/Agent/MachineEditTools.cs", "ReBuzz/Agent/MachineTools.cs", "ReBuzz/Agent/NoteWireTools.cs", "ReBuzz/Agent/StateTools.cs",
        };

        static IEnumerable<(string File, int Line, string Text)> AgentTexts(string root)
        {
            foreach (var rel in AgentTextRoots)
            {
                var dir = Path.Combine(root, rel);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    var r = Path.GetRelativePath(root, f).Replace('\\', '/');
                    if (r.Contains("/bin/") || r.Contains("/obj/")) continue;
                    foreach (var (line, text) in Literals(File.ReadAllText(f))) yield return (r, line, text);
                }
            }
            var guides = Path.Combine(root, "ReBuzz.Agent", "Guides");
            if (Directory.Exists(guides))
                foreach (var f in Directory.EnumerateFiles(guides, "*.md", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    var r = Path.GetRelativePath(root, f).Replace('\\', '/');
                    int no = 0;
                    foreach (var raw in File.ReadLines(f))
                    {
                        no++;
                        if (Regex.IsMatch(raw, @"^\s*\|\s*(?:Quantise|Noise colour)\s*\|")) continue;   // parameter names kept so songs load
                        yield return (r, no, Regex.Replace(raw, "`[^`]*`", ""));
                    }
                }
        }

        [Test]
        public void AgentToolTextAndGuidesAreAmericanAndNameNoProducts()
        {
            var root = RepoRoot();
            var banned = LoadBanned();
            var british = new Regex(British);
            var report = new List<string>();
            var dirty = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (file, line, text) in AgentTexts(root))
            {
                if (AgentOldNames.Contains(text)) continue;
                if (AgentTextPending.Contains(file))
                {
                    if (british.IsMatch(text) || banned.Pattern.IsMatch(text)) dirty.Add(file);
                    continue;
                }
                if (british.IsMatch(text)) report.Add($"{file}:{line} [british] {Shorten(text)}");
                foreach (Match m in banned.Pattern.Matches(text))
                {
                    if (banned.Allow.TryGetValue(file, out var ok) && ok.Contains(m.Value)) continue;
                    report.Add($"{file}:{line} [banned-name {m.Value}] {Shorten(text)}");
                    break;
                }
            }
            Assert.That(AgentTextPending.Except(dirty), Is.Empty, "These files are clean now: take them off AgentTextPending");
            Assert.That(report, Is.Empty, "An agent-facing text (tool description, argument text or guide) uses a British spelling or names a product (AGENTS.md section 3):\n" +
                string.Join("\n", report.Take(60)) + (report.Count > 60 ? $"\n... and {report.Count - 60} more" : ""));
        }

        [TestCase("a Midi Controller", true)]
        [TestCase("MIDI Controller", false)]
        [TestCase("Cancelling…", true)]
        [TestCase("Canceling…", false)]
        public void TheRulesCatchTheCR27Forms(string text, bool caught)
        {
            Assert.That(Rules.Any(r => r.Pattern.IsMatch(text)), Is.EqualTo(caught));
        }

        // The rules catch what they say, and not what they shouldn't: the scan is only as good as these.
        [TestCase("-7.2dB", "ascii-minus,unit-glued")]
        [TestCase("Gain -6.0 dB", "ascii-minus")]
        [TestCase("−6.0 dB", "")]
        [TestCase("440 Hz", "")]
        [TestCase("440 Hz", "")]
        [TestCase("12 \u00B0", "percent-space")]
        [TestCase("12\u00B0", "")]
        [TestCase("250ms", "unit-glued")]
        [TestCase("{v:0.0}dB", "unit-glued")]
        [TestCase("100 %", "percent-space")]
        [TestCase("100%", "")]
        [TestCase("0–200%", "")]
        [TestCase("Colour", "british")]
        [TestCase("Normalise the level", "british")]
        [TestCase("Quantize and Normalize", "")]
        [TestCase("An organism, optimism and the 1st", "")]
        [TestCase("Canceling…", "")]
        [TestCase("Cancelling…", "british")]
        [TestCase("Midi Controller", "midi-case")]
        [TestCase("MIDI Controller", "")]
        [TestCase("Ok", "ok-case")]
        [TestCase("OK", "")]
        [TestCase("Save As...", "ascii-ellipsis")]
        [TestCase("Save As…", "")]
        [TestCase("MIDI learn", "term")]
        [TestCase("MIDI Map", "")]
        [TestCase("Select None", "term")]
        [TestCase("Deselect All", "")]
        [TestCase("Sequence editor", "term")]
        [TestCase("Arrangement", "")]
        [TestCase("Track 1, 12 bars, 1/4, -", "")]
        public void TheRulesCatchTheirForms(string text, string expected)
        {
            var found = Rules.Where(r => r.Pattern.IsMatch(text)).Select(r => r.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var want = expected.Length == 0 ? new string[0] : expected.Split(',').OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.That(found, Is.EqualTo(want), $"rules that matched \"{text}\"");
        }

        // UX58: the one label formatter (Machines/NeoBuzz.Editor/Core/LabelCase.cs), for the editor kit and the Device panel.
        [TestCase("Voice mode", "Voice Mode")]
        [TestCase("Velocity to amp", "Velocity to Amp", TestName = "SmallWordsStayLower")]
        [TestCase("Send To Return", "Send to Return")]
        [TestCase("Out of scale", "Out of Scale")]
        [TestCase("The mix", "The Mix", TestName = "ASmallWordOpeningTheLabelIsCapitalized")]
        [TestCase("LFO rate", "LFO Rate", TestName = "AnAcronymStays")]
        [TestCase("Osc A level", "Osc A Level", TestName = "ALetterStays")]
        [TestCase("Cutoff Hz", "Cutoff Hz", TestName = "AUnitStays")]
        [TestCase("Correlation (3 s)", "Correlation (3 s)", TestName = "AUnitAfterANumberStays")]
        [TestCase("odd/even", "Odd/Even")]
        [TestCase("Pre-delay", "Pre-Delay")]
        [TestCase("Built-in groove", "Built-in Groove", TestName = "ASmallWordAfterAHyphenStaysLower")]
        [TestCase("(linear)", "(Linear)", TestName = "ABracketIsSkipped")]
        [TestCase("1/4 dotted", "1/4 Dotted", TestName = "ADigitOpeningAWordStays")]
        [TestCase("Warp 1 amt", "Warp 1 Amount", TestName = "AnAbbreviationIsWrittenOut")]
        [TestCase("Hf damp", "High Damping")]
        [TestCase("Ir start", "IR Start")]
        [TestCase("HF loss", "HF Loss", TestName = "CapitalsAreNotExpanded")]
        [TestCase("LM freq", "Low Mid Freq")]
        [TestCase("XO 1", "Crossover 1")]
        [TestCase("Xover", "Crossover")]
        [TestCase("Vel \u2192 amp", "Velocity to Amp", TestName = "AnArrowBetweenWordsReadsTo")]
        [TestCase("\u2192 filter 2", "To Filter 2", TestName = "AnArrowOpeningALabelReadsTo")]
        [TestCase("-Lin", "\u2212Lin", TestName = "AHyphenOpeningAWordIsAMinus")]
        [TestCase("Anti-alias", "Anti-Alias")]
        [TestCase("one cycle \u2192", "One Cycle \u2192", TestName = "AClosingArrowStays")]
        [TestCase("", "")]
        public void LabelCaseWritesTitleCase(string text, string expected)
        {
            Assert.That(NeoBuzz.Editor.LabelCase.Format(text), Is.EqualTo(expected));
            Assert.That(NeoBuzz.Editor.LabelCase.Format(expected), Is.EqualTo(expected), "it is idempotent");
        }

        [Test]
        public void TheScannerReadsLiteralsAndSkipsComments()
        {
            var src = "var a = \"one\"; // \"two\"\n" +
                      "var b = $\"x {y:0.0}dB {{z}}\"; /* \"three\" */\n" +
                      "var c = @\"say \"\"hi\"\"\nnext\";\n" +
                      "var d = \"-5 dB\"; // wording-ok\n" +
                      "var e = '\"'; var f = \"\\u2212 1\\u00A0Hz\";\n" +
                      "var g = \"\"\"raw \"quoted\" \"\"\";\n";
            var lits = Literals(src);
            Assert.That(lits.Select(l => l.Text).ToArray(),
                Is.EqualTo(new[] { "one", "x {}dB {z}", "say \"hi\"\nnext", "− 1 Hz", "raw \"quoted\" " }));
            Assert.That(lits.Select(l => l.Line).ToArray(), Is.EqualTo(new[] { 1, 2, 3, 6, 7 }));
        }

        [Test]
        public void ParamsDefAndPresetTextsAreFound()
        {
            var def = new[]
            {
                "# a comment \"quoted\"",
                "summary Tempo-synced delay, feedback to ±99 %",
                "group Time",
                "Mode      \"Mode\"           0 2     0     enum Stereo Ping-pong Cross_over     | Stereo: each channel on its side",
                "    how Chooses how the echoes travel.",
                "    id 7",
                "    sound Stereo keeps a wide source wide.",
            };
            var texts = ParamsDefTexts(def).Select(t => t.Text).ToArray();
            Assert.That(texts, Is.EqualTo(new[]
            {
                "Tempo-synced delay, feedback to ±99 %", "Time", "Stereo: each channel on its side", "Mode",
                "Stereo", "Ping-pong", "Cross over", "Chooses how the echoes travel.", "Stereo keeps a wide source wide.",
            }));
            var prs = PresetTexts(new[] { "machine \"Neo Delay\"", "", "preset \"Mix — Dotted Eighth Throw\"", "Mode = Stereo" });
            Assert.That(prs.Select(t => t.Text).ToArray(), Is.EqualTo(new[] { "Neo Delay", "Mix — Dotted Eighth Throw" }));
        }

        [Test]
        public void BannedNamesMatchWholeWordsOnly()
        {
            var banned = LoadBanned();
            Assert.That(banned.Pattern.IsMatch("an Ableton set"), Is.True);
            Assert.That(banned.Pattern.IsMatch("Ableton"), Is.True);
            Assert.That(banned.Pattern.IsMatch("FSM_Infector_Demo.bmx"), Is.False, "an identifier is not a name");
            Assert.That(banned.Pattern.IsMatch("a finite state machine"), Is.False);
            Assert.That(banned.Pattern.IsMatch("Neo Delay"), Is.False);
        }
    }
}
