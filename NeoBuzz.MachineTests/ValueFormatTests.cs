using System.Reflection;
using System.Text.RegularExpressions;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// UX10, the one number and unit formatter (ValueFormat) and the owner's decision D2: U+2212 and "∞"; Hz to kHz and ms to s
    /// at 1000; one precision per parameter; no decimal on a whole percentage; no space before % ° ×, a no-break space before
    /// every other unit; one spelling each for st, cents, °, × and dB. And that no generated value text breaks them.
    /// </summary>
    [TestFixture]
    public class ValueFormatTests
    {
        const string M = "−", N = " ";

        [TestCase(-6.0, 1, true, M + "6.0")]
        [TestCase(6.0, 1, true, "+6.0")]
        [TestCase(0.0, 1, true, "0.0")]
        [TestCase(-0.04, 1, true, "0.0")]       // never "−0.0"
        [TestCase(12.345, 2, false, "12.35")]
        [TestCase(-12.0, 0, false, M + "12")]
        [TestCase(double.NegativeInfinity, 1, false, M + "∞")]
        [TestCase(double.PositiveInfinity, 1, false, "∞")]
        public void NumbersUseTheTrueMinusAndNoNegativeZero(double v, int digits, bool signed, string expect) =>
            Assert.That(ValueFormat.Number(v, digits, signed), Is.EqualTo(expect));

        [Test]
        public void TheTableOfReadouts()
        {
            var rows = new (string got, string expect)[]
            {
                (ValueFormat.Db(-6, 1), M + "6.0" + N + "dB"),
                (ValueFormat.Db(3, 1), "+3.0" + N + "dB"),
                (ValueFormat.Db(double.NegativeInfinity), M + "∞" + N + "dB"),
                (ValueFormat.Hz(440), "440" + N + "Hz"),
                (ValueFormat.Hz(999.7), "1.00" + N + "kHz"),         // rounds up into kHz, never "1000 Hz"
                (ValueFormat.Hz(1250), "1.25" + N + "kHz"),
                (ValueFormat.Hz(8006), "8.01" + N + "kHz"),
                (ValueFormat.Hz(10000), "10.0" + N + "kHz"),         // three significant digits, per value
                (ValueFormat.Hz(15200), "15.2" + N + "kHz"),
                (ValueFormat.Hz(9990), "9.99" + N + "kHz"),
                (ValueFormat.Hz(20000), "20.0" + N + "kHz"),
                (ValueFormat.Seconds(12.34), "12.3" + N + "s"),
                (ValueFormat.Seconds(9.876), "9.88" + N + "s"),
                (ValueFormat.Seconds(0.25, 0), "250" + N + "ms"),
                (ValueFormat.Seconds(0.0015, 1), "1.5" + N + "ms"),
                (ValueFormat.Seconds(1.503, 0), "1.50" + N + "s"),    // 1503 ms reads as seconds
                (ValueFormat.Seconds(0.9996, 0), "1.00" + N + "s"),
                (ValueFormat.Percent(100), "100%"),
                (ValueFormat.Percent(100, 1), "100%"),                // a whole percentage has no decimal
                (ValueFormat.Percent(37.5, 1), "37.5%"),
                (ValueFormat.Percent(37.5, 0), "38%"),
                (ValueFormat.Percent(-12, 0, true), M + "12%"),
                (ValueFormat.Percent(12, 0, true), "+12%"),
                (ValueFormat.Percent(0, 0, true), "0%"),
                (ValueFormat.Join("90", "°"), "90°"),
                (ValueFormat.Join("2", "×"), "2×"),
                (ValueFormat.Join("12", "st"), "12" + N + "st"),
                (ValueFormat.Join("+7", "cents"), "+7" + N + "cents"),
                (ValueFormat.Ratio(4), "4.0:1"),
                (ValueFormat.Ratio(double.PositiveInfinity), "∞:1"),
            };
            foreach (var (got, expect) in rows) Assert.That(got, Is.EqualTo(expect));
        }

        [TestCase("ct", "cents"), TestCase("cent", "cents"), TestCase("cents", "cents")]
        [TestCase("deg", "°"), TestCase("degrees", "°"), TestCase("°", "°")]
        [TestCase("x", "×"), TestCase("×", "×")]
        [TestCase("semitones", "st"), TestCase("st", "st")]
        [TestCase("db", "dB"), TestCase("DB", "dB"), TestCase("dB", "dB")]
        [TestCase("oct", "oct"), TestCase("", "")]
        public void OneSpellingForEachUnit(string given, string expect) => Assert.That(ValueFormat.Unit(given), Is.EqualTo(expect));

        [Test]
        public void ReadoutsWrittenByHandAreBroughtToTheStyle()
        {
            Assert.That(ValueFormat.Normalize("-20.8 dB"), Is.EqualTo(M + "20.8" + N + "dB"));
            Assert.That(ValueFormat.Normalize("-inf dB"), Is.EqualTo(M + "∞" + N + "dB"));
            Assert.That(ValueFormat.Normalize("-7.2dB"), Is.EqualTo(M + "7.2dB"), "a unit glued to its number is the caller's to space; the minus is fixed");
            Assert.That(ValueFormat.Normalize("100 %"), Is.EqualTo("100%"));
            Assert.That(ValueFormat.Normalize("0.0 %"), Is.EqualTo("0.0%"));
            Assert.That(ValueFormat.Normalize("90 °"), Is.EqualTo("90°"));
            Assert.That(ValueFormat.Normalize("2 ×"), Is.EqualTo("2×"));
            Assert.That(ValueFormat.Normalize("1.5 s"), Is.EqualTo("1.5" + N + "s"));
            Assert.That(ValueFormat.Normalize("440 Hz"), Is.EqualTo("440" + N + "Hz"));
            Assert.That(ValueFormat.Normalize("+12 st"), Is.EqualTo("+12" + N + "st"));
            Assert.That(ValueFormat.Normalize("Hi-Hat 2 sets"), Is.EqualTo("Hi-Hat 2 sets"), "words and hyphenated names stay");
            Assert.That(ValueFormat.Normalize("Mid 3-5"), Is.EqualTo("Mid 3-5"));
            string styled = M + "6.0" + N + "dB";
            Assert.That(ValueFormat.Normalize(styled), Is.EqualTo(styled), "text already in style is unchanged");
        }

        [Test]
        public void AKnobShowsAnyValueTextInTheStyle()
        {
            var k = new KnobModel(46) { ValueText = "-12 st" };
            Assert.That(k.ValueText, Is.EqualTo(M + "12" + N + "st"));
            k.ValueText = null;
            Assert.That(k.ValueText, Is.EqualTo(""));
        }

        [Test]
        public void OnePrecisionForTheWholeParameter()
        {
            // Hz 20 … 20000: whole Hz below 1 kHz, kHz above with two decimals below 10 and one from 10.
            var cutoff = new ParamDef(0, "cutoff", "Cutoff", 0, 1000, 500, MapKind.Freq, a: 20, b: 20000);
            for (int raw = 0; raw <= 1000; raw += 7)
            {
                string t = cutoff.Describe(raw);
                Assert.That(t, Does.Match(@"^\d+" + N + "Hz$").Or.Match(@"^\d+\.\d{1,2}" + N + "kHz$"), t);
            }
            // A time in ms (1 … 2000 ms) reads by the one rule (UX49): at most three significant digits, one decimal at the most below 100 ms, none above, then seconds with two.
            var time = new ParamDef(1, "t", "Time", 0, 1000, 500, MapKind.Time, a: 0.001, b: 2.0);
            for (int raw = 0; raw <= 1000; raw += 7)
            {
                string t = time.Describe(raw);
                Assert.That(t, Does.Match(@"^\d+(\.\d)?" + N + "ms$").Or.Match(@"^\d+\.\d{1,2}" + N + "s$"), t);
                Assert.That(SignificantDigits(t), Is.LessThanOrEqualTo(3), t);
            }
            // A linear value in ms that passes 1000 reads in seconds: "1503 ms" is "1.50 s".
            var rel = new ParamDef(2, "rel", "Release", 0, 1000, 0, MapKind.Linear, a: 0, b: 2000, unit: "ms", digits: 0);
            Assert.That(rel.Describe(0), Is.EqualTo("0" + N + "ms"));
            Assert.That(rel.Describe(751), Is.EqualTo("1.50" + N + "s"));
            Assert.That(rel.Describe(500), Is.EqualTo("1.00" + N + "s"));
            Assert.That(rel.Describe(250), Is.EqualTo("500" + N + "ms"));
        }

        /// <summary>The significant digits of a readout's number: its digits without the leading zeros ("0.25" has 2, "300" has 3, "1.22" has 3).</summary>
        static int SignificantDigits(string text)
        {
            var m = Regex.Match(text, @"^[+−]?(\d+)(?:\.(\d+))?");
            string digits = (m.Groups[1].Value + m.Groups[2].Value).TrimStart('0');
            return digits.Length;
        }

        // UX49: one precision rule for readouts. At most 3 significant digits, never more decimals than the step can produce, zero without decimals.
        [TestCase(0.0, -1, "0")]
        [TestCase(2.8, 1, "2.8")]
        [TestCase(2.84, 3, "2.84")]
        [TestCase(2.8431, 3, "2.84")]            // three significant digits
        [TestCase(16.0, 1, "16")]                // no trailing zero
        [TestCase(16.3, 0, "16")]                // never more decimals than the step gives
        [TestCase(300.04, 1, "300")]
        [TestCase(99.96, 1, "100")]              // a carry into the next decade keeps no zeros
        [TestCase(0.25, 2, "0.25")]
        [TestCase(0.5, 3, "0.5")]
        [TestCase(0.0123, 5, "0.0123")]
        [TestCase(-0.04, 1, "0")]                // never "−0"
        [TestCase(-12.5, 1, M + "12.5")]
        public void ThePrecisionRule(double v, int maxDecimals, string expect) => Assert.That(ValueFormat.Precise(v, maxDecimals), Is.EqualTo(expect));

        [Test]
        public void TimesReadWithAtMostThreeSignificantDigitsAndWholeMilliseconds()
        {
            Assert.That(ValueFormat.Seconds(0.0028, 1), Is.EqualTo("2.8" + N + "ms"));
            Assert.That(ValueFormat.Seconds(0.016, 1), Is.EqualTo("16" + N + "ms"));
            Assert.That(ValueFormat.Seconds(0.3, 1), Is.EqualTo("300" + N + "ms"));
            Assert.That(ValueFormat.Seconds(0.05, 2), Is.EqualTo("50" + N + "ms"), "no 50.00 ms");
            Assert.That(ValueFormat.Seconds(0.005, 2), Is.EqualTo("5" + N + "ms"), "no 5.00 ms next to 300.0 ms");
            Assert.That(ValueFormat.Seconds(0.0, 2), Is.EqualTo("0" + N + "ms"));
            Assert.That(ValueFormat.Seconds(1.22, 0), Is.EqualTo("1.22" + N + "s"));
            Assert.That(ValueFormat.Seconds(0.9997, 1), Is.EqualTo("1.00" + N + "s"), "999.7 ms reads as seconds, never 1000 ms");
        }

        [Test]
        public void ATimeParameterReadsLikeThat()
        {
            // Dye Essence's Glide: seconds, three decimals declared: "100.00 ms", "0.000 s" and "0.016 s" became "100 ms", "0 ms" and "16 ms".
            var glide = new ParamDef(0, "g", "Glide", 0, 1000, 0, MapKind.Linear, a: 0, b: 2, unit: "s", digits: 3);
            Assert.That(glide.Describe(0), Is.EqualTo("0" + N + "ms"));
            Assert.That(glide.Describe(8), Is.EqualTo("16" + N + "ms"));
            Assert.That(glide.Describe(50), Is.EqualTo("100" + N + "ms"));
            Assert.That(glide.Describe(500), Is.EqualTo("1.00" + N + "s"));
            Assert.That(glide.Describe(611), Is.EqualTo("1.22" + N + "s"));
            // A linear time in ms whose step is 0.1 ms: "2.8 ms", and a step of 1 ms never shows a decimal.
            var fine = new ParamDef(1, "f", "Fine", 0, 100, 0, MapKind.Linear, a: 0, b: 10, unit: "ms", digits: 3);
            Assert.That(fine.Describe(28), Is.EqualTo("2.8" + N + "ms"));
            Assert.That(fine.Describe(0), Is.EqualTo("0" + N + "ms"));
            var whole = new ParamDef(2, "w", "Whole", 0, 300, 0, MapKind.Linear, a: 0, b: 300, unit: "ms", digits: 3);
            Assert.That(whole.Describe(16), Is.EqualTo("16" + N + "ms"));
            Assert.That(whole.Describe(300), Is.EqualTo("300" + N + "ms"));
            // A range with 5 … 300 ms in it: no value has more than three significant digits.
            var range = new ParamDef(3, "r", "R", 0, 1000, 0, MapKind.Time, a: 0.0005, b: 0.3);
            for (int raw = 0; raw <= 1000; raw += 5)
                Assert.That(SignificantDigits(range.Describe(raw)), Is.LessThanOrEqualTo(3), range.Describe(raw));
        }

        [Test]
        public void OctavesAndCentsReadZeroWithoutDecimals()
        {
            // Neo Amp's Breakup tone: -1 … +1 oct, two decimals declared: "0.00 oct" became "0 oct".
            var tone = new ParamDef(0, "t", "Tone", 0, 1000, 500, MapKind.Linear, a: -1, b: 1, unit: "oct", digits: 2);
            Assert.That(tone.Describe(500), Is.EqualTo("0" + N + "oct"));
            Assert.That(tone.Describe(625), Is.EqualTo("0.25" + N + "oct"));
            Assert.That(tone.Describe(1000), Is.EqualTo("1" + N + "oct"));
            Assert.That(tone.Describe(0), Is.EqualTo(M + "1" + N + "oct"));
            var cents = new ParamDef(1, "c", "Detune", 0, 100, 50, MapKind.Linear, a: -50, b: 50, unit: "ct", digits: 1);
            Assert.That(cents.Describe(50), Is.EqualTo("0" + N + "cents"));
            Assert.That(cents.Describe(100), Is.EqualTo("50" + N + "cents"));
        }

        [Test]
        public void WholePercentagesHaveNoDecimalAndOthersKeepTheirs()
        {
            var amount = new ParamDef(0, "amount", "Amount", 0, 200, 100, MapKind.Linear, a: 0, b: 200, unit: "%", digits: 1);
            Assert.That(amount.Describe(100), Is.EqualTo("100%"));
            Assert.That(amount.Describe(0), Is.EqualTo("0%"));
            var fine = new ParamDef(1, "f", "F", 0, 2000, 0, MapKind.Linear, a: 0, b: 200, unit: "%", digits: 1);
            Assert.That(fine.Describe(1005), Is.EqualTo("100.5%"));
            var pct = new ParamDef(2, "p", "P", 0, 100, 30, MapKind.Percent);
            Assert.That(pct.Describe(30), Is.EqualTo("30%"));
            var bip = new ParamDef(3, "b", "B", 0, 200, 100, MapKind.Bipolar);
            Assert.That(bip.Describe(100), Is.EqualTo("0%"));
            Assert.That(bip.Describe(0), Is.EqualTo(M + "100%"));
            Assert.That(bip.Describe(200), Is.EqualTo("+100%"));
        }

        [Test]
        public void UnitsAreSpelledAndSpacedPerD2()
        {
            ParamDef Lin(string unit, double a, double b, int digits = 0) => new ParamDef(0, "x", "X", 0, 100, 0, MapKind.Linear, a: a, b: b, unit: unit, digits: digits);
            Assert.That(Lin("ct", -50, 50).Describe(100), Is.EqualTo("+50" + N + "cents").Or.EqualTo("50" + N + "cents"));
            Assert.That(Lin("ct", -50, 50).Describe(0), Is.EqualTo(M + "50" + N + "cents"));
            Assert.That(Lin("deg", 0, 360).Describe(25), Is.EqualTo("90°"));
            Assert.That(Lin("x", 1, 3, 0).Describe(100), Is.EqualTo("3×"));
            Assert.That(Lin("st", -12, 12).Describe(0), Is.EqualTo(M + "12" + N + "st"));
            var semis = new ParamDef(0, "s", "S", 0, 24, 12, MapKind.Int, a: -12, unit: "st", flag: true);
            Assert.That(semis.Describe(24), Is.EqualTo("+12" + N + "st"));
            Assert.That(semis.Describe(0), Is.EqualTo(M + "12" + N + "st"));
            Assert.That(semis.Describe(12), Is.EqualTo("0" + N + "st"));
        }

        [Test]
        public void NotesAreNamedFromASettableSourceC3Is60ByDefault()
        {
            Assert.That(NoteText.Name(60), Is.EqualTo("C3"));
            Assert.That(NoteText.Name(61), Is.EqualTo("C#3"));
            Assert.That(NoteText.Name(0), Is.EqualTo("C" + M + "2"));
            Assert.That(NoteText.Name(127), Is.EqualTo("G8"));
            var note = new ParamDef(0, "n", "Note", 0, 127, 60, MapKind.Linear, a: 0, b: 127, unit: "note", digits: 0);
            Assert.That(note.Describe(60), Is.EqualTo("C3"));
            var asInt = new ParamDef(0, "n", "Note", 0, 127, 60, MapKind.Int, a: 0, unit: "note");
            Assert.That(asInt.Describe(69), Is.EqualTo("A3"));
            var was = NoteText.Source;
            try
            {
                NoteText.Source = midi => "n" + midi;          // the host's naming (Preferences: C4 = 60, flats…)
                Assert.That(NoteText.Name(60), Is.EqualTo("n60"));
                Assert.That(note.Describe(60), Is.EqualTo("n60"));
            }
            finally { NoteText.Source = was; }
            Assert.That(NoteText.Name(60), Is.EqualTo("C3"));
        }

        /// <summary>Every machine's generated tables (Params.Table and Params.Taps), by the namespace of its machine.</summary>
        static IEnumerable<(string machine, ParamDef def)> AllParams()
        {
            foreach (var t in typeof(ParamDef).Assembly.GetTypes().Where(t => t.Name == "Params" && t.Namespace != null && t.Namespace.StartsWith("NeoBuzz.")))
                foreach (string field in new[] { "Table", "Taps" })
                    if (t.GetField(field, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is ParamDef[] table)
                        foreach (var d in table) yield return (t.Namespace, d);
        }

        static readonly Regex Hyphen = new(@"(^|[\s(+])-(?=[\d∞]|inf)");
        static readonly Regex SpaceBeforeTight = new(@"\d [%°×]");
        static readonly Regex PlainSpaceBeforeUnit = new(@"\d (dB|Hz|kHz|ms|s|st|cents)\b");

        [Test]
        public void NoGeneratedValueTextHasAHyphenMinusInfOrAWronglySpacedUnit()
        {
            int tables = 0, texts = 0;
            var problems = new List<string>();
            foreach (var (machine, d) in AllParams())
            {
                if (d.Kind is MapKind.Enum or MapKind.Switch) continue;
                tables++;
                int step = Math.Max(1, (d.Max - d.Min) / 97);
                var raws = new SortedSet<int> { d.Min, d.Max, d.Default };
                for (int raw = d.Min; raw <= d.Max; raw += step) raws.Add(raw);
                foreach (int raw in raws)
                {
                    // A machine's own describer (Fm6's envelope steps…) is checked as a knob shows it: through the kit's ValueText.
                    string text = d.Describer == null ? d.Describe(raw) : ParamMapping.ValueText(d, raw);
                    texts++;
                    if (Hyphen.IsMatch(text) || text.Contains("inf") || SpaceBeforeTight.IsMatch(text) || PlainSpaceBeforeUnit.IsMatch(text) || text.Contains(" %"))
                        problems.Add($"{machine}.{d.Id} raw {raw}: \"{text}\"");
                }
            }
            Assert.That(tables, Is.GreaterThan(500), "found the machines' tables");
            Assert.That(problems.Take(20), Is.Empty, $"{problems.Count} of {texts} texts");
        }

        [Test]
        public void TheKnobTextOfEveryParameterOfEveryMachineKeepsOnePrecision()
        {
            // Within one parameter every value of one display unit has the same decimals.
            var problems = new List<string>();
            foreach (var (machine, d) in AllParams())
            {
                if (d.Kind is not (MapKind.Linear or MapKind.Exp or MapKind.Power or MapKind.Freq or MapKind.Time or MapKind.Db)) continue;
                var decimals = new Dictionary<string, HashSet<int>>();
                int step = Math.Max(1, (d.Max - d.Min) / 200);
                for (int raw = d.Min; raw <= d.Max; raw += step)
                {
                    var m = Regex.Match(d.Describe(raw), @"^[+−]?\d+(?:\.(\d+))?(?: (\w+))?");
                    if (!m.Success) continue;
                    string unit = m.Groups[2].Value;
                    if (!decimals.TryGetValue(unit, out var set)) decimals[unit] = set = new HashSet<int>();
                    set.Add(m.Groups[1].Value.Length);
                }
                // kHz and s are decided per value (two decimals below 10, one from 10), and a whole percentage drops its decimals (D2); ms, oct and cents read by the
                // one rule of UX49 (three significant digits, no trailing zero), which TimesReadWithAtMostThreeSignificantDigits and the others test.
                foreach (var (unit, set) in decimals)
                    if (set.Count > 1 && unit != "" && unit != "kHz" && unit != "s" && unit != "%" && unit != "ms" && unit != "oct" && unit != "cents") problems.Add($"{machine}.{d.Id} ({unit}): decimals {string.Join("/", set.OrderBy(x => x))}");
            }
            Assert.That(problems.Take(20), Is.Empty, $"{problems.Count} parameters");
        }
    }
}
