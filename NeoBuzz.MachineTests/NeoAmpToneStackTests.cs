using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Amp AMP2c (docs/specs/neo-amp.md §19): the three tone stacks of the Circuit engine, each against its analytic transfer function (the network's
    /// equations solved at jω, a different route from the polynomials the filters are made of), the way the knobs move them, the place and kind of every
    /// voicing's stack, and the bright capacitor.
    /// </summary>
    [TestFixture]
    public class NeoAmpToneStackTests
    {
        static readonly (double Bass, double Mid, double Treble)[] Knobs =
        {
            (0.5, 0.5, 0.5), (0.0, 0.5, 1.0), (1.0, 0.0, 0.0), (0.2, 1.0, 0.3), (0.8, 0.3, 0.8),
        };

        static StackValues First(StackKind kind)
        {
            foreach (var v in CircuitVoicing.All) if (v.Stack.Kind == kind) return v.Stack;
            throw new InvalidOperationException(kind.ToString());
        }

        static string Name(StackKind k) => k switch { StackKind.ThreeBand => "treble-middle-bass network", StackKind.James => "passive two-knob network", _ => "active negative-feedback control" };

        [Test]
        public void EachTopologyFollowsItsAnalyticTransferFunctionWithin05dBFrom20HzTo10kHzAtFiveKnobSettingsAndEveryRate()
        {
            foreach (StackKind kind in new[] { StackKind.ThreeBand, StackKind.James, StackKind.Baxandall })
            {
                // every voicing that uses the topology (their component values differ)
                var users = new List<int>();
                for (int i = 0; i < CircuitVoicing.All.Length; i++) if (CircuitVoicing.All[i].Stack.Kind == kind) users.Add(i);
                Assert.That(users, Is.Not.Empty, kind + " is used by a voicing");
                double worstAll = 0;
                foreach (int vi in users)
                {
                    var st = CircuitVoicing.All[vi].Stack;
                    foreach (int factor in new[] { 2, 4, 8 })
                    {
                        double rate = Rate * factor;
                        foreach (var (b, m, t) in Knobs)
                        {
                            var tone = new CircuitTone();
                            tone.Configure(st);
                            tone.Update(rate, b, m, t);
                            double worst = 0, atHz = 0;
                            for (int i = 0; i < 120; i++)
                            {
                                double hz = 20 * Math.Pow(500.0, i / 119.0);
                                double got = tone.MagnitudeDb(hz, rate);
                                double want = ToneStackReference.ResponseDb(st, hz, b, m, t);
                                if (Math.Abs(got - want) > worst) { worst = Math.Abs(got - want); atHz = hz; }
                            }
                            Assert.That(worst, Is.LessThan(0.5), $"{Name(kind)} of voicing {vi} at {factor}x, bass {b} mid {m} treble {t}: worst at {atHz:0} Hz");
                            worstAll = Math.Max(worstAll, worst);
                        }
                    }
                }
                Measure.Report($"Neo Amp tone stack, {Name(kind)} ({kind}), used by voicings {string.Join(", ", users)}: the digital response is within {worstAll:0.000} dB of its analytic transfer function over 20 Hz - 10 kHz at 5 knob settings and 2x, 4x and 8x (gate 0.5 dB)");
            }
        }

        [Test]
        public void TheFilterRunsTheSameAsItsResponse()
        {
            // A sine through the running filter has the gain the response says (the coefficients and the state are consistent), for every topology.
            foreach (StackKind kind in new[] { StackKind.ThreeBand, StackKind.James, StackKind.Baxandall })
            {
                var st = First(kind);
                double rate = Rate * 4;
                foreach (double hz in new[] { 100.0, 800.0, 4000.0 })
                {
                    var tone = new CircuitTone();
                    tone.Configure(st);
                    tone.Update(rate, 0.6, 0.4, 0.7);
                    double peak = 0;
                    int n = (int)(rate * 0.5);
                    for (int i = 0; i < n; i++)
                    {
                        double y = tone.Process(Math.Sin(2 * Math.PI * hz * i / rate));
                        if (i > n / 2) peak = Math.Max(peak, Math.Abs(y));
                    }
                    Assert.That(Db(peak), Is.EqualTo(tone.MagnitudeDb(hz, rate)).Within(0.15), $"{kind} at {hz} Hz");
                }
            }
        }

        [Test]
        public void TheKnobsMoveTheBandsTheirNamesSayInEveryTopology()
        {
            double Db(StackValues st, double b, double m, double t, double hz) => ToneStackReference.ResponseDb(st, hz, b, m, t);
            // the three-band network and the active control: Bass lifts the lows, Treble the highs (a bass-heavy guitar stack is scooped: the bass knob moves the lows against the mids)
            foreach (var kind in new[] { StackKind.ThreeBand, StackKind.Baxandall })
            {
                var st = First(kind);
                Assert.That(Db(st, 1, 0.5, 0.5, 100) - Db(st, 0, 0.5, 0.5, 100), Is.GreaterThan(4), kind + ": Bass raises the lows");
                Assert.That(Db(st, 0.5, 0.5, 1, 4000) - Db(st, 0.5, 0.5, 0, 4000), Is.GreaterThan(4), kind + ": Treble raises the highs");
            }
            var tmb = First(StackKind.ThreeBand);
            Assert.That(Db(tmb, 0.5, 1, 0.5, 700) - Db(tmb, 0.5, 0, 0.5, 700), Is.GreaterThan(4), "Mid raises the middle");
            // the passive two-knob network: Treble raises the highs against the lows, Bass the lows against the highs, and it has no Mid
            var james = First(StackKind.James);
            Assert.That((Db(james, 0.5, 0.5, 1, 4000) - Db(james, 0.5, 0.5, 1, 100)) - (Db(james, 0.5, 0.5, 0, 4000) - Db(james, 0.5, 0.5, 0, 100)), Is.GreaterThan(4), "James: Treble tilts up");
            Assert.That((Db(james, 1, 0.5, 0, 100) - Db(james, 1, 0.5, 0, 4000)) - (Db(james, 0, 0.5, 0, 100) - Db(james, 0, 0.5, 0, 4000)), Is.GreaterThan(4), "James: Bass tilts the lows up against the highs");
            Assert.That(Db(james, 0.5, 0.0, 0.5, 700), Is.EqualTo(Db(james, 0.5, 1.0, 0.5, 700)).Within(1e-9), "James has no Mid");
            var bax = First(StackKind.Baxandall);
            Assert.That(Db(bax, 0.5, 0.0, 0.5, 700), Is.EqualTo(Db(bax, 0.5, 1.0, 0.5, 700)).Within(1e-9), "Baxandall has no Mid");
            Assert.That(Math.Abs(Db(bax, 0.5, 0.5, 0.5, 1000)), Is.LessThan(0.01), "the active control is flat with both knobs at the middle");
        }

        [Test]
        public void EveryVoicingNamesItsTopologyItsPlaceAndItsOwnValuesAndAllThreeTopologiesAreUsed()
        {
            var kinds = new HashSet<StackKind>();
            var places = new List<string>();
            for (int i = 0; i < CircuitVoicing.All.Length; i++)
            {
                var v = CircuitVoicing.All[i];
                var st = v.Stack;
                Assert.That(st, Is.Not.Null);
                Assert.That(st.After, Is.InRange(0, v.Stages - 1), $"{NeoBuzz.Amp.Voicing.All[i].Name}: the stack sits after a stage of the amp");
                kinds.Add(st.Kind);
                places.Add($"{NeoBuzz.Amp.Voicing.All[i].Name}: {st.Kind} after stage {st.After + 1} of {v.Stages}" + (v.BrightCap > 0 ? $", bright capacitor {v.BrightCap * 1e12:0} pF" : ""));
                Assert.That(v.Rstop[0], Is.GreaterThan(10000), "a grid stopper in front of the first grid");
                for (int k = 0; k < v.Stages; k++) Assert.That(v.Rstop[k], Is.InRange(10000, 1000000), $"{NeoBuzz.Amp.Voicing.All[i].Name} stage {k + 1} has a grid stopper");
            }
            Assert.That(kinds, Is.EquivalentTo(new[] { StackKind.ThreeBand, StackKind.James, StackKind.Baxandall }));
            Measure.Report("Neo Amp Circuit voicings: " + string.Join("; ", places));
        }

        [Test]
        public void TheBrightCapacitorLiftsTheHighsAtLowVolumeAndFadesAsTheVolumeRises()
        {
            // Bright clean (100 pF across a 500 kohm pot): the highs against the lows, at Gain 10, 30 and 40 dB, a small signal in the linear range.
            double[] lift = new double[3];
            int j = 0;
            foreach (double gain in new[] { 10.0, 30.0, 40.0 })
            {
                double Level(double hz, bool bright)
                {
                    var v = Values(s => { s.Set(P.EngineKind, 1); Voicing(s, 1); Cabinet(s, 0); Set(s, P.Gain, gain); });
                    var saved = CircuitVoicing.All[1].BrightCap;
                    CircuitVoicing.All[1].BrightCap = bright ? saved : 0;
                    try
                    {
                        var e = Engine(v);
                        int bin = (int)Math.Round(hz * 65536 / (double)Rate);
                        double f = Measure.BinFrequency(bin);
                        var y = Run(e, Sine(f, 0.001, 65536 + 30000));
                        return Db(Measure.Spectrum(y, 30000, 65536)[bin]);
                    }
                    finally { CircuitVoicing.All[1].BrightCap = saved; }
                }
                lift[j++] = (Level(6000, true) - Level(300, true)) - (Level(6000, false) - Level(300, false));
            }
            Measure.Report($"Neo Amp bright capacitor (Bright clean, 100 pF): the highs (6 kHz) against the lows (300 Hz) are lifted by {lift[0]:0.0} dB at Gain 10 dB, {lift[1]:0.0} dB at 30 dB and {lift[2]:0.0} dB at 40 dB");
            Assert.That(lift[0], Is.GreaterThan(3), "the capacitor lifts the highs at low volume");
            Assert.That(lift[0], Is.GreaterThan(lift[1]), "less at a higher volume");
            Assert.That(lift[1], Is.GreaterThan(lift[2] + 1), "and still less at the top");
            Assert.That(Math.Abs(lift[2]), Is.LessThan(0.5), "none at full volume");
        }

        [Test]
        public void ClassicIsUntouchedByTheStacksAndTheMidKnobStillWorksThereInEveryVoicing()
        {
            // The Classic engine's tone stack is the three-band network in every voicing (AMP2c changes the Circuit engine only): the Mid knob moves the middle.
            for (int vc = 0; vc < 8; vc++)
            {
                double Mid(double m)
                {
                    var v = Values(s => { Voicing(s, vc); Cabinet(s, 0); Pct(s, P.Mid, m); Pct(s, P.Master, 20); Set(s, P.Gain, 5); });
                    var e = Engine(v);
                    var y = Run(e, Sine(Measure.BinFrequency(930), 0.01, 65536 + 30000));
                    return Db(Measure.Spectrum(y, 30000, 65536)[930]);
                }
                Assert.That(Math.Abs(Mid(100) - Mid(0)), Is.GreaterThan(0.5), $"voicing {vc}: Mid moves the Classic engine");
            }
        }
    }
}
