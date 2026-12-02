#nullable disable
// Neo Amp (docs/specs/neo-amp.md §18): the Circuit engine's amp, solved per sample at the oversampled rate.
//
//   in ─► [up ×F] ─► triode stage 1 ─► … ─► stage N ─► tone stack ─► Master ─► phase inverter ─► two coupling networks ─► push-pull pair
//                      (Gain: the volume pot in front of one stage)                        ▲                               │ plate-to-plate
//                                                                                          │                               ▼
//                         negative feedback (Presence and Resonance shape it) ◄── speaker ◄── output transformer ◄─────────┘
//                      the supply: mains ─► rectifier ─► reservoir ─► the output stage, and (filtered) every preamp stage ─► Sag
//
// Every stage is a circuit solved with its own components, not a curve with a bias:
//   * The triode stage: plate load Rp, cathode resistor Rk with its bypass capacitor Ck, the plate current of Koren's model (CircuitTubes.cs).
//     Per sample the plate current Ip is the unknown of one equation, Ip = I(Vgk(Ip), Vpk(Ip)), where the cathode voltage follows from Ip,
//     the grid current and the capacitor's trapezoidal companion model; Newton's method from last sample's value converges in two steps
//     (the DK method's nodal solution, Yeh, Abel and Smith, "Automated physical modeling of nonlinear audio circuits for real-time audio
//     effects, part I", IEEE TASLP 18(4), 2010, with the table lookup of the nonlinearity and a one-dimensional unknown).
//   * The coupling network between two stages is a capacitor, the source resistance of the stage before (its plate load in parallel with its
//     plate resistance at the operating point, from the same Newton step) and the next grid's leak and grid current. The grid current flows when
//     the grid goes above the cathode; it charges the coupling capacitor, which holds the new bias until the grid leak bleeds it off with the
//     time constant Rg Cc. That is the stage "blocking": it bias-shifts on a hard hit, sounds tighter, and recovers.
//   * The phase inverter is a long-tailed pair: a soft limit on the plate swing it can pass.
//   * The output pair is two pentodes (Koren) biased by a fixed grid supply, driven through coupling capacitors with grid current: class AB.
//     Their plate-to-plate voltage V is the unknown of one equation per sample, tube currents against the transformer: the magnetising
//     branch (flux linkage lambda: a leaky integral of V with a saturating current, I_m = lambda / Lm (1 + (lambda / lambda_sat)²)) and the
//     secondary, a trapezoidal state-space model of the speaker's electrical impedance (winding resistance and leakage inductance, the
//     voice coil's resistance and inductance and the parallel resonance of the box, from its Thiele-Small values: Small, JAES 1972) behind the turns
//     ratio. Newton's method again, three steps at most.
//   * The negative feedback takes the speaker terminals' voltage back to the phase inverter through a one-sample delay. Presence shunts the
//     highs out of the feedback (its high-pass fraction is taken away), Resonance the lows, so they act inside the loop.
//   * The supply is a mains rectifier into a reservoir capacitor: C dV/dt = (|v_ac| - V) / Rs while the diode conducts, minus the load the
//     tubes draw. Sag sets the source resistance Rs: the voltage droops under a loud chord and recovers, the output tubes' plates and screens
//     and, through a filter each, the preamp's stages follow it. (Pakarinen and Yeh, Computer Music Journal 33(2), 2009, describe the parts.)
//
// Allocation-free after construction; portable maths only; the sums in a fixed order.

using System;
using System.Runtime.CompilerServices;
using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    /// <summary>What the engine asks of an amp core, Classic's or the Circuit's.</summary>
    internal interface IAmpCore
    {
        int VoicingIndex { get; }
        int Factor { get; }
        Voicing Definition { get; }
        int Latency { get; }
        void Configure(int voicing, int oversampling, double sampleRate, int speaker = 3);
        void Configure(int voicing, int oversampling, double sampleRate, int speaker, in CoreSetup setup);
        void Reset();
        void Process(float[] input, float[] output, int n, in AmpSettings s, float[] gain, float[] power, double gainNorm);
    }

    internal sealed class CircuitCore : IAmpCore
    {
        public const int MaxBlock = 256;
        /// <summary>The wiring capacitance on a plate node (the grid's input capacitance, Miller included, is on the grid: <see cref="CircuitVoicing.Cgk"/> and the voicing's grid stoppers).</summary>
        internal const double PlateWire = 12e-12, TapHz = 14000, ToneHz = 12000;
        const int Chunk = 32;
        const double MainsHz = 50.0;
        internal const double Re = 6.5, Qmech = 5.0;

        struct Pre
        {
            // constants of the stage
            public double Rp, Rk, InvRk, Ak, G, Rstop, Rg, Ac, InvAc, SupFrac, SupA, LpA, Cin, Gci, MillerGain;
            public bool Coupled;
            // state
            public double Gc, Hp, Vf, Vb, Vb1, Vb2, Vk, Ick, Ip, Vp, Vg, Ig, Vc, Ic, VpRef, Ro, VgPrev, IcgPrev;
        }

        readonly FastOversampler os = new FastOversampler(MaxBlock);
        readonly Pre[] st = new Pre[4];
        readonly double[] num = new double[5], den = new double[5];
        readonly double[] pcomp = new double[Chunk];
        CircuitTone tone;
        int toneAfter;
        double toneRout;
        // the bright capacitor across the volume control
        double brightLp, brightC, volPot, brightA, brightX1;
        int brightJ = -1;
        CircuitVoicing cv;
        Voicing v;
        Triode triode = Triode.T12AX7;
        GridCurrent preGrid = new GridCurrent(3.0e-4, 12.0);
        GridCurrent powGrid = new GridCurrent(1.0e-3, 10.0);
        int voicingIndex = -1, factor = 4, speakerIndex = 3;
        // AMP2d: the sections. A Circuit core runs the Tube preamp or the Shaped one, the Push-pull power stage or the Simple one (never both Shaped and Simple: that is AmpCore).
        bool shapedPre, simplePower;
        readonly ShapedPre sp = new ShapedPre();
        readonly SimplePower pw = new SimplePower();
        CoreSetup setup;
        TubeSetting tube, ownTube;
        TubeExact ownExact;
        int nStages;
        double jointVolts = 1, simpleVolts = 1;
        // the Tube preamp's per-stage component values before the live parameters (Bias, Supply, Coupling, Stage high cut) act, and the operating point
        readonly double[] bRk = new double[4], bCc = new double[4], bRstop = new double[4], bSup = new double[4], vkOwn = new double[4], bCin = new double[4], bCk = new double[4], bRo = new double[4];
        double tBias, tSupply, tCoupling, tCut;           // smoothed raw values (0 ... 1000)
        double aBias = double.NaN, aSupply, aCoupling, aCut;   // what the stages were last made with
        double sagAmtNow;
        // the speaker's electrical values (live, smoothed) and where they are going
        double lfres, lqtc, lle, tfres, tqtc, tle;
        double rate = 48000, osRate = 192000, T = 1.0 / 192000;

        // the tone stack and the knobs
        double sBass = 0.5, sMid = 0.5, sTreble = 0.5, sSag, sPres, sRes;
        double lastBass = double.NaN, lastMid = double.NaN, lastTreble = double.NaN;
        double toneComp = 1;
        bool toneDirty = true, primed;
        double smoothK;
        double hpState, hpState2, hpA;
        double levelLin = 1;
        double powerRef = 1;

        // the phase inverter and the output stage
        double piMil, piMilA, piOutDc, piMil1, piMil2;
        // stray capacitance in front of the phase inverter and the output grids: three poles each, so that no edge a driven stage makes is sharper than the oversampled rate can hold
        double toneLp1, toneLp2, toneLp3, toneLpA;
        double vgp1, vgp2, igp1, igp2, vcp1, icp1, vcp2, icp2;
        double acp, invAcp;
        Pentode pent;
        double pentScale, vg2k;
        int pentCount;
        double Vpp, vppPrev;
        double lamH, im, invLm;
        double lamS2inv;
        // the speaker's electrical model (trapezoid): x = (coil current, motional voltage, resonance inductor current)
        readonly double[] mx = new double[9], nx = new double[3], xs = new double[3];
        double gs, v2Prev, isPrev, vSpk;
        double invN;
        // feedback
        double fbLpP, fbLpR, fbComp, fbComp2, fbSignal, aP, aR, aC, presK, resK;
        // the supply
        double vm, vacPk, rs, cres, iLoad, osc, ocs, oscSin, oscCos;
        int oscCount;
        double idleLoad;
        // test seams
        internal double TestFeedbackScale = 1.0;
        /// <summary>Test hook: the input sample drives the phase inverter directly (half a volt at full scale), so the power stage and its load are measured alone.</summary>
        internal bool TestDirect;
        double gcap, icapPrev, vcapPrev;
        // the output tap: the speaker terminals' voltage through a 4th order Butterworth low-pass at 14 kHz (the voice coil's inductance makes spikes at every edge of a driven
        // stage that carry on far above the audio band; the anti-alias filter that follows is built for a signal that is already band-limited)
        Biquad tapA, tapB;
        // the preamp's share of the rail: the supply seen through two poles at 5 Hz (the preamp rail's first filter), so the ripple of the rectifier is far down before it meets a stage
        double vmSlow1, vmSlow2, slowA;
        // the output tubes' plates and screens: the reservoir seen through a choke and a second capacitor (two poles at 20 Hz), so that the rectifier's 100 Hz ripple is a small thing and the sag (tens of ms) is not
        double vmP1, vmP2, vmP, powA;

        public CircuitCore() { Configure(0, 4, 48000); }

        public int VoicingIndex => voicingIndex;
        public int Factor => factor;
        public Voicing Definition => v;
        public int Latency => os.Latency;
        public int Speaker => speakerIndex;
        public CircuitVoicing Circuit => cv;

        /// <summary>The main rail's voltage now (the output stage's plate supply), volts.</summary>
        public double SupplyVoltage => vm;
        /// <summary>The voltage on the coupling capacitor in front of stage <paramref name="k"/> (0 for stage 0), volts.</summary>
        public double CouplingVoltage(int k) => st[k].Vc;
        /// <summary>The coupling network's time constant in front of stage <paramref name="k"/>: the grid leak times the capacitor, seconds.</summary>
        public double CouplingTimeConstant(int k) => st[k].Coupled ? st[k].Rg * cv.Cc[k] : 0;
        public double CouplingCap(int k) => st[k].Coupled ? cv.Cc[k] : 0;
        /// <summary>The plate voltage of stage <paramref name="k"/> at rest and now, volts.</summary>
        public double PlateRest(int k) => st[k].VpRef;
        public double PlateNow(int k) => st[k].Vp;
        /// <summary>The input capacitance of stage <paramref name="k"/> (grid-cathode plus Miller plus wiring), farads, the gain it was made with, and the cathode voltage at rest.</summary>
        public double InputCapacitance(int k) => st[k].Cin;
        public double MillerGain(int k) => st[k].MillerGain;
        public double CathodeVoltage(int k) => st[k].Vk;
        /// <summary>The plate current of stage <paramref name="k"/>, amps.</summary>
        public double PlateCurrent(int k) => st[k].Ip;
        /// <summary>The speaker terminals' voltage now, volts.</summary>
        public double SpeakerVoltage => vSpk;
        /// <summary>The impedance of the speaker's electrical model at <paramref name="hz"/> (ohms, magnitude), as the amp sees it behind the transformer's secondary.</summary>
        public double SpeakerImpedance(double hz) => Impedance(speakerIndex, hz, cv);

        // ---- the speaker's electrical parameters, from the cabinet's driver (Thiele-Small, Small 1972)

        internal static void SpeakerParts(int speaker, out double fres, out double qtc, out double le) => SpeakerParts(AmpCircuit.DriverOf(Math.Clamp(speaker, 1, 6)), out fres, out qtc, out le);

        internal static void SpeakerParts(AmpCircuit.Driver d, out double fres, out double qtc, out double le)
        {
            fres = d.BoxFc;
            qtc = Math.Min(d.BoxQ, 0.8 * Qmech);
            le = 0.9e-3 * d.Radius / 0.13;
        }

        /// <summary>The impedance of the voice coil, the resonance and the winding at the secondary terminals, ohms (complex).</summary>
        internal static System.Numerics.Complex SpeakerZ(int speaker, double hz, CircuitVoicing c) => SpeakerZ(AmpCircuit.DriverOf(Math.Clamp(speaker, 1, 6)), hz, c);

        internal static System.Numerics.Complex SpeakerZ(AmpCircuit.Driver d, double hz, CircuitVoicing c)
        {
            SpeakerParts(d, out double fres, out double qtc, out double le);
            double qec = qtc * Qmech / (Qmech - qtc);
            double w = 2 * Math.PI * hz, w0 = 2 * Math.PI * fres;
            double res = Re * Qmech / qec, cm = qec / (w0 * Re), lc = Re / (w0 * qec);
            // Zmot = 1 / (1 / R + jwC + 1 / (jwL))
            double yr = 1.0 / res, yi = w * cm - 1.0 / (w * lc);
            double zr = yr / (yr * yr + yi * yi), zi = -yi / (yr * yr + yi * yi);
            return new System.Numerics.Complex(c.RwSec + Re + zr, w * (c.LeakSec + le) + zi);
        }

        /// <summary>|Z| of the voice coil, the resonance and the winding at the secondary terminals, ohms.</summary>
        internal static double Impedance(int speaker, double hz, CircuitVoicing c) => SpeakerZ(speaker, hz, c).Magnitude;

        /// <summary>|Z| of the speaker this core drives at <paramref name="hz"/> (the live values: the speaker parameters act here).</summary>
        public double LoadImpedance(double hz)
        {
            double w = 2 * Math.PI * hz, w0 = 2 * Math.PI * lfres;
            double qec = lqtc * Qmech / (Qmech - lqtc);
            double res = Re * Qmech / qec, cm = qec / (w0 * Re), lc = Re / (w0 * qec);
            double yr = 1.0 / res, yi = w * cm - 1.0 / (w * lc);
            double zr = yr / (yr * yr + yi * yi), zi = -yi / (yr * yr + yi * yi);
            return new System.Numerics.Complex(cv.RwSec + Re + zr, w * (cv.LeakSec + lle) + zi).Magnitude;
        }

        // ------------------------------------------------------------------------------------------------------------------------

        public void Configure(int voicing, int oversampling, double sampleRate, int speaker = 3) =>
            Configure(voicing, oversampling, sampleRate, speaker, CoreSetup.Pure(Math.Clamp(voicing, 0, Voicing.All.Length - 1)));

        /// <summary>Sets the Tube preamp's live parameters of <paramref name="s"/> to the voicing's own raw values (a caller that has no parameters, as the core's own tests).</summary>
        public void TakeOwnTube(ref AmpSettings s) { var o = ownTube; s.TubeBias = o.Bias; s.TubeSupply = o.Supply; s.TubeCoupling = o.Coupling; s.TubeCut = o.Cut; }

        public void Configure(int voicing, int oversampling, double sampleRate, int speaker, in CoreSetup setup)
        {
            TubeTables.Ensure();
            this.setup = setup;
            voicingIndex = Math.Clamp(voicing, 0, Voicing.All.Length - 1);
            v = Voicing.All[voicingIndex];
            cv = CircuitVoicing.All[voicingIndex];
            shapedPre = setup.ShapedPre; simplePower = setup.SimplePower;
            tube = setup.Tube; ownTube = TubeOwn.Setting(voicingIndex); ownExact = TubeOwn.Exact(voicingIndex);
            jointVolts = MixLevels.JointVolts[voicingIndex]; simpleVolts = MixLevels.SimpleVolts[voicingIndex];
            nStages = Math.Clamp(tube.Stages + 1, 1, 4);
            speakerIndex = Math.Clamp(speaker, 1, 6);
            if (setup.Fc > 0) { lfres = setup.Fc; lqtc = setup.Q; lle = setup.Le; } else SpeakerParts(speakerIndex, out lfres, out lqtc, out lle);
            tfres = lfres; tqtc = lqtc; tle = lle;
            factor = oversampling >= 8 ? 8 : oversampling >= 4 ? 4 : 2;
            rate = sampleRate;
            osRate = sampleRate * factor;
            T = 1.0 / osRate;
            os.SetFactor(factor);
            os.Reset();
            smoothK = 1.0 - PortableMath.Exp(-(double)Chunk / (0.03 * rate));
            levelLin = DspMath.DbToGain(simplePower ? v.LevelDb : cv.LevelDb);
            powerRef = DspMath.DbToGain(v.PowerMinDb + (v.PowerMaxDb - v.PowerMinDb) * 0.6);
            triode = tube.Triode == 0 ? new Triode(100, cv.Kp, 300, 1060, 1.4) : TubeMap.Profile(tube.Triode, cv.Kp);
            preGrid = new GridCurrent(3.0e-4, cv.GridCg);
            tone.Configure(cv.Stack);
            toneAfter = Math.Min(cv.Stack.After, nStages - 1);
            toneRout = cv.Stack.Rout;
            brightC = tube.Bright == ownTube.Bright ? cv.BrightCap : tube.Bright == 1 ? 47e-12 : 0; volPot = cv.VolumePot; brightLp = 0; brightX1 = 0; brightJ = -1;
            toneDirty = true; primed = false;
            lastBass = lastMid = lastTreble = double.NaN;
            hpA = 1.0 - PortableMath.Exp(-2 * Math.PI * 12.0 / osRate);
            hpState = 0; hpState2 = 0;
            slowA = 1.0 - PortableMath.Exp(-2 * Math.PI * 5.0 / osRate);
            powA = 1.0 - PortableMath.Exp(-2 * Math.PI * 20.0 / osRate);
            tapA.Set(BiquadType.LowPass, TapHz, osRate, 0.5412); tapB.Set(BiquadType.LowPass, TapHz, osRate, 1.3066);
            tapA.Reset(); tapB.Reset();

            // the supply at rest: the reservoir settled under the idle load
            pent = cv.Tube;
            vacPk = cv.Vmain * 1.04;
            cres = cv.Reservoir;
            double sag0 = 0.3;
            rs = cv.RsMin + (cv.RsMax - cv.RsMin) * sag0 * v.SagDepth;
            vm = cv.Vmain;
            vg2k = vm * 0.98;
            pentScale = pent.Scale(vg2k);
            double ip0 = pent.Current(-cv.Vbias, vm, vg2k, pentScale, out _, out _);
            idleLoad = 2 * ip0 * 1.12 + 0.006;
            oscSin = PortableMath.Sin(2 * Math.PI * MainsHz * T);
            oscCos = PortableMath.Cos(2 * Math.PI * MainsHz * T);
            osc = 0; ocs = 1; oscCount = 0;
            iLoad = idleLoad;
            for (int i = 0, n = (int)(0.2 * osRate); i < n; i++) SupplyStep(idleLoad);
            vg2k = vm * 0.98;
            pentScale = pent.Scale(vg2k);
            pentCount = 0;

            // the preamp stages at their operating points
            vmSlow1 = vmSlow2 = vm; vmP1 = vmP2 = vmP = vm;
            tBias = tube.Bias; tSupply = tube.Supply; tCoupling = tube.Coupling; tCut = tube.Cut;
            for (int k = 0; k < 4; k++)
            {
                var s = default(Pre);
                if (k < nStages)
                {
                    int sk = Math.Min(k, cv.Stages - 1);      // a stage the voicing does not have is made like its last one
                    double ck = cv.Ck[sk];
                    if (ck > 0 && tube.Bypass != ownTube.Bypass) ck = tube.Bypass == 0 ? 0 : tube.Bypass == 1 ? Math.Min(ck, 1.5e-6) : Math.Max(ck, 25e-6);
                    bCk[k] = ck;
                    bRk[k] = cv.Rk[sk]; bCc[k] = k > 0 ? cv.Cc[Math.Max(sk, 1)] : 0; bRstop[k] = cv.Rstop[sk]; bSup[k] = cv.SupFrac[k];
                    s.Rp = cv.Rp[sk]; s.Rk = bRk[k]; s.InvRk = 1.0 / s.Rk;
                    s.Ak = ck > 0 ? 2 * ck / T : 0;
                    s.G = s.InvRk + s.Ak;
                    s.Rstop = bRstop[k]; s.Rg = cv.Rg[sk];
                    s.Coupled = k > 0;
                    s.Ac = s.Coupled ? 2 * bCc[k] / T : 0;
                    s.InvAc = s.Coupled ? 1.0 / s.Ac : 0;
                    s.SupFrac = bSup[k];
                    s.Gc = 2 * PlateWire / T;
                    s.SupA = 1.0 - PortableMath.Exp(-T / (0.5 * cv.SupTau[k]));
                    s.Vb = s.Vb1 = s.Vb2 = vm * s.SupFrac;
                    var op = StageOperatingPoint(cv, sk, triode, s.Vb, s.Rk, ck);
                    // the voicing's own cathode voltage (High gain triode, its own cathode resistor, its own supply): the Bias parameter scales it
                    vkOwn[k] = StageOperatingPoint(cv, sk, TubeMap.Profile(0, cv.Kp), cv.Vmain * cv.SupFrac[k], cv.Rk[sk], cv.Ck[sk]).Vk;
                    s.Ip = op.Ip; s.Vk = op.Vk; s.Ick = 0;
                    s.MillerGain = op.MillerGain;
                    s.Cin = op.Cin; bCin[k] = op.Cin; bRo[k] = op.Ro;
                    s.Gci = 2 * s.Cin / T;
                    s.Vp = s.VpRef = s.Vf = s.Hp = s.Vb - op.Ip * s.Rp;
                    s.Vg = 0; s.Ig = 0; s.Ro = s.Rp * 0.45;
                    if (k > 0) s.Vc = st[k - 1].VpRef;
                    s.Ic = 0;
                }
                st[k] = s;
            }
            aBias = double.NaN;
            ApplyTube(tBias, tSupply, tCoupling, tCut, true);
            sp.Configure(v, rate, factor);
            pw.Configure(v, rate, factor);

            // the phase inverter and the output stage at rest
            piMil = piMil1 = piMil2 = 0; piMilA = 1.0 - PortableMath.Exp(-2 * Math.PI * cv.PiHz / osRate);
            toneLp1 = toneLp2 = toneLp3 = 0; toneLpA = 1.0 - PortableMath.Exp(-2 * Math.PI * ToneHz / osRate);
            acp = 2 * cv.PowerCc / T; invAcp = 1.0 / acp;
            vgp1 = vgp2 = -cv.Vbias; igp1 = igp2 = 0;
            vcp1 = vcp2 = cv.Vbias; icp1 = icp2 = 0;
            Vpp = vppPrev = 0; gcap = 2 * cv.PrimaryCap / T; icapPrev = 0; vcapPrev = 0;
            invLm = 1.0 / cv.Lm;
            lamS2inv = 1.0 / (cv.FluxSat * cv.FluxSat);
            lamH = 0; im = 0;
            invN = 1.0 / cv.TurnsRatio;
            SpeakerDiscrete();
            gs = nx[0];
            Array.Clear(xs, 0, 3);
            v2Prev = 0; isPrev = 0; vSpk = 0;
            fbLpP = fbLpR = fbComp = fbComp2 = fbSignal = 0;
            aP = 1.0 - PortableMath.Exp(-2 * Math.PI * Math.Max(500.0, v.PresHz) / osRate);
            aR = 1.0 - PortableMath.Exp(-2 * Math.PI * Math.Max(20.0, v.ResHz) / osRate);
            aC = 1.0 - PortableMath.Exp(-2 * Math.PI * 3000.0 / osRate);
            presK = resK = 0;
        }

        /// <summary>The DC operating point of a stage of voicing <paramref name="c"/> (its component values of stage <paramref name="k"/>, the cathode resistor <paramref name="rk"/> and bypass <paramref name="ck"/> given) on the supply <paramref name="vb"/>.</summary>
        internal struct StageDc { public double Ip, Vk, Ro, MillerGain, Cin; }

        internal static StageDc StageOperatingPoint(CircuitVoicing c, int k, in Triode tr, double vb, double rk, double ck)
        {
            double rp = c.Rp[k];
            double ip = 0.0005;
            for (int it = 0; it < 60; it++)
            {
                double vk = ip * rk;
                double i0 = tr.Current(-vk, vb - ip * (rp + rk), out double gm, out double gp);
                double f = ip - i0;
                double df = 1 + gm * rk + gp * (rp + rk);
                ip -= f / df;
                if (ip < 0) ip = 0;
            }
            var r = new StageDc { Ip = ip, Vk = ip * rk };
            // the stage's input capacitance: the grid-cathode capacitance plus the grid-plate capacitance times (1 + the stage's gain at the operating point)
            tr.Current(-r.Vk, vb - ip * (rp + rk), out double gm0, out double gp0);
            double rpl = gp0 > 1e-9 ? 1.0 / gp0 : 1e6;
            double rl = rp * rpl / (rp + rpl);
            double zk = ck > 0 ? rk / Math.Sqrt(1.0 + (2 * Math.PI * 1000.0 * rk * ck) * (2 * Math.PI * 1000.0 * rk * ck)) : rk;
            r.Ro = rl;
            r.MillerGain = gm0 * rl / (1.0 + gm0 * zk);
            r.Cin = c.Cgk + c.Cgp * (1.0 + r.MillerGain) + c.CStray;
            return r;
        }

        /// <summary>The cathode resistor that gives a stage the cathode voltage <paramref name="vk"/> (its bias is then -vk) on the supply <paramref name="vb"/>.</summary>
        double SolveRk(double rp, double vb, double vk, double ip0)
        {
            double ip = ip0 > 1e-6 ? ip0 : 0.0005;
            for (int it = 0; it < 40; it++)
            {
                double i0 = triode.Current(-vk, vb - ip * rp - vk, out _, out double gp);
                double df = 1 + gp * rp;
                double dip = (ip - i0) / df;
                ip -= dip;
                if (ip < 1e-7) ip = 1e-7;
                if (dip < 1e-10 && dip > -1e-10) break;
            }
            return vk / ip;
        }

        /// <summary>
        /// The Tube preamp's live parameters (raw 0 ... 1000): the first stage's grid bias, plate supply, coupling low cut and grid-stopper band limit; the other stages keep the
        /// voicing's own ratios to them. A value at the voicing's own raw value gives the voicing's exact components (a bypass, a stage count or a triode other than the
        /// voicing's always solves the bias for the new tube). Cheap enough for every chunk: four short Newton solves.
        /// </summary>
        void ApplyTube(double biasRaw, double supplyRaw, double couplingRaw, double cutRaw, bool all)
        {
            bool ownBias = tube.Triode == 0 && Math.Abs(biasRaw - ownTube.Bias) < 1e-9 && tube.Bypass == ownTube.Bypass;
            bool ownSupply = Math.Abs(supplyRaw - ownTube.Supply) < 1e-9;
            bool ownCoupling = Math.Abs(couplingRaw - ownTube.Coupling) < 1e-9;
            bool ownCut = Math.Abs(cutRaw - ownTube.Cut) < 1e-9;
            double biasRatio = Math.Abs(TubeMap.BiasV(biasRaw)) / ownExact.Bias;
            double supplyRatio = TubeMap.SupplyV(supplyRaw) / ownExact.Supply;
            // the first coupling network's capacitor for the set corner (its source: the first stage's plate and the second grid's stopper; its load: the leak across the grid's capacitance);
            // the later couplings keep the voicing's own ratios to it
            double ccRatio = 1.0;
            if (!ownCoupling && nStages > 1) ccRatio = TubeMap.CouplingCap(TubeMap.CouplingHz(couplingRaw), bRo[0] + bRstop[1], st[1].Rg, bCin[1]) / bCc[1];
            // the shown cut is the digital corner at the core rate: the analog one that gives it (the trapezoid rule warps a corner near the Nyquist rate) is what the capacitance scales to
            double cutRatio = ownExact.Cut / TubeMap.AnalogOfDigital(TubeMap.CutKHz(cutRaw), osRate / 1000.0);
            for (int k = 0; k < nStages; k++)
            {
                ref Pre q = ref st[k];
                q.SupFrac = ownSupply ? bSup[k] : bSup[k] * supplyRatio;
                if (ownBias) q.Rk = bRk[k];
                else q.Rk = SolveRk(q.Rp, q.Vb, vkOwn[k] * biasRatio, q.Ip);
                q.InvRk = 1.0 / q.Rk;
                q.G = q.InvRk + q.Ak;
                if (q.Coupled)
                {
                    double cc = ownCoupling ? bCc[k] : bCc[k] * ccRatio;
                    q.Ac = 2 * cc / T; q.InvAc = 1.0 / q.Ac;
                }
                if (all)
                {
                    // a fresh core starts from the operating point of these components
                    var op = StageOperatingPointAt(k);
                    q.Ip = op.Ip; q.Vk = op.Vk;
                    q.Vp = q.VpRef = q.Vf = q.Hp = q.Vb - op.Ip * q.Rp;
                    if (k > 0) q.Vc = st[k - 1].VpRef;
                    q.MillerGain = op.MillerGain; q.Cin = op.Cin; q.Gci = 2 * q.Cin / T;
                }
                // the stage's band limit: the grid stopper against the grid's capacitance, which is scaled so that the corner moves to the set one (the stopper keeps its value:
                // the signal it divides against the grid leak does not change)
                q.Gci = 2 * q.Cin * (ownCut ? 1.0 : cutRatio) / T;
            }
            aBias = biasRaw; aSupply = supplyRaw; aCoupling = couplingRaw; aCut = cutRaw;
        }

        StageDc StageOperatingPointAt(int k)
        {
            ref Pre q = ref st[k];
            var c = cv;
            double ip = 0.0005;
            for (int it = 0; it < 60; it++)
            {
                double vk = ip * q.Rk;
                double i0 = triode.Current(-vk, q.Vb - ip * (q.Rp + q.Rk), out double gm, out double gp);
                double f = ip - i0;
                double df = 1 + gm * q.Rk + gp * (q.Rp + q.Rk);
                ip -= f / df;
                if (ip < 0) ip = 0;
            }
            var r = new StageDc { Ip = ip, Vk = ip * q.Rk };
            triode.Current(-r.Vk, q.Vb - ip * (q.Rp + q.Rk), out double gm0, out double gp0);
            double rpl = gp0 > 1e-9 ? 1.0 / gp0 : 1e6;
            double rl = q.Rp * rpl / (q.Rp + rpl);
            double ckk = bCk[k];
            double zk = ckk > 0 ? q.Rk / Math.Sqrt(1.0 + (2 * Math.PI * 1000.0 * q.Rk * ckk) * (2 * Math.PI * 1000.0 * q.Rk * ckk)) : q.Rk;
            r.MillerGain = gm0 * rl / (1.0 + gm0 * zk);
            r.Cin = c.Cgk + c.Cgp * (1.0 + r.MillerGain) + c.CStray;
            return r;
        }

        public void Reset()
        {
            Configure(voicingIndex < 0 ? 0 : voicingIndex, factor, rate, speakerIndex);
        }

        // The speaker's electrical states in state-space form and their trapezoid solution.
        void SpeakerDiscrete()
        {
            double fres = lfres, qtc = lqtc, le = lle;
            double qec = qtc * Qmech / (Qmech - qtc);
            double w0 = 2 * Math.PI * fres;
            double res = Re * Qmech / qec, cm = qec / (w0 * Re), lc = Re / (w0 * qec);
            double lt = cv.LeakSec + le, rt = cv.RwSec + Re;
            double a00 = -rt / lt, a01 = -1.0 / lt, a02 = 0;
            double a10 = 1.0 / cm, a11 = -1.0 / (res * cm), a12 = -1.0 / cm;
            double a20 = 0, a21 = 1.0 / lc, a22 = 0;
            double h = 0.5 * T;
            // P = (I - hA)^-1
            double b00 = 1 - h * a00, b01 = -h * a01, b02 = -h * a02;
            double b10 = -h * a10, b11 = 1 - h * a11, b12 = -h * a12;
            double b20 = -h * a20, b21 = -h * a21, b22 = 1 - h * a22;
            double det = b00 * (b11 * b22 - b12 * b21) - b01 * (b10 * b22 - b12 * b20) + b02 * (b10 * b21 - b11 * b20);
            double i = 1.0 / det;
            double p00 = (b11 * b22 - b12 * b21) * i, p01 = (b02 * b21 - b01 * b22) * i, p02 = (b01 * b12 - b02 * b11) * i;
            double p10 = (b12 * b20 - b10 * b22) * i, p11 = (b00 * b22 - b02 * b20) * i, p12 = (b02 * b10 - b00 * b12) * i;
            double p20 = (b10 * b21 - b11 * b20) * i, p21 = (b01 * b20 - b00 * b21) * i, p22 = (b00 * b11 - b01 * b10) * i;
            // M = P (I + hA)
            double c00 = 1 + h * a00, c01 = h * a01, c02 = h * a02;
            double c10 = h * a10, c11 = 1 + h * a11, c12 = h * a12;
            double c20 = h * a20, c21 = h * a21, c22 = 1 + h * a22;
            mx[0] = p00 * c00 + p01 * c10 + p02 * c20; mx[1] = p00 * c01 + p01 * c11 + p02 * c21; mx[2] = p00 * c02 + p01 * c12 + p02 * c22;
            mx[3] = p10 * c00 + p11 * c10 + p12 * c20; mx[4] = p10 * c01 + p11 * c11 + p12 * c21; mx[5] = p10 * c02 + p11 * c12 + p12 * c22;
            mx[6] = p20 * c00 + p21 * c10 + p22 * c20; mx[7] = p20 * c01 + p21 * c11 + p22 * c21; mx[8] = p20 * c02 + p21 * c12 + p22 * c22;
            // N = P h B, B = (1 / Lt, 0, 0)
            double bl = h / lt;
            nx[0] = p00 * bl; nx[1] = p10 * bl; nx[2] = p20 * bl;
        }

        // ---- the supply

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SupplyStep(double load)
        {
            // the mains: a rotation (no libm per sample), full-wave rectified
            double s = osc * oscCos + ocs * oscSin;
            double c = ocs * oscCos - osc * oscSin;
            osc = s; ocs = c;
            if (++oscCount >= 8192)
            {
                oscCount = 0;
                double mag = Math.Sqrt(osc * osc + ocs * ocs);
                osc /= mag; ocs /= mag;
            }
            double vac = vacPk * (s < 0 ? -s : s);
            double vnc = vm - T * load / cres;
            if (vac > vnc)
            {
                double ct = cres / T;
                double vn = (ct * vm + vac / rs - load) / (ct + 1.0 / rs);
                vm = vn > vac ? vac : vn;
            }
            else vm = vnc;
        }

        // ---- a grid node: the stage before, a coupling capacitor, the grid leak and the grid current

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double GridNode(double vs, double hc, double rt, double rg, double vref, double vk, in GridCurrent gc, out double ig, double gci = 0, double hci = 0, double vguess = double.NaN)
        {
            // the grid node: the source through its series resistance (and the coupling capacitor's companion source hc), the grid leak to vref, the grid current,
            // and the grid's input capacitance (trapezoid companion: conductance gci, history hci)
            double g1 = 1.0 / rt, g2 = 1.0 / rg;
            double vg = ((vs - hc) * g1 + vref * g2 + hci) / (g1 + g2 + gci);
            ig = 0;
            if (vg - vk < -0.8) return vg;
            if (vguess == vguess && vguess - vk > -0.8) vg = vguess;      // conducting: start from the last sample's grid voltage
            for (int it = 0; it < 5; it++)
            {
                double i = gc.Current(vg - vk, out double di);
                double f = (vs - vg - hc) * g1 - (vg - vref) * g2 - i - gci * vg + hci;
                double df = -(g1 + g2 + gci + di);
                double dv = f / df;
                if (dv > 2.0) dv = 2.0; else if (dv < -2.0) dv = -2.0;
                vg -= dv;
                ig = i;
                if (dv < 2e-4 && dv > -2e-4) break;
            }
            return vg;
        }

        // ------------------------------------------------------------------------------------------------------------------------

        public void Process(float[] input, float[] output, int n, in AmpSettings s, float[] gain, float[] power, double gainNorm)
        {
            if (!primed)
            {
                sBass = s.Bass; sMid = s.Mid; sTreble = s.Treble; sSag = s.Sag; sPres = s.Presence; sRes = s.Resonance;
                primed = true;
                toneDirty = true;
            }
            int stages = nStages;
            int gs0 = Math.Min(v.GainStage, nStages - 1);
            double invOut = 1.0 / cv.OutVolts;
            double vin0 = cv.InputVolts;
            double fbBeta = cv.Feedback * TestFeedbackScale;
            for (int c0 = 0; c0 < n; c0 += Chunk)
            {
                int m = Math.Min(Chunk, n - c0);
                sBass += (s.Bass - sBass) * smoothK;
                sMid += (s.Mid - sMid) * smoothK;
                sTreble += (s.Treble - sTreble) * smoothK;
                sSag += (s.Sag - sSag) * smoothK;
                sPres += (s.Presence - sPres) * smoothK;
                sRes += (s.Resonance - sRes) * smoothK;
                if (Math.Abs(s.Bass - sBass) < 1e-7) sBass = s.Bass;
                if (Math.Abs(s.Mid - sMid) < 1e-7) sMid = s.Mid;
                if (Math.Abs(s.Treble - sTreble) < 1e-7) sTreble = s.Treble;
                if (Math.Abs(s.Sag - sSag) < 1e-7) sSag = s.Sag;
                if (Math.Abs(s.Presence - sPres) < 1e-7) sPres = s.Presence;
                if (Math.Abs(s.Resonance - sRes) < 1e-7) sRes = s.Resonance;
                if (!shapedPre)
                {
                    UpdateTone();
                    // the Tube preamp's live parameters, smoothed like the knobs (the discrete ones, Stages, Triode, Cathode bypass and Bright, make a new core)
                    tBias += (s.TubeBias - tBias) * smoothK; tSupply += (s.TubeSupply - tSupply) * smoothK;
                    tCoupling += (s.TubeCoupling - tCoupling) * smoothK; tCut += (s.TubeCut - tCut) * smoothK;
                    if (Math.Abs(s.TubeBias - tBias) < 1e-3) tBias = s.TubeBias;
                    if (Math.Abs(s.TubeSupply - tSupply) < 1e-3) tSupply = s.TubeSupply;
                    if (Math.Abs(s.TubeCoupling - tCoupling) < 1e-3) tCoupling = s.TubeCoupling;
                    if (Math.Abs(s.TubeCut - tCut) < 1e-3) tCut = s.TubeCut;
                    if (tBias != aBias || tSupply != aSupply || tCoupling != aCoupling || tCut != aCut) ApplyTube(tBias, tSupply, tCoupling, tCut, false);
                }
                else sp.UpdateTone(sBass, sMid, sTreble);
                if (s.SpkFc > 0 && !simplePower)
                {
                    // the speaker parameters move the amp's load: smoothed, and the discrete model made again when it moved
                    tfres += (s.SpkFc - tfres) * smoothK; tqtc += (s.SpkQ - tqtc) * smoothK; tle += (s.SpkLe - tle) * smoothK;
                    if (Math.Abs(s.SpkFc - tfres) < 1e-6 * s.SpkFc) tfres = s.SpkFc;
                    if (Math.Abs(s.SpkQ - tqtc) < 1e-6) tqtc = s.SpkQ;
                    if (Math.Abs(s.SpkLe - tle) < 1e-9) tle = s.SpkLe;
                    if (tfres != lfres || tqtc != lqtc || tle != lle)
                    {
                        lfres = tfres; lqtc = tqtc; lle = tle;
                        SpeakerDiscrete();
                        gs = nx[0];
                    }
                }
                if (simplePower) pw.UpdateShelves(sPres, sRes);
                sagAmtNow = sSag * v.SagDepth;
                double brightK = shapedPre && v.BrightDb > 0 ? (DspMath.DbToGain(v.BrightDb) - 1.0) * (1.0 - gainNorm) : 0;
                presK = 0.9 * sPres; resK = 0.9 * sRes;
                rs = cv.RsMin + (cv.RsMax - cv.RsMin) * sSag * v.SagDepth;

                float[] buf = os.Up(input, c0, m);
                int total = m * factor;
                int f = factor;
                for (int i = 0; i < m; i++) pcomp[i] = 1.0 / Math.Sqrt(power[c0 + i] / powerRef);
                double comp = toneComp;
                for (int i = 0; i < total; i++)
                {
                    int j = c0 + i / f;
                    // ---- the supply
                    SupplyStep(iLoad);
                    if (++pentCount >= 8)
                    {
                        pentCount = 0;
                        vg2k = vmP * 0.98;
                        pentScale = pent.Scale(vg2k);
                    }

                    vmP1 += (vm - vmP1) * powA;
                    vmP2 += (vmP1 - vmP2) * powA;
                    vmP = vmP2;
                    vmSlow1 += (vm - vmSlow1) * slowA;
                    vmSlow2 += (vmSlow1 - vmSlow2) * slowA;
                    // ---- the preamp
                    double t0;
                    if (shapedPre) t0 = sp.Process(buf[i], gain[j], brightK) * jointVolts;
                    else {
                    double vs = buf[i] * vin0;
                    double ro = 0;
                    double vpPrevRef = 0;
                    double volume = gain[j] * 0.01;     // the Gain knob's 0 to 40 dB as the volume pot: 0.01 (-40 dB) to 1
                    if (brightC > 0 && j != brightJ)
                    {
                        brightJ = j;
                        double g = Math.Clamp(volume, 1e-4, 0.9999);
                        brightA = T / (T + 2.0 * brightC * volPot * g * (1.0 - g));     // the bilinear one-pole: exact where the pole is far above the audio band too
                    }
                    for (int k = 0; k < stages; k++)
                    {
                        ref Pre q = ref st[k];
                        q.Vb1 += (vmSlow2 * q.SupFrac - q.Vb1) * q.SupA;     // three poles: the rail's 100 Hz ripple does not reach the signal
                        q.Vb2 += (q.Vb1 - q.Vb2) * q.SupA;
                        q.Vb += (q.Vb2 - q.Vb) * q.SupA;
                        double src = vs, rsrc = ro;
                        double hc = 0, rt;
                        if (q.Coupled)
                        {
                            if (k == gs0)
                            {
                                double x = vs - vpPrevRef;
                                src = vpPrevRef + x * volume;
                                if (brightC > 0)
                                {
                                    // the bright capacitor across the pot's upper part: H = 1 + (g - 1) lowpass(tau), tau = C Rpot g (1 - g)
                                    brightLp = brightA * (x + brightX1) + (1.0 - 2.0 * brightA) * brightLp;
                                    brightX1 = x;
                                    src = vpPrevRef + x + (volume - 1.0) * brightLp;
                                }
                            }
                            hc = q.Vc + q.Ic * q.InvAc;
                            rt = rsrc + q.Rstop + q.InvAc;
                        }
                        else
                        {
                            rt = q.Rstop;
                            if (k == gs0) src = vs * volume;     // one stage: the volume control is in front of the only grid
                        }
                        double ig;
                        double hci = q.Gci * q.VgPrev + q.IcgPrev;
                        double vg = GridNode(src, hc, rt, q.Rg, 0.0, q.Vk, preGrid, out ig, q.Gci, hci, q.Vg);
                        double icg = q.Gci * vg - hci;
                        q.VgPrev = vg; q.IcgPrev = icg;
                        if (q.Coupled)
                        {
                            double ic = (src - vg - hc) / rt;
                            q.Vc += (ic + q.Ic) * q.InvAc;
                            q.Ic = ic;
                        }
                        q.Vg = vg; q.Ig = ig;
                        // the plate: Newton on the plate current
                        double hk = q.Ak * q.Vk + q.Ick;
                        double ip = q.Ip;
                        double gm = 0, gp = 0, df = 1;
                        // the plate node has a capacitance (the next grid's Miller capacitance and the wiring): a trapezoid companion, so the plate is a Thevenin source
                        double rpe = 1.0 / (1.0 / q.Rp + q.Gc);
                        double vbe = (q.Vb / q.Rp + q.Gc * q.Hp) * rpe;
                        for (int it = 0; it < 6; it++)
                        {
                            double vk = (ip + ig + hk) / q.G;
                            double i0 = triode.Current(vg - vk, vbe - rpe * ip - vk, out gm, out gp);
                            double fe = ip - i0;
                            df = 1 + gm / q.G + gp * (rpe + 1.0 / q.G);
                            double dip = fe / df;
                            ip -= dip;
                            if (ip < 0) ip = 0;
                            else if (ip * rpe > vbe) ip = vbe / rpe;
                            if (dip < 1e-7 && dip > -1e-7) break;
                        }
                        double vkn = (ip + ig + hk) / q.G;
                        q.Ick = q.Ak * vkn - hk;
                        q.Vk = vkn;
                        q.Ip = ip;
                        q.Vp = vbe - rpe * ip;
                        q.Hp = q.Vp + (q.Gc * (q.Vp - q.Hp)) / q.Gc;       // = 2 Vp - Hp: the next step's history (Vp + i_cap / g)
                        q.Ro = rpe * (1 + (gm + gp) / q.G) / df;
                        vpPrevRef = q.VpRef;
                        vs = q.Vp;
                        ro = q.Ro;
                        if (k == toneAfter && k < stages - 1)
                        {
                            // the tone stack between two stages: this plate's alternating part through the stack, into the next grid
                            double acm = vs - q.VpRef;
                            hpState += hpA * (acm - hpState);
                            vs = q.VpRef + tone.Process(acm - hpState) * comp;
                            ro = toneRout;
                        }
                    }
                    // the last plate, coupled to the tone stack: its alternating part
                    if (toneAfter < stages - 1)
                    {
                        double ac = vs - st[stages - 1].VpRef;
                        hpState2 += hpA * (ac - hpState2);
                        t0 = ac - hpState2;
                    }
                    else
                    {
                        double ac = vs - st[stages - 1].VpRef;
                        hpState += hpA * (ac - hpState);
                        t0 = tone.Process(ac - hpState) * comp;
                    }
                    }
                    toneLp1 += toneLpA * (t0 - toneLp1);
                    toneLp2 += toneLpA * (toneLp1 - toneLp2);
                    toneLp3 += toneLpA * (toneLp2 - toneLp3);
                    double t = toneLp3;
                    if (simplePower)
                    {
                        // the Simple power stage: the preamp's volts back to the Classic amp's units
                        buf[i] = pw.Process(t / simpleVolts, power[j], pcomp[i / f], sagAmtNow);
                        continue;
                    }

                    // ---- the phase inverter
                    double xin = (TestDirect ? buf[i] * 0.5 : t * power[j] * cv.PiDrive) - fbSignal;
                    double z = xin * cv.PiGain / cv.PiLimit;
                    double vd = cv.PiLimit * z / Math.Sqrt(1.0 + z * z);
                    piMil1 += piMilA * (vd - piMil1);
                    piMil2 += piMilA * (piMil1 - piMil2);
                    piMil += piMilA * (piMil2 - piMil);
                    // ---- the output tubes' grids
                    {
                        double rt = cv.PiRo + cv.PowerStop + invAcp;
                        double hc1 = vcp1 + icp1 * invAcp;
                        vgp1 = GridNode(piMil, hc1, rt, cv.PowerRg, -cv.Vbias, 0.0, powGrid, out igp1);
                        double i1c = (piMil - vgp1 - hc1) / rt;
                        vcp1 += (i1c + icp1) * invAcp; icp1 = i1c;
                        double hc2 = vcp2 + icp2 * invAcp;
                        vgp2 = GridNode(-piMil, hc2, rt, cv.PowerRg, -cv.Vbias, 0.0, powGrid, out igp2);
                        double i2c = (-piMil - vgp2 - hc2) / rt;
                        vcp2 += (i2c + icp2) * invAcp; icp2 = i2c;
                    }
                    // ---- the plate-to-plate voltage
                    double hsp = mx[0] * xs[0] + mx[1] * xs[1] + mx[2] * xs[2] + nx[0] * v2Prev;
                    double lamBase = lamH;
                    double V = Vpp;
                    double ia = 0, ib = 0;
                    // the current balance at the primary falls with V everywhere (the tube on the side that V pulls down gives less, the other more, the load takes more), so there is
                    // one root, between the rails: Newton's steps, kept inside a bracket that every evaluation narrows, and bisected when one leaves it
                    double lo = -2 * vmP, hi = 2 * vmP;
                    for (int it = 0; it < 10; it++)
                    {
                        double p1 = vmP - 0.5 * V, p2 = vmP + 0.5 * V;
                        ia = pent.Current(vgp1, p1, vg2k, pentScale, out double gm1, out double gp1);
                        ib = pent.Current(vgp2, p2, vg2k, pentScale, out double gm2, out double gp2);
                        double lam = lamBase + 0.5 * T * V;
                        double q2 = lam * lam * lamS2inv;
                        double imv = lam * invLm * (1 + q2);
                        double dim = invLm * (1 + 3 * q2);
                        double isec = gs * V * invN + hsp;
                        double icap = gcap * (V - vcapPrev) - icapPrev;
                        double fe = 0.5 * (ia - ib) - imv - isec * invN - icap;
                        double dfe = -0.25 * (gp1 + gp2) - dim * 0.5 * T - gs * invN * invN - gcap;
                        if (fe > 0) lo = V; else hi = V;
                        double vn = V - fe / dfe;
                        if (!(vn > lo && vn < hi)) vn = 0.5 * (lo + hi);
                        double dv = vn - V;
                        V = vn;
                        if (dv < 0.002 && dv > -0.002) break;
                    }
                    double lamN = lamBase + 0.5 * T * V;
                    double q2n = lamN * lamN * lamS2inv;
                    im = lamN * invLm * (1 + q2n);
                    lamH = lamN + 0.5 * T * V - T * cv.Rpri * im;
                    icapPrev = gcap * (V - vcapPrev) - icapPrev; vcapPrev = V;
                    Vpp = V;
                    double v2 = V * invN;
                    double sum = v2 + v2Prev;
                    double x0 = mx[0] * xs[0] + mx[1] * xs[1] + mx[2] * xs[2] + nx[0] * sum;
                    double x1 = mx[3] * xs[0] + mx[4] * xs[1] + mx[5] * xs[2] + nx[1] * sum;
                    double x2 = mx[6] * xs[0] + mx[7] * xs[1] + mx[8] * xs[2] + nx[2] * sum;
                    xs[0] = x0; xs[1] = x1; xs[2] = x2;
                    v2Prev = v2;
                    vSpk = v2 - cv.RwSec * x0 - cv.LeakSec * (x0 - isPrev) / T;
                    isPrev = x0;
                    // what the supply has to give
                    iLoad = (ia + ib) * 1.12 + 0.006 + ((igp1 + igp2) > 0 ? igp1 + igp2 : 0) * 0;
                    // ---- the feedback to the phase inverter, one sample later
                    fbLpP += aP * (vSpk - fbLpP);
                    fbLpR += aR * (vSpk - fbLpR);
                    double fbRaw = vSpk - presK * (vSpk - fbLpP) - resK * fbLpR;
                    fbComp += aC * (fbBeta * fbRaw - fbComp);
                    fbComp2 += aC * (fbComp - fbComp2);
                    fbSignal = fbComp2;
                    buf[i] = tapB.Process(tapA.Process((float)(vSpk * invOut * pcomp[i / f])));
                }
                os.Down(output, c0, m);
                Flush();
                if (!(Math.Abs(vSpk) < 1e6)) Reset();
            }
            double lv = levelLin;
            for (int i = 0; i < n; i++) output[i] = (float)(output[i] * lv);
        }

        void Flush()
        {
            for (int k = 0; k < 4; k++)
            {
                st[k].Ick = DspMath.Flush(st[k].Ick);
                st[k].Ic = DspMath.Flush(st[k].Ic);
            }
            hpState = DspMath.Flush(hpState); hpState2 = DspMath.Flush(hpState2);
            piMil = DspMath.Flush(piMil); piMil1 = DspMath.Flush(piMil1); piMil2 = DspMath.Flush(piMil2);
            toneLp1 = DspMath.Flush(toneLp1); toneLp2 = DspMath.Flush(toneLp2); toneLp3 = DspMath.Flush(toneLp3);
            fbLpP = DspMath.Flush(fbLpP); fbLpR = DspMath.Flush(fbLpR); fbComp = DspMath.Flush(fbComp); fbComp2 = DspMath.Flush(fbComp2); fbSignal = DspMath.Flush(fbSignal);
            for (int i = 0; i < 3; i++) xs[i] = DspMath.Flush(xs[i]);
            isPrev = DspMath.Flush(isPrev);
            v2Prev = DspMath.Flush(v2Prev);
            lamH = DspMath.Flush(lamH);
            tone.Flush();
            sp.Flush(); pw.Flush();
            tapA.Flush(); tapB.Flush();
        }

        void UpdateTone()
        {
            if (!toneDirty && Math.Abs(sBass - lastBass) < 1e-5 && Math.Abs(sMid - lastMid) < 1e-5 && Math.Abs(sTreble - lastTreble) < 1e-5) return;
            lastBass = sBass; lastMid = sMid; lastTreble = sTreble;
            toneDirty = false;
            tone.Update(osRate, sBass, sMid, sTreble);
            double acc = 0;
            for (int i = 0; i < MakeupFreqs.Length; i++)
            {
                double mag = tone.Magnitude(MakeupFreqs[i], osRate);
                acc += mag * mag;
            }
            double rms = Math.Sqrt(acc / MakeupFreqs.Length);
            toneComp = Math.Min(100.0, 1.0 / Math.Max(rms, 1e-9));
        }

        static readonly double[] MakeupFreqs = { 120, 240, 480, 960, 1920, 3840 };
    }
}
