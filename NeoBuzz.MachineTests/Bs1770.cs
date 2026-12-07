namespace NeoBuzz.MachineTests
{
    /// <summary>ITU-R BS.1770-4 integrated loudness of a mono 48 kHz signal (K-weighting, 400 ms blocks every 100 ms, absolute gate -70 LUFS, relative gate -10 LU).</summary>
    internal static class Bs1770
    {
        // the standard's coefficients at 48 kHz
        static readonly double[] B1 = { 1.53512485958697, -2.69169618940638, 1.19839281085285 };
        static readonly double[] A1 = { 1.0, -1.69065929318241, 0.73248077421585 };
        static readonly double[] B2 = { 1.0, -2.0, 1.0 };
        static readonly double[] A2 = { 1.0, -1.99004745483398, 0.99007225036621 };

        static double[] Biquad(double[] x, double[] b, double[] a)
        {
            var y = new double[x.Length];
            double z1 = 0, z2 = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double v = x[i];
                double o = b[0] * v + z1;
                z1 = b[1] * v - a[1] * o + z2;
                z2 = b[2] * v - a[2] * o;
                y[i] = o;
            }
            return y;
        }

        /// <summary>Integrated loudness in LUFS of a stereo pair: the standard's sum of the two channels' mean squares (each weighted 1) per block, gated as the mono measure is.</summary>
        public static double Integrated(float[] left, float[] right)
        {
            var kl = KWeighted(left); var kr = KWeighted(right);
            int blk = Measure.Rate * 4 / 10, hop = Measure.Rate / 10;
            var z = new List<double>();
            for (int at = 0; at + blk <= kl.Length; at += hop)
            {
                double s = 0;
                for (int i = at; i < at + blk; i++) s += kl[i] * kl[i] + kr[i] * kr[i];
                z.Add(s / blk);
            }
            return Gated(z);
        }

        static double[] KWeighted(float[] x)
        {
            var d = new double[x.Length];
            for (int i = 0; i < d.Length; i++) d[i] = x[i];
            return Biquad(Biquad(d, B1, A1), B2, A2);
        }

        static double Gated(List<double> z)
        {
            if (z.Count == 0) return -120;
            double L(double e) => -0.691 + 10 * Math.Log10(e + 1e-20);
            var g = z.Where(e => L(e) > -70).ToList();
            if (g.Count == 0) return -120;
            double rel = L(g.Average()) - 10;
            var g2 = g.Where(e => L(e) > rel).ToList();
            return g2.Count == 0 ? -120 : L(g2.Average());
        }

        /// <summary>Integrated loudness in LUFS (a mono channel counts once, as the standard's single front channel).</summary>
        public static double Integrated(float[] x)
        {
            var d = new double[x.Length];
            for (int i = 0; i < d.Length; i++) d[i] = x[i];
            var k = Biquad(Biquad(d, B1, A1), B2, A2);
            int blk = Measure.Rate * 4 / 10, hop = Measure.Rate / 10;
            var z = new List<double>();
            for (int at = 0; at + blk <= k.Length; at += hop)
            {
                double s = 0;
                for (int i = at; i < at + blk; i++) s += k[i] * k[i];
                z.Add(s / blk);
            }
            if (z.Count == 0) return -120;
            double L(double e) => -0.691 + 10 * Math.Log10(e + 1e-20);
            var g = z.Where(e => L(e) > -70).ToList();
            if (g.Count == 0) return -120;
            double rel = L(g.Average()) - 10;
            var g2 = g.Where(e => L(e) > rel).ToList();
            return g2.Count == 0 ? -120 : L(g2.Average());
        }
    }
}
