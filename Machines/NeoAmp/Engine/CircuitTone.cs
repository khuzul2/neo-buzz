#nullable disable
// Neo Amp (docs/specs/neo-amp.md §19): the three tone stacks of the Circuit engine. Each voicing names one of them, where it sits in the chain and its
// own component values (CircuitVoicing). The three are published topologies; the component values are ours:
//
//   ThreeBand  the passive treble-middle-bass network: a capacitor and a pot to the treble wiper, a bass pot, a slope resistor and a mid pot,
//              analysed as a network of resistors and capacitors and discretised: D. T. Yeh and J. O. Smith, DAFx-06 (Montreal, 2006; the title
//              names an amplifier, so it is paraphrased here: the discretisation of a classic passive guitar-amplifier tone stack); and D. T. Yeh,
//              "Digital implementation of musical distortion circuits by analysis and simulation", PhD thesis, Stanford University, 2009. The
//              network is the one of AmpTone.cs (ToneNetwork), with the capacitor scales of the voicing.
//   James      the passive two-knob bass-and-treble network of the kind E. J. James described in "Simple bass and treble controls",
//              Wireless World, 1949: a treble pot that blends a high-passed branch (a capacitor) against a low-passed one, and a bass rheostat that
//              loads the low-passed branch through a capacitor. The nodes are a, b, c:  Ct: in-a,  Rt: a-b (the treble pot's track, its wiper
//              the output),  Rs: in-b,  Rg: b-ground,  Rb: b-c (the bass rheostat),  Cb: c-ground. Output = t Va + (1 - t) Vb.
//   Baxandall  the active negative-feedback bass-and-treble control of P. J. Baxandall, "Negative-feedback tone control", Wireless World, 1952,
//              around an inverting amplifier with a high open-loop gain: the input leg (a resistor and the bass pot's input-side part with a
//              capacitor across it, in parallel with a capacitor and a resistor and the treble pot's input-side part) and the feedback leg (the same
//              on the output side), the pot wipers at the amplifier's virtual earth. H(s) = Yin(s) / Yfb(s) (the inverting sign is not carried).
//
// The digital filters: the polynomials of the network in s' = s / 2π·1 kHz, then the bilinear transform pre-warped to match at 1.5 kHz, in double
// precision. ToneStackReference is a different route to the same responses (complex nodal equations, or the legs' impedances) that the tests compare to.
// No allocation after construction; portable maths only.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    internal enum StackKind { ThreeBand = 0, James = 1, Baxandall = 2 }

    /// <summary>The component values of a voicing's tone stack (ohms, farads).</summary>
    internal sealed class StackValues
    {
        public StackKind Kind;
        /// <summary>After which preamp stage the stack sits (that stage's plate drives it, the next stage's grid follows it); the last stage = just before the power stage.</summary>
        public int After;
        /// <summary>The stack's output resistance seen by the next grid, ohms (when it sits between two stages).</summary>
        public double Rout = 40000;
        /// <summary>ThreeBand: capacitor scales (treble, bass side, mid side).</summary>
        public double[] CapScale = { 1, 1, 1 };
        /// <summary>James: Ct, Rt, Rs, Rg, Rbmax, Cb.</summary>
        public double JCt = 1e-9, JRt = 27e3, JRs = 100e3, JRg = 82e3, JRb = 68e3, JCb = 15e-9;
        /// <summary>Baxandall: the series resistor of the bass section (input and feedback leg alike), the bass pot, the bass capacitors, the treble capacitors, the series resistor of the treble section and the treble pot.</summary>
        public double BR1 = 47e3, BPb = 250e3, BCb = 4.7e-9, BCt = 3.3e-9, BR3 = 3.3e3, BPt = 100e3;

        public bool HasMid => Kind == StackKind.ThreeBand;
    }

    /// <summary>A second-order section from polynomials in s' (ascending powers).</summary>
    internal struct Biquad2
    {
        double b0, b1, b2, a1, a2, s1, s2;

        public void Reset() { s1 = s2 = 0; }

        public void Set(double rate, ReadOnlySpan<double> n, ReadOnlySpan<double> d)
        {
            double wref = 2 * Math.PI * 1500.0;
            double k = wref / PortableMath.Tan(wref / (2 * rate)) / ToneNetwork.Omega0;
            double k2 = k * k;
            double n0 = n[0] + n[1] * k + n[2] * k2, n1 = 2 * n[0] - 2 * n[2] * k2, n2 = n[0] - n[1] * k + n[2] * k2;
            double d0 = d[0] + d[1] * k + d[2] * k2, d1 = 2 * d[0] - 2 * d[2] * k2, d2 = d[0] - d[1] * k + d[2] * k2;
            double inv = 1.0 / d0;
            b0 = n0 * inv; b1 = n1 * inv; b2 = n2 * inv; a1 = d1 * inv; a2 = d2 * inv;
        }

        public double Process(double x)
        {
            double y = b0 * x + s1;
            s1 = b1 * x - a1 * y + s2;
            s2 = b2 * x - a2 * y;
            return y;
        }

        public void Flush()
        {
            if (s1 > -1e-30 && s1 < 1e-30) s1 = 0;
            if (s2 > -1e-30 && s2 < 1e-30) s2 = 0;
        }

        public (double Re, double Im) Response(double hz, double rate)
        {
            double w = 2 * Math.PI * hz / rate;
            double c1 = PortableMath.Cos(w), s1_ = PortableMath.Sin(w), c2 = PortableMath.Cos(2 * w), s2_ = PortableMath.Sin(2 * w);
            double nr = b0 + b1 * c1 + b2 * c2, ni = -(b1 * s1_ + b2 * s2_);
            double dr = 1 + a1 * c1 + a2 * c2, di = -(a1 * s1_ + a2 * s2_);
            double dd = dr * dr + di * di;
            return ((nr * dr + ni * di) / dd, (ni * dr - nr * di) / dd);
        }
    }

    /// <summary>The tone stack of a voicing as a digital filter: coefficients from the knob positions, then run per sample.</summary>
    internal struct CircuitTone
    {
        StackValues v;
        ToneFilter tmb;
        Biquad2 q1, q2;
        double[] num5, den5;

        public StackKind Kind => v == null ? StackKind.ThreeBand : v.Kind;

        public void Configure(StackValues values)
        {
            v = values;
            num5 ??= new double[5]; den5 ??= new double[5];
            tmb.Reset(); q1.Reset(); q2.Reset();
        }

        public void Reset() { tmb.Reset(); q1.Reset(); q2.Reset(); }

        public void Flush() { tmb.Flush(); q1.Flush(); q2.Flush(); }

        // ---- polynomial helpers (ascending powers)

        static void Mul(ReadOnlySpan<double> a, ReadOnlySpan<double> b, Span<double> r)
        {
            // a, b of degree <= 1, r of length 3
            r[0] = a[0] * b[0];
            r[1] = a[0] * b[1] + a[1] * b[0];
            r[2] = a[1] * b[1];
        }

        /// <summary>The bass and treble parts of one leg of the Baxandall network at pot fractions xb, xt (this leg's part of each pot): the admittance's numerator and denominator.</summary>
        static void Leg(StackValues c, double xb, double xt, Span<double> num, Span<double> den)
        {
            double w0 = ToneNetwork.Omega0;
            double pb = xb * c.BPb;
            double tau = pb * c.BCb * w0;
            // the bass part: Y = (1 + s tau) / ((R1 + pb) + s R1 tau)
            Span<double> ab = stackalloc double[2], bb = stackalloc double[2], at = stackalloc double[2], bt = stackalloc double[2];
            ab[0] = 1; ab[1] = tau;
            bb[0] = c.BR1 + pb; bb[1] = c.BR1 * tau;
            // the treble part: Y = s Ct / (1 + s Ct (R3 + xt Pt))
            at[0] = 0; at[1] = c.BCt * w0;
            bt[0] = 1; bt[1] = c.BCt * w0 * (c.BR3 + xt * c.BPt);
            Span<double> p1 = stackalloc double[3], p2 = stackalloc double[3];
            Mul(ab, bt, p1);
            Mul(at, bb, p2);
            for (int i = 0; i < 3; i++) num[i] = p1[i] + p2[i];
            Mul(bb, bt, den);
        }

        static void BaxandallPots(double bass, double treble, out double xb, out double xt)
        {
            xb = Math.Clamp(1.0 - bass, 0.01, 0.99);
            xt = Math.Clamp(1.0 - treble, 0.01, 0.99);
        }

        /// <summary>The James rheostat for the bass knob (0 … 1): the more bass, the lower it is.</summary>
        public static double JamesRheostat(StackValues c, double bass) => Math.Max(c.JRb * (1.0 - Math.Clamp(bass, 0, 1)), 1000.0);

        /// <summary>Sets the coefficients for the knobs (0 … 1) at the sample rate.</summary>
        public void Update(double rate, double bass, double mid, double treble)
        {
            switch (v.Kind)
            {
                case StackKind.ThreeBand:
                    {
                        ToneFilter.Polynomials(bass, mid, treble, v.CapScale, num5, den5);
                        tmb.Set(rate, num5, den5);
                        break;
                    }
                case StackKind.James:
                    {
                        Span<double> num = stackalloc double[3], den = stackalloc double[3];
                        JamesPolynomials(v, bass, treble, num, den);
                        q1.Set(rate, num, den);
                        break;
                    }
                default:
                    {
                        BaxandallPots(bass, treble, out double xb, out double xt);
                        Span<double> ni = stackalloc double[3], di = stackalloc double[3], nf = stackalloc double[3], df = stackalloc double[3];
                        Leg(v, xb, xt, ni, di);
                        Leg(v, 1.0 - xb, 1.0 - xt, nf, df);
                        // H = Yin / Yfb = (Ni Df) / (Di Nf): two sections, Yin * Rbase and Zfb / Rbase
                        for (int i = 0; i < 3; i++) ni[i] *= ToneNetwork.Rbase;
                        for (int i = 0; i < 3; i++) df[i] /= ToneNetwork.Rbase;
                        q1.Set(rate, ni, di);
                        q2.Set(rate, df, nf);
                        break;
                    }
            }
        }

        public double Process(double x)
        {
            switch (v.Kind)
            {
                case StackKind.ThreeBand: return tmb.Process(x);
                case StackKind.James: return q1.Process(x);
                default: return q2.Process(q1.Process(x));
            }
        }

        public double Magnitude(double hz, double rate)
        {
            switch (v.Kind)
            {
                case StackKind.ThreeBand: return tmb.Magnitude(hz, rate);
                case StackKind.James:
                    {
                        var (re, im) = q1.Response(hz, rate);
                        return Math.Sqrt(re * re + im * im);
                    }
                default:
                    {
                        var (r1, i1) = q1.Response(hz, rate);
                        var (r2, i2) = q2.Response(hz, rate);
                        double re = r1 * r2 - i1 * i2, im = r1 * i2 + i1 * r2;
                        return Math.Sqrt(re * re + im * im);
                    }
            }
        }

        public double MagnitudeDb(double hz, double rate)
        {
            double g = Magnitude(hz, rate);
            return g > 1e-12 ? 20.0 * PortableMath.Log10(g) : -240.0;
        }

        // ---- James: the nodal equations of the three unknown nodes as polynomials

        static readonly int[][] Perms3 = { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };
        static readonly int[] Signs3 = { 1, -1, -1, 1, 1, -1 };

        static void JamesPolynomials(StackValues c, double bass, double treble, Span<double> num, Span<double> den)
        {
            double t = Math.Clamp(treble, 0, 1);
            double rb = JamesRheostat(c, bass);
            double w0 = ToneNetwork.Omega0, rbase = ToneNetwork.Rbase;
            Span<double> g = stackalloc double[9], cc = stackalloc double[9], rg = stackalloc double[3], rc = stackalloc double[3];
            g.Clear(); cc.Clear(); rg.Clear(); rc.Clear();
            // nodes: 0 = a, 1 = b, 2 = c; -1 = the input, -2 = ground
            Cap(cc, rc, -1, 0, c.JCt * w0 * rbase);          // Ct: in - a
            Res(g, rg, 0, 1, rbase / c.JRt);                // Rt: a - b
            Res(g, rg, -1, 1, rbase / c.JRs);               // Rs: in - b
            Res(g, rg, 1, -2, rbase / c.JRg);               // Rg: b - ground
            Res(g, rg, 1, 2, rbase / rb);                   // Rb: b - c
            Cap(cc, rc, 2, -2, c.JCb * w0 * rbase);         // Cb: c - ground
            Span<double> d = stackalloc double[4], na = stackalloc double[4], nb = stackalloc double[4];
            Det3(g, cc, rg, rc, -1, d);
            Det3(g, cc, rg, rc, 0, na);
            Det3(g, cc, rg, rc, 1, nb);
            for (int k = 0; k < 3; k++)
            {
                den[k] = d[k];
                num[k] = t * na[k] + (1 - t) * nb[k];
            }
        }

        static void Res(Span<double> g, Span<double> rg, int i, int j, double y)
        {
            if (i >= 0) g[i * 3 + i] += y;
            if (j >= 0) g[j * 3 + j] += y;
            if (i >= 0 && j >= 0) { g[i * 3 + j] -= y; g[j * 3 + i] -= y; }
            if (i == -1 && j >= 0) rg[j] += y;
            if (j == -1 && i >= 0) rg[i] += y;
        }

        static void Cap(Span<double> c, Span<double> rc, int i, int j, double y)
        {
            if (i >= 0) c[i * 3 + i] += y;
            if (j >= 0) c[j * 3 + j] += y;
            if (i >= 0 && j >= 0) { c[i * 3 + j] -= y; c[j * 3 + i] -= y; }
            if (i == -1 && j >= 0) rc[j] += y;
            if (j == -1 && i >= 0) rc[i] += y;
        }

        static void Det3(ReadOnlySpan<double> g, ReadOnlySpan<double> c, ReadOnlySpan<double> rg, ReadOnlySpan<double> rc, int col, Span<double> result)
        {
            result.Clear();
            Span<double> poly = stackalloc double[4];
            for (int p = 0; p < 6; p++)
            {
                var perm = Perms3[p];
                poly.Clear();
                poly[0] = 1;
                int degree = 0;
                for (int r = 0; r < 3; r++)
                {
                    int k = perm[r];
                    double e0, e1;
                    if (k == col) { e0 = rg[r]; e1 = rc[r]; }
                    else { e0 = g[r * 3 + k]; e1 = c[r * 3 + k]; }
                    for (int dd = degree + 1; dd >= 0; dd--)
                    {
                        double vv = poly[dd] * e0;
                        if (dd > 0) vv += poly[dd - 1] * e1;
                        poly[dd] = vv;
                    }
                    degree++;
                }
                double sign = Signs3[p];
                for (int dd = 0; dd < 4; dd++) result[dd] += sign * poly[dd];
            }
        }
    }

    /// <summary>The tone stacks' reference responses: not the polynomials the filters are made of, but the equations solved at jω.</summary>
    internal static class ToneStackReference
    {
        /// <summary>The response (complex) of the stack at <paramref name="hz"/> for the knobs (0 … 1).</summary>
        public static System.Numerics.Complex Response(StackValues c, double hz, double bass, double mid, double treble)
        {
            switch (c.Kind)
            {
                case StackKind.ThreeBand:
                    {
                        var (re, im) = ToneNetwork.Response(hz, bass, mid, treble, c.CapScale);
                        return new System.Numerics.Complex(re, im);
                    }
                case StackKind.James: return James(c, hz, bass, treble);
                default: return Baxandall(c, hz, bass, treble);
            }
        }

        public static double ResponseDb(StackValues c, double hz, double bass, double mid, double treble)
        {
            double m = Response(c, hz, bass, mid, treble).Magnitude;
            return m > 1e-12 ? 20.0 * PortableMath.Log10(m) : -240.0;
        }

        static System.Numerics.Complex Baxandall(StackValues c, double hz, double bass, double treble)
        {
            double xb = Math.Clamp(1.0 - bass, 0.01, 0.99), xt = Math.Clamp(1.0 - treble, 0.01, 0.99);
            var s = new System.Numerics.Complex(0, 2 * Math.PI * hz);
            System.Numerics.Complex one = 1;
            // a pot part with the bass capacitor across it, and the treble leg
            System.Numerics.Complex Zp(double part) => one / (one / part + s * c.BCb);
            System.Numerics.Complex yin = one / (c.BR1 + Zp(xb * c.BPb)) + one / (one / (s * c.BCt) + c.BR3 + xt * c.BPt);
            System.Numerics.Complex yfb = one / (c.BR1 + Zp((1 - xb) * c.BPb)) + one / (one / (s * c.BCt) + c.BR3 + (1 - xt) * c.BPt);
            return yin / yfb;
        }

        static System.Numerics.Complex James(StackValues c, double hz, double bass, double treble)
        {
            double t = Math.Clamp(treble, 0, 1);
            double rb = CircuitTone.JamesRheostat(c, bass);
            var s = new System.Numerics.Complex(0, 2 * Math.PI * hz);
            // unknown nodes a, b, c; the input is 1 V
            var y = new System.Numerics.Complex[3, 3];
            var rhs = new System.Numerics.Complex[3];
            System.Numerics.Complex yct = s * c.JCt, yrt = 1.0 / c.JRt, yrs = 1.0 / c.JRs, yrg = 1.0 / c.JRg, yrb = 1.0 / rb, ycb = s * c.JCb;
            y[0, 0] += yct; rhs[0] += yct;                                        // Ct: in-a
            y[0, 0] += yrt; y[1, 1] += yrt; y[0, 1] -= yrt; y[1, 0] -= yrt;       // Rt: a-b
            y[1, 1] += yrs; rhs[1] += yrs;                                        // Rs: in-b
            y[1, 1] += yrg;                                                       // Rg: b-ground
            y[1, 1] += yrb; y[2, 2] += yrb; y[1, 2] -= yrb; y[2, 1] -= yrb;       // Rb: b-c
            y[2, 2] += ycb;                                                       // Cb: c-ground
            for (int col = 0; col < 3; col++)
            {
                int piv = col;
                for (int r = col + 1; r < 3; r++) if (y[r, col].Magnitude > y[piv, col].Magnitude) piv = r;
                if (piv != col)
                {
                    for (int k = 0; k < 3; k++) (y[col, k], y[piv, k]) = (y[piv, k], y[col, k]);
                    (rhs[col], rhs[piv]) = (rhs[piv], rhs[col]);
                }
                for (int r = col + 1; r < 3; r++)
                {
                    var f = y[r, col] / y[col, col];
                    for (int k = col; k < 3; k++) y[r, k] -= f * y[col, k];
                    rhs[r] -= f * rhs[col];
                }
            }
            var x = new System.Numerics.Complex[3];
            for (int r = 2; r >= 0; r--)
            {
                var sum = rhs[r];
                for (int k = r + 1; k < 3; k++) sum -= y[r, k] * x[k];
                x[r] = sum / y[r, r];
            }
            return t * x[0] + (1 - t) * x[1];
        }
    }
}
