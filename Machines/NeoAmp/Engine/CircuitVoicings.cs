#nullable disable
// Neo Amp (docs/specs/neo-amp.md §18): the eight voicings as circuits. A voicing here is a list of component values: for each triode stage its
// plate load, cathode resistor and bypass capacitor, the coupling capacitor and grid leak in front of it and the supply node it hangs on; then
// the power stage (the output tubes, their bias, the phase inverter's gain, the output transformer, the amount of negative feedback and the
// supply). The numbers of the Classic voicings (number of stages, how hard they are driven, how tight the lows are, how much the power stage
// is driven, Presence and Resonance corners) are kept where a circuit has a place for them: a stage's cathode bypass sets how much bass it
// amplifies, its coupling capacitor and grid leak how it blocks; the Presence corner is where the feedback shunt acts, the Resonance corner
// where the low shunt acts.

using System;

namespace NeoBuzz.Amp
{
    internal sealed class CircuitVoicing
    {
        public int Stages;
        /// <summary>Plate load, cathode resistor (ohms) and cathode bypass capacitor (farads, 0 = none) of each stage.</summary>
        public double[] Rp, Rk, Ck;
        /// <summary>The capacitor coupling the previous stage's plate to this stage's grid (farads; unused for stage 0) and this grid's leak (ohms).</summary>
        public double[] Cc, Rg;
        /// <summary>The grid stopper in front of each stage's grid, ohms, and the triodes' knee (Koren's Kp: lower is softer) and the grid current's knee (Cg: lower is softer).</summary>
        public double[] Rstop;
        public double Kp = 600, GridCg = 12;
        /// <summary>The 12AX7's grid-cathode and grid-plate capacitances, farads (the stage's input capacitance is Cgk + Cgp (1 + the stage's gain) + the wiring), and the wiring's.</summary>
        public double Cgk = 1.6e-12, Cgp = 1.7e-12, CStray = 5e-12;
        /// <summary>The tone stack: its topology, place and component values.</summary>
        public StackValues Stack;
        /// <summary>The bright capacitor across the volume control (farads, 0 = none) and the volume pot's resistance.</summary>
        public double BrightCap, VolumePot = 500e3;
        /// <summary>The supply node of each stage: its share of the main rail and the time constant of its RC filter, seconds.</summary>
        public double[] SupFrac, SupTau;
        /// <summary>The volts one full-scale input sample stands for (the pickup's output at its loudest).</summary>
        public double InputVolts = 0.25;

        // ---- the power stage
        public Pentode Tube;
        /// <summary>The main rail at rest, volts; the output tubes' (negative) grid bias, volts; how many volts the rectifier would give unloaded.</summary>
        public double Vmain, Vbias;
        /// <summary>The phase inverter: the voltage gain from its grid to one plate, and the plate swing it cannot pass (volts).</summary>
        public double PiGain = 22, PiLimit = 85;
        /// <summary>The corner of each of the three poles at the phase inverter's output: its plate resistance against the output tubes' grid capacitance (their Miller capacitance with the stage's gain), Hz.</summary>
        public double PiHz = 14000;
        /// <summary>The phase inverter's output resistance, the output tubes' coupling capacitor and grid leak.</summary>
        public double PiRo = 40000, PowerCc = 22e-9, PowerRg = 220000, PowerStop = 1500;
        /// <summary>The output transformer: turns ratio (primary plate-to-plate over secondary, volts), magnetising inductance (henries), the flux where its core starts to saturate (weber-turns), the primary's resistance, the leakage inductance referred to the secondary, the secondary's resistance.</summary>
        public double TurnsRatio = 22.4, Lm = 25, FluxSat = 6, Rpri = 80, LeakSec = 8e-5, RwSec = 0.45;
        /// <summary>Negative feedback from the speaker terminals to the phase inverter: the share of the speaker voltage fed back.</summary>
        public double Feedback = 0.08;
        /// <summary>The capacitance across the whole primary (winding and tube capacitances), farads.</summary>
        public double PrimaryCap = 0;
        /// <summary>The supply: reservoir capacitor (farads), the stiffest and softest source resistance (ohms).</summary>
        public double Reservoir = 150e-6, RsMin = 12, RsMax = 380;
        /// <summary>Volts of speaker voltage that stand for full scale, and the amp's level in dB (so the voicings sit at the loudness of Classic).</summary>
        public double OutVolts = 26, LevelDb;
        /// <summary>The gain from the tone stack's output (volts, after its makeup) to the phase inverter's grid at Master 60 %.</summary>
        public double PiDrive = 0.05;

        static double[] A(params double[] v) => v;

        static readonly double[] GuitarCaps = { 1.0, 1.0, 1.0 };
        static readonly double[] BassCaps = { 2.5, 2.5, 3.0 };

        static readonly double[] Frac = { 0.60, 0.53, 0.47, 0.42 };
        static readonly double[] Tau = { 1.2, 1.0, 0.8, 0.6 };

        static CircuitVoicing Make(int stages, double[] rk, double[] ck, double[] cc, double rg, Pentode tube, double vmain, double vbias)
        {
            var v = new CircuitVoicing
            {
                Stages = stages,
                Rp = new double[4], Rk = new double[4], Ck = new double[4], Cc = new double[4], Rg = new double[4], Rstop = A(68000, 68000, 68000, 68000),
                Stack = new StackValues(),
                SupFrac = (double[])Frac.Clone(), SupTau = (double[])Tau.Clone(),
                Tube = tube, Vmain = vmain, Vbias = vbias,
                PiLimit = 1.12 * vbias,
            };
            for (int k = 0; k < 4; k++)
            {
                v.Rp[k] = 100000;
                v.Rk[k] = rk[k]; v.Ck[k] = ck[k]; v.Cc[k] = cc[k]; v.Rg[k] = rg;
            }
            return v;
        }

        static readonly Pentode El34 = new Pentode(11, 60, 24, 1650, 1.35);
        static readonly Pentode Beam6L6 = new Pentode(8.7, 48, 12, 1460, 1.35);

        public static readonly CircuitVoicing[] All = Build();

        static StackValues ThreeBand(int after, double[] caps, double rout = 40000) => new StackValues { Kind = StackKind.ThreeBand, After = after, CapScale = caps, Rout = rout };

        static CircuitVoicing[] Build()
        {
            var all = new CircuitVoicing[8];
            // 0 Clean: two stages, the second unbypassed (a recovery stage); a stiff supply, a lot of negative feedback. The active bass-and-treble control after the
            // last stage; a small bright capacitor.
            all[0] = Make(2, A(1500, 2700, 0, 0), A(25e-6, 0, 0, 0), A(0, 22e-9, 0, 0), 470000, Beam6L6, 440, 36);
            all[0].Feedback = 0.11; all[0].RsMax = 260; all[0].InputVolts = 0.5; all[0].LevelDb = 8.2;
            all[0].Kp = 400; all[0].GridCg = 8; all[0].Rstop = A(68000, 68000, 0, 0);
            all[0].Stack = new StackValues { Kind = StackKind.Baxandall, After = 1, Rout = 10000, BCb = 4.7e-9, BCt = 3.3e-9 };
            all[0].BrightCap = 68e-12; all[0].PiHz = 10000;
            // 1 Bright clean: a smaller bypass on the first stage (less bass gain, a brighter amp), a bit less feedback. The passive two-knob control between the stages;
            // a large bright capacitor.
            all[1] = Make(2, A(1500, 2700, 0, 0), A(2.2e-6, 0, 0, 0), A(0, 15e-9, 0, 0), 470000, Beam6L6, 440, 36);
            all[1].Feedback = 0.10; all[1].LevelDb = 3.1; all[1].RsMax = 240; all[1].InputVolts = 0.8;
            all[1].Kp = 400; all[1].GridCg = 8; all[1].Rstop = A(220000, 150000, 0, 0);
            all[1].Stack = new StackValues { Kind = StackKind.James, After = 0, Rout = 30000 };
            all[1].BrightCap = 68e-12; all[1].PiHz = 3200;
            // 2 Crunch: three stages, tighter coupling. The three-band stack between the second and third stage.
            all[2] = Make(3, A(1500, 1500, 2700, 0), A(25e-6, 4.7e-6, 0, 0), A(0, 22e-9, 15e-9, 0), 470000, El34, 430, 31);
            all[2].Feedback = 0.08; all[2].RsMax = 300; all[2].LevelDb = -12.9;
            all[2].Kp = 300; all[2].GridCg = 6; all[2].Rstop = A(68000, 100000, 100000, 0);
            all[2].Stack = ThreeBand(1, GuitarCaps);
            all[2].BrightCap = 47e-12; all[2].PiHz = 5000;
            // 3 Classic rock: three stages, hotter, a softer supply and less feedback. The stack between the second and third stage.
            all[3] = Make(3, A(1500, 1500, 2200, 0), A(25e-6, 10e-6, 0.68e-6, 0), A(0, 15e-9, 10e-9, 0), 470000, El34, 430, 31);
            all[3].Feedback = 0.06; all[3].RsMax = 380; all[3].LevelDb = -12.6;
            all[3].Kp = 300; all[3].GridCg = 6; all[3].Rstop = A(68000, 120000, 150000, 0); all[3].Cc[1] = 10e-9; all[3].Cc[2] = 6.8e-9; all[3].PiHz = 7000;
            all[3].Stack = ThreeBand(1, GuitarCaps);
            // 4 Lead: four stages. The stack between the second and third stage.
            all[4] = Make(4, A(1500, 1500, 1800, 2700), A(25e-6, 10e-6, 2.2e-6, 0.68e-6), A(0, 15e-9, 10e-9, 10e-9), 470000, El34, 430, 31);
            all[4].Feedback = 0.06; all[4].RsMax = 340; all[4].LevelDb = -11.0;
            all[4].Kp = 200; all[4].GridCg = 4; all[4].Rstop = A(68000, 120000, 180000, 220000); all[4].Cc[1] = 6.8e-9; all[4].Cc[2] = 4.7e-9; all[4].Cc[3] = 3.3e-9; all[4].PiHz = 6500;
            all[4].Stack = ThreeBand(1, GuitarCaps);
            // 5 High gain: four stages, tight lows (small bypasses and couplings), a stiff-ish supply. The stack between the second and third stage.
            all[5] = Make(4, A(1800, 1500, 1500, 2700), A(1.5e-6, 1.0e-6, 0.68e-6, 0.47e-6), A(0, 6.8e-9, 4.7e-9, 4.7e-9), 470000, Beam6L6, 450, 38);
            all[5].Feedback = 0.07; all[5].RsMax = 220; all[5].InputVolts = 0.18; all[5].LevelDb = -17.2;
            all[5].Kp = 150; all[5].GridCg = 3; all[5].Rstop = A(68000, 150000, 220000, 330000); all[5].PiHz = 6000;
            all[5].Stack = ThreeBand(1, GuitarCaps);
            // 6 Bass clean: two stages with big couplings and bypasses (the lows pass), a stiff supply. The active control after the last stage.
            all[6] = Make(2, A(1500, 2700, 0, 0), A(47e-6, 0, 0, 0), A(0, 47e-9, 0, 0), 470000, Beam6L6, 450, 38);
            all[6].Feedback = 0.09; all[6].RsMax = 220; all[6].InputVolts = 1.6; all[6].LevelDb = 3.1; all[6].Lm = 40; all[6].FluxSat = 12;
            all[6].Kp = 400; all[6].GridCg = 8; all[6].Rstop = A(68000, 68000, 0, 0);
            all[6].Stack = new StackValues { Kind = StackKind.Baxandall, After = 1, Rout = 10000, BCb = 10e-9, BCt = 2.2e-9, BPb = 120e3 }; all[6].PiHz = 12000;
            // 7 Bass drive: three stages. The three-band stack with the bass amp's larger capacitors between the second and third stage.
            all[7] = Make(3, A(1500, 1500, 2700, 0), A(47e-6, 22e-6, 0, 0), A(0, 47e-9, 33e-9, 0), 470000, Beam6L6, 450, 38);
            all[7].Feedback = 0.07; all[7].RsMax = 320; all[7].LevelDb = -7.1; all[7].Lm = 40; all[7].FluxSat = 12;
            all[7].Kp = 300; all[7].GridCg = 6; all[7].Rstop = A(150000, 150000, 100000, 0); all[7].PiHz = 2800;
            all[7].Stack = ThreeBand(2, BassCaps);
            return all;
        }
    }
}
