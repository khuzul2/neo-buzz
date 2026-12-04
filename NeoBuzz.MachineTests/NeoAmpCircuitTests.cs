using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using NeoBuzz.TestSupport;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Amp AMP2a (docs/specs/neo-amp.md, "The Circuit engine"): the speaker and microphone generator, the second microphone, the two waves and
    /// the Engine switch, measured. The analytic references are written out here (the baffled piston's directivity and near field, the
    /// pressure-gradient microphone's proximity term, the comb of two delayed copies); they are not read from the generator.
    /// </summary>
    [TestFixture]
    public class NeoAmpCircuitTests
    {
        const int N = 65536;
        const double C = 343.0;

        static MicSetting Mic(double pos, double distM, double angle, int type = 1) => new MicSetting(pos, distM, angle, type);

        static float[] Ir(int cab, MicSetting m) => AmpCircuit.Build(cab, m, false, m, 0, false, Rate);

        /// <summary>Linear magnitude of an impulse response on a 65536-point grid (bins 0 … N/2).</summary>
        static double[] Spectrum(float[] ir)
        {
            var re = new double[N];
            var im = new double[N];
            for (int i = 0; i < ir.Length && i < N; i++) re[i] = ir[i];
            Fft.Transform(re, im, false);
            var m = new double[N / 2 + 1];
            for (int k = 0; k <= N / 2; k++) m[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            return m;
        }

        static int Bin(double hz) => (int)Math.Round(hz * N / Rate);

        static double Hz(int bin) => bin * (double)Rate / N;

        static double Db(double lin) => 20 * Math.Log10(lin + 1e-30);

        // ---- references written out here

        /// <summary>J1 by its power series (exact to double precision for the arguments used).</summary>
        static double J1(double x)
        {
            double sum = 0, term = x / 2;
            for (int m = 0; m < 80; m++)
            {
                sum += term;
                term *= -(x * x / 4) / ((m + 1) * (m + 2));
            }
            return sum;
        }

        static double PistonDirectivity(double hz, double a, double theta)
        {
            double x = 2 * Math.PI * hz / C * a * Math.Sin(theta);
            return x < 1e-9 ? 1 : Math.Abs(2 * J1(x) / x);
        }

        /// <summary>The on-axis pressure of a baffled piston of radius a at distance r, against its far field's 1/r.</summary>
        static double PistonNear(double hz, double a, double r)
        {
            double k = 2 * Math.PI * hz / C;
            return 2 * Math.Abs(Math.Sin(0.5 * k * (Math.Sqrt(r * r + a * a) - r))) / (k * a * a / (2 * r));
        }

        /// <summary>A first-order microphone of pressure fraction alpha in a spherical wave: |alpha + (1 - alpha)(1 + 1 / (j k r))|.</summary>
        static double ProximityTerm(double alpha, double r, double hz)
        {
            double kr = 2 * Math.PI * hz / C * r;
            double re = 1, im = -(1 - alpha) / kr;
            return Math.Sqrt(re * re + im * im);
        }

        // ================================================================================== the maths

        /// <summary>J1 for large x by Hankel's asymptotic expansion.</summary>
        static double J1Large(double x)
        {
            double chi = x - 3 * Math.PI / 4;
            double p = 1 + 15 / (128 * x * x);
            double q = 3 / (8 * x) - 315 / (3072 * x * x * x);
            return Math.Sqrt(2 / (Math.PI * x)) * (p * Math.Cos(chi) - q * Math.Sin(chi));
        }

        [Test]
        public void TheBesselFunctionMatchesItsSeriesAndItsAsymptoteAndIsOdd()
        {
            double worst = 0, worstLarge = 0;
            for (double x = 0.01; x < 18; x += 0.0137)
                worst = Math.Max(worst, Math.Abs(AmpCircuit.BesselJ1(x) - J1(x)));
            for (double x = 25; x < 400; x += 0.731)
                worstLarge = Math.Max(worstLarge, Math.Abs(AmpCircuit.BesselJ1(x) - J1Large(x)));
            Measure.Report($"Neo Amp Circuit: J1 within {worst:0.0e+0} of its series from 0 to 18 and within {worstLarge:0.0e+0} of its asymptote from 25 to 400");
            Assert.That(worst, Is.LessThan(2e-7));
            Assert.That(worstLarge, Is.LessThan(2e-7));
            Assert.That(AmpCircuit.BesselJ1(-2.5), Is.EqualTo(-AmpCircuit.BesselJ1(2.5)));
        }

        // ================================================================================== gate: off axis

        [Test]
        public void OffAxisTheCabinetFallsAsThePistonDirectivityPredictsWithin1dBUpToTheFirstBreakupMode()
        {
            var d = AmpCircuit.DriverOf(1);
            double a = d.Radius, limit = d.FirstMode;
            var on = Spectrum(Ir(1, Mic(0, 1.0, 0)));
            double worstAll = 0;
            foreach (double deg in new[] { 30.0, 60.0 })
            {
                var off = Spectrum(Ir(1, Mic(0, 1.0, deg)));
                double theta = deg * Math.PI / 180;
                double worst = 0, last = 0;
                int k0 = Bin(200);
                for (int k = k0; Hz(k) <= limit; k++)
                {
                    double want = PistonDirectivity(Hz(k), a, theta);
                    if (want < 0.1) break;   // the piston's curve is under -20 dB there (the generator keeps a floor of -30 dB: a real cone is not a rigid piston)
                    // The level of each cabinet is its own (pink-spectrum gain 1), so both are taken against 200 Hz.
                    double got = Db(off[k] / off[k0]) - Db(on[k] / on[k0]);
                    double expected = Db(want / PistonDirectivity(200, a, theta));
                    double err = Math.Abs(got - expected);
                    if (err > worst) worst = err;
                    last = Hz(k);
                }
                Measure.Report($"Neo Amp Circuit, off axis {deg:0} degrees at 1 m: within {worst:0.00} dB of the piston directivity from 200 Hz to {last:0} Hz (first breakup mode {limit:0} Hz)");
                Assert.That(last, Is.GreaterThan(900), "the compared band reaches the upper mids");
                Assert.That(worst, Is.LessThan(1.0), $"{deg} degrees");
                worstAll = Math.Max(worstAll, worst);
            }
            // The highs fall further the further off axis.
            var s30 = Spectrum(Ir(1, Mic(0, 1.0, 30))); var s60 = Spectrum(Ir(1, Mic(0, 1.0, 60)));
            Assert.That(Db(s60[Bin(1200)] / s60[Bin(200)]), Is.LessThan(Db(s30[Bin(1200)] / s30[Bin(200)]) - 3));
        }

        // ================================================================================== gate: proximity

        [Test]
        public void ACardioidAt2cmAgainst30cmRisesAtTheLowEndAsTheAnalyticProximityTermSaysWithin1dBAndTheOmniPartShowsNone()
        {
            var near = Spectrum(Ir(1, Mic(0, 0.02, 0, 0)));
            var far = Spectrum(Ir(1, Mic(0, 0.30, 0, 0)));
            double a = AmpCircuit.DriverOf(1).Radius;
            double Want(double hz) => Db(ProximityTerm(0.5, 0.02, hz) * PistonNear(hz, a, 0.02)) - Db(ProximityTerm(0.5, 0.30, hz) * PistonNear(hz, a, 0.30));
            double Got(double hz) => Db(near[Bin(hz)]) - Db(far[Bin(hz)]);
            double worst = 0;
            foreach (double hz in new[] { 70.0, 100, 150, 200, 300 })
            {
                // The two cabinets are levelled separately, so every frequency is taken against 400 Hz.
                double err = Math.Abs((Got(hz) - Got(400)) - (Want(hz) - Want(400)));
                worst = Math.Max(worst, err);
                Assert.That(err, Is.LessThan(1.0), $"{hz} Hz");
            }
            double rise = Got(100) - Got(400);
            Measure.Report($"Neo Amp Circuit proximity: a cardioid at 2 cm against 30 cm is {rise:0.0} dB stronger at 100 Hz than at 400 Hz (analytic {Want(100) - Want(400):0.0} dB), worst error {worst:0.00} dB over 70 to 300 Hz");
            Assert.That(rise, Is.GreaterThan(6), "a real rise");
            // The omnidirectional part (pressure fraction 1) has no proximity term at any distance; the gradient part is the whole of it.
            foreach (double r in new[] { 0.01, 0.02, 0.1, 0.3 })
                foreach (double hz in new[] { 40.0, 100, 1000 })
                {
                    Assert.That(AmpCircuit.Proximity(1.0, r, hz), Is.EqualTo(1.0).Within(1e-12), "omni");
                    Assert.That(AmpCircuit.Proximity(0.5, r, hz), Is.EqualTo(ProximityTerm(0.5, r, hz)).Within(1e-9));
                    Assert.That(AmpCircuit.Proximity(0.0, r, hz), Is.EqualTo(ProximityTerm(0.0, r, hz)).Within(1e-9));
                }
        }

        [Test]
        public void CloserIsBassierAndOffToTheSideIsDarkerAndTheTypesDiffer()
        {
            double Tilt(MicSetting m, double top = 2500, int cab = 3)
            {
                var s = Spectrum(Ir(cab, m));
                return Db(s[Bin(120)] / s[Bin(top)]);
            }
            Assert.That(Tilt(Mic(0.3, 0.02, 0)), Is.GreaterThan(Tilt(Mic(0.3, 0.30, 0)) + 4), "closer: more low end against the highs");
            Assert.That(Tilt(Mic(0.3, 0.10, 60)), Is.GreaterThan(Tilt(Mic(0.3, 0.10, 0)) + 3), "off axis: darker");
            Assert.That(Tilt(Mic(0.8, 0.05, 0), 5000), Is.GreaterThan(Tilt(Mic(0.0, 0.05, 0), 5000) + 6), "toward the edge: darker in the top");
            Assert.That(Tilt(Mic(0.3, 0.05, 0, 2)), Is.GreaterThan(Tilt(Mic(0.3, 0.05, 0, 1)) + 3), "the ribbon is darker and bassier than the condenser");
            Assert.That(Tilt(Mic(0.3, 0.05, 0, 0)), Is.LessThan(Tilt(Mic(0.3, 0.05, 0, 1))), "the dynamic's presence lift is brighter than the condenser");
        }

        // ================================================================================== gate: breakup

        [Test]
        public void TheResponsesPeaksSitAtTheModelledBreakupModesWithin3Percent()
        {
            double worstAll = 0;
            var problems = new List<string>();
            int modes = 0;
            for (int cab = 1; cab <= 6; cab++)
            {
                var d = AmpCircuit.DriverOf(cab);
                var s = Spectrum(Ir(cab, Mic(0, 0.30, 0, 1)));
                for (int i = 0; i < d.Modes.Length; i += 3)
                {
                    double f = d.Modes[i], level = d.Modes[i + 2];
                    int lo = Bin(f / 1.2), hi = Bin(f * 1.2);
                    int best = lo;
                    for (int k = lo; k <= hi; k++)
                        if (level > 0 ? s[k] > s[best] : s[k] < s[best]) best = k;
                    modes++;
                    if (best == lo || best == hi) { problems.Add($"{AmpCabs.Names[cab]}: the mode at {f:0} Hz ({level:+0.0;-0.0} dB) has no {(level > 0 ? "peak" : "dip")} in the response"); continue; }
                    double err = Math.Abs(Hz(best) / f - 1);
                    worstAll = Math.Max(worstAll, err);
                    if (err >= 0.03) problems.Add($"{AmpCabs.Names[cab]}: mode {f:0} Hz is at {Hz(best):0} Hz");
                }
            }
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            Measure.Report($"Neo Amp Circuit breakup: all {modes} modes of the six cabinets are peaks or dips of the response, within {100 * worstAll:0.0} % of their modelled frequency");
        }

        // ================================================================================== gate: the second microphone

        [Test]
        public void TheSecondMicrophoneMakesACombWhoseFirstNotchIsAtCOver2DeltaDUnalignedAndNoneWhenAligned()
        {
            var m1 = Mic(0, 0.05, 0, 0);
            var m2 = Mic(0, 0.20, 0, 0);
            double dd = 0.15;
            var a = Spectrum(Ir(1, m1));
            var b = Spectrum(Ir(1, m2));
            var unaligned = Spectrum(AmpCircuit.Build(1, m1, true, m2, 0.5, false, Rate));
            var aligned = Spectrum(AmpCircuit.Build(1, m1, true, m2, 0.5, true, Rate));
            // The combination against the plain average of the two microphones' magnitudes: what the pairing itself does.
            double[] Ratio(double[] x)
            {
                var r = new double[N / 2 + 1];
                for (int k = 1; k <= N / 2; k++) r[k] = Db(x[k] / (0.5 * (a[k] + b[k])));
                var band = new List<double>();
                for (int k = Bin(100); k <= Bin(5000); k++) band.Add(r[k]);
                band.Sort();
                double median = band[band.Count / 2];
                for (int k = 0; k < r.Length; k++) r[k] -= median;
                return r;
            }
            var ru = Ratio(unaligned);
            var ra = Ratio(aligned);
            double expected = C / (2 * dd);
            int from = Bin(300), at = from;
            for (int k = from; k < Bin(5000); k++)
            {
                if (ru[k] < ru[k - 1] && ru[k] <= ru[k + 1]) { at = k; break; }
            }
            double notch = Hz(at);
            double depth = -ru[at];
            Measure.Report($"Neo Amp Circuit, two microphones 5 and 20 cm: first notch unaligned at {notch:0} Hz (c / 2 delta d = {expected:0} Hz), {depth:0.0} dB deep");
            Assert.That(Math.Abs(notch / expected - 1), Is.LessThan(0.02));
            Assert.That(depth, Is.GreaterThan(3));
            double deepest = 0;
            for (int k = Bin(100); k <= Bin(5000); k++) deepest = Math.Max(deepest, -ra[k]);
            Measure.Report($"Neo Amp Circuit, aligned: the deepest notch below 5 kHz is {deepest:0.00} dB");
            Assert.That(deepest, Is.LessThan(1.0), "aligned: no comb");
            // The comb repeats at the odd multiples.
            int second = at + 1;
            double second0 = 3 * expected;
            for (int k = Bin(second0 * 0.9); k < Bin(second0 * 1.1); k++) if (ru[k] < ru[second]) second = k;
            Assert.That(Math.Abs(Hz(second) / second0 - 1), Is.LessThan(0.03), "the second notch at 3 c / (2 delta d)");
        }

        [Test]
        public void TheTimeOfFlightIsTheDifferenceOfTheDistancesAndTheNearerMicrophoneHasNoDelayAndTheLengthStaysWithin50msPlusIt()
        {
            var m1 = Mic(0, 0.01, 0, 1);
            var m2 = Mic(0, 1.0, 0, 1);
            var ir = AmpCircuit.Build(3, m1, true, m2, 0.5, false, Rate);
            double tof = (1.0 - 0.01) / C;
            Assert.That(ir.Length, Is.LessThanOrEqualTo((int)Math.Ceiling((AmpCabs.MaxSeconds + tof) * Rate) + 1));
            Assert.That(ir.Length, Is.GreaterThan((int)(AmpCabs.MaxSeconds * Rate)), "the later microphone's time of flight is added to the 50 ms");
            var one = Ir(3, m1);
            Assert.That(one.Length, Is.LessThanOrEqualTo((int)(AmpCabs.MaxSeconds * Rate) + 1));
            // The nearer microphone starts at once: the first big sample of the sum is in the first 2 ms.
            int first = Array.FindIndex(ir, x => Math.Abs(x) > 0.05 * ir.Max(Math.Abs));
            Assert.That(first, Is.LessThan(Rate / 500));
        }

        // ================================================================================== the cabinets

        [Test]
        public void TheSixCircuitCabinetsAreMinimumPhaseLevelledUnder50msAndDifferent()
        {
            var spectra = new List<double[]>();
            for (int cab = 1; cab <= 6; cab++)
            {
                var ir = Ir(cab, Mic(0.3, 0.10, 0, 0));
                Assert.That(ir.Length, Is.LessThanOrEqualTo((int)(AmpCabs.MaxSeconds * Rate) + 1), AmpCabs.Names[cab]);
                Assert.That(ir.All(float.IsFinite), Is.True);
                Assert.That(Db(AmpCabs.PinkGain(ir, Rate)), Is.EqualTo(0).Within(0.05), $"{AmpCabs.Names[cab]}: levelled to 1 on a pink spectrum");
                // Minimum phase: nearly all of the energy is early.
                double total = 0, early = 0;
                for (int i = 0; i < ir.Length; i++) { total += ir[i] * (double)ir[i]; if (i < Rate / 100) early += ir[i] * (double)ir[i]; }
                Assert.That(early / total, Is.GreaterThan(0.97), $"{AmpCabs.Names[cab]}: the energy is in the first 10 ms");
                spectra.Add(Spectrum(ir));
            }
            for (int i = 0; i < 6; i++)
                for (int j = i + 1; j < 6; j++)
                {
                    double sum = 0; int cnt = 0;
                    for (double hz = 80; hz < 8000; hz *= 1.12)
                    {
                        double dd = Db(spectra[i][Bin(hz)]) - Db(spectra[j][Bin(hz)]);
                        sum += dd * dd; cnt++;
                    }
                    Assert.That(Math.Sqrt(sum / cnt), Is.GreaterThan(1.5), $"{AmpCabs.Names[i + 1]} and {AmpCabs.Names[j + 1]} differ");
                }
        }

        // ================================================================================== the engine switch

        static AmpEngine CircuitEngine(Action<ParamValues> setup, IAmpWaves waves, out ParamValues values)
        {
            var v = new ParamValues(Params.Table);
            v.Set(P.EngineKind, 1);
            setup?.Invoke(v);
            values = v;
            return Engine(v, waves);
        }

        [Test]
        public void TheEngineDefaultsToClassicAndTheStateIsVersion1WithTheNewParametersAppendedAtTheEnd()
        {
            var table = Params.Table;
            Assert.That(new ParamValues(table)[P.EngineKind], Is.EqualTo(0), "Classic: what a preset or song that names no Engine takes");
            Assert.That(table[P.EngineKind].Names, Is.EqualTo(new[] { "Classic", "Circuit" }));
            Assert.That(P.EngineKind, Is.EqualTo(24), "appended after Amount");
            Assert.That(table[P.Amount].Id, Is.EqualTo("Amount"));
            Assert.That(table.Length, Is.EqualTo(55));
            Assert.That(AmpMigrations.Chain.Current, Is.EqualTo(2));
            Assert.That(AmpMigrations.Version0.Length, Is.EqualTo(24));
            for (int i = 0; i < 24; i++) Assert.That(table[i].Id, Is.EqualTo(AmpMigrations.Version0[i]), "the first 24 are as they were");
            var v = new ParamValues(table);
            Assert.That(table[P.MicDist].Value(v[P.MicDist]), Is.EqualTo(10).Within(0.2), "10 cm");
            Assert.That(v[P.Wave2], Is.EqualTo(0), "no second wave");
            Assert.That(v[P.Mic2], Is.EqualTo(0), "one microphone");
            Assert.That(table[P.MicDist].Value(table[P.MicDist].Min), Is.EqualTo(1).Within(1e-6));
            Assert.That(table[P.MicDist].Value(table[P.MicDist].Max), Is.EqualTo(100).Within(1e-6));
            Assert.That(table[P.MicAngle].Value(table[P.MicAngle].Max), Is.EqualTo(90).Within(1e-6));
        }

        [Test]
        public void TheMicrophoneControlsRebuildTheCircuitCabinetAndAreIgnoredByClassicAndByAWave()
        {
            // Circuit, a built-in cabinet: every microphone control builds another cabinet.
            var e = CircuitEngine(s => Cabinet(s, 3), null, out var v);
            var first = e.CurrentCab;
            Assert.That(first.Key.Engine, Is.EqualTo(1));
            foreach (var (name, change) in new (string, Action<ParamValues>)[]
            {
                ("distance", s => s.Set(P.MicDist, 200)), ("angle", s => s.Set(P.MicAngle, 500)), ("type", s => s.Set(P.MicType, 2)), ("position", s => s.Set(P.MicPos, 800)),
                ("mic 2", s => s.Set(P.Mic2, 1)), ("mic 2 distance", s => s.Set(P.Mic2Dist, 900)), ("blend", s => s.Set(P.MicBlend, 200)), ("align", s => s.Set(P.Mic2Align, 1)),
            })
            {
                var before = e.CurrentCab;
                change(v);
                e.BuildNow();
                Assert.That(ReferenceEquals(before, e.CurrentCab), Is.False, name + " builds another cabinet");
                Run(e, new float[Block * 8]);   // let the crossfade finish
            }
            // Classic: the microphone's controls beyond the position do not touch the cabinet.
            var c = Engine(Values(s => Cabinet(s, 3)));
            var cab = c.CurrentCab;
            var cv = Values(s => Cabinet(s, 3));
            var c2 = Engine(cv);
            cv.Set(P.MicDist, 100); cv.Set(P.MicAngle, 700); cv.Set(P.Mic2, 1); cv.Set(P.MicType, 2); cv.Set(P.MicPos, 900);
            c2.BuildNow();
            Assert.That(c2.CurrentCab.Key.Equals(c.CurrentCab.Key), Is.True, "Classic ignores them: the same key");
            // Circuit with a wave as the cabinet: the wave is a recording, with its microphone already in it.
            var waves = new FakeWaves();
            waves.Put(1, "a", Burst(0.08, 0.03, 5), null);
            var w = CircuitEngine(s => { Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, 1); }, waves, out var wv);
            var wcab = w.CurrentCab;
            wv.Set(P.MicDist, 100); wv.Set(P.MicAngle, 700); wv.Set(P.Mic2, 1); wv.Set(P.MicPos, 900);
            w.BuildNow();
            Assert.That(ReferenceEquals(w.CurrentCab, wcab), Is.True, "no microphone for a wave");
        }

        [Test]
        public void ChangingTheEngineTheCabinetTheMicrophonesOrTheWavesWhilePlayingClicksNothingAndCrossfadesIn30ms()
        {
            var x = AmpSources.Chords(8.0, 0.25);
            var waves = new FakeWaves();
            waves.Put(1, "short ir", Burst(0.08, 0.04), null);
            waves.Put(2, "another ir", Burst(0.1, 0.05, 9), null);
            var e = CircuitEngine(s => { Voicing(s, 2); Cabinet(s, 1); }, waves, out var v);
            var steps = new Action<ParamValues>[]
            {
                s => EngineSwitch(s, 0), s => EngineSwitch(s, 1), s => s.Set(P.MicDist, 800), s => s.Set(P.MicAngle, 600), s => s.Set(P.MicType, 2),
                s => s.Set(P.Mic2, 1), s => s.Set(P.Mic2Align, 1), s => s.Set(P.MicBlend, 800), s => s.Set(P.Mic2Align, 0), s => Cabinet(s, 3),
                s => { Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, 1); }, s => s.Set(P.Wave2, 2), s => s.Set(P.WaveBlend, 300), s => EngineSwitch(s, 0), s => s.Set(P.Wave2, 0),
                s => Cabinet(s, 2), s => EngineSwitch(s, 1), s => Cabinet(s, 0), s => Cabinet(s, 5),
            };
            int per = Rate * 8 / steps.Length / Block;
            int swaps = 0;
            var y = Run(e, x, Block, b =>
            {
                if (b % per == per / 4 && b / per < steps.Length) { steps[b / per](v); swaps++; }
                if (b % per == per / 4 + 1) e.WaitForBuilder();
            });
            int steady = 0;
            foreach (int engine in new[] { 0, 1 })
                foreach (int cab in new[] { 0, 1, 3, 6, 2 })
                    foreach (bool two in new[] { false, true })
                    {
                        var f = Engine(Values(s => { s.Set(P.EngineKind, engine); Voicing(s, 2); Cabinet(s, cab); s.Set(P.Mic2, two ? 1 : 0); }));
                        steady = Math.Max(steady, ClickDetector.Find(Run(f, x)).Count);
                    }
            int clicks = ClickDetector.Find(y).Count;
            Measure.Report($"Neo Amp Circuit: {swaps} changes of engine, cabinet, microphones and waves under a chord strum: {clicks} clicks in the output (the worst setting held still has {steady})");
            Assert.That(swaps, Is.GreaterThanOrEqualTo(steps.Length - 1));
            Assert.That(clicks, Is.LessThanOrEqualTo(steady), "0 new clicks");
            Assert.That(AmpEngine.FadeSeconds, Is.EqualTo(0.03));
        }

        [Test]
        public void SwitchingTheEngineTheMicrophonesAndTheWavesAllocatesNothingOnTheAudioThread()
        {
            var waves = new FakeWaves();
            waves.Put(1, "short ir", Burst(0.08, 0.04), null);
            waves.Put(2, "another ir", Burst(0.1, 0.05, 9), null);
            var e = CircuitEngine(s => { Voicing(s, 0); Cabinet(s, 1); }, waves, out var v);
            var x = AmpSources.Chords(4.0, 0.25);
            var l = new float[Block];
            var r = new float[Block];
            var steps = new Action<ParamValues>[]
            {
                s => EngineSwitch(s, 0), s => EngineSwitch(s, 1), s => s.Set(P.MicDist, 800), s => s.Set(P.MicAngle, 600), s => { s.Set(P.Mic2, 1); s.Set(P.Mic2Align, 1); },
                s => s.Set(P.Mic2Align, 0), s => { Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, 1); s.Set(P.Wave2, 2); }, s => s.Set(P.WaveBlend, 700), s => EngineSwitch(s, 0),
                s => { Cabinet(s, 3); s.Set(P.MicType, 0); }, s => EngineSwitch(s, 1), s => Cabinet(s, 6),
            };
            var plan = new int[steps.Length][];
            var scratch = Values();
            for (int i = 0; i < P.Count; i++) scratch.Set(i, v[i]);
            for (int k = 0; k < steps.Length; k++)
            {
                steps[k](scratch);
                plan[k] = Enumerable.Range(0, P.Count).Select(i => scratch[i]).ToArray();
            }
            int swaps = 0;
            var (bytes, why) = AllocationCheck.Run(2000, b =>
            {
                if (b % 100 == 20) { var raw = plan[(b / 100) % plan.Length]; for (int i = 0; i < raw.Length; i++) v.Set(i, raw[i]); }
                if (b % 100 == 22) { e.WaitForBuilder(); swaps++; }
                int pos = (b % 700) * Block;
                Array.Copy(x, pos, l, 0, Block);
                Array.Copy(x, pos, r, 0, Block);
                e.Process(l, r, Block);
            });
            Measure.Report($"Neo Amp Circuit: {swaps} switches over the measured blocks, {bytes} bytes allocated on the audio thread");
            Assert.That(swaps, Is.GreaterThanOrEqualTo(18));
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        [Test]
        public void NothingIsAllocatedPerBlockOver2000BlocksOnCircuitWithEveryMicrophoneKnobMoving()
        {
            var e = CircuitEngine(s => { Voicing(s, 5); Cabinet(s, 3); Set(s, P.Gain, 30); s.Set(P.Mic2, 1); }, null, out var v);
            var x = AmpSources.Chords(4.0, 0.25);
            var l = new float[Block];
            var r = new float[Block];
            var (bytes, why) = AllocationCheck.Run(2000, b =>
            {
                int pos = (b % 700) * Block;
                Array.Copy(x, pos, l, 0, Block);
                Array.Copy(x, pos, r, 0, Block);
                v.Set(P.MicDist, 300 + (b * 7) % 400);
                v.Set(P.MicAngle, (b * 5) % 600);
                v.Set(P.MicPos, (b * 9) % 1000);
                v.Set(P.Mic2Dist, 400 + (b * 3) % 400);
                v.Set(P.MicBlend, (b * 11) % 1000);
                v.Set(P.Mix, 700 + (b * 7) % 300);
                v.Set(P.Gain, 400 + (b * 11) % 400);
                e.Process(l, r, Block);
            });
            Measure.Report($"Neo Amp Circuit: {bytes} bytes allocated per block over 2000 blocks with the microphone knobs moving every block");
            Assert.That(bytes, Is.EqualTo(0), why);
            Assert.That(e.CurrentCab, Is.Not.Null);
        }

        [Test]
        public void ThirtySecondsOfTailOnCircuitWithTwoMicrophonesHoldNoDenormalsAndEndInSilence()
        {
            foreach (bool align in new[] { false, true })
            {
                var e = CircuitEngine(s => { Voicing(s, 5); Cabinet(s, 3); Set(s, P.Gain, 40); Pct(s, P.Master, 100); s.Set(P.Mic2, 1); s.Set(P.Mic2Align, align ? 1 : 0); s.Set(P.MicDist, 200); s.Set(P.Mic2Dist, 900); }, null, out _);
                int frames = 30 * Rate + Rate / 2;
                var x = new float[frames];
                var burst = AmpSources.Chords(1.0, 0.5);
                Array.Copy(burst, x, burst.Length);
                var y = Run(e, x);
                long subnormal = 0, nonFinite = 0;
                for (int i = 0; i < frames; i++)
                {
                    if (float.IsSubnormal(y[i])) subnormal++;
                    if (!float.IsFinite(y[i])) nonFinite++;
                }
                Measure.Report($"Neo Amp Circuit 30 s tail, two microphones {(align ? "aligned" : "unaligned")}: {subnormal} denormals, {nonFinite} non-finite samples");
                Assert.That(subnormal, Is.EqualTo(0));
                Assert.That(nonFinite, Is.EqualTo(0));
                for (int i = 3 * Rate; i < frames; i++) Assert.That(Math.Abs(y[i]), Is.LessThan(1e-7f), $"sample {i}");
                Assert.That(Rms(y, 0, Rate), Is.GreaterThan(0.01), "it played");
            }
        }

        [Test]
        public void TheCircuitEngineWithTwoMicrophonesCostsAtMostAFifthOfACoreAt48kHzAnd4x()
        {
            var x = AmpSources.Chords(3.0, 0.25);
            const int Warm = Rate;
            Throughput.Result Speed(string name, int engine)
            {
                return Throughput.Measure(name, 2, Rate, Block, () =>
                {
                    var v = Values(s => { s.Set(P.EngineKind, engine); Voicing(s, 4); Cabinet(s, 3); Set(s, P.Gain, 30); s.Set(P.Quality, 1); s.Set(P.Mic2, 1); });
                    var e = Engine(v);
                    var l = new float[Block];
                    var r = new float[Block];
                    void Step(int pos, int n)
                    {
                        Array.Copy(x, pos % (x.Length - Block), l, 0, n);
                        Array.Copy(x, pos % (x.Length - Block), r, 0, n);
                        e.Process(l, r, n);
                    }
                    for (int pos = 0; pos < Warm; pos += Block) Step(pos, Block);
                    return Throughput.InBlocks(Block, (pos, n) => Step(Warm + pos, n));
                });
            }
            var classic = Speed("Neo Amp (Lead, 4x, Classic engine, closed 4x12 with two microphones, blocks of 256)", 0);
            var circuit = Speed("Neo Amp (Lead, 4x, Circuit engine, closed 4x12 with two microphones, blocks of 256)", 1);
            Measure.Report(classic.ToString());
            Measure.Report(circuit.ToString());
            // AMP2p (#231): the solvers were made cheaper (the stages and the power stage run side by side, a stage's work is cheaper); the gate is 15 % of one core on x64 and 20 % on arm64
            double floor = Throughput.Floor(x64: 100.0 / 15, arm64: 5.0);
            Measure.Report($"Neo Amp Circuit engine, Lead at 4x with two microphones: {100.0 / circuit.Speed:F2} % of one core at 48 kHz (gate {100.0 / floor:F0} %), Classic engine {100.0 / classic.Speed:F2} %, {circuit.Speed / classic.Speed:F2} of Classic's speed");
            Assert.That(circuit.Speed, Is.GreaterThan(floor), $"at most {100.0 / floor:F0} % of one core");
        }

        // ================================================================================== the two waves

        static FakeWaves TwoWaves()
        {
            var w = new FakeWaves();
            w.Put(1, "first speaker", Burst(0.10, 0.04, 5), null);
            w.Put(2, "second speaker", Burst(0.12, 0.05, 9), Burst(0.12, 0.05, 11));
            return w;
        }

        static float[] Material() => AmpSources.Chords(2.0, 0.25);

        [Test]
        public void BlendZeroAndOneHundredPercentAreEachWaveAloneInBothEnginesAndTheMiddleIsBothLevelled()
        {
            var x = Material();
            foreach (int engine in new[] { 0, 1 })
            {
                float[] Render(Action<ParamValues> setup) => Run(Engine(Values(s => { s.Set(P.EngineKind, engine); Voicing(s, 2); Cabinet(s, AmpCabs.WaveCab); setup(s); }), TwoWaves()), x);
                var one = Render(s => WaveSlot(s, 1));
                var two = Render(s => WaveSlot(s, 2));
                var b0 = Render(s => { WaveSlot(s, 1); s.Set(P.Wave2, 2); s.Set(P.WaveBlend, 0); });
                var b100 = Render(s => { WaveSlot(s, 1); s.Set(P.Wave2, 2); s.Set(P.WaveBlend, 1000); });
                var mid = Render(s => { WaveSlot(s, 1); s.Set(P.Wave2, 2); s.Set(P.WaveBlend, 500); });
                Assert.That(b0, Is.EqualTo(one), $"engine {engine}: blend 0 % is the first wave alone, bit for bit");
                Assert.That(b100, Is.EqualTo(two), $"engine {engine}: blend 100 % is the second wave alone, bit for bit");
                Assert.That(mid, Is.Not.EqualTo(one));
                Assert.That(mid, Is.Not.EqualTo(two));
                var e = Engine(Values(s => { s.Set(P.EngineKind, engine); Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, 1); s.Set(P.Wave2, 2); s.Set(P.WaveBlend, 500); }), TwoWaves());
                Assert.That(e.CurrentCab.Name, Is.EqualTo("first speaker + second speaker"));
                Assert.That(Db(AmpCabs.PinkGain(e.CurrentCab.Ir, Rate)), Is.EqualTo(0).Within(0.05), "the blend is levelled like each wave");
                Assert.That(e.CurrentCab.FellBack, Is.False);
                Assert.That(e.MissingWaves, Is.EqualTo(0));
            }
        }

        [Test]
        public void BothWavesRoundTripInTheSongAndFollowTheSong()
        {
            var x = Material();
            var v = Values(s => { s.Set(P.EngineKind, 1); Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, 1); s.Set(P.Wave2, 2); s.Set(P.WaveBlend, 350); });
            var a = Run(Engine(v, TwoWaves()), x);
            var saved = Enumerable.Range(0, P.Count).Select(i => v[i]).ToArray();
            Assert.That(saved[P.Wave2], Is.EqualTo(2), "the slot is stored as it is, 0 = none");
            Assert.That(saved[P.WaveBlend], Is.EqualTo(350));
            // Reopened: a new machine, the song's waves read in again (the same samples, other objects), the saved values.
            var songB = new FakeWaves();
            songB.Put(1, "first speaker", Burst(0.10, 0.04, 5), null);
            songB.Put(2, "second speaker", Burst(0.12, 0.05, 9), Burst(0.12, 0.05, 11));
            var w = Values(s => { for (int i = 0; i < P.Count; i++) s.Set(i, saved[i]); });
            var b = Run(Engine(w, songB), x);
            Assert.That(b, Is.EqualTo(a), "the same cabinet, bit for bit");
            Assert.That(songB.Wanted, Is.EqualTo(1));
            Assert.That(songB.WantedSecond, Is.EqualTo(2));
            // The reference follows the song: another wave in slot 2 gives another cabinet.
            var songC = TwoWaves();
            songC.Put(2, "other", Burst(0.12, 0.05, 77), null);
            var c = Run(Engine(Values(s => { for (int i = 0; i < P.Count; i++) s.Set(i, saved[i]); }), songC), x);
            Assert.That(c, Is.Not.EqualTo(a));
        }

        [Test]
        public void AMissingWaveFallsBackToTheClosed4x12ForThatWaveAndTheEditorSaysWhich()
        {
            foreach (int engine in new[] { 0, 1 })
            {
                var songs = new FakeWaves();
                songs.Put(1, "first speaker", Burst(0.10, 0.04, 5), null);
                void Setup(ParamValues s, int w1, int w2) { s.Set(P.EngineKind, engine); Cabinet(s, AmpCabs.WaveCab); WaveSlot(s, w1); s.Set(P.Wave2, w2); }
                // The second is missing: the first plays with the closed 4x12 in its place.
                var e = Engine(Values(s => Setup(s, 1, 9)), songs);
                Assert.That(e.CurrentCab.Name, Is.EqualTo("first speaker + Closed 4x12"));
                Assert.That(e.CurrentCab.FellBack, Is.True);
                Assert.That(e.Status, Is.EqualTo(AmpCabStatus.WaveMissing));
                Assert.That(e.MissingWaves, Is.EqualTo(2));
                Assert.That(AmpCabs.WaveNote(e.Status, e.MissingWaves, 1, 9), Does.Contain("Wave 2"));
                Assert.That(AmpCabs.WaveNote(e.Status, e.MissingWaves, 1, 9), Does.Not.Contain("Wave 1"));
                // The first is missing, the second is there.
                var f = Engine(Values(s => Setup(s, 5, 1)), songs);
                Assert.That(f.CurrentCab.Name, Is.EqualTo("Closed 4x12 + first speaker"));
                Assert.That(f.MissingWaves, Is.EqualTo(1));
                Assert.That(AmpCabs.WaveNote(f.Status, f.MissingWaves, 5, 1), Does.Contain("Wave 5"));
                // Both are missing.
                var g = Engine(Values(s => Setup(s, 5, 9)), songs);
                Assert.That(g.MissingWaves, Is.EqualTo(3));
                // As today: one wave, missing: the closed 4x12 itself.
                var h = Engine(Values(s => Setup(s, 5, 0)), songs);
                Assert.That(h.CurrentCab.Name, Is.EqualTo("Closed 4x12"));
                Assert.That(h.MissingWaves, Is.EqualTo(1));
                var plain = Engine(Values(s => { s.Set(P.EngineKind, engine); Cabinet(s, 3); }));
                var x = Material();
                Assert.That(Run(h, x), Is.EqualTo(Run(plain, x)), "the same bits as the closed 4x12");
                // A wave being read keeps what plays.
                songs.Loading.Add(7);
                var i = Engine(Values(s => Setup(s, 1, 7)), songs);
                i.Process(new float[Block], new float[Block], Block);
                Assert.That(i.Status, Is.EqualTo(AmpCabStatus.WaveLoading));
                Assert.That(i.Pending, Is.True);
                // The wave appears: the cabinet is the blend, the note clears.
                songs.Loading.Remove(7);
                songs.Put(7, "late wave", Burst(0.1, 0.04, 3), null);
                i.Process(new float[Block], new float[Block], Block);
                i.WaitForBuilder();
                i.Process(new float[Block], new float[Block], Block);
                Assert.That(i.CurrentCab.Name, Is.EqualTo("first speaker + late wave"));
                Assert.That(i.Status, Is.EqualTo(AmpCabStatus.Ready));
                Assert.That(i.MissingWaves, Is.EqualTo(0));
                Assert.That(AmpCabs.WaveNote(i.Status, i.MissingWaves, 1, 7) ?? "", Does.Not.Contain("not in the song"));
            }
        }
    }
}
