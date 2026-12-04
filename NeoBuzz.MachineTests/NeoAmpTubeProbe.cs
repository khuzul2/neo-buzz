using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>The Tube preamp's probes: a core configured with a Tube setting, a sine in, a plate voltage out per sample.</summary>
    internal static class TubeProbe
    {
        public static CircuitCore Core(int voicing, TubeSetting t, int factor = 4, int rate = Rate)
        {
            var c = new CircuitCore();
            c.Configure(voicing, factor, rate, 3, new CoreSetup(false, false, t));
            return c;
        }

        /// <summary>A sine of <paramref name="amp"/> (1.0 = the voicing's input volts) at 48000 / <paramref name="period"/> Hz through the Tube preamp at the Gain knob's <paramref name="gainDb"/>; the plate voltage (minus its rest value) of stage <paramref name="stage"/> over <paramref name="cycles"/> whole cycles after the settling.</summary>
        public static double[] Plate(CircuitCore c, TubeSetting t, int period, double amp, double gainDb, int stage, int cycles = 40, double settle = 0.4, double sag = 0.0, int rate = Rate) =>
            Series(c, t, period, amp, gainDb, cycles, settle, sag, rate, k => k.PlateNow(stage))[0];

        /// <summary>Several readings of the core after each input sample, over <paramref name="cycles"/> whole cycles after the settling.</summary>
        public static double[][] Series(CircuitCore c, TubeSetting t, int period, double amp, double gainDb, int cycles, double settle, double sag, params Func<CircuitCore, double>[] reads) =>
            Series(c, t, period, amp, gainDb, cycles, settle, sag, Rate, reads);

        public static double[][] Series(CircuitCore c, TubeSetting t, int period, double amp, double gainDb, int cycles, double settle, double sag, int rate, params Func<CircuitCore, double>[] reads)
        {
            var gain = new float[1]; var power = new float[1];
            gain[0] = (float)DspMath.DbToGain(gainDb); power[0] = 1f;
            var s = new AmpSettings { Bass = 0.5, Mid = 0.5, Treble = 0.5, Sag = sag, Presence = 0.4, Resonance = 0.3, Speaker = c.Speaker };
            s.TubeBias = t.Bias; s.TubeSupply = t.Supply; s.TubeCoupling = t.Coupling; s.TubeCut = t.Cut;
            var inb = new float[1]; var outb = new float[1];
            int pre = (int)(settle * rate / period) * period;
            var y = new double[reads.Length][];
            for (int r = 0; r < y.Length; r++) y[r] = new double[cycles * period];
            for (int i = 0; i < pre + cycles * period; i++)
            {
                inb[0] = (float)(amp * Math.Sin(2 * Math.PI * i / period));
                c.Process(inb, outb, 1, s, gain, power, Math.Clamp(gainDb / 40, 0, 1));
                if (i >= pre) for (int r = 0; r < y.Length; r++) y[r][i - pre] = reads[r](c);
            }
            return y;
        }

        /// <summary>Amplitude of harmonic h of a signal that holds whole cycles of period samples (lock-in).</summary>
        public static double Harm(double[] y, int period, int h)
        {
            double re = 0, im = 0;
            for (int i = 0; i < y.Length; i++) { double a = 2 * Math.PI * h * i / period; re += y[i] * Math.Cos(a); im += y[i] * Math.Sin(a); }
            return 2 * Math.Sqrt(re * re + im * im) / y.Length;
        }

        /// <summary>
        /// The plate's amplitude (volts) at <paramref name="fHz"/> of a small sine of <paramref name="amp"/> through the first stage, measured over <paramref name="n"/> samples that hold a whole number of its cycles
        /// (the frequency is rounded to a multiple of rate / n); returns the frequency actually used.
        /// </summary>
        public static (double Hz, double Amp) PlateAt(CircuitCore c, TubeSetting t, double fHz, int rate, double amp, double gainDb, int n = 19200, int settle = 9600)
        {
            int cycles = Math.Max(1, (int)Math.Round(fHz * n / rate));
            var gain = new float[1]; var power = new float[1];
            gain[0] = (float)DspMath.DbToGain(gainDb); power[0] = 1f;
            var s = new AmpSettings { Bass = 0.5, Mid = 0.5, Treble = 0.5, Sag = 0, Presence = 0.4, Resonance = 0.3, Speaker = c.Speaker };
            s.TubeBias = t.Bias; s.TubeSupply = t.Supply; s.TubeCoupling = t.Coupling; s.TubeCut = t.Cut;
            var inb = new float[1]; var outb = new float[1];
            double re = 0, im = 0;
            for (int i = 0; i < settle + n; i++)
            {
                inb[0] = (float)(amp * Math.Sin(2 * Math.PI * cycles * i / n));
                c.Process(inb, outb, 1, s, gain, power, Math.Clamp(gainDb / 40, 0, 1));
                if (i >= settle)
                {
                    double v = c.PlateNow(0), a = 2 * Math.PI * cycles * (i - settle) / n;
                    re += v * Math.Cos(a); im += v * Math.Sin(a);
                }
            }
            return ((double)cycles * rate / n, 2 * Math.Sqrt(re * re + im * im) / n);
        }

        public static double Dc(double[] y) => y.Average();
        public static double Db(double x) => 20 * Math.Log10(x + 1e-30);
        public static double Thd(double[] y, int period) { double f = Harm(y, period, 1), s = 0; for (int h = 2; h <= 9; h++) { double a = Harm(y, period, h); s += a * a; } return Math.Sqrt(s) / f; }
    }
}
