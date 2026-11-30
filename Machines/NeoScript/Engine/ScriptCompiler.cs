#nullable disable
// Neo Script's compiler (docs/specs/neo-script.md §2 and §3): the YAML tree (ScriptYaml) to a flat program (ScriptProgram). It runs off the audio thread, when a
// script is set. The first problem stops it, with its line, column and a plain-English message. Expressions are parsed to a small tree, folded where they are
// constants (note names, 12 * 2, 1 / 4) and emitted as instructions for a stack machine with a fixed stack.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using NeoBuzz.Dsp;

namespace NeoBuzz.Script
{
    // ====================================================================================================================== expressions

    abstract class Ex { public int Line, Col; }
    sealed class ExNum : Ex { public double V; }
    sealed class ExName : Ex { public string Name; }
    sealed class ExBin : Ex { public string Op; public Ex L, R; }
    sealed class ExUn : Ex { public string Op; public Ex E; }
    sealed class ExCall : Ex { public string Name; public List<Ex> Args = new List<Ex>(); }
    sealed class ExIndex : Ex { public Ex List, Index; }
    sealed class ExList : Ex { public List<Ex> Items = new List<Ex>(); }

    /// <summary>The words a bare name can stand for in a given place.</summary>
    enum Words { None, Shape, Mode }

    /// <summary>The words, built-ins and tables of the language, shared by the compiler, the VM, the guide and the agent.</summary>
    internal static class ScriptLanguage
    {
        public static readonly string[] ModeNames =
        {
            "chromatic", "major", "minor", "harmonic_minor", "melodic_minor", "dorian", "phrygian", "lydian", "mixolydian", "locrian", "major_pentatonic", "minor_pentatonic",
        };

        public static readonly string[] ShapeNames =
        {
            "maj", "min", "dim", "aug", "sus2", "sus4", "maj7", "min7", "dom7", "dim7", "hdim7", "maj6", "min6", "maj9", "min9", "dom9", "add9", "power", "octave",
        };

        public static readonly int[][] Shapes =
        {
            new[] { 0, 4, 7 }, new[] { 0, 3, 7 }, new[] { 0, 3, 6 }, new[] { 0, 4, 8 }, new[] { 0, 2, 7 }, new[] { 0, 5, 7 },
            new[] { 0, 4, 7, 11 }, new[] { 0, 3, 7, 10 }, new[] { 0, 4, 7, 10 }, new[] { 0, 3, 6, 9 }, new[] { 0, 3, 6, 10 }, new[] { 0, 4, 7, 9 }, new[] { 0, 3, 7, 9 },
            new[] { 0, 4, 7, 11, 14 }, new[] { 0, 3, 7, 10, 14 }, new[] { 0, 4, 7, 10, 14 }, new[] { 0, 4, 7, 14 }, new[] { 0, 7 }, new[] { 0, 12 },
        };

        /// <summary>The built-in functions: name, number of arguments, and what each does (for the agent's list).</summary>
        public static readonly (string Name, string Signature, string What)[] Builtins =
        {
            ("rand", "rand(a, b)", "a random number from a up to b, from the seeded generator"),
            ("irand", "irand(a, b)", "a random whole number from a to b, both included"),
            ("chance", "chance(p)", "1 with the probability p (0 to 1), else 0"),
            ("choose", "choose(list)", "one item of a list, at random"),
            ("scale", "scale(root, mode, degree)", "the note that is degree steps up a scale from root; degree wraps into octaves and may be negative"),
            ("euclid", "euclid(hits, steps, rotate)", "1 when the current step is a hit of a Euclidean rhythm of hits in steps, else 0"),
            ("sin", "sin(phase)", "a sine of a phase in cycles (1 is one turn), from -1 to 1"),
            ("tri", "tri(phase)", "a triangle of a phase in cycles, from -1 to 1"),
            ("saw", "saw(phase)", "a rising saw of a phase in cycles, from -1 to 1"),
            ("clamp", "clamp(x, low, high)", "x kept between low and high"),
            ("abs", "abs(x)", "x without its sign"),
            ("min", "min(a, b)", "the smaller of two numbers"),
            ("max", "max(a, b)", "the larger of two numbers"),
            ("floor", "floor(x)", "x rounded down to a whole number"),
            ("round", "round(x)", "x rounded to the nearest whole number"),
        };

        public static readonly string[] ReadOnly = { "step", "bar", "beat", "tempo", "a", "b", "c", "d", "e", "f", "g", "h", "in.pitch", "in.vel" };

        static readonly HashSet<string> reserved = BuildReserved();

        static HashSet<string> BuildReserved()
        {
            var set = new HashSet<string> { "step", "bar", "beat", "tempo", "in", "true", "false", "and", "or", "not", "i", "j", "k", "a", "b", "c", "d", "e", "f", "g", "h" };
            foreach (var b in Builtins) set.Add(b.Name);
            foreach (var m in ModeNames) set.Add(m);
            foreach (var s in ShapeNames) set.Add(s);
            set.Add("natural_minor");
            return set;
        }

        public static bool IsReserved(string name) => reserved.Contains(name) || IsNoteName(name, out _);

        public static bool IsIdentifier(string s)
        {
            if (string.IsNullOrEmpty(s) || !(char.IsAsciiLetter(s[0]) || s[0] == '_')) return false;
            for (int i = 1; i < s.Length; i++) if (!(char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) return false;
            return true;
        }

        /// <summary>A note name such as C3, F#2 or Bb4 (C3 is MIDI 60). Octaves 0 to 8.</summary>
        public static bool IsNoteName(string s, out int midi)
        {
            midi = 0;
            if (s.Length < 2 || s[0] < 'A' || s[0] > 'G') return false;
            int semi = s[0] switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, _ => 11 };
            int i = 1;
            if (s[i] == '#') { semi++; i++; }
            else if (s[i] == 'b' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])) { semi--; i++; }
            if (i >= s.Length || s.Length - i > 1 || !char.IsAsciiDigit(s[i])) return false;
            int oct = s[i] - '0';
            midi = 12 * (oct + 2) + semi;
            return true;
        }

        public static int ModeIndex(string word) => word == "natural_minor" ? 2 : Array.IndexOf(ModeNames, word);
        public static int ShapeIndex(string word) => Array.IndexOf(ShapeNames, word);
    }

    // ====================================================================================================================== the compiler

    internal sealed class ScriptCompiler
    {
        public const int MaxVars = 128;
        public const int MaxListLength = 64;
        const int MaxStack = 48;

        readonly List<Ins> code = new List<Ins>();
        readonly List<double> mem = new List<double>();
        readonly List<ScriptVar> vars = new List<ScriptVar>();
        readonly Dictionary<string, ScriptVar> varByName = new Dictionary<string, ScriptVar>();
        readonly List<string> targets = new List<string>();
        readonly List<double> smooth = new List<double>();
        readonly List<(string Name, int Cell)> loops = new List<(string, int)>();
        string currentHandler;
        int depth, maxDepth;

        /// <summary>Compiles a script's text. Never throws: a problem comes back as <see cref="ScriptCompileResult.Error"/>.</summary>
        public static ScriptCompileResult Compile(string text)
        {
            var sw = Stopwatch.StartNew();
            var result = new ScriptCompileResult();
            try
            {
                var c = new ScriptCompiler();
                result.Program = c.Build(text ?? "");
            }
            catch (ScriptException e)
            {
                result.Error = new ScriptDiagnostic(e.Line, e.Col, e.Message);
            }
            catch (Exception e)
            {
                // Whatever else: a bug in the compiler must not take the machine down; the script is refused.
                result.Error = new ScriptDiagnostic(1, 1, "the script could not be read (" + e.GetType().Name + ")");
            }
            result.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        static ScriptException Err(YNode n, string message) => new ScriptException(n.Line, n.Col, message);

        // ------------------------------------------------------------------ the top level

        static readonly string[] TopKeys = { "name", "about", "grid", "seed", "vars", "targets", "on_start", "on_step", "on_bar", "on_note" };

        ScriptProgram Build(string text)
        {
            var root = ScriptYaml.Parse(text);
            var p = new ScriptProgram { Text = text };
            p.TextHash = Hash(text);
            if (root is YScalar rs)
            {
                if (rs.IsNull) root = new YMap { Line = 1, Col = 1 };
                else throw Err(rs, "a script is a list of names with values, such as \"grid: 1/16\" and \"on_step:\"");
            }
            if (root is YSeq) throw Err(root, "a script is a list of names with values (grid, vars, on_step ...), not a list of dashes");
            var top = (YMap)root;
            foreach (var key in top.Keys)
                if (Array.IndexOf(TopKeys, key.Text) < 0)
                    throw Err(key, $"\"{key.Text}\" is not a name a script has at its top. These are: grid, seed, vars, targets, on_start, on_step, on_bar, on_note");

            int gi = top.Find("grid");
            if (gi >= 0) ReadGrid(top.Values[gi], p);
            int si = top.Find("seed");
            if (si >= 0)
            {
                double v = ConstNumber(top.Values[si], "the seed");
                if (v < 0 || v > 2147483647 || v != Math.Floor(v)) throw Err(top.Values[si], "the seed is a whole number from 0 to 2147483647");
                p.Seed = (int)v;
            }
            int vi = top.Find("vars");
            if (vi >= 0) ReadVars(top.Values[vi]);
            int ti = top.Find("targets");
            if (ti >= 0) ReadTargets(top.Values[ti]);

            for (int h = 0; h < Handler.Count; h++)
            {
                int hi = top.Find(Handler.Names[h]);
                if (hi < 0) continue;
                var body = top.Values[hi];
                if (body is YScalar bs && bs.IsNull) continue;
                currentHandler = Handler.Names[h];
                p.Start[h] = code.Count;
                loops.Clear();
                Actions(body);
                Emit(Op.End);
                if (code.Count > ScriptProgram.MaxInstructions) throw Err(body, $"the script is too long ({ScriptProgram.MaxInstructions} instructions at most)");
            }

            p.Code = code.ToArray();
            p.MemInit = mem.ToArray();
            p.Mem = (double[])p.MemInit.Clone();
            p.Vars.AddRange(vars);
            p.TargetNames = targets.ToArray();
            p.TargetSmoothMs = smooth.ToArray();
            return p;
        }

        static int Hash(string s)
        {
            unchecked
            {
                int h = (int)2166136261;
                foreach (char c in s) h = (h ^ c) * 16777619;
                return h;
            }
        }

        void ReadGrid(YNode node, ScriptProgram p)
        {
            if (node is not YScalar s || s.IsNull) throw Err(node, "grid is a step length such as 1/16, 1/8t (a triplet) or 1/4");
            string t = s.Text.Trim();
            bool triplet = t.EndsWith("t", StringComparison.OrdinalIgnoreCase);
            string body = triplet ? t.Substring(0, t.Length - 1) : t;
            int[] ok = { 1, 2, 4, 8, 16, 32, 64 };
            if (!body.StartsWith("1/") || !int.TryParse(body.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || Array.IndexOf(ok, n) < 0)
                throw Err(s, $"\"{t}\" is not a grid: use 1/1, 1/2, 1/4, 1/8, 1/16, 1/32 or 1/64, with a t after it for triplets (1/8t)");
            double beats = 4.0 / n;
            if (triplet) beats = beats * 2.0 / 3.0;
            p.GridBeats = beats;
            p.GridText = "1/" + n + (triplet ? "t" : "");
        }

        double ConstNumber(YNode node, string what)
        {
            var ex = ParseValue(node, Words.None);
            ex = Fold(ex);
            if (ex is not ExNum n) throw Err(node, $"{what} must be a plain number (or a note name), not something that changes");
            return n.V;
        }

        void ReadVars(YNode node)
        {
            if (node is YScalar vs && vs.IsNull) return;
            if (node is not YMap map) throw Err(node, "vars is a list of names with start values: \"count: 0\" or \"notes: [0, 3, 7]\"");
            for (int i = 0; i < map.Keys.Count; i++)
            {
                var key = map.Keys[i];
                string name = key.Text;
                if (!ScriptLanguage.IsIdentifier(name)) throw Err(key, $"\"{name}\" is not a name for a variable: use letters, digits and _, starting with a letter");
                if (ScriptLanguage.IsReserved(name)) throw Err(key, $"\"{name}\" is a word the language uses: choose another name");
                if (varByName.ContainsKey(name)) throw Err(key, $"the variable \"{name}\" is defined twice");
                if (vars.Count >= MaxVars) throw Err(key, $"a script has at most {MaxVars} variables");
                var v = map.Values[i];
                var info = new ScriptVar { Name = name, Offset = mem.Count };
                if (v is YSeq seq)
                {
                    if (seq.Items.Count == 0) throw Err(seq, $"the list \"{name}\" is empty: give it at least one value");
                    if (seq.Items.Count > MaxListLength) throw Err(seq, $"a list has at most {MaxListLength} values");
                    info.Length = seq.Items.Count;
                    foreach (var item in seq.Items) mem.Add(ConstNumber(item, "a list value"));
                }
                else
                {
                    if (v is YScalar sc && sc.IsNull) throw Err(key, $"\"{name}\" has no start value: write \"{name}: 0\"");
                    mem.Add(ConstNumber(v, $"the start value of \"{name}\""));
                }
                if (mem.Count > ScriptProgram.MaxMemory) throw Err(key, "the variables are too large");
                vars.Add(info);
                varByName[name] = info;
            }
        }

        void ReadTargets(YNode node)
        {
            if (node is YScalar ts && ts.IsNull) return;
            void Add(YScalar name, double ms)
            {
                if (!ScriptLanguage.IsIdentifier(name.Text)) throw Err(name, $"\"{name.Text}\" is not a name for a target: use letters, digits and _, starting with a letter");
                if (targets.Contains(name.Text)) throw Err(name, $"the target \"{name.Text}\" is listed twice");
                if (targets.Count >= ScriptProgram.MaxTargets) throw Err(name, $"a script has at most {ScriptProgram.MaxTargets} targets");
                targets.Add(name.Text);
                smooth.Add(ms);
            }
            double ReadSmooth(YNode settings)
            {
                if (settings is YScalar sc && sc.IsNull) return 10;
                if (settings is not YMap m) throw Err(settings, "a target takes settings in braces: {smooth: 50}");
                for (int i = 0; i < m.Keys.Count; i++)
                    if (m.Keys[i].Text != "smooth") throw Err(m.Keys[i], $"\"{m.Keys[i].Text}\" is not a target setting: the only one is smooth (in milliseconds)");
                int si = m.Find("smooth");
                if (si < 0) return 10;
                double v = ConstNumber(m.Values[si], "smooth");
                if (v < 0 || v > 10000) throw Err(m.Values[si], "smooth is a time in milliseconds from 0 to 10000");
                return v;
            }
            if (node is YMap map)
            {
                for (int i = 0; i < map.Keys.Count; i++) Add(map.Keys[i], ReadSmooth(map.Values[i]));
            }
            else if (node is YSeq seq)
            {
                foreach (var item in seq.Items)
                {
                    if (item is YScalar s) Add(s, 10);
                    else if (item is YMap m)
                    {
                        // {name: cutoff, smooth: 50}
                        int ni = m.Find("name");
                        if (ni >= 0 && m.Values[ni] is YScalar ns)
                        {
                            var rest = new YMap { Line = m.Line, Col = m.Col };
                            for (int i = 0; i < m.Keys.Count; i++) if (i != ni) { rest.Keys.Add(m.Keys[i]); rest.Values.Add(m.Values[i]); }
                            Add(ns, ReadSmooth(rest));
                        }
                        else if (m.Keys.Count == 1) Add(m.Keys[0], ReadSmooth(m.Values[0]));
                        else throw Err(m, "write a target as its name, or as {name: cutoff, smooth: 50}");
                    }
                    else throw Err(item, "a target is a name");
                }
            }
            else throw Err(node, "targets is a list of names: [cutoff, resonance]");
        }

        // ------------------------------------------------------------------ actions

        static readonly string[] Primary = { "note", "chord", "set", "let", "pass", "if", "every", "chance", "repeat" };

        void Actions(YNode node)
        {
            if (node is YScalar s)
            {
                if (s.IsNull) return;
                throw Err(s, "a list of actions is expected here, each starting with a dash and a name such as \"- note: C3\"");
            }
            if (node is YMap single) { Action(single); return; }
            foreach (var item in ((YSeq)node).Items)
            {
                if (item is YMap m) Action(m);
                else if (item is YScalar sc && sc.IsNull) continue;
                else throw Err(item, "an action looks like \"note: C3\" or \"set: {cutoff: 0.5}\"");
            }
        }

        void Action(YMap m)
        {
            depth = 0;
            if (m.Keys.Count == 0) return;
            string primary = null;
            foreach (var key in m.Keys)
            {
                if (Array.IndexOf(Primary, key.Text) >= 0)
                {
                    if (primary != null) throw Err(key, $"\"{key.Text}\" and \"{primary}\" are two actions: start the second with its own dash");
                    primary = key.Text;
                }
            }
            if (primary == null)
            {
                var k = m.Keys[0];
                bool secondary = k.Text == "then" || k.Text == "else" || k.Text == "do" || k.Text == "offset";
                throw Err(k, secondary
                    ? $"\"{k.Text}\" needs an action before it (if, every, chance or repeat)"
                    : $"\"{k.Text}\" is not an action. The actions are: note, chord, set, let, pass, if, every, chance, repeat");
            }
            string[] allowed = primary switch
            {
                "if" => new[] { "if", "then", "else" },
                "every" => new[] { "every", "do", "then", "else", "offset" },
                "chance" => new[] { "chance", "do", "then", "else" },
                "repeat" => new[] { "repeat", "do" },
                _ => new[] { primary },
            };
            foreach (var key in m.Keys)
                if (Array.IndexOf(allowed, key.Text) < 0)
                    throw Err(key, $"\"{key.Text}\" does not belong with \"{primary}\"" + (primary is "note" or "chord" or "set" or "let" or "pass" ? ": start it with its own dash" : ""));

            int pi = m.Find(primary);
            var value = m.Values[pi];
            switch (primary)
            {
                case "note": Note(m.Keys[pi], value); break;
                case "chord": Chord(m.Keys[pi], value); break;
                case "set": SetAction(m.Keys[pi], value); break;
                case "let": LetAction(m.Keys[pi], value); break;
                case "pass":
                    if (currentHandler != "on_note") throw Err(m.Keys[pi], "pass only means something inside on_note: it lets the note that arrived go through");
                    Value(value, Words.None);
                    Emit(Op.Pass);
                    break;
                case "if": Conditional(m, value, "then", "else"); break;
                case "every": Every(m, value); break;
                case "chance": Chance(m, value); break;
                case "repeat": Repeat(m, value); break;
            }
        }

        YNode Body(YMap m, string primary, params string[] names)
        {
            foreach (var n in names)
            {
                int i = m.Find(n);
                if (i >= 0) return m.Values[i];
            }
            throw Err(m.Keys[m.Find(primary)], $"\"{primary}\" needs a \"{names[0]}:\" list of actions under it");
        }

        void Conditional(YMap m, YNode cond, string thenName, string elseName)
        {
            Value(cond, Words.None);
            int jz = Emit(Op.Jz);
            depth = 0;
            Actions(Body(m, "if", thenName));
            int ei = m.Find(elseName);
            if (ei >= 0)
            {
                int jmp = Emit(Op.Jmp);
                Patch(jz, code.Count);
                Actions(m.Values[ei]);
                Patch(jmp, code.Count);
            }
            else Patch(jz, code.Count);
        }

        void Every(YMap m, YNode n)
        {
            // (step - offset) % n == 0
            Emit(Op.Step);
            int oi = m.Find("offset");
            if (oi >= 0) { Value(m.Values[oi], Words.None); Emit(Op.Sub); }
            Value(n, Words.None);
            Emit(Op.Mod);
            EmitConst(0);
            Emit(Op.Eq);
            int jz = Emit(Op.Jz);
            depth = 0;
            Actions(Body(m, "every", "do", "then"));
            int ei = m.Find("else");
            if (ei >= 0)
            {
                int jmp = Emit(Op.Jmp);
                Patch(jz, code.Count);
                Actions(m.Values[ei]);
                Patch(jmp, code.Count);
            }
            else Patch(jz, code.Count);
        }

        void Chance(YMap m, YNode p)
        {
            Value(p, Words.None);
            Emit(Op.Chance);
            int jz = Emit(Op.Jz);
            depth = 0;
            Actions(Body(m, "chance", "do", "then"));
            int ei = m.Find("else");
            if (ei >= 0)
            {
                int jmp = Emit(Op.Jmp);
                Patch(jz, code.Count);
                Actions(m.Values[ei]);
                Patch(jmp, code.Count);
            }
            else Patch(jz, code.Count);
        }

        static readonly string[] LoopNames = { "i", "j", "k" };

        void Repeat(YMap m, YNode n)
        {
            if (loops.Count >= LoopNames.Length) throw Err(n, "repeat can be nested three deep at most");
            int cell = mem.Count;
            mem.Add(0); mem.Add(0);
            if (mem.Count > ScriptProgram.MaxMemory) throw Err(n, "the script is too large");
            Value(n, Words.None);
            Emit(Op.RepeatInit, cell);
            depth = 0;
            int next = Emit(Op.RepeatNext, cell);
            loops.Add((LoopNames[loops.Count], cell + 1));
            Actions(Body(m, "repeat", "do"));
            loops.RemoveAt(loops.Count - 1);
            Emit(Op.Jmp, next);
            var ins = code[next];
            ins.B = code.Count;
            code[next] = ins;
        }

        void Note(YScalar at, YNode node)
        {
            YNode pitch = null, vel = null, len = null, delay = null;
            if (node is YMap m)
            {
                for (int i = 0; i < m.Keys.Count; i++)
                {
                    switch (m.Keys[i].Text)
                    {
                        case "pitch": pitch = m.Values[i]; break;
                        case "vel": vel = m.Values[i]; break;
                        case "len": len = m.Values[i]; break;
                        case "delay": delay = m.Values[i]; break;
                        default: throw Err(m.Keys[i], $"\"{m.Keys[i].Text}\" is not a setting of a note. A note has pitch, vel, len and delay");
                    }
                }
                if (pitch == null) throw Err(at, "a note needs a pitch: \"note: {pitch: C3}\"");
            }
            else if (node is YScalar s && !s.IsNull) pitch = s;
            else throw Err(at, "a note needs a pitch: \"note: C3\" or \"note: {pitch: C3, vel: 100}\"");
            Value(pitch, Words.None);
            if (vel != null) Value(vel, Words.None); else EmitConst(100);
            if (len != null) Value(len, Words.None); else EmitConst(1);
            if (delay != null) Value(delay, Words.None); else EmitConst(0);
            Emit(Op.Note);
            Pop(4);
        }

        void Chord(YScalar at, YNode node)
        {
            if (node is not YMap m) throw Err(at, "a chord needs a root: \"chord: {root: C3, shape: min7}\"");
            YNode root = null, shape = null, vel = null, len = null, delay = null;
            for (int i = 0; i < m.Keys.Count; i++)
            {
                switch (m.Keys[i].Text)
                {
                    case "root": root = m.Values[i]; break;
                    case "shape": shape = m.Values[i]; break;
                    case "vel": vel = m.Values[i]; break;
                    case "len": len = m.Values[i]; break;
                    case "delay": delay = m.Values[i]; break;
                    default: throw Err(m.Keys[i], $"\"{m.Keys[i].Text}\" is not a setting of a chord. A chord has root, shape, vel, len and delay");
                }
            }
            if (root == null) throw Err(at, "a chord needs a root: \"chord: {root: C3, shape: min7}\"");
            Value(root, Words.None);
            // The shape comes last on the stack's side: root, vel, len, delay, then the shape or a list.
            if (vel != null) Value(vel, Words.None); else EmitConst(100);
            if (len != null) Value(len, Words.None); else EmitConst(1);
            if (delay != null) Value(delay, Words.None); else EmitConst(0);
            if (shape == null) { EmitConst(0); Emit(Op.ChordT); Pop(5); return; }
            ExList literal = null;
            ExName listName = null;
            Ex shapeEx;
            if (shape is YSeq seq)
            {
                literal = new ExList { Line = seq.Line, Col = seq.Col };
                foreach (var item in seq.Items) literal.Items.Add(ParseValue(item, Words.None));
                shapeEx = literal;
            }
            else
            {
                shapeEx = ParseValue(shape, Words.Shape);
                if (shapeEx is ExName nn && varByName.TryGetValue(nn.Name, out var sv) && sv.IsList) listName = nn;
            }
            if (literal != null || listName != null)
            {
                var (off, len2) = ListRef(literal != null ? (Ex)literal : listName);
                if (len2 > 16) throw Err(shape, "a chord has at most 16 notes");
                Emit(Op.ChordL, off, len2);
            }
            else
            {
                Emit(shapeEx, Words.Shape);
                Emit(Op.ChordT);
                Pop(1);
            }
            Pop(4);
        }

        void SetAction(YScalar at, YNode node)
        {
            if (node is not YMap m || m.Keys.Count == 0) throw Err(at, "set takes a target and a value: \"set: {cutoff: 0.5}\"");
            for (int i = 0; i < m.Keys.Count; i++)
            {
                int slot = targets.IndexOf(m.Keys[i].Text);
                if (slot < 0)
                    throw Err(m.Keys[i], targets.Count == 0
                        ? $"\"{m.Keys[i].Text}\" is not a target: the script has no targets yet (add \"targets: [{m.Keys[i].Text}]\" at the top)"
                        : $"\"{m.Keys[i].Text}\" is not one of the targets ({string.Join(", ", targets)})");
                Value(m.Values[i], Words.None);
                Emit(Op.SetT, slot);
                Pop(1);
            }
        }

        void LetAction(YScalar at, YNode node)
        {
            if (node is not YMap m || m.Keys.Count == 0) throw Err(at, "let takes a variable and a value: \"let: {count: count + 1}\"");
            for (int i = 0; i < m.Keys.Count; i++)
            {
                var key = m.Keys[i];
                string name = key.Text;
                int br = name.IndexOf('[');
                if (br < 0)
                {
                    if (!varByName.TryGetValue(name, out var v))
                    {
                        if (Array.IndexOf(ScriptLanguage.ReadOnly, name) >= 0 || name == "i" || name == "j" || name == "k")
                            throw Err(key, $"\"{name}\" can only be read, not set");
                        throw Err(key, $"\"{name}\" is not a variable: add it under vars first");
                    }
                    if (v.IsList) throw Err(key, $"\"{name}\" is a list: set one place of it, \"{name}[0]: 5\"");
                    Value(m.Values[i], Words.None);
                    Emit(Op.Store, v.Offset);
                    Pop(1);
                }
                else
                {
                    var target = ParseText(name, key.Line, key.Col + (key.Quoted ? 1 : 0), Words.None);
                    if (target is not ExIndex ix || ix.List is not ExName ln || !varByName.TryGetValue(ln.Name, out var lv) || !lv.IsList)
                        throw Err(key, $"\"{name}\" is not a place in a list: write the list's name and a number in brackets, \"notes[2]\"");
                    Emit(ix.Index, Words.None);
                    Value(m.Values[i], Words.None);
                    Emit(Op.StoreIdx, lv.Offset, lv.Length);
                    Pop(2);
                }
            }
        }

        // ------------------------------------------------------------------ emitting

        int Emit(Op op, int a = 0, int b = 0, double d = 0)
        {
            code.Add(new Ins { Op = op, A = a, B = b, D = d });
            return code.Count - 1;
        }

        void Patch(int at, int target)
        {
            var ins = code[at];
            ins.A = target;
            code[at] = ins;
        }

        void Push(int n = 1)
        {
            depth += n;
            if (depth > maxDepth) maxDepth = depth;
            if (depth > MaxStack) throw new ScriptException(1, 1, "an expression is too complicated: split it in two with a variable");
        }

        void Pop(int n = 1) => depth -= n;

        void EmitConst(double v)
        {
            Emit(Op.PushC, 0, 0, v);
            Push();
        }

        /// <summary>Parses a value (a scalar's text or a flow list) and emits it (leaving one number on the stack).</summary>
        void Value(YNode node, Words words)
        {
            var ex = ParseValue(node, words);
            Emit(ex, words);
        }

        Ex ParseValue(YNode node, Words words)
        {
            if (node is YScalar s)
            {
                if (s.IsNull) throw Err(s, "a value is missing here");
                return ParseText(s.Text, s.Line, s.Col + (s.Quoted ? 1 : 0), words);
            }
            if (node is YSeq seq)
            {
                var list = new ExList { Line = seq.Line, Col = seq.Col };
                foreach (var item in seq.Items) list.Items.Add(ParseValue(item, Words.None));
                return list;
            }
            throw Err(node, "a number or a calculation is expected here, not a list of names");
        }

        // ------------------------------------------------------------------ the expression parser

        struct Tok
        {
            public char Kind;      // 'n' number, 'i' identifier or note name, 's' symbol, 'e' end
            public string Text;
            public double Num;
            public int Pos;
        }

        sealed class ExprParser
        {
            readonly string s;
            readonly int line, col0;
            int i;
            Tok tok;
            int nest;

            public ExprParser(string s, int line, int col0)
            {
                this.s = s;
                this.line = line;
                this.col0 = col0;
                Next();
            }

            ScriptException Error(int pos, string message) => new ScriptException(line, col0 + pos, message);

            void Next()
            {
                while (i < s.Length && s[i] == ' ') i++;
                int start = i;
                if (i >= s.Length) { tok = new Tok { Kind = 'e', Text = "", Pos = start }; return; }
                char c = s[i];
                if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])))
                {
                    while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
                    string t = s.Substring(start, i - start);
                    if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw Error(start, $"\"{t}\" is not a number");
                    if (i < s.Length && (char.IsAsciiLetter(s[i]) || s[i] == '_')) throw Error(start, $"\"{s.Substring(start)}\" is not a number or a name");
                    tok = new Tok { Kind = 'n', Text = t, Num = v, Pos = start };
                    return;
                }
                if (char.IsAsciiLetter(c) || c == '_')
                {
                    while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    // F#2: a letter A-G, a sharp, a digit
                    if (i - start == 1 && c >= 'A' && c <= 'G' && i + 1 < s.Length && s[i] == '#' && char.IsAsciiDigit(s[i + 1])) i += 2;
                    // in.pitch
                    else if (s.Substring(start, i - start) == "in" && i < s.Length && s[i] == '.')
                    {
                        i++;
                        while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
                    }
                    tok = new Tok { Kind = 'i', Text = s.Substring(start, i - start), Pos = start };
                    return;
                }
                string two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                if (two == "==" || two == "!=" || two == "<=" || two == ">=")
                {
                    i += 2;
                    tok = new Tok { Kind = 's', Text = two, Pos = start };
                    return;
                }
                if ("+-*/%<>()[],".IndexOf(c) >= 0)
                {
                    i++;
                    tok = new Tok { Kind = 's', Text = c.ToString(), Pos = start };
                    return;
                }
                if (c == '=') throw Error(start, "a single = is not used: write == to compare two numbers, or use let: to set a variable");
                if (c == '&' || c == '|' || c == '!') throw Error(start, $"\"{c}\" is not used: write and, or, not and != in words");
                throw Error(start, $"the character \"{c}\" is not used in a calculation");
            }

            bool IsSym(string t) => tok.Kind == 's' && tok.Text == t;
            bool IsWord(string t) => tok.Kind == 'i' && tok.Text == t;

            public Ex Parse()
            {
                if (tok.Kind == 'e') throw Error(0, "a value is missing here");
                var e = Or();
                if (tok.Kind != 'e') throw Error(tok.Pos, $"\"{tok.Text}\" is not expected here");
                return e;
            }

            Ex At(Ex e, int pos) { e.Line = line; e.Col = col0 + pos; return e; }

            Ex Or()
            {
                var l = And();
                while (IsWord("or")) { int p = tok.Pos; Next(); l = At(new ExBin { Op = "or", L = l, R = And() }, p); }
                return l;
            }

            Ex And()
            {
                var l = Not();
                while (IsWord("and")) { int p = tok.Pos; Next(); l = At(new ExBin { Op = "and", L = l, R = Not() }, p); }
                return l;
            }

            Ex Not()
            {
                if (IsWord("not")) { int p = tok.Pos; Next(); return At(new ExUn { Op = "not", E = Not() }, p); }
                return Cmp();
            }

            Ex Cmp()
            {
                var l = Add();
                while (tok.Kind == 's' && (tok.Text == "==" || tok.Text == "!=" || tok.Text == "<" || tok.Text == ">" || tok.Text == "<=" || tok.Text == ">="))
                {
                    string op = tok.Text; int p = tok.Pos; Next();
                    l = At(new ExBin { Op = op, L = l, R = Add() }, p);
                }
                return l;
            }

            Ex Add()
            {
                var l = Mul();
                while (IsSym("+") || IsSym("-")) { string op = tok.Text; int p = tok.Pos; Next(); l = At(new ExBin { Op = op, L = l, R = Mul() }, p); }
                return l;
            }

            Ex Mul()
            {
                var l = Unary();
                while (IsSym("*") || IsSym("/") || IsSym("%")) { string op = tok.Text; int p = tok.Pos; Next(); l = At(new ExBin { Op = op, L = l, R = Unary() }, p); }
                return l;
            }

            Ex Unary()
            {
                if (IsSym("-")) { int p = tok.Pos; Next(); return At(new ExUn { Op = "neg", E = Unary() }, p); }
                if (IsSym("+")) { Next(); return Unary(); }
                return Postfix();
            }

            Ex Postfix()
            {
                var e = Primary();
                while (IsSym("["))
                {
                    int p = tok.Pos;
                    Next();
                    if (++nest > 8) throw Error(p, "too many brackets inside brackets");
                    var idx = Or();
                    if (!IsSym("]")) throw Error(tok.Pos, "expected ] here");
                    Next();
                    nest--;
                    e = At(new ExIndex { List = e, Index = idx }, p);
                }
                return e;
            }

            Ex Primary()
            {
                int p = tok.Pos;
                if (tok.Kind == 'n') { var n = At(new ExNum { V = tok.Num }, p); Next(); return n; }
                if (tok.Kind == 'i')
                {
                    string name = tok.Text;
                    Next();
                    if (IsSym("("))
                    {
                        Next();
                        var call = (ExCall)At(new ExCall { Name = name }, p);
                        if (IsSym(")")) { Next(); return call; }
                        while (true)
                        {
                            call.Args.Add(Or());
                            if (IsSym(",")) { Next(); continue; }
                            if (IsSym(")")) { Next(); return call; }
                            throw Error(tok.Pos, "expected a comma or ) here");
                        }
                    }
                    if (ScriptLanguage.IsNoteName(name, out int midi)) return At(new ExNum { V = midi }, p);
                    return At(new ExName { Name = name }, p);
                }
                if (IsSym("("))
                {
                    Next();
                    var e = Or();
                    if (!IsSym(")")) throw Error(tok.Pos, "expected ) here");
                    Next();
                    return e;
                }
                if (IsSym("["))
                {
                    var list = (ExList)At(new ExList(), p);
                    Next();
                    if (IsSym("]")) { Next(); return list; }
                    while (true)
                    {
                        list.Items.Add(Or());
                        if (IsSym(",")) { Next(); continue; }
                        if (IsSym("]")) { Next(); return list; }
                        throw Error(tok.Pos, "expected a comma or ] here");
                    }
                }
                if (tok.Kind == 'e') throw Error(tok.Pos, "the calculation ends too soon: something is missing here");
                throw Error(tok.Pos, $"\"{tok.Text}\" is not expected here");
            }
        }

        Ex ParseText(string text, int line, int col, Words words)
        {
            var ex = new ExprParser(text, line, col).Parse();
            return ex;
        }

        // ------------------------------------------------------------------ folding and emitting a tree

        static double Truth(bool b) => b ? 1 : 0;

        static double Mod(double a, double b)
        {
            if (b == 0) return 0;
            double r = a - b * Math.Floor(a / b);
            return r;
        }

        Ex Fold(Ex e)
        {
            switch (e)
            {
                case ExBin b:
                    b.L = Fold(b.L);
                    b.R = Fold(b.R);
                    if (b.L is ExNum l && b.R is ExNum r)
                    {
                        double v = b.Op switch
                        {
                            "+" => l.V + r.V, "-" => l.V - r.V, "*" => l.V * r.V, "/" => r.V == 0 ? 0 : l.V / r.V, "%" => Mod(l.V, r.V),
                            "<" => Truth(l.V < r.V), ">" => Truth(l.V > r.V), "<=" => Truth(l.V <= r.V), ">=" => Truth(l.V >= r.V),
                            "==" => Truth(l.V == r.V), "!=" => Truth(l.V != r.V),
                            "and" => Truth(l.V != 0 && r.V != 0), "or" => Truth(l.V != 0 || r.V != 0),
                            _ => 0,
                        };
                        return new ExNum { V = v, Line = e.Line, Col = e.Col };
                    }
                    return b;
                case ExUn u:
                    u.E = Fold(u.E);
                    if (u.E is ExNum n) return new ExNum { V = u.Op == "neg" ? -n.V : Truth(n.V == 0), Line = e.Line, Col = e.Col };
                    return u;
                case ExName nm:
                    if (nm.Name == "true") return new ExNum { V = 1, Line = e.Line, Col = e.Col };
                    if (nm.Name == "false") return new ExNum { V = 0, Line = e.Line, Col = e.Col };
                    return e;
                default:
                    return e;
            }
        }

        /// <summary>The place of a list in memory: a variable, or a list written out in the script (put into memory).</summary>
        (int Offset, int Length) ListRef(Ex e)
        {
            if (e is ExName n && varByName.TryGetValue(n.Name, out var v) && v.IsList) return (v.Offset, v.Length);
            if (e is ExList l)
            {
                if (l.Items.Count == 0) throw new ScriptException(e.Line, e.Col, "this list is empty");
                if (l.Items.Count > MaxListLength) throw new ScriptException(e.Line, e.Col, $"a list has at most {MaxListLength} values");
                int off = mem.Count;
                foreach (var item in l.Items)
                {
                    var f = Fold(item);
                    if (f is not ExNum num) throw new ScriptException(item.Line, item.Col, "a list written in an action holds plain numbers (or note names); put changing values in a variable list");
                    mem.Add(num.V);
                }
                if (mem.Count > ScriptProgram.MaxMemory) throw new ScriptException(e.Line, e.Col, "the script is too large");
                return (off, l.Items.Count);
            }
            throw new ScriptException(e.Line, e.Col, "a list is expected here: the name of a list from vars, or [0, 3, 7]");
        }

        void Emit(Ex e, Words words)
        {
            e = Fold(e);
            switch (e)
            {
                case ExNum n:
                    EmitConst(n.V);
                    return;
                case ExName nm:
                    EmitName(nm, words);
                    return;
                case ExUn u:
                    Emit(u.E, Words.None);
                    Emit(u.Op == "neg" ? Op.Neg : Op.Not);
                    return;
                case ExBin b:
                {
                    Emit(b.L, Words.None);
                    Emit(b.R, Words.None);
                    Op op = b.Op switch
                    {
                        "+" => Op.Add, "-" => Op.Sub, "*" => Op.Mul, "/" => Op.Div, "%" => Op.Mod, "<" => Op.Lt, ">" => Op.Gt, "<=" => Op.Le, ">=" => Op.Ge,
                        "==" => Op.Eq, "!=" => Op.Ne, "and" => Op.And, _ => Op.Or,
                    };
                    Emit(op);
                    Pop(1);
                    return;
                }
                case ExIndex ix:
                {
                    var (off, len) = ListRef(ix.List);
                    Emit(ix.Index, Words.None);
                    Emit(Op.LoadIdx, off, len);
                    return;
                }
                case ExList l:
                    throw new ScriptException(l.Line, l.Col, "a list cannot be used as a number here: pick one with list[index], or use choose(list)");
                case ExCall c:
                    EmitCall(c);
                    return;
            }
            throw new ScriptException(e.Line, e.Col, "this cannot be used here");
        }

        void EmitName(ExName nm, Words words)
        {
            string name = nm.Name;
            for (int i = loops.Count - 1; i >= 0; i--)
                if (loops[i].Name == name) { Emit(Op.Load, loops[i].Cell); Push(); return; }
            if (varByName.TryGetValue(name, out var v))
            {
                if (v.IsList) throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is a list: pick one place of it with {name}[0], or use choose({name})");
                Emit(Op.Load, v.Offset);
                Push();
                return;
            }
            switch (name)
            {
                case "step": Emit(Op.Step); Push(); return;
                case "bar": Emit(Op.Bar); Push(); return;
                case "beat": Emit(Op.Beat); Push(); return;
                case "tempo": Emit(Op.Tempo); Push(); return;
                case "in.pitch":
                case "in.vel":
                    if (currentHandler != "on_note") throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is only known inside on_note, where a note has arrived");
                    Emit(name == "in.pitch" ? Op.InPitch : Op.InVel);
                    Push();
                    return;
            }
            if (name.Length == 1 && name[0] >= 'a' && name[0] <= 'h')
            {
                Emit(Op.Knob, name[0] - 'a');
                Push();
                return;
            }
            if (name.StartsWith("in.")) throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is not known: a note that arrives has in.pitch and in.vel");
            if (name == "in") throw new ScriptException(nm.Line, nm.Col, "\"in\" is followed by .pitch or .vel");
            if (words == Words.Shape)
            {
                int s = ScriptLanguage.ShapeIndex(name);
                if (s >= 0) { EmitConst(s); return; }
                throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is not a chord shape. The shapes are: {string.Join(", ", ScriptLanguage.ShapeNames)}");
            }
            if (words == Words.Mode)
            {
                int m = ScriptLanguage.ModeIndex(name);
                if (m >= 0) { EmitConst(m); return; }
                throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is not a scale. The scales are: {string.Join(", ", ScriptLanguage.ModeNames)}");
            }
            if (ScriptLanguage.ModeIndex(name) >= 0 || ScriptLanguage.ShapeIndex(name) >= 0)
                throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is a word for scale(root, {name}, degree) or for a chord's shape, not a number");
            throw new ScriptException(nm.Line, nm.Col, $"\"{name}\" is not known: add it under vars, or check the spelling");
        }

        void EmitCall(ExCall c)
        {
            string name = c.Name;
            void Args(int n, string signature)
            {
                if (c.Args.Count != n) throw new ScriptException(c.Line, c.Col, $"{name} takes {(n == 1 ? "one value" : n + " values")}: {signature}");
            }
            switch (name)
            {
                case "rand": Args(2, "rand(a, b)"); EmitArgs(c, Op.Rand); return;
                case "irand": Args(2, "irand(a, b)"); EmitArgs(c, Op.Irand); return;
                case "chance": Args(1, "chance(p)"); EmitArgs(c, Op.Chance); return;
                case "sin": Args(1, "sin(phase)"); EmitArgs(c, Op.Sin); return;
                case "tri": Args(1, "tri(phase)"); EmitArgs(c, Op.Tri); return;
                case "saw": Args(1, "saw(phase)"); EmitArgs(c, Op.Saw); return;
                case "abs": Args(1, "abs(x)"); EmitArgs(c, Op.Abs); return;
                case "floor": Args(1, "floor(x)"); EmitArgs(c, Op.Floor); return;
                case "round": Args(1, "round(x)"); EmitArgs(c, Op.Round); return;
                case "min": Args(2, "min(a, b)"); EmitArgs(c, Op.Min); return;
                case "max": Args(2, "max(a, b)"); EmitArgs(c, Op.Max); return;
                case "clamp": Args(3, "clamp(x, low, high)"); EmitArgs(c, Op.Clamp); return;
                case "euclid": Args(3, "euclid(hits, steps, rotate)"); EmitArgs(c, Op.Euclid); return;
                case "scale":
                    Args(3, "scale(root, mode, degree)");
                    Emit(c.Args[0], Words.None);
                    Emit(c.Args[1], Words.Mode);
                    Emit(c.Args[2], Words.None);
                    Emit(Op.Scale);
                    Pop(2);
                    return;
                case "choose":
                {
                    Args(1, "choose(list)");
                    var (off, len) = ListRef(c.Args[0]);
                    Emit(Op.Choose, off, len);
                    Push();
                    return;
                }
            }
            throw new ScriptException(c.Line, c.Col, $"\"{name}\" is not a function. They are: {string.Join(", ", Array.ConvertAll(ScriptLanguage.Builtins, b => b.Name))}");
        }

        void EmitArgs(ExCall c, Op op)
        {
            foreach (var a in c.Args) Emit(a, Words.None);
            Emit(op);
            Pop(c.Args.Count - 1);
        }
    }
}
