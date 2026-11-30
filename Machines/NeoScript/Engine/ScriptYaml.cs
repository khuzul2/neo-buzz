#nullable disable
// Neo Script's YAML reader (docs/specs/neo-script.md §2): a strict, documented subset of YAML, parsed by our own code (no library).
//
// Accepted: block mappings and block sequences (spaces only), flow sequences [ ] and flow mappings { } on one line, plain scalars, single-quoted and
// double-quoted scalars, and # comments. Refused, each with its line, its column and a plain-English message: anchors (&), aliases (*), tags (!), block
// scalars (| and >), document markers (--- and ...), directives (%), complex keys (?), merge keys (<<), tabs in the indentation, duplicate keys,
// escapes other than \" and \\ in double quotes, and flow collections that run over more than one line.
//
// Pure C#, no allocation concerns (it runs off the audio thread, when a script is set).

using System;
using System.Collections.Generic;
using System.Text;

namespace NeoBuzz.Script
{
    /// <summary>A problem in a script: where it is (1-based line and column) and what is wrong, in plain English.</summary>
    internal sealed class ScriptException : Exception
    {
        public int Line { get; }
        public int Col { get; }

        public ScriptException(int line, int col, string message) : base(message)
        {
            Line = line;
            Col = col;
        }

        public override string ToString() => $"line {Line}, column {Col}: {Message}";
    }

    /// <summary>One problem as the editor and the agent report it.</summary>
    internal readonly record struct ScriptDiagnostic(int Line, int Col, string Message)
    {
        public override string ToString() => $"line {Line}, column {Col}: {Message}";
    }

    internal abstract class YNode
    {
        public int Line, Col;
    }

    internal sealed class YScalar : YNode
    {
        public string Text = "";
        public bool Quoted;
        public bool IsNull => !Quoted && Text.Length == 0;
    }

    internal sealed class YMap : YNode
    {
        public readonly List<YScalar> Keys = new List<YScalar>();
        public readonly List<YNode> Values = new List<YNode>();

        public int Find(string key)
        {
            for (int i = 0; i < Keys.Count; i++) if (Keys[i].Text == key) return i;
            return -1;
        }
    }

    internal sealed class YSeq : YNode
    {
        public readonly List<YNode> Items = new List<YNode>();
    }

    internal static class ScriptYaml
    {
        struct Ln
        {
            public int Number;    // 1-based
            public int Indent;    // spaces before the text (0-based count)
            public string Text;   // comment and trailing spaces removed
        }

        public const int MaxDepth = 24;
        public const int MaxLines = 2000;

        /// <summary>Parses a script's text. Throws <see cref="ScriptException"/> with the first problem.</summary>
        public static YNode Parse(string text)
        {
            var p = new Reader(text ?? "");
            return p.Document();
        }

        sealed class Reader
        {
            readonly List<Ln> lines = new List<Ln>();
            int pos;
            int depth;

            public Reader(string text)
            {
                int number = 0;
                int start = 0;
                if (text.Length > 0 && text[0] == '﻿') start = 1;
                while (start <= text.Length)
                {
                    int end = text.IndexOf('\n', start);
                    if (end < 0) end = text.Length;
                    string raw = text.Substring(start, end - start);
                    if (raw.EndsWith('\r')) raw = raw.Substring(0, raw.Length - 1);
                    number++;
                    if (number > MaxLines) throw new ScriptException(number, 1, $"the script is longer than {MaxLines} lines");
                    Add(number, raw);
                    start = end + 1;
                    if (end == text.Length) break;
                }
            }

            void Add(int number, string raw)
            {
                int indent = 0;
                while (indent < raw.Length && raw[indent] == ' ') indent++;
                if (indent < raw.Length && raw[indent] == '\t')
                    throw new ScriptException(number, indent + 1, "a tab is not allowed in the indentation: use spaces");
                string body = StripComment(raw.Substring(indent)).TrimEnd();
                if (body.Length == 0) return;
                if (indent == 0 && (body == "---" || body == "..." || body.StartsWith("--- ") || body.StartsWith("... ")))
                    throw new ScriptException(number, 1, "document markers (--- and ...) are not supported: a script is one document");
                if (indent == 0 && body[0] == '%')
                    throw new ScriptException(number, 1, "directives (%) are not supported");
                lines.Add(new Ln { Number = number, Indent = indent, Text = body });
            }

            /// <summary>Removes a # comment: one at the start of the text, or after a space, outside quotes.</summary>
            static string StripComment(string s)
            {
                char quote = '\0';
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (quote != '\0')
                    {
                        if (quote == '"' && c == '\\') { i++; continue; }
                        if (c == quote) quote = '\0';
                        continue;
                    }
                    if ((c == '"' || c == '\'') && OpensQuote(s, i)) { quote = c; continue; }
                    if (c == '#' && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t')) return s.Substring(0, i);
                }
                return s;
            }

            static bool OpensQuote(string s, int i)
            {
                int j = i - 1;
                while (j >= 0 && s[j] == ' ') j--;
                if (j < 0) return true;
                char p = s[j];
                return p == ':' || p == ',' || p == '[' || p == '{' || p == '-';
            }

            public YNode Document()
            {
                if (lines.Count == 0) return new YMap { Line = 1, Col = 1 };
                var root = Block(lines[0].Indent);
                if (pos < lines.Count)
                    throw new ScriptException(lines[pos].Number, lines[pos].Indent + 1, "unexpected indentation or text: this line does not line up with the lines above it");
                return root;
            }

            static bool IsSeqItem(string text) => text[0] == '-' && (text.Length == 1 || text[1] == ' ');

            YNode Block(int indent)
            {
                if (++depth > MaxDepth) throw new ScriptException(lines[pos].Number, lines[pos].Indent + 1, $"nested more than {MaxDepth} levels deep");
                try
                {
                    var ln = lines[pos];
                    if (IsSeqItem(ln.Text)) return Seq(indent);
                    if (KeyColon(ln.Text) >= 0) return Map(indent);
                    pos++;
                    return Inline(ln.Text, ln.Number, ln.Indent + 1, false);
                }
                finally { depth--; }
            }

            YNode Seq(int indent)
            {
                var seq = new YSeq { Line = lines[pos].Number, Col = indent + 1 };
                while (pos < lines.Count && lines[pos].Indent == indent && IsSeqItem(lines[pos].Text))
                {
                    var ln = lines[pos];
                    string rest = ln.Text.Substring(1);
                    int k = 0;
                    while (k < rest.Length && rest[k] == ' ') k++;
                    rest = rest.Substring(k);
                    if (rest.Length == 0)
                    {
                        pos++;
                        if (pos < lines.Count && lines[pos].Indent > indent) seq.Items.Add(Block(lines[pos].Indent));
                        else seq.Items.Add(new YScalar { Line = ln.Number, Col = indent + 1 });
                        continue;
                    }
                    int itemIndent = indent + 1 + k;
                    // The item's text is a line of its own, indented to where it starts: "- key: v" continues with keys at that column.
                    lines[pos] = new Ln { Number = ln.Number, Indent = itemIndent, Text = rest };
                    seq.Items.Add(Block(itemIndent));
                }
                return seq;
            }

            YNode Map(int indent)
            {
                var map = new YMap { Line = lines[pos].Number, Col = indent + 1 };
                while (pos < lines.Count && lines[pos].Indent == indent && !IsSeqItem(lines[pos].Text))
                {
                    var ln = lines[pos];
                    int c = KeyColon(ln.Text);
                    if (c < 0)
                        throw new ScriptException(ln.Number, indent + 1, "expected \"name: value\" here");
                    string keyText = ln.Text.Substring(0, c).TrimEnd();
                    var key = Scalar(keyText, ln.Number, indent + 1, true);
                    if (key.Text.Length == 0 && !key.Quoted) throw new ScriptException(ln.Number, indent + 1, "a name is missing before the colon");
                    if (key.Text == "<<" && !key.Quoted) throw new ScriptException(ln.Number, indent + 1, "merge keys (<<) are not supported");
                    if (map.Find(key.Text) >= 0) throw new ScriptException(ln.Number, indent + 1, $"the name \"{key.Text}\" is used twice in the same place");
                    string rest = ln.Text.Substring(c + 1);
                    int k = 0;
                    while (k < rest.Length && rest[k] == ' ') k++;
                    rest = rest.Substring(k);
                    int valueCol = indent + c + 1 + k + 1;
                    map.Keys.Add(key);
                    pos++;
                    YNode value;
                    if (rest.Length == 0)
                    {
                        if (pos < lines.Count && lines[pos].Indent > indent) value = Block(lines[pos].Indent);
                        else if (pos < lines.Count && lines[pos].Indent == indent && IsSeqItem(lines[pos].Text)) value = Seq(indent);
                        else value = new YScalar { Line = ln.Number, Col = indent + c + 2 };
                    }
                    else
                    {
                        value = Inline(rest, ln.Number, valueCol, false);
                        if (pos < lines.Count && lines[pos].Indent > indent)
                            throw new ScriptException(lines[pos].Number, lines[pos].Indent + 1, "this line is indented under a value that is already complete: a value cannot continue on the next line");
                    }
                    map.Values.Add(value);
                }
                return map;
            }

            /// <summary>The index of the colon that ends a key (followed by a space or the end), outside quotes and brackets; -1 if the text is not "key: ...".</summary>
            static int KeyColon(string s)
            {
                if (s[0] == '[' || s[0] == '{') return -1;
                char quote = '\0';
                int depthB = 0;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (quote != '\0')
                    {
                        if (quote == '"' && c == '\\') { i++; continue; }
                        if (c == quote) quote = '\0';
                        continue;
                    }
                    if ((c == '"' || c == '\'') && (i == 0 || OpensQuote(s, i))) { quote = c; continue; }
                    if (c == '[' || c == '{' || c == '(') depthB++;
                    else if (c == ']' || c == '}' || c == ')') depthB--;
                    else if (c == ':' && depthB <= 0 && (i + 1 == s.Length || s[i + 1] == ' ')) return i;
                }
                return -1;
            }

            // ------------------------------------------------------------------ values on one line

            YNode Inline(string text, int line, int col, bool inFlow)
            {
                text = text.Trim();
                if (text.Length == 0) return new YScalar { Line = line, Col = col };
                if (text[0] == '[' || text[0] == '{')
                {
                    var f = new Flow(text, line, col);
                    var node = f.Value();
                    f.End();
                    return node;
                }
                return Scalar(text, line, col, false);
            }

            static void Refuse(string text, int line, int col)
            {
                switch (text[0])
                {
                    case '&': throw new ScriptException(line, col, "anchors (&) are not supported");
                    case '*': throw new ScriptException(line, col, "aliases (*) are not supported");
                    case '!': throw new ScriptException(line, col, "tags (!) are not supported");
                    case '|':
                    case '>': throw new ScriptException(line, col, "block scalars (| and >) are not supported: write the value on one line");
                    case '?': if (text.Length == 1 || text[1] == ' ') throw new ScriptException(line, col, "complex keys (?) are not supported"); break;
                    case '@':
                    case '`': throw new ScriptException(line, col, $"a value cannot start with {text[0]}: put it in quotes");
                }
            }

            internal static YScalar Scalar(string text, int line, int col, bool isKey)
            {
                text = text.Trim();
                var s = new YScalar { Line = line, Col = col };
                if (text.Length == 0) return s;
                if (text[0] == '"' || text[0] == '\'')
                {
                    s.Quoted = true;
                    s.Text = Unquote(text, line, col, out int used);
                    if (used != text.Length) throw new ScriptException(line, col + used, "there is text after the closing quote");
                    return s;
                }
                Refuse(text, line, col);
                s.Text = text;
                return s;
            }

            /// <summary>Reads a quoted scalar at the start of <paramref name="text"/>; <paramref name="used"/> is the number of characters it took.</summary>
            internal static string Unquote(string text, int line, int col, out int used)
            {
                char q = text[0];
                var sb = new StringBuilder();
                for (int i = 1; i < text.Length; i++)
                {
                    char c = text[i];
                    if (q == '\'')
                    {
                        if (c == '\'')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                            used = i + 1;
                            return sb.ToString();
                        }
                        sb.Append(c);
                    }
                    else
                    {
                        if (c == '\\')
                        {
                            if (i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\')) { sb.Append(text[i + 1]); i++; continue; }
                            string what = i + 1 < text.Length ? "\\" + text[i + 1] : "\\";
                            throw new ScriptException(line, col + i, $"the escape {what} is not supported: only \\\" and \\\\ are");
                        }
                        if (c == '"') { used = i + 1; return sb.ToString(); }
                        sb.Append(c);
                    }
                }
                throw new ScriptException(line, col, "this quote is never closed");
            }

            /// <summary>A flow sequence or mapping on one line.</summary>
            sealed class Flow
            {
                readonly string s;
                readonly int line, col0;
                int i;
                int depth;

                public Flow(string s, int line, int col0) { this.s = s; this.line = line; this.col0 = col0; }

                int Col => col0 + i;

                ScriptException Error(string message) => new ScriptException(line, Col, message);

                void Skip() { while (i < s.Length && s[i] == ' ') i++; }

                public void End()
                {
                    Skip();
                    if (i < s.Length) throw Error("there is text after the end of the list or mapping");
                }

                public YNode Value()
                {
                    if (++depth > MaxDepth) throw Error($"nested more than {MaxDepth} levels deep");
                    try
                    {
                        Skip();
                        if (i >= s.Length) throw Error("the list or mapping is never closed: [ ] and { } must close on the same line");
                        char c = s[i];
                        if (c == '[') return Seq();
                        if (c == '{') return Map();
                        return Item(false);
                    }
                    finally { depth--; }
                }

                YNode Seq()
                {
                    var seq = new YSeq { Line = line, Col = Col };
                    i++;
                    while (true)
                    {
                        Skip();
                        if (i >= s.Length) throw Error("the list is never closed: [ ] must close on the same line");
                        if (s[i] == ']') { i++; return seq; }
                        var item = Value();
                        seq.Items.Add(item);
                        Skip();
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == ']') { i++; return seq; }
                        throw Error("expected a comma or ] here");
                    }
                }

                YNode Map()
                {
                    var map = new YMap { Line = line, Col = Col };
                    i++;
                    while (true)
                    {
                        Skip();
                        if (i >= s.Length) throw Error("the mapping is never closed: { } must close on the same line");
                        if (s[i] == '}') { i++; return map; }
                        int keyCol = Col;
                        var key = Item(true);
                        if (key is not YScalar ks) throw new ScriptException(line, keyCol, "a name is expected here");
                        Skip();
                        if (i >= s.Length || s[i] != ':') throw Error($"expected a colon after \"{ks.Text}\"");
                        if (i + 1 < s.Length && s[i + 1] != ' ' && s[i + 1] != ',' && s[i + 1] != '}') throw Error("put a space after the colon");
                        i++;
                        if (map.Find(ks.Text) >= 0) throw new ScriptException(line, keyCol, $"the name \"{ks.Text}\" is used twice in the same place");
                        Skip();
                        YNode value;
                        if (i < s.Length && (s[i] == ',' || s[i] == '}')) value = new YScalar { Line = line, Col = Col };
                        else value = Value();
                        map.Keys.Add(ks);
                        map.Values.Add(value);
                        Skip();
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == '}') { i++; return map; }
                        throw Error("expected a comma or } here");
                    }
                }

                /// <summary>A scalar: quoted, or plain up to a comma or closing bracket (brackets and parentheses inside it, as in notes[i] and rand(1, 3), nest).</summary>
                YNode Item(bool isKey)
                {
                    Skip();
                    int start = i;
                    int startCol = Col;
                    if (i >= s.Length) throw Error("a value is missing here");
                    if (s[i] == '"' || s[i] == '\'')
                    {
                        string t = Unquote(s.Substring(i), line, startCol, out int used);
                        i += used;
                        return new YScalar { Line = line, Col = startCol, Text = t, Quoted = true };
                    }
                    int nest = 0;
                    while (i < s.Length)
                    {
                        char c = s[i];
                        if (c == '(' || c == '[') nest++;
                        else if (c == ')' || c == ']')
                        {
                            if (nest == 0) break;
                            nest--;
                        }
                        else if (nest == 0 && (c == ',' || c == '}')) break;
                        else if (nest == 0 && c == '{') throw Error("a { here starts a mapping: put it after a name and a colon");
                        else if (nest == 0 && isKey && c == ':' && (i + 1 >= s.Length || s[i + 1] == ' ' || s[i + 1] == ',' || s[i + 1] == '}')) break;
                        i++;
                    }
                    string text = s.Substring(start, i - start).Trim();
                    if (text.Length > 0) Refuse(text, line, startCol);
                    return new YScalar { Line = line, Col = startCol, Text = text };
                }
            }
        }
    }
}
