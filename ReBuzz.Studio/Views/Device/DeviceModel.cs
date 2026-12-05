// Fork (docs/specs/ux-overhaul.md P3e, decisions 62-70): what the device view shows of a machine, as plain data with no controls:
// its parameters in groups (the manifest's, else the name prefixes, Buzz's "- " indents, or the Global/Track/Inputs sections),
// the kind of control each gets (slider, segmented control of up to four choices, toggle), the macro strip's picks, the track
// parameters as a table, and the flat list of items (headers, rows, the table) the virtualised list draws for a search.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Agent.Model;
using ReBuzz.Studio.Parameters;

namespace ReBuzz.Studio.Views.Device
{
    internal enum DeviceKind { Slider, Segmented, Toggle }

    /// <summary>One parameter (on one track) as the device view shows it.</summary>
    internal sealed class DeviceParam
    {
        public IParameter Parameter { get; init; }
        public int Track { get; init; }
        /// <summary>The name shown in its group (a prefix the group's header says is cut).</summary>
        public string Name { get; init; }
        /// <summary>The machine's own name for it (what the old window and the agent show).</summary>
        public string FullName { get; init; }
        public string Group { get; init; } = "";
        public bool IsTrack { get; init; }
        public bool IsInput { get; init; }
        public int Min { get; init; }
        public int Max { get; init; }
        public int Default { get; init; }
        public DeviceKind Kind { get; init; }
        /// <summary>The choices of a segmented control or a drop-down, their texts from the machine.</summary>
        public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();
        /// <summary>The unit the manifest names ("Hz", "dB", "%"); empty when it doesn't or the machine's text says it.</summary>
        public string Unit { get; init; } = "";
        public string Description { get; init; } = "";
        /// <summary>Explain (neo-learn.md §5.3): how the control changes the sound, and what you will hear; empty without them.</summary>
        public string How { get; init; } = "";
        public string Sound { get; init; } = "";
        /// <summary>The manifest's role ("filter.cutoff"), the macro strip's pick; empty without one.</summary>
        public string Role { get; init; } = "";
        /// <summary>The manifest's plain English name ("Filter cutoff"); empty without one.</summary>
        public string PlainName { get; init; } = "";
        /// <summary>The macro strip's label: the plain name, else the name, in Title Case ("L depth" is "L Depth").</summary>
        public string MacroLabel => TitleCase(PlainName.Length > 0 ? PlainName : Name);

        /// <summary>Capitalises each lower-case word; words with a capital in them (LFO, PEG, Hz) stay.</summary>
        /// <summary>A parameter's name as the machine shows it: inputs "a-"/"p-", tracks "1-Name".</summary>
        public static string DisplayName(IParameter parameter, int track)
        {
            string n = parameter.GetDisplayName(track);
            return parameter.Group.Type switch
            {
                ParameterGroupType.Input => parameter.IndexInGroup switch { 0 => "a-" + n, 1 => "p-" + n, _ => "?-" + n },
                ParameterGroupType.Track => $"{track}-{n}",
                _ => n,
            };
        }

        /// <summary>An input's plain name on its control (UX47, A-057): "Limiter level" and "Limiter pan", not the "a-Limiter" and "p-Limiter" of the old window (FullName keeps those).</summary>
        public static string InputName(IParameter parameter, int track)
        {
            string n = parameter.GetDisplayName(track);
            return parameter.IndexInGroup switch { 0 => n + " level", 1 => n + " pan", _ => n };
        }

        /// <summary>A unit written against its number ("0.0dB") gets the no-break space ("0.0 dB").</summary>
        static string SpaceUnit(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"(?<=\d)(dB|Hz|kHz|ms)$", "\u00A0$1");

        /// <summary>The name shown on a control: sentence case ("Filter Env" is "Filter env", "attack" is "Attack"); words with a capital inside (LFO, PW), single letters and units stay. Display only: the parameter keeps its name.</summary>
        public string Label => SentenceCase(Name);

        static readonly HashSet<string> KeepCase = new(StringComparer.Ordinal) { "Hz", "Db", "Ms" };

        public static string SentenceCase(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return s ?? "";
            var words = s.Split(' ');
            bool first = true;
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Length == 0) continue;
                if (first)
                {
                    if (char.IsLower(w[0])) w = char.ToUpperInvariant(w[0]) + w.Substring(1);
                    first = false;
                }
                else if (w.Length >= 2 && char.IsUpper(w[0]) && !KeepCase.Contains(w) && w.Skip(1).All(c => !char.IsUpper(c)) && w.Skip(1).Any(char.IsLetter))
                    w = char.ToLowerInvariant(w[0]) + w.Substring(1);
                words[i] = w;
            }
            return string.Join(" ", words);
        }

        /// <summary>The machine this parameter belongs to.</summary>
        public IMachine Machine => Parameter?.Group?.Machine;

        /// <summary>What a lock and a pin call it in the song: a global's name; "T:" and the name for a track parameter.</summary>
        public string LockKey => IsTrack ? "T:" + Parameter.Name : Parameter.Name;

        /// <summary>Input parameters (the amps and pans of connections) are never randomized or morphed, as in the old window; the rest can be locked.</summary>
        public bool CanLock => !IsInput;

        /// <summary>Left out of Randomize and Morph: locked by the person (kept in the song), or an input.</summary>
        public bool Locked => IsInput || ((Machine?.Graph?.Buzz as ReBuzz.Core.ReBuzzCore)?.PinStore?.IsLocked(Machine.Name, LockKey) ?? false);

        /// <summary>Hidden by the person (the old window's list of unused parameters, per machine type): out of view unless "Show hidden" is on.</summary>
        public bool Hidden => !IsInput && Parameter != null && !ReBuzz.Studio.Parameters.ParameterVisibility.IsVisible(Parameter);

        /// <summary>A choice (a strip, a toggle or a drop-down) rather than a knob.</summary>
        public bool IsChoice => Kind != DeviceKind.Slider;

        public static string TitleCase(string s) =>
            string.Join(" ", (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.IsLower(w[0]) ? char.ToUpperInvariant(w[0]) + w.Substring(1) : w));

        public ParamInfo Info { get; init; }
        /// <summary>Where the manifest's value is zero inside the range (a bipolar mapping, a linear one through zero, a count that starts below it); null: not inside it.</summary>
        public double? ZeroAt { get; init; }
        /// <summary>The range holds zero inside it, in raw values or in the unit: the slider fills from there.</summary>
        public bool Bipolar => Min < 0 && Max > 0 || ZeroAt is > 0 and < 1;
        public bool HasExplain => How.Length > 0 || Sound.Length > 0;

        public int Value => Math.Clamp(Parameter.GetValue(Track), Min, Max);

        /// <summary>The value is not the parameter's default ("Changed only" shows these).</summary>
        public bool IsChanged => Value != Default;

        /// <summary>A global parameter can be pinned to the machine's card in the Inspector.</summary>
        public bool CanPin => !IsTrack && !IsInput;

        /// <summary>Where the value is in its range, 0 to 1.</summary>
        public double Fraction(int raw) => Max == Min ? 0 : Math.Clamp((raw - Min) / (double)(Max - Min), 0, 1);

        /// <summary>Where a slider's fill starts: the left end, or the middle of a bipolar range.</summary>
        public double ZeroFraction => ZeroAt is > 0 and < 1 ? ZeroAt.Value : Min < 0 && Max > 0 ? Fraction(0) : 0;

        /// <summary>The machine's text for a value, with the manifest's unit when the text is a bare number.</summary>
        public string Describe(int raw)
        {
            string text;
            try { text = Parameter.DescribeValue(raw); }
            catch (Exception) { text = null; }
            if (string.IsNullOrWhiteSpace(text)) text = raw.ToString(CultureInfo.InvariantCulture);
            text = text.Trim();
            if (IsInput) text = SpaceUnit(text);
            if (Unit.Length > 0 && Kind == DeviceKind.Slider && !HasLetterOrPercent(text) && !SaysUnit(text, Unit)) text += " " + Unit;
            return text;
        }

        static bool HasLetterOrPercent(string s) => s.Any(c => char.IsLetter(c) || c == '%');

        /// <summary>The machine's text already carries the unit ("0°" with the unit "°": Dye Essence's phase showed "0° °").</summary>
        static bool SaysUnit(string text, string unit) =>
            text.Contains(unit, StringComparison.OrdinalIgnoreCase) || unit.Any(c => !char.IsLetterOrDigit(c) && text.Contains(c));

        public bool Matches(string[] words)
        {
            foreach (var w in words)
            {
                if (!(Contains(Name, w) || Contains(FullName, w) || Contains(Group, w) || Contains(Description, w) || Contains(How, w)
                      || Contains(Sound, w) || Contains(Unit, w) || Choices.Any(c => Contains(c, w)))) return false;
            }
            return true;
        }

        static bool Contains(string s, string word) => !string.IsNullOrEmpty(s) && s.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A group of parameters under a header; the track parameters are one table.</summary>
    internal sealed class DeviceSection
    {
        public string Name { get; init; }
        /// <summary>"manifest", "prefix", "indent" or "section": where the group came from.</summary>
        public string Source { get; init; }
        public List<DeviceParam> Params { get; } = new List<DeviceParam>();
        /// <summary>The track parameters: one table, a row per track and a column per parameter (Params holds track 0's).</summary>
        public bool IsTable { get; init; }
        public int Tracks { get; set; }
        public List<DeviceParam> TableCells { get; } = new List<DeviceParam>();

        public DeviceParam Cell(int track, int column) => TableCells[track * Params.Count + column];
    }

    /// <summary>An item of the list the view draws: a header, a parameter row, or the table.</summary>
    internal abstract class DeviceItem
    {
        public abstract double Height { get; }
        public const double RowHeight = 24;
        public const double HeaderHeight = 28;
    }

    internal sealed class HeaderItem : DeviceItem
    {
        public HeaderItem(DeviceSection section, int count, bool collapsed)
        {
            Section = section;
            Count = count;
            Collapsed = collapsed;
        }
        public DeviceSection Section { get; }
        public int Count { get; }
        public bool Collapsed { get; }
        public override double Height => HeaderHeight;
    }

    internal sealed class ParamItem : DeviceItem
    {
        public ParamItem(DeviceParam param) { Param = param; }
        public DeviceParam Param { get; }
        public override double Height => RowHeight;
    }

    internal sealed class TableItem : DeviceItem
    {
        public TableItem(DeviceSection section, List<int> columns)
        {
            Section = section;
            Columns = columns;
        }
        public DeviceSection Section { get; }
        /// <summary>Which of the section's parameters are the table's columns (a search narrows them).</summary>
        public List<int> Columns { get; }
        public override double Height => RowHeight * (Section.Tracks + 1);
    }

    /// <summary>
    /// A card of knobs (Knobs mode): up to <see cref="Capacity"/> of one section's parameters, three rows of four. A section with more
    /// splits into several, the later ones titled "Osc A (continued)".
    /// </summary>
    internal sealed class DeviceCard
    {
        /// <summary>Knobs in a row of a card, and the rows: what a card holds (its choices come on top and don't count).</summary>
        public const int Columns = 4, Rows = 3, Capacity = Columns * Rows;

        /// <summary>
        /// A card's title: the section's name on its first card, and "(continued)" after it on the cards that follow. Never a counter: "LFO 1/2"
        /// reads as the first of two LFOs, and the count changes with the layout (UX39).
        /// </summary>
        public static string TitleOf(string section, int index) => index == 0 ? section : section + " (continued)";

        /// <summary>The most choices (strips, toggles, drop-downs) a card holds.</summary>
        public const int ControlCapacity = 10;

        public DeviceSection Section { get; init; }
        public string Title { get; init; }
        public int Index { get; init; }
        public int Count { get; init; }
        /// <summary>The card's parameters: its choices first, then its knobs.</summary>
        public IReadOnlyList<DeviceParam> Params { get; init; }
        public IEnumerable<DeviceParam> Choices => Params.Where(p => p.IsChoice);
        public IEnumerable<DeviceParam> Knobs => Params.Where(p => !p.IsChoice);
        /// <summary>Rows of knobs the card has (at most three).</summary>
        public int RowCount => Math.Max(1, (Knobs.Count() + Columns - 1) / Columns);
    }

    /// <summary>The machine's parameters grouped and classified, built once per view.</summary>
    internal sealed class DeviceLayout
    {
        public IMachine Machine { get; init; }
        public IReadOnlyList<DeviceSection> Sections { get; init; }
        public IReadOnlyList<DeviceParam> All { get; init; }
        public IReadOnlyList<DeviceParam> Macros { get; init; }
        /// <summary>Where the global parameters' groups came from: "manifest", "prefix", "indent" or "section".</summary>
        public string GroupSource { get; init; } = "section";

        /// <summary>Hidden parameters show too (the bar's "Show hidden").</summary>
        public bool ShowHidden { get; set; }

        /// <summary>How many parameters the person hid.</summary>
        public int HiddenParams => All.Count(p => p.Hidden && (!p.IsTrack || p.Track == 0));

        // ------------------------------------------------------------------ building

        /// <summary>Roles the macro strip prefers, in order; without them the machine's first sliders.</summary>
        static readonly string[] MacroRoles =
        {
            "filter.cutoff", "filter.resonance", "level", "mix.wet", "pitch.coarse", "env.attack", "env.release", "drive", "mix.dry", "width",
        };

        public const int MacroCount = 8;

        /// <summary>The group of a machine whose parameters have no groups of their own (no manifest groups, no "- " indents, no shared prefix).</summary>
        public const string OneGroup = "Parameters";

        /// <summary>A name prefix makes a group only when this many parameters share it.</summary>
        public const int PrefixGroupMin = 3;

        public static DeviceLayout Build(IMachine machine)
        {
            var manifest = machine.DLL != null ? SongModel.Manifest(machine) : null;
            var sections = new List<DeviceSection>();
            var all = new List<DeviceParam>();

            DeviceParam Make(IParameter p, int track, string name, string group, bool isTrack, bool input, ManifestParameter entry)
            {
                if (entry != null && (entry.Min != p.MinValue || entry.Max != p.MaxValue)) entry = null;   // a stale manifest: the machine decides
                var (kind, choices) = Classify(p, entry);
                var param = p;
                return new DeviceParam
                {
                    Parameter = p,
                    Track = track,
                    Name = name,
                    FullName = DeviceParam.DisplayName(p, track),
                    Group = group,
                    IsTrack = isTrack,
                    IsInput = input,
                    Min = p.MinValue,
                    Max = p.MaxValue,
                    Default = Math.Clamp(p.DefValue, p.MinValue, p.MaxValue),
                    Kind = kind,
                    Choices = choices,
                    Unit = entry != null ? DeviceExplain.Unit(entry) : "",
                    Description = entry?.Description is { Length: > 0 } d ? d : p.Description ?? "",
                    How = DeviceExplain.How(entry),
                    Sound = DeviceExplain.Sound(entry),
                    Role = entry?.Role ?? "",
                    PlainName = entry?.PlainName ?? "",
                    ZeroAt = ZeroOf(entry, p.MinValue, p.MaxValue),
                    Info = new ParamInfo
                    {
                        Name = p.Name,
                        Index = p.IndexInGroup,
                        Group = entry?.Group ?? "",
                        Description = entry?.Description ?? p.Description ?? "",
                        Min = p.MinValue,
                        Max = p.MaxValue,
                        Default = p.DefValue,
                        Mapping = entry?.Mapping,
                        TextsFirst = entry != null && manifest != null && (manifest.IsDraft || manifest.IsCurated),
                        Describe = raw => SongModel.Describe(param, raw),
                        SafeRange = entry?.SafeRange,
                    },
                };
            }

            // Inputs: an amp (and a pan on a stereo input) for each connected input.
            var inputs = machine.ParameterGroups.FirstOrDefault(g => g.Type == ParameterGroupType.Input);
            if (inputs != null && inputs.TrackCount > 0)
            {
                var s = new DeviceSection { Name = "Inputs", Source = "section" };
                for (int t = 0; t < inputs.TrackCount; t++)
                    for (int i = 0; i < Math.Min(2, inputs.Parameters.Count); i++)
                    {
                        if (i == 1 && !machine.HasStereoInput) break;
                        var p = inputs.Parameters[i];
                        var dp = Make(p, t, DeviceParam.InputName(p, t), "Inputs", false, true, null);
                        s.Params.Add(dp);
                        all.Add(dp);
                    }
                if (s.Params.Count > 0) sections.Add(s);
            }

            // Global: grouped from the manifest, else the "- " indents, else the name prefixes, else one section.
            var global = machine.ParameterGroups.FirstOrDefault(g => g.Type == ParameterGroupType.Global);
            string source = "section";
            if (global != null)
            {
                var ps = global.Parameters.Where(p => IsShown(p)).ToList();
                var entries = ps.Select(p => manifest?.FindAt(false, p.IndexInGroup, p.Name)).ToList();
                var names = ps.Select(p => p.Name ?? "").ToList();
                var plan = GroupFromManifest(ps, entries) ?? GroupFromIndents(names) ?? GroupFromPrefixes(names);
                if (plan.Source == "section") plan = new GroupPlan("section", new[] { (DeviceLayout.OneGroup, Enumerable.Range(0, ps.Count).Select(i => (i, names[i])).ToList()) });
                source = plan.Source;
                foreach (var (title, members) in plan.Groups)
                {
                    if (members.Count == 0) continue;
                    var s = new DeviceSection { Name = title, Source = plan.Source };
                    // The card says what the section is: the machine's own editor label where it has one (UX13), else the name without the
                    // section's title and then without the word most of the section shares.
                    var stripped = StripPrefix(StripTitle(title, members.Select(m => m.Shown).ToList()));
                    int at = 0;
                    foreach (var (i, shown) in members)
                    {
                        string name = stripped[at++];
                        if (EditorLabel(machine, ps[i]) is { Length: > 0 } label) name = label;
                        var dp = Make(ps[i], 0, name, title, false, false, entries[i]);
                        s.Params.Add(dp);
                        all.Add(dp);
                    }
                    sections.Add(s);
                }
            }

            // Track parameters: one table, a column for each and a row for each track.
            var track = machine.ParameterGroups.FirstOrDefault(g => g.Type == ParameterGroupType.Track);
            if (track != null && track.TrackCount > 0)
            {
                var ps = track.Parameters.Where(p => IsShown(p)).ToList();
                if (ps.Count > 0)
                {
                    var s = new DeviceSection { Name = "Tracks", Source = "section", IsTable = true, Tracks = track.TrackCount };
                    foreach (var p in ps)
                        s.Params.Add(Make(p, 0, p.Name ?? "", "Tracks", true, false, manifest?.FindAt(true, p.IndexInGroup, p.Name)));
                    for (int t = 0; t < track.TrackCount; t++)
                        for (int c = 0; c < ps.Count; c++)
                        {
                            var column = s.Params[c];
                            var cell = t == 0 ? column : Make(ps[c], t, column.Name, "Tracks", true, false, manifest?.FindAt(true, ps[c].IndexInGroup, ps[c].Name));
                            s.TableCells.Add(cell);
                            all.Add(cell);
                        }
                    sections.Add(s);
                }
            }

            return new DeviceLayout { Machine = machine, Sections = sections, All = all, Macros = PickMacros(sections), GroupSource = source };
        }

        /// <summary>Where a manifest's mapping passes through zero, as a fraction of the raw range; null where it doesn't (or there is no manifest).</summary>
        static double? ZeroOf(ManifestParameter e, int min, int max)
        {
            if (e == null || max <= min) return null;
            var m = e.Mapping;
            switch (m.Kind)
            {
                case MappingKind.Bipolar: return 0.5;
                case MappingKind.Linear when m.A < 0 && m.B > 0: return -m.A / (m.B - m.A);
                case MappingKind.Int when -m.A > min && -m.A < max: return (-m.A - min) / (double)(max - min);
                default: return null;
            }
        }

        /// <summary>
        /// The names of a group without what its title already says: the leading words that are words of the title ("Hat tune" under
        /// "Closed hat"), or the title's initials with its number ("F1 cutoff" under "Filter 1"). A name keeps at least one word.
        /// </summary>
        internal static List<string> StripTitle(string title, List<string> names)
        {
            var result = names.ToList();
            var words = (title ?? "").Split(new[] { ' ', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return result;
            var set = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
            string initials = string.Concat(words.Select(w => char.IsDigit(w[0]) ? w : w.Substring(0, 1)));
            for (int i = 0; i < names.Count; i++)
            {
                var parts = names[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int cut = 0;
                while (cut < parts.Length - 1 && (set.Contains(parts[cut]) || cut == 0 && words.Length > 1 && parts[0].Equals(initials, StringComparison.OrdinalIgnoreCase))) cut++;
                if (cut > 0) result[i] = string.Join(" ", parts.Skip(cut));
            }
            return result;
        }

        static readonly Dictionary<System.Reflection.Assembly, System.Reflection.MethodInfo> labelRules = new();

        /// <summary>
        /// The label a machine's own editor puts on a global parameter (`label` in its Params.def, UX13: "Env amount" in Envelope reads
        /// "Amount"), read from the machine's generated ParamRules.Label; null where it has none. The parameter keeps its name.
        /// </summary>
        static string EditorLabel(IMachine machine, IParameter p)
        {
            try
            {
                if (p.Group?.Type != ParameterGroupType.Global) return null;
                var assembly = (machine as ReBuzz.Core.MachineCore)?.ManagedMachine?.GetType().Assembly;
                if (assembly == null) return null;
                System.Reflection.MethodInfo method;
                lock (labelRules)
                {
                    if (!labelRules.TryGetValue(assembly, out method))
                    {
                        var type = assembly.GetTypes().FirstOrDefault(t => t.Name == "ParamRules" && t.IsAbstract && t.IsSealed);
                        method = type?.GetMethod("Label", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, new[] { typeof(int) }, null);
                        labelRules[assembly] = method;
                    }
                }
                string label = method?.Invoke(null, new object[] { p.IndexInGroup }) as string;
                // Only a label that is the name or part of it: a machine whose indexes don't line up with the table (several tables in one
                // assembly, hidden parameters) must not hand a knob another parameter's label.
                if (string.IsNullOrWhiteSpace(label)) return null;
                var own = (p.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return label.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => own.Any(o => o.Equals(w, StringComparison.OrdinalIgnoreCase))) ? label : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The names of a group without the word the header says: the first word most of them start with ("O2 shape", "O2 PW": "O2"), cut
        /// from every name that has it (a name that is only that word stays), so one group's cards read alike.
        /// </summary>
        internal static List<string> StripPrefix(List<string> names)
        {
            var result = names.ToList();
            if (names.Count < 3) return result;
            string Word(string n) { int sp = n.IndexOf(' '); return sp > 0 ? n.Substring(0, sp) : ""; }
            var top = names.Select(Word).Where(w => w.Length > 0).GroupBy(w => w, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (top == null || top.Count() < 3 || top.Count() * 5 < names.Count * 3) return result;      // three at least, and three in five
            for (int i = 0; i < names.Count; i++)
            {
                string w = Word(names[i]);
                if (w.Equals(top.Key, StringComparison.OrdinalIgnoreCase) && names[i].Substring(w.Length).Trim().Length > 0)
                    result[i] = names[i].Substring(w.Length).TrimStart();
            }
            return result;
        }

        /// <summary>A state parameter a view shows (notes, triggers and internals are played, not set).</summary>
        static bool IsShown(IParameter p) => p.Flags.HasFlag(ParameterFlags.State) && p.Type != ParameterType.Note && p.Type != ParameterType.Internal
            && !IsHidden(p);

        /// <summary>
        /// A parameter its machine hides at run time (Neo Plug's slots with no plug-in parameter bound): hidden by its metadata, or, before the
        /// machine has said so (a Neo Plug nothing is loaded in), still carrying the description it was declared with.
        /// </summary>
        static bool IsHidden(IParameter p) =>
            p is IParameterMetadata { IsVisible: false } || p.Description == "Unused" || (p.Description?.Contains("named once a plug-in is loaded", StringComparison.Ordinal) ?? false);

        /// <summary>How many parameters the machine hides at run time (Neo Plug's unbound slots): what the layout's signature watches.</summary>
        public static int HiddenCount(IMachine machine) =>
            machine.ParameterGroups.Sum(g => g.Parameters.Count(IsHidden));

        /// <summary>A machine whose parameters are hidden because nothing is loaded in it (Neo Plug before a plug-in is loaded): it has no value to show but its Output (and Neo Plug FX's Mix).</summary>
        public bool NothingLoaded => HiddenCount(Machine) > 0 && All.All(p => p.IsTrack || p.Name == "Output" || p.Name == "Mix");

        /// <summary>Words of a parameter's name that make it a macro without a manifest role, most wanted first.</summary>
        static readonly string[] MacroWords =
        {
            "cutoff", "reso", "threshold", "ratio", "drive", "volume", "level", "gain", "output", "makeup", "mix", "wet", "attack", "decay", "release", "size", "time", "feedback", "rate", "depth",
        };

        static IReadOnlyList<DeviceParam> PickMacros(List<DeviceSection> sections)
        {
            var globals = sections.Where(s => !s.IsTable && s.Name != "Inputs").SelectMany(s => s.Params).Where(p => p.Kind == DeviceKind.Slider && p.Max > p.Min).ToList();
            var picks = new List<DeviceParam>();
            void Add(DeviceParam p) { if (picks.Count < MacroCount && !picks.Contains(p)) picks.Add(p); }
            // The manifest's roles first; names only fill what they leave (and never an envelope stage, an operator or an LFO's numbered part).
            foreach (var role in MacroRoles)
                foreach (var p in globals.Where(p => p.Role == role)) Add(p);
            if (picks.Count < 4)
            {
                var plain = globals.Where(p => !p.FullName.Any(char.IsDigit) && !p.Group.Any(char.IsDigit)).ToList();
                foreach (var word in MacroWords)       // a name that is the word, then one that holds it
                    foreach (var p in plain.Where(p => p.Name.Equals(word, StringComparison.OrdinalIgnoreCase)))
                    {
                        Add(p);
                        break;
                    }
                foreach (var word in MacroWords)
                    foreach (var p in plain.Where(p => p.FullName.Contains(word, StringComparison.OrdinalIgnoreCase)))
                    {
                        Add(p);
                        break;                      // one of each kind: the first filter's cutoff, not every cutoff
                    }
                foreach (var p in plain) if (picks.Count < 4) Add(p);
            }
            return picks;
        }

        // ------------------------------------------------------------------ the kind of control

        /// <summary>
        /// A switch is a toggle; two to <see cref="ChoiceMax"/> values that the machine names (not numbers) are a choice (up to three a
        /// strip, more a drop-down); the rest are sliders. A manifest enum with names says its choices even where the machine's texts are numbers.
        /// </summary>
        /// <summary>The most values a choice has: a parameter with more is a knob.</summary>
        public const int ChoiceMax = 64;

        static (DeviceKind, IReadOnlyList<string>) Classify(IParameter p, ManifestParameter entry)
        {
            int n = p.MaxValue - p.MinValue + 1;
            if (n < 2 || n > ChoiceMax) return (DeviceKind.Slider, Array.Empty<string>());
            bool wide = n > 4;
            bool numeric = entry != null && entry.Mapping.Kind is not (MappingKind.Enum or MappingKind.Switch) && !(entry.Mapping.Names is { Count: > 0 });
            if (wide && numeric) return (DeviceKind.Slider, Array.Empty<string>());
            var texts = new List<string>();
            for (int v = p.MinValue; v <= p.MaxValue; v++)
            {
                string t;
                try { t = p.DescribeValue(v); }
                catch (Exception) { t = null; }
                texts.Add(string.IsNullOrWhiteSpace(t) ? v.ToString(CultureInfo.InvariantCulture) : t.Trim());
            }
            bool named = texts.Distinct().Count() == texts.Count && texts.All(t => t.Any(char.IsLetter));
            if (entry?.Mapping.Names is { Count: > 0 } names && names.Count == n && names.All(x => !string.IsNullOrWhiteSpace(x)))
            {
                texts = names.Select(x => x.Trim()).ToList();
                named = texts.Distinct().Count() == texts.Count;
            }
            if (p.Type == ParameterType.Switch || entry?.Mapping.Kind == MappingKind.Switch) return (DeviceKind.Toggle, texts);
            if (n == 2 && !named) return (DeviceKind.Toggle, texts);
            // Many values are a choice only where the machine names them: not "440 Hz", "-6 dB" or "37".
            if (wide && named && texts.Count(t => char.IsDigit(t[0]) || t[0] is '-' or '+' && t.Length > 1 && char.IsDigit(t[1])) * 4 > texts.Count) named = false;
            if (named) return (DeviceKind.Segmented, texts);
            return (DeviceKind.Slider, Array.Empty<string>());
        }

        // ------------------------------------------------------------------ grouping

        /// <summary>The groups the names alone make (for a machine with no manifest groups): the "- " indents, else the prefixes, else none.</summary>
        internal static (string Source, List<(string Title, List<string> Names)> Groups) Plan(IReadOnlyList<string> names)
        {
            var list = names.ToList();
            var plan = GroupFromIndents(list) ?? GroupFromPrefixes(list);
            return (plan.Source, plan.Groups.Select(g => (g.Title, g.Members.Select(m => m.Shown).ToList())).ToList());
        }

        sealed class GroupPlan
        {
            public GroupPlan(string source, IEnumerable<(string Title, List<(int Index, string Shown)> Members)> groups)
            {
                Source = source;
                Groups = groups.ToList();
            }
            public string Source { get; }
            public List<(string Title, List<(int Index, string Shown)> Members)> Groups { get; }
        }

        static GroupPlan Plain => new GroupPlan("section", Array.Empty<(string, List<(int, string)>)>());

        /// <summary>The manifest's groups, in the order they first appear; null when it names fewer than two.</summary>
        static GroupPlan GroupFromManifest(List<IParameter> ps, List<ManifestParameter> entries)
        {
            var order = new List<string>();
            var map = new Dictionary<string, List<(int, string)>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ps.Count; i++)
            {
                string g = entries[i]?.Group?.Trim() ?? "";
                if (g.Length == 0) g = "General";
                if (!map.TryGetValue(g, out var list))
                {
                    map[g] = list = new List<(int, string)>();
                    order.Add(g);
                }
                list.Add((i, ps[i].Name ?? ""));
            }
            if (order.Count < 2 || order.All(g => g == "General")) return null;
            return new GroupPlan("manifest", order.Select(g => (g, map[g])));
        }

        /// <summary>
        /// Buzz's indents: a name that starts with "- " belongs to the parameter above it that isn't indented, which names
        /// the group (FSM's "Osc 1 Wave", "- Decay"); null when fewer than two names are indented.
        /// </summary>
        static GroupPlan GroupFromIndents(List<string> names)
        {
            if (names.Count(IsIndented) < 2) return null;
            var groups = new List<(string, List<(int, string)>)>();
            for (int i = 0; i < names.Count; i++)
            {
                if (IsIndented(names[i]))
                {
                    if (groups.Count == 0) groups.Add(("General", new List<(int, string)>()));
                    groups[^1].Item2.Add((i, Unindent(names[i])));
                }
                else groups.Add((names[i].Trim(), new List<(int, string)> { (i, names[i].Trim()) }));
            }
            // A parent with no children is no group: those run together under "General".
            var result = new List<(string, List<(int, string)>)>();
            List<(int, string)> loose = null;
            foreach (var g in groups)
            {
                if (g.Item2.Count > 1 || g.Item1 == "General") result.Add(g);
                else
                {
                    if (loose == null) { loose = new List<(int, string)>(); result.Add(("General", loose)); }
                    loose.AddRange(g.Item2);
                }
            }
            // Same-named "General" groups merge.
            var merged = result.GroupBy(g => g.Item1, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.SelectMany(x => x.Item2).ToList())).ToList();
            return new GroupPlan("indent", merged);
        }

        static bool IsIndented(string name)
        {
            string t = name.TrimStart();
            return t.StartsWith("- ") || t.StartsWith("-") && t.Length > 1 && char.IsLetter(t[1]) && name.StartsWith(" ");
        }

        static string Unindent(string name)
        {
            string t = name.TrimStart();
            return t.TrimStart('-', ' ');
        }

        /// <summary>The first word of the names ("F1 cutoff", "F1 res", "F1 type"): a group for each word that three or more share.</summary>
        static GroupPlan GroupFromPrefixes(List<string> names)
        {
            string Prefix(string name)
            {
                string n = name.Trim();
                int cut = n.IndexOfAny(new[] { ' ', '_', ':', '.' });
                return cut > 0 && cut < n.Length - 1 ? n.Substring(0, cut) : "";
            }
            var prefixes = names.Select(Prefix).ToList();
            var counts = prefixes.Where(p => p.Length > 0).GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= PrefixGroupMin).Select(g => g.Key).ToList();
            if (counts.Count < 1) return Plain;
            var keep = new HashSet<string>(counts, StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var map = new Dictionary<string, List<(int, string)>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
            {
                bool grouped = prefixes[i].Length > 0 && keep.Contains(prefixes[i]);
                string g = grouped ? prefixes[i] : "General";
                string shown = grouped ? names[i].Trim().Substring(prefixes[i].Length).TrimStart(' ', '_', ':', '.', '-') : names[i].Trim();
                if (shown.Length == 0) shown = names[i].Trim();
                if (!map.TryGetValue(g, out var list))
                {
                    map[g] = list = new List<(int, string)>();
                    order.Add(g);
                }
                list.Add((i, shown));
            }
            // "General" first, as the loose parameters are usually the master ones.
            order.Sort((a, b) => (a == "General" ? 0 : 1) - (b == "General" ? 0 : 1));
            return new GroupPlan("prefix", order.Select(g => (g, map[g])));
        }

        // ------------------------------------------------------------------ the list

        static string[] Words(string query) => (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The parameters of a section a search (and "Changed only") leaves: those matching every word (all of them when the section's name does).</summary>
        IEnumerable<DeviceParam> Shown(DeviceSection s, string[] words, bool changedOnly) =>
            s.Params.Where(p => (ShowHidden || !p.Hidden) && (words.Length == 0 || p.Matches(words) || words.All(w => s.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) && (!changedOnly || p.IsChanged));

        /// <summary>The track table's columns a search leaves; with "Changed only", those a track has moved off its default.</summary>
        List<int> TableColumns(DeviceSection s, string[] words, bool changedOnly) =>
            Enumerable.Range(0, s.Params.Count)
                .Where(c => ShowHidden || !s.Params[c].Hidden)
                .Where(c => words.Length == 0 || s.Params[c].Matches(words) || words.All(w => "tracks".Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Where(c => !changedOnly || Enumerable.Range(0, s.Tracks).Any(t => s.Cell(t, c).IsChanged))
                .ToList();

        /// <summary>The items a search leaves: the headers of the groups with a match, the matching rows, the table with the matching columns.</summary>
        public List<DeviceItem> Items(string query, ISet<string> collapsed = null, bool changedOnly = false)
        {
            var words = Words(query);
            var items = new List<DeviceItem>();
            foreach (var s in Sections)
            {
                bool closed = words.Length == 0 && !changedOnly && collapsed != null && collapsed.Contains(s.Name);
                if (s.IsTable)
                {
                    var columns = TableColumns(s, words, changedOnly);
                    if (columns.Count == 0) continue;
                    items.Add(new HeaderItem(s, columns.Count, closed));
                    if (!closed) items.Add(new TableItem(s, columns));
                    continue;
                }
                var shown = Shown(s, words, changedOnly).ToList();
                if (shown.Count == 0) continue;
                items.Add(new HeaderItem(s, shown.Count, closed));
                if (!closed) items.AddRange(shown.Select(p => new ParamItem(p)));
            }
            return items;
        }

        /// <summary>
        /// The cards of knobs a search leaves (Knobs mode), in section order: each section's matching parameters in cards of at most
        /// <see cref="DeviceCard.Capacity"/>, split evenly (the first keeps the section's name, the rest say "(continued)"). The track table is not a card (see <see cref="TableSection"/>).
        /// </summary>
        public List<DeviceCard> Cards(string query, bool changedOnly = false)
        {
            var words = Words(query);
            var cards = new List<DeviceCard>();
            foreach (var s in Sections)
            {
                if (s.IsTable) continue;
                var shown = Shown(s, words, changedOnly).ToList();
                if (shown.Count == 0) continue;
                var choices = shown.Where(p => p.IsChoice).ToList();
                var knobs = shown.Where(p => !p.IsChoice).ToList();
                int count = Math.Max(1, Math.Max((knobs.Count + DeviceCard.Capacity - 1) / DeviceCard.Capacity, (choices.Count + DeviceCard.ControlCapacity - 1) / DeviceCard.ControlCapacity));
                int eachKnobs = (knobs.Count + count - 1) / count, eachChoices = (choices.Count + count - 1) / count;
                for (int k = 0; k < count; k++)
                {
                    var params_ = choices.Skip(k * eachChoices).Take(eachChoices).Concat(knobs.Skip(k * eachKnobs).Take(eachKnobs)).ToList();
                    if (params_.Count == 0) continue;
                    cards.Add(new DeviceCard
                    {
                        Section = s,
                        Index = k,
                        Count = count,
                        Title = DeviceCard.TitleOf(s.Name, k),
                        Params = params_,
                    });
                }
            }
            return cards;
        }

        /// <summary>The track parameters' section (the table), or null.</summary>
        public DeviceSection TableSection => Sections.FirstOrDefault(s => s.IsTable);

        /// <summary>The track table's columns a search leaves, or none.</summary>
        public List<int> TableColumnsFor(string query, bool changedOnly = false) => TableSection is { } t ? TableColumns(t, Words(query), changedOnly) : new List<int>();

        /// <summary>The sections a chip jumps to: those with something left by the search, the track table last.</summary>
        public List<DeviceSection> Chips(string query, bool changedOnly = false)
        {
            var words = Words(query);
            return Sections.Where(s => s.IsTable ? TableColumns(s, words, changedOnly).Count > 0 : Shown(s, words, changedOnly).Any()).ToList();
        }
    }
}
