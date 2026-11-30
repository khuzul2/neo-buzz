#nullable disable
// Neo machines shared DSP (docs/specs/machines.md §3): one parameter of a machine, as declared in
// its Params.def. Maps a Buzz parameter value (an int) to the physical value the engine uses, and
// describes it for the parameter window, pattern editor and the machine's editor.

using System;
using System.Globalization;

namespace NeoBuzz.Dsp
{
    internal enum MapKind
    {
        /// <summary>A + t·(B − A).</summary>
        Linear,
        /// <summary>A·(B/A)^t.</summary>
        Exp,
        /// <summary>A + t^Exponent·(B − A).</summary>
        Power,
        /// <summary>Decibels, linear in dB from A to B (the bottom is −∞ when flagged).</summary>
        Db,
        /// <summary>Seconds, exponential from A to B.</summary>
        Time,
        /// <summary>Hertz, exponential from A to B.</summary>
        Freq,
        /// <summary>0 … 1 shown as a percentage.</summary>
        Percent,
        /// <summary>−1 … +1 shown as a signed percentage.</summary>
        Bipolar,
        /// <summary>The raw value plus an offset (semitones, steps…).</summary>
        Int,
        /// <summary>A choice from Names.</summary>
        Enum,
        /// <summary>Off / On.</summary>
        Switch,
        /// <summary>A ratio n:1, exponential from A to B, ∞ at the top.</summary>
        Ratio,
    }

    internal sealed class ParamDef
    {
        public ParamDef(int index, string id, string name, int min, int max, int def, MapKind kind,
            double a = 0, double b = 1, double exponent = 1, string unit = "", int digits = -1,
            string[] names = null, bool flag = false, string group = "", string description = "", string how = "", string sound = "", double detent = 0, string[] formerNames = null)
        {
            Index = index;
            Id = id;
            Name = name;
            Min = min;
            Max = max;
            Default = def;
            Kind = kind;
            A = a;
            B = b;
            Exponent = exponent;
            Unit = unit ?? "";
            Digits = digits;
            Names = names;
            Flag = flag;
            Group = group ?? "";
            Description = description ?? name;
            How = how ?? "";
            Sound = sound ?? "";
            Detent = detent;
            FormerNames = formerNames ?? Array.Empty<string>();
        }

        public int Index { get; }
        public string Id { get; }
        public string Name { get; }
        public int Min { get; }
        public int Max { get; }
        public int Default { get; }
        public MapKind Kind { get; }
        public double A { get; }
        public double B { get; }
        public double Exponent { get; }
        public string Unit { get; }
        public int Digits { get; }
        public string[] Names { get; }
        /// <summary>Db: the bottom is −∞. Int: shown with a sign. Ratio: the top is ∞.</summary>
        public bool Flag { get; }
        public string Group { get; }
        public string Description { get; }
        /// <summary>Explain (neo-learn.md §5.3): how the control changes the sound (one sentence); empty when the machine has no Explain text.</summary>
        public string How { get; }
        /// <summary>Explain: what you will hear (one sentence).</summary>
        public string Sound { get; }
        /// <summary>
        /// Exp, Time and Freq only (neo-learn.md §5.2): detents. A value within <see cref="DetentWindow"/> of a multiple of this
        /// (a ratio's whole and half numbers) reads as that multiple (see <see cref="DetentWindow"/>), so the knob rests on it; 0: none.
        /// </summary>
        public double Detent { get; }
        /// <summary>
        /// The names the parameter was shown under before a rename (Params.def `was`), newest first: a user preset saved before
        /// presets stored ids names the parameter by one of them (BuzzGUI.Common's Preset, IRenamedParameters).
        /// </summary>
        public string[] FormerNames { get; }
        /// <summary>How near a detent a value must be to rest on it, as a fraction of the value, at most 12 % of the detent spacing either way (so at high values free ratios remain between detents).</summary>
        public const double DetentWindow = 0.015, DetentWindowMax = 0.12;
        /// <summary>Whether the control has Explain text (How or Sound).</summary>
        public bool HasExplain => How.Length > 0 || Sound.Length > 0;

        /// <summary>How the control spreads its range: "linear", "logarithmic" (Exp, Time, Freq, Ratio), "bipolar" or "power".</summary>
        public string Curve => Kind switch
        {
            MapKind.Exp or MapKind.Time or MapKind.Freq or MapKind.Ratio => "logarithmic",
            MapKind.Bipolar => "bipolar",
            MapKind.Power => "power",
            _ => "linear",
        };

        /// <summary>Position of a raw value in its range, 0 … 1.</summary>
        public double Normalized(int raw) => Max == Min ? 0 : Math.Clamp((raw - Min) / (double)(Max - Min), 0.0, 1.0);

        /// <summary>The physical value of a raw value (dB, seconds, Hz, ratio, index…).</summary>
        public double Value(int raw)
        {
            double t = Normalized(raw);
            switch (Kind)
            {
                case MapKind.Linear: return A + t * (B - A);
                case MapKind.Exp:
                case MapKind.Time:
                case MapKind.Freq: return Detent > 0 ? Snap(A * PortableMath.Pow(B / A, t)) : A * PortableMath.Pow(B / A, t);
                case MapKind.Power: return A + PortableMath.Pow(t, Exponent) * (B - A);
                case MapKind.Db: return Flag && raw <= Min ? double.NegativeInfinity : A + t * (B - A);
                case MapKind.Percent: return t;
                case MapKind.Bipolar: return t * 2.0 - 1.0;
                case MapKind.Int: return Math.Clamp(raw, Min, Max) + A;
                case MapKind.Enum:
                case MapKind.Switch: return Math.Clamp(raw, Min, Max) - Min;
                case MapKind.Ratio: return Flag && raw >= Max ? double.PositiveInfinity : A * PortableMath.Pow(B / A, t);
                default: return t;
            }
        }

        double Snap(double v)
        {
            double n = Math.Round(v / Detent) * Detent;
            return n > 0 && Math.Abs(v - n) <= Math.Min(DetentWindow * n, DetentWindowMax * Detent) ? n : v;
        }

        /// <summary>The raw value whose physical value is closest to <paramref name="value"/>.</summary>
        public int Raw(double value)
        {
            double t;
            switch (Kind)
            {
                case MapKind.Linear: t = (value - A) / (B - A); break;
                case MapKind.Exp:
                case MapKind.Time:
                case MapKind.Freq: t = value <= 0 ? 0 : PortableMath.Log(value / A) / PortableMath.Log(B / A); break;
                case MapKind.Power: t = PortableMath.Pow(Math.Max(0, (value - A) / (B - A)), 1.0 / Exponent); break;
                case MapKind.Db: t = double.IsNegativeInfinity(value) ? 0 : (value - A) / (B - A); break;
                case MapKind.Percent: t = value; break;
                case MapKind.Bipolar: t = (value + 1.0) * 0.5; break;
                case MapKind.Int: return Math.Clamp((int)Math.Round(value - A), Min, Max);
                case MapKind.Enum:
                case MapKind.Switch: return Math.Clamp((int)Math.Round(value) + Min, Min, Max);
                case MapKind.Ratio: t = double.IsPositiveInfinity(value) ? 1 : PortableMath.Log(value / A) / PortableMath.Log(B / A); break;
                default: t = value; break;
            }
            t = Math.Clamp(double.IsNaN(t) ? 0 : t, 0.0, 1.0);
            return Math.Clamp((int)Math.Round(Min + t * (Max - Min)), Min, Max);
        }

        /// <summary>Optional: the machine's own text for a raw value (note names, ratios, …).</summary>
        public Func<int, string> Describer { get; set; }

        /// <summary>The text shown for a raw value (<see cref="ValueFormat"/>: U+2212, ∞, kHz and s from 1000, a no-break space before a unit).</summary>
        public string Describe(int raw)
        {
            raw = Math.Clamp(raw, Min, Max);
            if (Describer != null) return Describer(raw);
            double v = Value(raw);
            var c = CultureInfo.InvariantCulture;
            switch (Kind)
            {
                case MapKind.Enum:
                    return Names != null && (int)v < Names.Length ? Names[(int)v] : ((int)v).ToString(c);
                case MapKind.Switch:
                    return Names != null && Names.Length == 2 ? Names[(int)v] : v > 0 ? "On" : "Off";
                case MapKind.Percent:
                    return ValueFormat.Percent(v * 100, Digits >= 0 ? Digits : 0);
                case MapKind.Bipolar:
                    return ValueFormat.Percent(v * 100, Digits >= 0 ? Digits : 0, signed: true);
                case MapKind.Db:
                    return ValueFormat.Db(v, Digits >= 0 ? Digits : 1);
                case MapKind.Time:
                    return ValueFormat.Seconds(v, MsDigits(), SDigits());
                case MapKind.Freq:
                    return ValueFormat.Hz(v, HzDigits());
                case MapKind.Int:
                    if (Unit == "note") return NoteText.Name((int)v);
                    return ValueFormat.Join(ValueFormat.Number((int)v, 0, Flag), Unit);
                case MapKind.Ratio:
                    return ValueFormat.Ratio(v);
                default:
                    if (Unit == "note") return NoteText.Name((int)Math.Round(v));
                    return ValueFormat.Value(v, Unit, Digits, false, Value(Min), Value(Max));
            }
        }

        // One precision for the whole parameter (ValueFormat.AutoDigits), from the physical ends of its range.
        int HzDigits() => Digits >= 0 ? Digits : ValueFormat.AutoDigits("Hz", Value(Min), Value(Max));
        int MsDigits() => Digits >= 0 ? Digits : ValueFormat.AutoDigits("ms", Value(Min) * 1000, Value(Max) * 1000);
        int SDigits() => Digits >= 0 ? Digits : Math.Max(Math.Abs(Value(Min)), Math.Abs(Value(Max))) >= 10 ? 1 : 2;

        /// <summary>"12.5 ms", "1.20 s".</summary>
        public static string Time(double seconds, CultureInfo c = null) => ValueFormat.Seconds(seconds, seconds < 0.01 ? 2 : seconds < 0.1 ? 1 : 0, seconds < 10 ? 2 : 1);

        /// <summary>"440 Hz", "1.25 kHz".</summary>
        public static string Freq(double hz, CultureInfo c = null) => ValueFormat.Hz(hz, hz >= 100 ? 0 : hz >= 10 ? 1 : 2, hz >= 10000 ? 1 : 2);

        public override string ToString() => Name;
    }

    /// <summary>
    /// A machine's parameters, their raw values as ReBuzz last set them, and change tracking for
    /// the engine. Setters are called from ReBuzz's tick (audio thread); the engine reads in Work.
    /// </summary>
    internal sealed class ParamValues
    {
        readonly int[] raw;
        readonly bool[] dirty;
        volatile bool anyDirty;

        public ParamValues(ParamDef[] table)
        {
            Table = table;
            raw = new int[table.Length];
            dirty = new bool[table.Length];
            for (int i = 0; i < table.Length; i++)
            {
                raw[i] = table[i].Default;
                dirty[i] = true;
            }
            anyDirty = true;
        }

        public ParamDef[] Table { get; }

        public int this[int index] => raw[index];

        public double Value(int index) => over != null && hasOver[index] ? over[index] : Table[index].Value(raw[index]);

        public float F(int index) => (float)Value(index);

        public int Choice(int index) => (int)Value(index);

        public bool On(int index) => Value(index) > 0;

        // A physical value that stands in for the raw one (FxStage's Amount: the effective settings are not on the raw grid).
        double[] over;
        bool[] hasOver;

        /// <summary>Makes room for <see cref="SetPhysical"/> (once, before the audio runs).</summary>
        public void AllowPhysical()
        {
            over ??= new double[Table.Length];
            hasOver ??= new bool[Table.Length];
        }

        /// <summary>The parameter's physical value is <paramref name="value"/> whatever its raw value says, until <see cref="ClearPhysical"/> (needs <see cref="AllowPhysical"/>).</summary>
        public void SetPhysical(int index, double value)
        {
            if (hasOver[index] && over[index] == value) return;
            over[index] = value;
            hasOver[index] = true;
            dirty[index] = true;
            anyDirty = true;
        }

        /// <summary>The raw value rules again.</summary>
        public void ClearPhysical(int index)
        {
            if (over == null || !hasOver[index]) return;
            hasOver[index] = false;
            dirty[index] = true;
            anyDirty = true;
        }

        public void Set(int index, int value)
        {
            var d = Table[index];
            value = Math.Clamp(value, d.Min, d.Max);
            if (raw[index] == value && !dirty[index]) return;
            raw[index] = value;
            dirty[index] = true;
            anyDirty = true;
        }

        /// <summary>Whether any value changed since the last <see cref="Clean"/>.</summary>
        public bool AnyDirty => anyDirty;

        public bool IsDirty(int index) => dirty[index];

        /// <summary>Marks everything as applied.</summary>
        public void Clean()
        {
            Array.Clear(dirty, 0, dirty.Length);
            anyDirty = false;
        }

        /// <summary>Sets every parameter to its default.</summary>
        public void ResetToDefaults()
        {
            for (int i = 0; i < Table.Length; i++) Set(i, Table[i].Default);
        }
    }
}
