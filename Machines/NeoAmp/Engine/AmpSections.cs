#nullable disable
// Neo Amp (docs/specs/neo-amp.md §20): one engine with a switch per section (AMP2d). The amp is three sections that can be mixed in any way:
//
//   Preamp      Shaped (the designed stages of the Classic amp: a coupling filter, a curve, two low-passes each) | Tube (the circuit's triode stages)
//   Power amp   Simple (the designed power stage: a curve, a sag follower, the Presence and Resonance shelves) | Push-pull (phase inverter, output
//               tubes, transformer, negative feedback through the speaker's own load)
//   Cabinet     Designed (the six designed curves and the mic shelf) | Physical (a speaker and one or two microphones, made from their physics)
//
// Shaped + Simple + Designed is the Classic amp, bit for bit; Tube + Push-pull + Physical is the Circuit engine of AMP2c, bit for bit (CircuitCore). A
// mixed amp is a CircuitCore that runs the Shaped preamp and/or the Simple power stage from this file (ShapedPre and SimplePower are the Classic
// AmpCore's stage and power code, kept in step with it), joined at the one place the two have in common: the tone stack's output.
//
// What crosses a joint is a level, so each joint has a gain (JointVolts): a Shaped preamp's output, in the Classic amp's units, times JointVolts is
// the signal the Push-pull amp's phase inverter takes, in volts; a Tube preamp's output in volts divided by JointVolts is what the Simple power stage
// takes. JointVolts is a number per voicing, the ratio of the two preamps' levels at a guitar signal (the lab test NeoAmpMixLab prints them).
//
// The Tube preamp's parameters (Stages, Triode, Bias, Supply, Cathode bypass, Coupling, Stage high cut, Bright): the voicing's own values are the
// parameters' own raw values (TubeOwn); a parameter at its own raw value gives the voicing's exact component values, any other value is applied as the
// circuit's physics says (solved bias, a scaled supply, a scaled coupling capacitor and grid stopper). Allocation-free after construction; portable maths only.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    /// <summary>The raw values of the Tube preamp's parameters.</summary>
    internal readonly struct TubeSetting : IEquatable<TubeSetting>
    {
        /// <summary>Stages 0 … 3 (1 … 4 stages), Triode 0 … 2, Cathode bypass 0 … 2, Bright 0 or 1.</summary>
        public readonly int Stages, Triode, Bypass, Bright;
        /// <summary>The raw values (0 … 1000) of Bias, Supply, Coupling and Stage high cut.</summary>
        public readonly int Bias, Supply, Coupling, Cut;

        public TubeSetting(int stages, int triode, int bypass, int bright, int bias, int supply, int coupling, int cut)
        {
            Stages = stages; Triode = triode; Bypass = bypass; Bright = bright; Bias = bias; Supply = supply; Coupling = coupling; Cut = cut;
        }

        public bool Equals(TubeSetting o) => Stages == o.Stages && Triode == o.Triode && Bypass == o.Bypass && Bright == o.Bright && Bias == o.Bias && Supply == o.Supply
            && Coupling == o.Coupling && Cut == o.Cut;

        /// <summary>The discrete values only (what a change crossfades).</summary>
        public bool SameCircuit(TubeSetting o) => Stages == o.Stages && Triode == o.Triode && Bypass == o.Bypass && Bright == o.Bright;

        public static TubeSetting FromValues(ParamValues v) =>
            new TubeSetting(v[P.TubeStages], v[P.Triode], v[P.CathodeBypass], v[P.TubeBright], v[P.TubeBias], v[P.TubeSupply], v[P.Coupling], v[P.StageCut]);
    }

    /// <summary>A voicing's own Bias (volts, the magnitude), Supply (volts), Coupling (Hz) and Stage high cut (kHz) as its circuit has them.</summary>
    internal readonly struct TubeExact
    {
        public readonly double Bias, Supply, Coupling, Cut;
        public TubeExact(double bias, double supply, double coupling, double cut) { Bias = bias; Supply = supply; Coupling = coupling; Cut = cut; }
    }

    /// <summary>What an amp core is configured with besides its voicing: which sections it runs, the Tube preamp's parameters, the speaker it drives.</summary>
    internal readonly struct CoreSetup
    {
        public readonly bool ShapedPre, SimplePower;
        public readonly TubeSetting Tube;
        /// <summary>The electrical load the Push-pull stage starts with: the speaker's resonance (Hz), box Q and voice-coil inductance (H); 0 = the cabinet's own, from the speaker index.</summary>
        public readonly double Fc, Q, Le;

        public CoreSetup(bool shapedPre, bool simplePower, TubeSetting tube, double fc = 0, double q = 0, double le = 0)
        {
            ShapedPre = shapedPre; SimplePower = simplePower; Tube = tube; Fc = fc; Q = q; Le = le;
        }

        /// <summary>Tube + Push-pull with the voicing's own values: the Circuit engine of AMP2c.</summary>
        public static CoreSetup Pure(int voicing) => new CoreSetup(false, false, TubeOwn.Setting(voicing));
    }

    /// <summary>The Tube preamp's parameters as numbers, and each voicing's own values.</summary>
    internal static class TubeMap
    {
        /// <summary>Bias in volts (the first stage's grid bias), from a raw value that may lie between two steps.</summary>
        public static double BiasV(double raw) => -3.0 + 2.4 * raw / 1000.0;
        public static double SupplyV(double raw) => 150.0 + 250.0 * raw / 1000.0;
        public static double CouplingHz(double raw) => 5.0 * PortableMath.Pow(140.0, raw / 1000.0);
        /// <summary>The stage high cut in kHz: the -3 dB corner of the first stage at the core's rate of 4 x 48 kHz (what is shown is what the stage does), 3 to 40 kHz.</summary>
        public static double CutKHz(double raw) => 3.0 * PortableMath.Pow(40.0 / 3.0, raw / 1000.0);

        /// <summary>The rate the shown corners refer to (kHz): 4 x 48 kHz.</summary>
        public const double CoreKHz = 192.0;

        /// <summary>The analog corner (kHz) whose trapezoid-rule digital corner at the core rate <paramref name="coreKHz"/> is <paramref name="digitalKHz"/> (the bilinear warp).</summary>
        public static double AnalogOfDigital(double digitalKHz, double coreKHz) => coreKHz / Math.PI * PortableMath.Tan(Math.PI * digitalKHz / coreKHz);

        /// <summary>The digital corner (kHz) a first-order analog corner <paramref name="analogKHz"/> has at the core rate (the inverse).</summary>
        public static double DigitalOfAnalog(double analogKHz, double coreKHz) => coreKHz / Math.PI * PortableMath.Atan(Math.PI * analogKHz / coreKHz);

        public static int RawBias(double v) => Math.Clamp((int)Math.Round((v + 3.0) / 2.4 * 1000.0), 0, 1000);
        public static int RawSupply(double v) => Math.Clamp((int)Math.Round((v - 150.0) / 250.0 * 1000.0), 0, 1000);
        public static int RawCoupling(double hz) => Math.Clamp((int)Math.Round(1000.0 * PortableMath.Log(hz / 5.0) / PortableMath.Log(140.0)), 0, 1000);
        public static int RawCut(double khz) => Math.Clamp((int)Math.Round(1000.0 * PortableMath.Log(khz / 3.0) / PortableMath.Log(40.0 / 3.0)), 0, 1000);

        /// <summary>
        /// The coupling capacitor <paramref name="hz"/> asks for: the first coupling network is the capacitor in series with the source resistance <paramref name="rs"/> (the plate's
        /// and the grid stopper) and the grid leak <paramref name="rg"/> across the grid's capacitance <paramref name="cin"/>; its -3 dB corner is solved exactly.
        /// </summary>
        public static double CouplingCap(double hz, double rs, double rg, double cin)
        {
            double w = 2 * Math.PI * hz, y = w * rg * cin;
            double a = rs + rg / (1 + y * y), b = -rg * y / (1 + y * y);
            double x = b + Math.Sqrt(a * a + 2 * b * b);
            return 1.0 / (w * x);
        }

        /// <summary>The corner (Hz) of the coupling network for the capacitor <paramref name="c"/> (the inverse of <see cref="CouplingCap"/>), by bisection.</summary>
        public static double CouplingCorner(double c, double rs, double rg, double cin)
        {
            double lo = 0.01, hi = 100000;
            for (int i = 0; i < 80; i++)
            {
                double mid = Math.Sqrt(lo * hi);
                if (CouplingCap(mid, rs, rg, cin) > c) lo = mid; else hi = mid;
            }
            return Math.Sqrt(lo * hi);
        }

        /// <summary>The three triode profiles: generic constants from the published model's fits (our own values: the plate current at 250 V and -2 V of each fit is kept, with the one exponent the tables hold).</summary>
        public static Triode Profile(int triode, double kpKnee)
        {
            // kpKnee is the voicing's own knee constant for the first profile (600 is the published value; a lower one is softer): the others scale with it.
            double soft = kpKnee / 600.0;
            switch (triode)
            {
                case 1: return new Triode(60, 300 * soft, 300, 478.8, 1.4);
                case 2: return new Triode(21.5, 84 * soft, 300, 1481.7, 1.4);
                default: return new Triode(100, kpKnee, 300, 1060, 1.4);
            }
        }

        /// <summary>The Bypass class that matches a voicing's capacitors: Full (0 = Off, 1 = Partial, 2 = Full).</summary>
        public static int OwnBypass(CircuitVoicing cv) => cv.Ck[0] <= 0 ? 0 : cv.Ck[0] >= 10e-6 ? 2 : 1;
    }

    /// <summary>Each voicing's own values of the Tube preamp's parameters (the editor sets them when a voicing is picked; a parameter at them gives the voicing's exact circuit).</summary>
    internal static class TubeOwn
    {
        static readonly TubeExact[] exact = new TubeExact[CircuitVoicing.All.Length];
        static readonly TubeSetting[] own = Make();

        static TubeSetting[] Make()
        {
            var r = new TubeSetting[CircuitVoicing.All.Length];
            for (int i = 0; i < r.Length; i++)
            {
                var cv = CircuitVoicing.All[i];
                var a = CircuitCore.StageOperatingPoint(cv, 0, TubeMap.Profile(0, cv.Kp), cv.Vmain * cv.SupFrac[0], cv.Rk[0], cv.Ck[0]);
                double bias = -a.Vk;
                double supply = cv.Vmain * cv.SupFrac[0];
                double ro0 = a.Ro;
                double coupling;
                if (cv.Stages > 1)
                {
                    var a1 = CircuitCore.StageOperatingPoint(cv, 1, TubeMap.Profile(0, cv.Kp), cv.Vmain * cv.SupFrac[1], cv.Rk[1], cv.Ck[1]);
                    coupling = TubeMap.CouplingCorner(cv.Cc[1], ro0 + cv.Rstop[1], cv.Rg[1], a1.Cin);
                }
                else coupling = 1.0 / (2 * Math.PI * (cv.Rg[0] + 60000.0) * 22e-9);
                double rs = cv.Rstop[0] * cv.Rg[0] / (cv.Rstop[0] + cv.Rg[0]);
                double cut = 1.0 / (2 * Math.PI * rs * a.Cin) / 1000.0;
                r[i] = new TubeSetting(cv.Stages - 1, 0, TubeMap.OwnBypass(cv), cv.BrightCap > 0 ? 1 : 0, TubeMap.RawBias(bias), TubeMap.RawSupply(supply), TubeMap.RawCoupling(coupling), TubeMap.RawCut(TubeMap.DigitalOfAnalog(cut, TubeMap.CoreKHz)));
                exact[i] = new TubeExact(-bias, supply, coupling, cut);
            }
            return r;
        }

        /// <summary>The Tube preamp's own setting of a voicing.</summary>
        public static TubeSetting Setting(int voicing) => own[Math.Clamp(voicing, 0, own.Length - 1)];

        /// <summary>The voicing's own values before the raw values round and clamp them (a voicing's own stage cut is an analog corner, the knob shows its digital one at the core rate): a setting that is not the own one scales from these.</summary>
        public static TubeExact Exact(int voicing) => exact[Math.Clamp(voicing, 0, exact.Length - 1)];

        /// <summary>The values as a parameter-index to raw-value list (the editor and the state migration set them together).</summary>
        public static void Apply(int voicing, Action<int, int> set)
        {
            var t = Setting(voicing);
            set(P.TubeStages, t.Stages); set(P.Triode, t.Triode); set(P.CathodeBypass, t.Bypass); set(P.TubeBright, t.Bright);
            set(P.TubeBias, t.Bias); set(P.TubeSupply, t.Supply); set(P.Coupling, t.Coupling); set(P.StageCut, t.Cut);
        }
    }

    /// <summary>The speaker's parameters as the cabinet's own values (the editor and the state migration set them when a cabinet is picked).</summary>
    internal static class SpeakerOwn
    {
        public static AmpCircuit.SpeakerSetting Setting(int cab) => AmpCircuit.Own(cab >= AmpCabs.FirstBuiltIn && cab <= AmpCabs.LastBuiltIn ? cab : AmpCabs.Fallback);

        public static void Apply(int cab, Action<int, int> set)
        {
            var s = Setting(cab);
            set(P.SpkSize, s.Size); set(P.SpkCount, s.Count); set(P.SpkBack, s.Back); set(P.BoxFreq, s.BoxFreq); set(P.BoxQ, s.BoxQ); set(P.BrkAmount, s.Breakup); set(P.BrkTone, s.Tone);
        }

        public static AmpCircuit.SpeakerSetting FromValues(ParamValues v) =>
            new AmpCircuit.SpeakerSetting(v[P.SpkSize], v[P.SpkCount], v[P.SpkBack], v[P.BoxFreq], v[P.BoxQ], v[P.BrkAmount], v[P.BrkTone]);
    }

    /// <summary>
    /// The Shaped preamp inside a Circuit core: AmpCore's four gain stages, bright filter and tone stack (its code, kept in step with it), at the
    /// oversampled rate. Process returns the signal after the tone stack's level makeup.
    /// </summary>
    internal sealed class ShapedPre
    {
        struct Stage
        {
            public double PrevU, PrevF;
            public bool Primed;
            public double Hp, Lp1, Lp2, Lp3;
            public double HpA, LpA;
            public double Gain, K, Bias, FBias, InvK;
        }

        readonly Stage[] st = new Stage[4];
        readonly double[] num = new double[5], den = new double[5];
        ToneFilter tone;
        Voicing v;
        double osRate;
        double brLp, brA;
        double toneComp = 1;
        bool toneDirty = true;
        double lastBass = double.NaN, lastMid = double.NaN, lastTreble = double.NaN;
        static readonly double[] MakeupFreqs = { 120, 240, 480, 960, 1920, 3840 };

        static double Curve(double u, double k, double invK)
        {
            if (u >= 0) return u / Math.Sqrt(1.0 + u * u);
            double w = u * invK;
            return u / Math.Sqrt(1.0 + w * w);
        }

        static double F(double u, double k, double invK)
        {
            if (u >= 0) return Math.Sqrt(1.0 + u * u) - 1.0;
            double w = u * invK;
            return k * k * (Math.Sqrt(1.0 + w * w) - 1.0);
        }

        public void Configure(Voicing voicing, double sampleRate, int factor)
        {
            v = voicing;
            osRate = sampleRate * factor;
            for (int k = 0; k < 4; k++)
            {
                var s = default(Stage);
                if (k < v.Stages)
                {
                    s.Gain = DspMath.DbToGain(v.StageDb[k]);
                    s.K = v.Asym[k];
                    s.InvK = 1.0 / s.K;
                    s.Bias = v.Bias[k];
                    s.FBias = Curve(s.Bias, s.K, s.InvK);
                    s.HpA = 1.0 - PortableMath.Exp(-2 * Math.PI * Math.Max(1.0, v.HpHz[k]) / osRate);
                    s.LpA = 1.0 - PortableMath.Exp(-2 * Math.PI * Math.Min(v.LpHz[k], osRate * 0.45) / osRate);
                }
                st[k] = s;
            }
            brA = 1.0 - PortableMath.Exp(-2 * Math.PI * v.BrightHz / osRate);
            brLp = 0;
            tone.Reset();
            lastBass = lastMid = lastTreble = double.NaN;
            toneDirty = true;
        }

        /// <summary>The tone stack for the knobs of this chunk (0 … 1).</summary>
        public void UpdateTone(double bass, double mid, double treble)
        {
            if (!toneDirty && Math.Abs(bass - lastBass) < 1e-5 && Math.Abs(mid - lastMid) < 1e-5 && Math.Abs(treble - lastTreble) < 1e-5) return;
            lastBass = bass; lastMid = mid; lastTreble = treble;
            toneDirty = false;
            ToneFilter.Polynomials(bass, mid, treble, v.CapScale, num, den);
            tone.Set(osRate, num, den);
            double acc = 0;
            for (int i = 0; i < MakeupFreqs.Length; i++)
            {
                double mag = tone.Magnitude(MakeupFreqs[i], osRate);
                acc += mag * mag;
            }
            double rms = Math.Sqrt(acc / MakeupFreqs.Length);
            toneComp = Math.Min(100.0, 1.0 / Math.Max(rms, 1e-9));
        }

        /// <summary>One oversampled sample: the stages (the Gain knob's linear gain <paramref name="gainJ"/> in front of the voicing's gain stage), and the tone stack.</summary>
        public double Process(double x, double gainJ, double brightK)
        {
            int stages = v.Stages, gs = v.GainStage;
            for (int k = 0; k < stages; k++)
            {
                ref Stage q = ref st[k];
                q.Hp += q.HpA * (x - q.Hp);
                x -= q.Hp;
                double g = q.Gain;
                if (k == gs) g *= gainJ;
                double u = x * g + q.Bias;
                double Fu = F(u, q.K, q.InvK);
                double y;
                if (!q.Primed) { y = Curve(u, q.K, q.InvK); q.Primed = true; }
                else
                {
                    double d = u - q.PrevU;
                    if (d > 1e-7 || d < -1e-7) y = (Fu - q.PrevF) / d;
                    else y = Curve(0.5 * (u + q.PrevU), q.K, q.InvK);
                }
                q.PrevU = u; q.PrevF = Fu;
                y = q.FBias - y;
                q.Lp1 += q.LpA * (y - q.Lp1);
                q.Lp2 += q.LpA * (q.Lp1 - q.Lp2);
                q.Lp3 += q.LpA * (q.Lp2 - q.Lp3);
                x = q.Lp3;
                if (k == gs - 1 && brightK > 0)
                {
                    brLp += brA * (x - brLp);
                    x += (x - brLp) * brightK;
                }
            }
            return tone.Process(x) * toneComp;
        }

        public void Flush()
        {
            for (int k = 0; k < 4; k++)
            {
                ref Stage q = ref st[k];
                q.Hp = DspMath.Flush(q.Hp); q.Lp1 = DspMath.Flush(q.Lp1); q.Lp2 = DspMath.Flush(q.Lp2); q.Lp3 = DspMath.Flush(q.Lp3);
            }
            brLp = DspMath.Flush(brLp);
            tone.Flush();
        }
    }

    /// <summary>
    /// The Simple power stage inside a Circuit core: AmpCore's power stage (its code, kept in step with it): the input low-passes, a curve with a sag
    /// follower and the Presence and Resonance shelves, then a DC blocker. It takes the preamp's signal in the Classic amp's units.
    /// </summary>
    internal sealed class SimplePower
    {
        Voicing v;
        double osRate;
        double pl1, pl2, plA;
        double pPrevU, pPrevF;
        bool pPrimed;
        double pK = 1, pInvK = 1;
        double sagEnv, sagAtt, sagRel;
        Biquad pres, res;
        DcBlocker dc;
        double presApplied = double.NaN, resApplied = double.NaN;

        static double Curve(double u, double k, double invK)
        {
            if (u >= 0) return u / Math.Sqrt(1.0 + u * u);
            double w = u * invK;
            return u / Math.Sqrt(1.0 + w * w);
        }

        static double F(double u, double k, double invK)
        {
            if (u >= 0) return Math.Sqrt(1.0 + u * u) - 1.0;
            double w = u * invK;
            return k * k * (Math.Sqrt(1.0 + w * w) - 1.0);
        }

        public void Configure(Voicing voicing, double sampleRate, int factor)
        {
            v = voicing;
            osRate = sampleRate * factor;
            pK = v.PowerAsym;
            pInvK = 1.0 / pK;
            sagAtt = 1.0 - PortableMath.Exp(-1.0 / (0.04 * osRate));
            sagRel = 1.0 - PortableMath.Exp(-1.0 / (0.25 * osRate));
            plA = 1.0 - PortableMath.Exp(-2 * Math.PI * Math.Min(v.PowerLpHz, osRate * 0.45) / osRate);
            pl1 = pl2 = 0;
            sagEnv = 0;
            pPrevU = pPrevF = 0; pPrimed = false;
            dc.Set(osRate, 8);
            dc.Reset();
            pres.Reset(); res.Reset();
            presApplied = resApplied = double.NaN;
        }

        public void UpdateShelves(double presence, double resonance)
        {
            if (Math.Abs(presence - presApplied) > 1e-4 || double.IsNaN(presApplied))
            {
                presApplied = presence;
                pres.Set(BiquadType.HighShelf, v.PresHz, osRate, 0.7, v.PresDb * presence);
            }
            if (Math.Abs(resonance - resApplied) > 1e-4 || double.IsNaN(resApplied))
            {
                resApplied = resonance;
                res.Set(BiquadType.LowShelf, v.ResHz, osRate, 0.7, v.ResDb * resonance);
            }
        }

        /// <summary>One oversampled sample: <paramref name="t"/> is the preamp's signal in the Classic amp's units, <paramref name="power"/> the drive, <paramref name="pcomp"/> its level makeup, <paramref name="sagAmt"/> Sag times the voicing's depth.</summary>
        public float Process(double t, double power, double pcomp, double sagAmt)
        {
            pl1 += plA * (t - pl1);
            pl2 += plA * (pl1 - pl2);
            t = pl2;
            double supply = 1.0 - sagAmt * (sagEnv / (sagEnv + 0.6));
            double up = t * power / supply;
            double Fp = F(up, pK, pInvK);
            double yp;
            if (!pPrimed) { yp = Curve(up, pK, pInvK); pPrimed = true; }
            else
            {
                double d = up - pPrevU;
                if (d > 1e-7 || d < -1e-7) yp = (Fp - pPrevF) / d;
                else yp = Curve(0.5 * (up + pPrevU), pK, pInvK);
            }
            pPrevU = up; pPrevF = Fp;
            yp *= supply * pcomp;
            double ay = yp < 0 ? -yp : yp;
            sagEnv += (ay - sagEnv) * (ay > sagEnv ? sagAtt : sagRel);
            float o = pres.Process((float)yp);
            o = res.Process(o);
            return dc.Process(o);
        }

        public void Flush()
        {
            sagEnv = DspMath.Flush(sagEnv);
            pl1 = DspMath.Flush(pl1); pl2 = DspMath.Flush(pl2);
            pres.Flush(); res.Flush();
        }
    }

    /// <summary>The level of each mix of the sections, so that swapping one section moves the loudness by at most 1 LU (a pure Classic or Circuit amp is 0 dB, untouched).</summary>
    internal static class MixLevels
    {
        /// <summary>Index: preamp (0 or 1) + 2 × power amp + 4 × cabinet model.</summary>
        public static int Index(int preamp, int power, int cabModel) => preamp + 2 * power + 4 * cabModel;

        /// <summary>The extra level in dB of mix <paramref name="index"/> of voicing <paramref name="voicing"/>.</summary>
        public static double Db(int voicing, int index) => Table[Math.Clamp(voicing, 0, 7) * 8 + index];

        /// <summary>The joint gains: the Shaped preamp's output times this is the signal a Push-pull phase inverter takes (volts); per voicing.</summary>
        public static readonly double[] JointVolts = { 19.7778, 7.4053, 42.6919, 194.6344, 159.8713, 1999.2974, 39.4053, 48.9615 };

        /// <summary>The same the other way: the Tube preamp's volts divided by this are the Simple power stage's input (the Classic amp's units); per voicing.</summary>
        public static readonly double[] SimpleVolts = { 19.6946, 6.9076, 41.5962, 62.0003, 85.1791, 82.7019, 49.4108, 71.3056 };

        // 8 voicings x 8 mixes, dB (NeoAmpLabD.CalibrateOnOwnMaterial): the mean over our own material (NeoAmpOwnMaterial: generated chords, riff, bass line, a lead and a funk rhythm, at several
        // levels; nothing third-party) of the loudness difference (BS.1770-4 integrated) between the all-Classic mix and each mix, so that every mix is about as loud as all-Classic (Shaped,
        // Simple, Designed: 0 dB, which renders what the main branch renders).
        public static readonly double[] Table =
        {
            0.00, -0.68, -6.47, -6.68, 0.01, 0.43, -6.47, -6.09,
            0.00, -3.01, 1.81, -1.39, -1.10, -3.65, 1.09, -1.98,
            0.00, 0.10, 0.78, 0.89, 1.83, 1.66, 2.54, 2.37,
            0.00, 0.04, -1.54, -1.13, 2.86, 3.29, 1.67, 2.28,
            0.00, -0.40, -3.10, -3.35, 2.78, 2.60, -0.00, -0.18,
            0.00, 0.01, -0.39, -0.70, 3.87, 3.77, 3.54, 3.21,
            0.00, 0.03, 0.20, 0.22, -0.19, 0.70, -0.53, 0.23,
            0.00, 0.13, 4.25, 4.28, 3.10, 2.64, 7.50, 7.25,
        };
    }
}
