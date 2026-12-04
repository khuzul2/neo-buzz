#nullable disable
// Neo Amp (docs/specs/neo-amp.md §18, the Circuit engine): the vacuum tubes. Our own implementation of published models:
//
//   triode    Koren, "Improved vacuum tube models for SPICE simulations", Glass Audio 8(5), 1996: the plate current
//               Ip = 2 / Kg1 * (Vpk / Kp)^Ex * g(u)^Ex,  u = Kp (1 / mu + Vgk / sqrt(Kvb + Vpk^2)),  g(u) = ln(1 + e^u)
//             (the softplus is the model's smooth knee between cut-off and conduction);
//   pentode   the same paper's pentode and beam tetrode:  Ip = 2 / Kg1 * (Vg2k / Kp)^Ex * g(u)^Ex * atan(Vpk / Kvb),  u = Kp (1 / mu + Vgk / Vg2k);
//   grid      the grid current of a grid driven above the cathode, a softplus power law after Dempwolf and Zölzer, "A physically-motivated
//             triode model for circuit simulations", DAFx-11, Paris, 2011:  Ig = Gg (g(Cg Vgk) / Cg)^xi.
//
// The constants of the 12AX7 (mu 100, Ex 1.4, Kg1 1060, Kp 600, Kvb 300) and of two output tubes (a pentode with mu 11, Ex 1.35, Kg1 1650, Kp 60,
// Kvb 24 and a beam tetrode with mu 8.7, Ex 1.35, Kg1 1460, Kp 48, Kvb 12) are the published fits of Koren's paper to the makers' curves; they
// are numbers in a paper, not a table of any product. The grid-current constants are ours.
//
// The powers and the softplus are tabulated off the audio thread (cubic Hermite on a uniform grid with the analytic slope at every node, so the
// curve and its first derivative are continuous: a Newton step and the sound see no kinks); the audio thread only interpolates.
// Allocation-free after construction; portable maths only.

using System;
using System.Runtime.CompilerServices;
using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    /// <summary>One cell of a <see cref="HermiteTable"/>: the cubic through its two nodes, as a polynomial in the position f (0 … 1) inside the cell.</summary>
    internal struct HermiteCell
    {
        public double A0, A1, A2, A3;
    }

    /// <summary>A function tabulated with its slope on a uniform grid and read by cubic Hermite interpolation (each cell kept as its polynomial: four multiply-adds a value, three a slope).</summary>
    internal sealed class HermiteTable
    {
        readonly double lo, hi, step, inv;
        readonly HermiteCell[] cells;
        readonly double endSlope0, endSlopeN, endValue0, endValueN;
        readonly Func<double, double> tail;
        readonly Func<double, double> tailSlope;

        public HermiteTable(double lo, double hi, double step, Func<double, double> f, Func<double, double> df, Func<double, double> tailF = null, Func<double, double> tailDf = null)
        {
            this.lo = lo; this.hi = hi; this.step = step; inv = 1.0 / step;
            int n = (int)Math.Round((hi - lo) / step) + 2;
            var y = new double[n];
            var m = new double[n];
            for (int i = 0; i < n; i++)
            {
                double x = lo + i * step;
                y[i] = f(x);
                m[i] = df(x);
            }
            cells = new HermiteCell[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                double y0 = y[i], y1 = y[i + 1], m0 = m[i] * step, m1 = m[i + 1] * step;
                cells[i] = new HermiteCell { A0 = y0, A1 = m0, A2 = -3 * y0 + 3 * y1 - 2 * m0 - m1, A3 = 2 * y0 - 2 * y1 + m0 + m1 };
            }
            endSlope0 = m[0]; endValue0 = y[0];
            endSlopeN = m[n - 2]; endValueN = y[n - 2];
            tail = tailF; tailSlope = tailDf;
        }

        /// <summary>The value and the slope at <paramref name="x"/>; outside the grid, the tail functions (or the end values).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Eval(double x, out double slope)
        {
            if (x <= lo)
            {
                slope = endSlope0;
                return endValue0 + endSlope0 * (x - lo);
            }
            if (x >= hi) return Tail(x, out slope);
            double t = (x - lo) * inv;
            int i = (int)t;
            double f = t - i;
            ref readonly HermiteCell c = ref cells[i];
            double f2 = f * f;
            slope = ((c.A1 + 2 * f * c.A2) + 3 * f2 * c.A3) * inv;
            return (c.A0 + f * c.A1) + f2 * (c.A2 + f * c.A3);
        }

        double Tail(double x, out double slope)
        {
            if (tail != null) { slope = tailSlope(x); return tail(x); }
            slope = endSlopeN;
            return endValueN + slope * (x - hi);
        }
    }

    /// <summary>The softplus raised to a power, g(u)^p, with g(u) = ln(1 + e^u): the knee of a tube's current (and of its grid current).</summary>
    internal sealed class SoftplusPower
    {
        public readonly double P;
        readonly HermiteTable table;

        public SoftplusPower(double p)
        {
            P = p;
            table = new HermiteTable(-60, 140, 1.0 / 32, u => Value(u, p), u => Slope(u, p),
                u => PortableMath.Pow(u, p), u => p * PortableMath.Pow(u, p - 1));
        }

        static double Softplus(double u) => u > 30 ? u + PortableMath.Log1p(PortableMath.Exp(-u)) : PortableMath.Log1p(PortableMath.Exp(u));

        static double Value(double u, double p) => PortableMath.Pow(Softplus(u), p);

        static double Slope(double u, double p)
        {
            double g = Softplus(u);
            double sig = u > 0 ? 1.0 / (1.0 + PortableMath.Exp(-u)) : PortableMath.Exp(u) / (1.0 + PortableMath.Exp(u));
            return p * PortableMath.Pow(g, p - 1) * sig;
        }

        /// <summary>g(u)^p and its slope.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Eval(double u, out double slope)
        {
            if (u < -60) { slope = 0; return 0; }
            return table.Eval(u, out slope);
        }
    }

    /// <summary>The shared tables (built once, off the audio thread, by <see cref="Ensure"/>).</summary>
    internal static class TubeTables
    {
        public static readonly SoftplusPower Triode;     // exponent 1.4
        public static readonly SoftplusPower Output;     // exponent 1.35
        public static readonly SoftplusPower Grid;       // exponent 1.5
        /// <summary>V^1.4 for the triode's plate voltage, 0 … 1000 V.</summary>
        public static readonly HermiteTable PlatePower14;
        /// <summary>atan(x), 0 … 60.</summary>
        public static readonly HermiteTable Atan;

        static TubeTables()
        {
            Triode = new SoftplusPower(1.4);
            Output = new SoftplusPower(1.35);
            Grid = new SoftplusPower(1.5);
            PlatePower14 = new HermiteTable(0, 1000, 0.25, v => v <= 0 ? 0 : PortableMath.Pow(v, 1.4), v => v <= 0 ? 0 : 1.4 * PortableMath.Pow(v, 0.4),
                v => PortableMath.Pow(v, 1.4), v => 1.4 * PortableMath.Pow(v, 0.4));
            Atan = new HermiteTable(0, 60, 1.0 / 64, x => PortableMath.Atan(x), x => 1.0 / (1.0 + x * x),
                x => 0.5 * Math.PI - 1.0 / x, x => 1.0 / (1.0 + x * x));
        }

        /// <summary>Forces the tables to be built (call from a thread that may allocate).</summary>
        public static void Ensure() { }
    }

    /// <summary>A triode (Koren), with its constants.</summary>
    internal readonly struct Triode
    {
        public readonly double Mu, Kp, Kvb, Kg1, Ex;
        readonly double invMu, c;

        public Triode(double mu, double kp, double kvb, double kg1, double ex = 1.4)
        {
            Mu = mu; Kp = kp; Kvb = kvb; Kg1 = kg1; Ex = ex;
            invMu = 1.0 / mu;
            c = 2.0 / kg1 / PortableMath.Pow(kp, ex);
        }

        /// <summary>The 12AX7: the preamp triode.</summary>
        public static readonly Triode T12AX7 = new Triode(100, 600, 300, 1060, 1.4);

        /// <summary>The plate current, amps (zero at and below the cathode's voltage), with ∂/∂Vgk and ∂/∂Vpk.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Current(double vgk, double vpk, out double gm, out double gp)
        {
            if (vpk <= 0.05) { vpk = 0.05; }
            double r = 1.0 / Math.Sqrt(Kvb + vpk * vpk);
            double u = Kp * (invMu + vgk * r);
            double g = TubeTables.Triode.Eval(u, out double dg);
            double p = TubeTables.PlatePower14.Eval(vpk, out double dp);
            double ip = c * p * g;
            gm = c * p * dg * Kp * r;
            gp = c * (dp * g + p * dg * Kp * vgk * (-vpk * r * r * r));
            if (gp < 0) gp = 0;
            return ip;
        }
    }

    /// <summary>A pentode or beam tetrode (Koren), with its constants.</summary>
    internal readonly struct Pentode
    {
        public readonly double Mu, Kp, Kvb, Kg1, Ex;
        readonly double invMu;

        public Pentode(double mu, double kp, double kvb, double kg1, double ex = 1.35)
        {
            Mu = mu; Kp = kp; Kvb = kvb; Kg1 = kg1; Ex = ex;
            invMu = 1.0 / mu;
        }

        /// <summary>The scale 2 / Kg1 (Vg2k / Kp)^Ex for a screen voltage (changes slowly: the caller refreshes it every few samples).</summary>
        public double Scale(double vg2k) => 2.0 / Kg1 * PortableMath.Pow(Math.Max(vg2k, 1.0) / Kp, Ex);

        /// <summary>The plate current for a screen scale from <see cref="Scale"/>, with the slopes.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Current(double vgk, double vpk, double vg2k, double scale, out double gm, out double gp)
        {
            if (vpk < 0) vpk = 0;
            double u = Kp * (invMu + vgk / vg2k);
            double g = TubeTables.Output.Eval(u, out double dg);
            double x = vpk / Kvb;
            double at = TubeTables.Atan.Eval(x, out double dat);
            double ip = scale * g * at;
            gm = scale * dg * (Kp / vg2k) * at;
            gp = scale * g * dat / Kvb;
            return ip;
        }
    }

    /// <summary>The grid current of a tube whose grid goes above its cathode: Ig = Gg (g(Cg Vgk) / Cg)^1.5.</summary>
    internal readonly struct GridCurrent
    {
        readonly double scale, cg;

        public GridCurrent(double gg, double cg)
        {
            this.cg = cg;
            scale = gg / PortableMath.Pow(cg, 1.5);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Current(double vgk, out double slope)
        {
            double u = cg * vgk;
            if (u < -40) { slope = 0; return 0; }
            double g = TubeTables.Grid.Eval(u, out double dg);
            slope = scale * dg * cg;
            return scale * g;
        }
    }
}
