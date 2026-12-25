#nullable disable
// Neo Tune's interpolator (docs/specs/neo-tune.md section 11.3): a 16-tap Kaiser-windowed sinc on a table of 256 fractional phases with
// a linear blend between neighbouring phases, every row normalised to a gain of exactly 1 at DC. The cubic it replaces lost about
// 1 dB above 5 kHz (the lead's listening measurements of NT1); this one is flat to within 0.05 dB up to 0.40 of the sample rate
// (measured in NeoBuzz.MachineTests, TuneTests). At a whole-sample position the row is a unit impulse: the sample as it is.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using NeoBuzz.Dsp;

namespace NeoBuzz.Tune
{
    internal static class TuneSinc
    {
        public const int Taps = 16, Half = 8, Phases = 256;
        /// <summary>(Phases + 2) rows of <see cref="Taps"/> coefficients; row p is the kernel for a position p / Phases past the sample; tap k reads the sample k - 7 from it.</summary>
        public static readonly float[] Table = Build();

        /// <summary>16-tap sinc dot product at neighbouring phase rows <paramref name="b0"/> and <paramref name="b1"/>, linearly blended by <paramref name="u"/>, with deterministic left-to-right reduction order.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Interp16(ref float ringRef, int idx, int b0, int b1, float u)
        {
            ref float tabRef = ref MemoryMarshal.GetArrayDataReference(Table);
            nuint xi = (nuint)idx, t0 = (nuint)b0, t1 = (nuint)b1;
            Vector128<float> x0 = Vector128.LoadUnsafe(ref ringRef, xi);
            Vector128<float> x1 = Vector128.LoadUnsafe(ref ringRef, xi + 4);
            Vector128<float> x2 = Vector128.LoadUnsafe(ref ringRef, xi + 8);
            Vector128<float> x3 = Vector128.LoadUnsafe(ref ringRef, xi + 12);

            float s0 = Sum16(
                Vector128.LoadUnsafe(ref tabRef, t0) * x0,
                Vector128.LoadUnsafe(ref tabRef, t0 + 4) * x1,
                Vector128.LoadUnsafe(ref tabRef, t0 + 8) * x2,
                Vector128.LoadUnsafe(ref tabRef, t0 + 12) * x3);
            float s1 = Sum16(
                Vector128.LoadUnsafe(ref tabRef, t1) * x0,
                Vector128.LoadUnsafe(ref tabRef, t1 + 4) * x1,
                Vector128.LoadUnsafe(ref tabRef, t1 + 8) * x2,
                Vector128.LoadUnsafe(ref tabRef, t1 + 12) * x3);
            return s0 + u * (s1 - s0);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float Sum16(Vector128<float> v0, Vector128<float> v1, Vector128<float> v2, Vector128<float> v3)
        {
            float s = 0f;
            s += v0.GetElement(0); s += v0.GetElement(1); s += v0.GetElement(2); s += v0.GetElement(3);
            s += v1.GetElement(0); s += v1.GetElement(1); s += v1.GetElement(2); s += v1.GetElement(3);
            s += v2.GetElement(0); s += v2.GetElement(1); s += v2.GetElement(2); s += v2.GetElement(3);
            s += v3.GetElement(0); s += v3.GetElement(1); s += v3.GetElement(2); s += v3.GetElement(3);
            return s;
        }

        static double I0(double x)
        {
            double sum = 1, term = 1, q = x * x * 0.25;
            for (int k = 1; k < 40; k++)
            {
                term *= q / ((double)k * k);
                sum += term;
                if (term < 1e-14 * sum) break;
            }
            return sum;
        }

        static float[] Build()
        {
            var t = new float[(Phases + 2) * Taps];
            const double beta = 5.0;
            double i0b = I0(beta);
            var row = new double[Taps];
            for (int p = 0; p < Phases + 2; p++)
            {
                double frac = p / (double)Phases;
                double sum = 0;
                for (int k = 0; k < Taps; k++)
                {
                    double x = (k - (Half - 1)) - frac;
                    double sinc = Math.Abs(x) < 1e-12 ? 1.0 : PortableMath.Sin(Math.PI * x) / (Math.PI * x);
                    double r = x / Half;
                    double w = Math.Abs(r) >= 1 ? 0.0 : I0(beta * Math.Sqrt(1 - r * r)) / i0b;
                    row[k] = sinc * w;
                    sum += row[k];
                }
                for (int k = 0; k < Taps; k++) t[p * Taps + k] = (float)(row[k] / sum);
            }
            return t;
        }
    }
}
