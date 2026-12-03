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
// AMP2p, cost: the Tube preamp and the power stage are the same equations as before, run as a wavefront. Stage k works on sample t-k and
// the power stage on sample t-stages, so the independent Newton steps of one tick sit side by side (the work is latency-bound, and the
// chains overlap). Every solver keeps its start value, its tolerance and its iteration cap, and the stages step in lockstep with a
// convergence mask per stage, so the iteration path and the output are those of the sample-by-sample solvers to rounding. Per-parameter
// reciprocals are held in the Pre structs, the table lookup stores per-cell polynomial coefficients. The pipeline drains every chunk.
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
            // reciprocals and the plate node's Thevenin resistance, made when the component values are (the audio loop only multiplies)
            public double InvG, InvRg, InvRp, Rpe;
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
        double pentScale, vg2k, pentKpOverVg2k, pentKpMu, pentInvKvb;
        // the output grids' nodes (constant source conductance and leak)
        double gpG1, gpG2, piGainOverLimit;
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
        double ctRes, tOverC, invRs, invCtDen, fbBetaNow, invOutNow;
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
            ctRes = cres / T; tOverC = T / cres;
            double sag0 = 0.3;
            rs = cv.RsMin + (cv.RsMax - cv.RsMin) * sag0 * v.SagDepth;
            RsChanged();
            vm = cv.Vmain;
            vg2k = vm * 0.98;
            pentScale = pent.Scale(vg2k);
            pentKpOverVg2k = pent.Kp / vg2k; pentKpMu = pent.Kp / pent.Mu; pentInvKvb = 1.0 / pent.Kvb;
            double ip0 = pent.Current(-cv.Vbias, vm, vg2k, pentScale, out _, out _);
            idleLoad = 2 * ip0 * 1.12 + 0.006;
            oscSin = PortableMath.Sin(2 * Math.PI * MainsHz * T);
            oscCos = PortableMath.Cos(2 * Math.PI * MainsHz * T);
            osc = 0; ocs = 1; oscCount = 0;
            iLoad = idleLoad;
            for (int i = 0, n = (int)(0.2 * osRate); i < n; i++) SupplyStep(idleLoad);
            vg2k = vm * 0.98;
            pentScale = pent.Scale(vg2k);
            pentKpOverVg2k = pent.Kp / vg2k;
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
                    s.G = s.InvRk + s.Ak; s.InvG = 1.0 / s.G;
                    s.Rstop = bRstop[k]; s.Rg = cv.Rg[sk]; s.InvRg = 1.0 / s.Rg;
                    s.Coupled = k > 0;
                    s.Ac = s.Coupled ? 2 * bCc[k] / T : 0;
                    s.InvAc = s.Coupled ? 1.0 / s.Ac : 0;
                    s.SupFrac = bSup[k];
                    s.Gc = 2 * PlateWire / T;
                    s.InvRp = 1.0 / s.Rp; s.Rpe = 1.0 / (s.InvRp + s.Gc);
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
            gpG1 = 1.0 / (cv.PiRo + cv.PowerStop + invAcp); gpG2 = 1.0 / cv.PowerRg; piGainOverLimit = cv.PiGain / cv.PiLimit;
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
                q.G = q.InvRk + q.Ak; q.InvG = 1.0 / q.G;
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

        void RsChanged() { invRs = 1.0 / rs; invCtDen = 1.0 / (ctRes + invRs); }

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
            double vnc = vm - tOverC * load;
            if (vac > vnc)
            {
                double vn = (ctRes * vm + vac * invRs - load) * invCtDen;
                vm = vn > vac ? vac : vn;
            }
            else vm = vnc;
        }

        // ---- a grid node: the stage before, a coupling capacitor, the grid leak and the grid current

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double GridNode(double vs, double hc, double g1, double g2, double vref, double vk, in GridCurrent gc, out double ig, double gci = 0, double hci = 0, double vguess = double.NaN)
        {
            // the grid node: the source through its series resistance (conductance g1) and the coupling capacitor's companion source hc, the grid leak to vref (conductance g2), the grid current,
            // and the grid's input capacitance (trapezoid companion: conductance gci, history hci)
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
            fbBetaNow = cv.Feedback * TestFeedbackScale; invOutNow = invOut;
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
                RsChanged();

                float[] buf = os.Up(input, c0, m);
                int f = factor;
                int lg = f == 2 ? 1 : f == 4 ? 2 : 3;
                for (int i = 0; i < m; i++) pcomp[i] = 1.0 / Math.Sqrt(power[c0 + i] / powerRef);
                double comp = toneComp;
                if (shapedPre)
                {
                    for (int ii = 0; ii < m; ii++)
                    {
                        int j = c0 + ii;
                        double pc = pcomp[ii];
                        double powJ = power[j], gainJ = gain[j];
                        for (int i = ii * f, iEnd = i + f; i < iEnd; i++)
                        {
                            SupplyTick(-1);
                            double t0 = sp.Process(buf[i], gainJ, brightK) * jointVolts;
                            buf[i] = PowerSample(t0, powJ, pc, vmP, pentScale, pentKpOverVg2k, buf[i]);
                        }
                    }
                }
                else
                {
                    // The Tube preamp as a wavefront: in step t stage k takes sample t - k (the stages are a chain, but a stage's sample needs only the sample before it in the
                    // stage before and its own state), and the power stage takes sample t - stages. The work of one step is independent chains of arithmetic that the processor
                    // overlaps; every stage, and the power stage, sees its own samples in order with the same inputs as in a sample-by-sample run.
                    // The one thing that crosses is the supply, whose load is the output tubes' current: with the Push-pull stage the supply takes its step with the power
                    // stage's sample, exactly as in a sample-by-sample run (the output tubes' plates and screens see their own supply), and the preamp's rails take the newest
                    // value of it, a few samples old (they are two poles at 5 Hz and three more of the stage's own: the time shift of a few samples is far below what they can pass).
                    // With the Simple stage nothing loads the supply, so it runs ahead and every stage has its own sample's value.
                    pBuf = buf; pGain = gain; pC0 = c0; pLg = lg; pComp = comp; pGs0 = gs0; pVin0 = vin0;
                    int total = m * f;
                    pSimple = simplePower;
                    for (int t = 0; t < total + stages; t++)
                    {
                        if (simplePower && t < total) SupplyTick(t);
                        int sP = t - stages;
                        bool pushPull = false;
                        int iiP = 0;
                        if (sP >= 0)
                        {
                            iiP = sP >> lg;
                            if (simplePower) buf[sP] = PowerSimple(t0Arr[sP], power[c0 + iiP], pcomp[iiP]);
                            else
                            {
                                SupplyTick(-1);
                                PowerPre(t0Arr[sP], power[c0 + iiP], pcomp[iiP], vmP, pentScale, pentKpOverVg2k, buf[sP]);
                                pushPull = true;
                            }
                        }
                        int act = 0;
                        for (int k = stages - 1; k >= 0; k--)
                        {
                            int sk = t - k;
                            if (sk >= 0 && sk < total) { StagePre(k, sk); act |= 1 << k; }
                        }
                        // the Newton steps of the stages and of the power stage, side by side: their chains do not depend on each other
                        int live = act;
                        for (int it = 0; it < 10 && (live != 0 || pushPull); it++)
                        {
                            if (pushPull && PowerNewtonStep()) pushPull = false;
                            if (it < 6)
                            {
                                for (int k = stages - 1; k >= 0; k--)
                                    if ((live >> k & 1) != 0 && StageNewtonStep(k)) live &= ~(1 << k);
                            }
                            else live = 0;
                        }
                        if (sP >= 0 && !simplePower) buf[sP] = PowerPost();
                        for (int k = stages - 1; k >= 0; k--)
                            if ((act >> k & 1) != 0) StagePost(k, t - k);
                    }
                }
                os.Down(output, c0, m);
                Flush();
                if (!(Math.Abs(vSpk) < 1e6)) Reset();
            }
            double lv = levelLin;
            for (int i = 0; i < n; i++) output[i] = (float)(output[i] * lv);
        }

        // ---- the wavefront's state: what a stage hands the next one, and the per-sample timeline of the supply
        readonly double[] latVs = new double[4], latRo = new double[4];
        readonly double[] tlSlow = new double[MaxBlock], t0Arr = new double[MaxBlock];
        float[] pBuf, pGain;
        int pC0, pLg, pGs0;
        double pComp, pVin0;
        bool pSimple;

        /// <summary>One sample of the supply: the mains, the reservoir, the filters for the output tubes' plates and for the preamp's rails; with <paramref name="idx"/> at least 0, the rail value is kept for that sample.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SupplyTick(int idx)
        {
            SupplyStep(iLoad);
            if (++pentCount >= 8)
            {
                pentCount = 0;
                vg2k = vmP * 0.98;
                pentScale = pent.Scale(vg2k);
                pentKpOverVg2k = pent.Kp / vg2k;
            }
            vmP1 += (vm - vmP1) * powA;
            vmP2 += (vmP1 - vmP2) * powA;
            vmP = vmP2;
            vmSlow1 += (vm - vmSlow1) * slowA;
            vmSlow2 += (vmSlow1 - vmSlow2) * slowA;
            if (idx >= 0) tlSlow[idx] = vmSlow2;
        }

        /// <summary>What a stage's Newton steps work on (set by <see cref="StagePre"/>, read by <see cref="StagePost"/>).</summary>
        struct StageNewton
        {
            public double Ip, Ig, Hk, Vg, Vbe, Rpe, InvG, Rpg, Gm, Gp, Df;
        }

        readonly StageNewton[] sn = new StageNewton[4];

        /// <summary>The first half of a Tube preamp stage for oversampled sample <paramref name="s"/> of the chunk: the rail, the grid node and the coupling network, up to the plate current's first guess.</summary>
        void StagePre(int k, int s)
        {
            ref Pre q = ref st[k];
            double vs, ro, vpPrevRef;
            if (k == 0) { vs = pBuf[s] * pVin0; ro = 0; vpPrevRef = 0; }
            else { vs = latVs[k]; ro = latRo[k]; vpPrevRef = st[k - 1].VpRef; }
            q.Vb1 += ((pSimple ? tlSlow[s] : vmSlow2) * q.SupFrac - q.Vb1) * q.SupA;     // three poles: the rail's 100 Hz ripple does not reach the signal
            q.Vb2 += (q.Vb1 - q.Vb2) * q.SupA;
            q.Vb += (q.Vb2 - q.Vb) * q.SupA;
            double src = vs, rsrc = ro;
            double hc = 0, rt;
            double volume = 0;
            if (k == pGs0)
            {
                int j = pC0 + (s >> pLg);
                volume = pGain[j] * 0.01;     // the Gain knob's 0 to 40 dB as the volume pot: 0.01 (-40 dB) to 1
                if (brightC > 0 && j != brightJ)
                {
                    brightJ = j;
                    double g = Math.Clamp(volume, 1e-4, 0.9999);
                    brightA = T / (T + 2.0 * brightC * volPot * g * (1.0 - g));     // the bilinear one-pole: exact where the pole is far above the audio band too
                }
            }
            if (q.Coupled)
            {
                if (k == pGs0)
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
                if (k == pGs0) src = vs * volume;     // one stage: the volume control is in front of the only grid
            }
            double ig;
            double hci = q.Gci * q.VgPrev + q.IcgPrev;
            double gt = 1.0 / rt;
            double vg = GridNode(src, hc, gt, q.InvRg, 0.0, q.Vk, preGrid, out ig, q.Gci, hci, q.Vg);
            double icg = q.Gci * vg - hci;
            q.VgPrev = vg; q.IcgPrev = icg;
            if (q.Coupled)
            {
                double ic = (src - vg - hc) * gt;
                q.Vc += (ic + q.Ic) * q.InvAc;
                q.Ic = ic;
            }
            q.Vg = vg; q.Ig = ig;
            // the plate: Newton on the plate current, from last sample's value (the old sound depends on these very steps: a stage driven into cut-off takes a few that
            // do not settle, and what they leave is part of the sound)
            ref StageNewton n = ref sn[k];
            n.Ig = ig; n.Vg = vg;
            n.Hk = q.Ak * q.Vk + q.Ick;
            n.InvG = q.InvG;
            // the plate node has a capacitance (the next grid's Miller capacitance and the wiring): a trapezoid companion, so the plate is a Thevenin source
            n.Rpe = q.Rpe;
            n.Vbe = (q.Vb * q.InvRp + q.Gc * q.Hp) * q.Rpe;
            n.Ip = q.Ip;
            n.Rpg = q.Rpe + q.InvG;
            n.Gm = 0; n.Gp = 0; n.Df = 1;
        }

        /// <summary>One Newton step of stage <paramref name="k"/>'s plate current; true when the step was below 0.1 µA.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool StageNewtonStep(int k)
        {
            ref StageNewton n = ref sn[k];
            double ip = n.Ip;
            double vk = (ip + n.Ig + n.Hk) * n.InvG;
            double i0 = triode.Current(n.Vg - vk, n.Vbe - n.Rpe * ip - vk, out double gm, out double gp);
            double fe = ip - i0;
            double df = 1 + gm * n.InvG + gp * n.Rpg;
            double dip = fe / df;
            ip -= dip;
            if (ip < 0) ip = 0;
            else if (ip * n.Rpe > n.Vbe) ip = n.Vbe / n.Rpe;
            n.Ip = ip; n.Gm = gm; n.Gp = gp; n.Df = df;
            return dip < 1e-7 && dip > -1e-7;
        }

        /// <summary>The second half of a stage: what the plate current leaves in the stage's state, and what the stage hands on (or, for the last stage, the preamp's output).</summary>
        void StagePost(int k, int s)
        {
            int stages = nStages;
            ref Pre q = ref st[k];
            ref StageNewton n = ref sn[k];
            double ip = n.Ip, invG = n.InvG, rpe = n.Rpe;
            double vkn = (ip + n.Ig + n.Hk) * invG;
            q.Ick = q.Ak * vkn - n.Hk;
            q.Vk = vkn;
            q.Ip = ip;
            q.Vp = n.Vbe - rpe * ip;
            q.Hp = 2 * q.Vp - q.Hp;       // the next step's history (Vp + i_cap / g)
            q.Ro = rpe * (1 + (n.Gm + n.Gp) * invG) / n.Df;
            double vs = q.Vp;
            double ro = q.Ro;
            if (k < stages - 1)
            {
                if (k == toneAfter)
                {
                    // the tone stack between two stages: this plate's alternating part through the stack, into the next grid
                    double acm = vs - q.VpRef;
                    hpState += hpA * (acm - hpState);
                    vs = q.VpRef + tone.Process(acm - hpState) * pComp;
                    ro = toneRout;
                }
                latVs[k + 1] = vs; latRo[k + 1] = ro;
            }
            else
            {
                // the last plate, coupled to the tone stack: its alternating part
                double ac = vs - q.VpRef;
                if (toneAfter < stages - 1)
                {
                    hpState2 += hpA * (ac - hpState2);
                    t0Arr[s] = ac - hpState2;
                }
                else
                {
                    hpState += hpA * (ac - hpState);
                    t0Arr[s] = tone.Process(ac - hpState) * pComp;
                }
            }
        }

        // the Push-pull stage's Newton steps work on these
        double pwV, pwLo, pwHi, pwSa, pwSb, pwLamBase, pwHT, pwGTot, pwCst, pwVm, pwIa, pwIb, pwPc;

        /// <summary>The power section for one oversampled sample: the preamp's output <paramref name="t0"/> (volts) through the stray low-passes, then the Simple stage or the phase inverter, the output tubes, the transformer and the feedback; returns the sample at the amp's output (before the cabinet), as the oversampled signal.</summary>
        float PowerSample(double t0, double powJ, double pc, double vmPv, double scalev, double kpv, float direct)
        {
            if (simplePower) return PowerSimple(t0, powJ, pc);
            PowerPre(t0, powJ, pc, vmPv, scalev, kpv, direct);
            for (int it = 0; it < 10; it++)
                if (PowerNewtonStep()) break;
            return PowerPost();
        }

        float PowerSimple(double t0, double powJ, double pc)
        {
            toneLp1 += toneLpA * (t0 - toneLp1);
            toneLp2 += toneLpA * (toneLp1 - toneLp2);
            toneLp3 += toneLpA * (toneLp2 - toneLp3);
            // the Simple power stage: the preamp's volts back to the Classic amp's units
            return pw.Process(toneLp3 / simpleVolts, powJ, pc, sagAmtNow);
        }

        /// <summary>The Push-pull stage up to the first Newton step: the stray low-passes, the phase inverter, the output tubes' grids and what is fixed for the sample.</summary>
        void PowerPre(double t0, double powJ, double pc, double vmPv, double scalev, double kpv, float direct)
        {
            toneLp1 += toneLpA * (t0 - toneLp1);
            toneLp2 += toneLpA * (toneLp1 - toneLp2);
            toneLp3 += toneLpA * (toneLp2 - toneLp3);
            double t = toneLp3;
            pwPc = pc;
            // ---- the phase inverter
            double xin = (TestDirect ? direct * 0.5 : t * powJ * cv.PiDrive) - fbSignal;
            double z = xin * piGainOverLimit;
            double vd = cv.PiLimit * z / Math.Sqrt(1.0 + z * z);
            piMil1 += piMilA * (vd - piMil1);
            piMil2 += piMilA * (piMil1 - piMil2);
            piMil += piMilA * (piMil2 - piMil);
            // ---- the output tubes' grids
            {
                double hc1 = vcp1 + icp1 * invAcp;
                vgp1 = GridNode(piMil, hc1, gpG1, gpG2, -cv.Vbias, 0.0, powGrid, out igp1);
                double i1c = (piMil - vgp1 - hc1) * gpG1;
                vcp1 += (i1c + icp1) * invAcp; icp1 = i1c;
                double hc2 = vcp2 + icp2 * invAcp;
                vgp2 = GridNode(-piMil, hc2, gpG1, gpG2, -cv.Vbias, 0.0, powGrid, out igp2);
                double i2c = (-piMil - vgp2 - hc2) * gpG1;
                vcp2 += (i2c + icp2) * invAcp; icp2 = i2c;
            }
            // ---- the plate-to-plate voltage
            double hsp = mx[0] * xs[0] + mx[1] * xs[1] + mx[2] * xs[2] + nx[0] * v2Prev;
            pwLamBase = lamH;
            // the output tubes' grid voltages are fixed for the sample, so the softplus power of each (the knee of its current) is read once; the Newton steps read only the plate's arctangent
            double ga = TubeTables.Output.Eval(pentKpMu + vgp1 * kpv, out _);
            double gb = TubeTables.Output.Eval(pentKpMu + vgp2 * kpv, out _);
            pwSa = scalev * ga; pwSb = scalev * gb;
            pwV = Vpp;
            pwVm = vmPv;
            // the current balance at the primary falls with V everywhere (the tube on the side that V pulls down gives less, the other more, the load takes more), so there is
            // one root, between the rails: Newton's steps, kept inside a bracket that every evaluation narrows, and bisected when one leaves it
            pwLo = -2 * vmPv; pwHi = 2 * vmPv;
            // what does not move with V in the sample's steps: the transformer's secondary (through the turns ratio) and the primary capacitor's companion, and the flux step
            pwHT = 0.5 * T;
            pwGTot = gs * invN * invN + gcap;
            pwCst = gcap * vcapPrev + icapPrev - hsp * invN;
            pwIa = 0; pwIb = 0;
        }

        /// <summary>One Newton step on the plate-to-plate voltage; true when the step was below 2 mV.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool PowerNewtonStep()
        {
            double V = pwV;
            double p1 = pwVm - 0.5 * V, p2 = pwVm + 0.5 * V;
            if (p1 < 0) p1 = 0;
            if (p2 < 0) p2 = 0;
            double at1 = TubeTables.Atan.Eval(p1 * pentInvKvb, out double dat1);
            double at2 = TubeTables.Atan.Eval(p2 * pentInvKvb, out double dat2);
            double ia = pwSa * at1, ib = pwSb * at2;
            double gp1 = pwSa * dat1 * pentInvKvb, gp2 = pwSb * dat2 * pentInvKvb;
            double lam = pwLamBase + pwHT * V;
            double q2 = lam * lam * lamS2inv;
            double imv = lam * invLm * (1 + q2);
            double dim = invLm * (1 + 3 * q2);
            double fe = 0.5 * (ia - ib) - imv - pwGTot * V + pwCst;
            double dfe = -0.25 * (gp1 + gp2) - dim * pwHT - pwGTot;
            // the bracket narrows to V on the side the sign of fe names (as selects: which side is not predictable)
            long vBits = BitConverter.DoubleToInt64Bits(V);
            long loBits = BitConverter.DoubleToInt64Bits(pwLo), hiBits = BitConverter.DoubleToInt64Bits(pwHi);
            bool above = fe > 0;
            pwLo = BitConverter.Int64BitsToDouble(above ? vBits : loBits);
            pwHi = BitConverter.Int64BitsToDouble(above ? hiBits : vBits);
            double vn = V - fe / dfe;
            if (!(vn > pwLo && vn < pwHi)) vn = 0.5 * (pwLo + pwHi);
            double dv = vn - V;
            pwV = vn; pwIa = ia; pwIb = ib;
            return dv < 0.002 && dv > -0.002;
        }

        /// <summary>The Push-pull stage after the Newton steps: the transformer's and the speaker's states, the load on the supply, the feedback; the sample at the amp's output.</summary>
        float PowerPost()
        {
            double V = pwV;
            double lamN = pwLamBase + pwHT * V;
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
            iLoad = (pwIa + pwIb) * 1.12 + 0.006;
            // ---- the feedback to the phase inverter, one sample later
            fbLpP += aP * (vSpk - fbLpP);
            fbLpR += aR * (vSpk - fbLpR);
            double fbRaw = vSpk - presK * (vSpk - fbLpP) - resK * fbLpR;
            fbComp += aC * (fbBetaNow * fbRaw - fbComp);
            fbComp2 += aC * (fbComp - fbComp2);
            fbSignal = fbComp2;
            return tapB.Process(tapA.Process((float)(vSpk * invOutNow * pwPc)));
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
