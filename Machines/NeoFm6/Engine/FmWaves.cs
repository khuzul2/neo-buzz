#nullable disable
// Neo FM6's operator waveforms (docs/specs/machines.md, Neo FM6). The first four are cut from a sine and read as they always were. The others are
// sums of harmonics, from their Fourier series: every wave has one table per octave of pitch that holds only the harmonics under 43 kHz. The Clean
// engine's voices run at twice the song's rate, so there an operator that nothing modulates does not alias (Raw folds, as it is meant to). The
// harmonics that go from one table to the next are above 20 kHz, so a glide passes from table to table unheard.
// Every added wave has no DC, rises through zero at the start of its cycle (the pulses: see below) and has the sine's RMS level: another wave
// changes the tone, not the loudness, and as a modulator it moves the pitch about as far.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Fm6
{
    internal static class FmWaves
    {
        /// <summary>The waves of the Wave parameters, in order (Params.def). New ones go to the end: a song saves the index.</summary>
        public const int Count = 16, Classic = 4;

        /// <summary>The harmonics of the lowest octave's table, and the tables of a wave: 1024, 512, … 1.</summary>
        public const int MaxHarmonics = 1024, Octaves = 11;

        /// <summary>The highest harmonic stays under this frequency (Hz): under the Nyquist frequency of 88.2 kHz, and an octave under it is still above 20 kHz.</summary>
        const double Top = 43000;

        // (Before the tables: static fields are filled in the order they stand in.)
        static readonly double[] Organ = { 0, 1, 0.8, 0.6, 0.5, 0, 0.35, 0, 0.3 };            // drawbars: 8', 4', 2 2/3', 2', 1 1/3', 1'
        static readonly double[] Hollow = { 0, 1, 0, 0.75, 0, 0.5, 0, 0.14, 0, 0.2 };         // a closed pipe: odd harmonics, strong up to the fifth
        static readonly double[] Glass = { 0, 1, 0, 0, 0.5, 0, 0, 0.45, 0, 0, 0, 0.35, 0, 0, 0, 0.25 };   // few harmonics, far apart

        static readonly float[][][] Tables = Build();

        /// <summary>Builds the tables now (they are static), so the first note does not.</summary>
        public static void Prepare() => _ = Tables.Length;

        /// <summary>The table of a wave for an operator that runs at <paramref name="hz"/>.</summary>
        public static float[] Table(int wave, double hz)
        {
            if (wave < Classic) return FmEngine.Waves[Math.Max(0, wave)];
            int octave = 0;
            for (double top = MaxHarmonics * hz; top > Top && octave < Octaves - 1; top *= 0.5) octave++;
            return Tables[Math.Min(wave, Count - 1) - Classic][octave];
        }

        /// <summary>A wave's harmonic <paramref name="k"/> (1 = the fundamental): the amplitudes of its sine and cosine, before levelling.</summary>
        static (double Sin, double Cos) Harmonic(int wave, int k)
        {
            bool odd = (k & 1) != 0;
            switch (wave)
            {
                case 4: return (odd ? ((k & 2) == 0 ? 1.0 : -1.0) / ((double)k * k) : 0, 0);         // Triangle
                case 5: return ((odd ? 1.0 : -1.0) / k, 0);                                          // Saw
                case 6: return (odd ? 1.0 / k : 0, 0);                                               // Square
                case 7: return Pulse(k, 0.25);                                                       // Pulse 25%
                case 8: return Pulse(k, 0.10);                                                       // Pulse 10%
                case 9: return ((odd ? 1.0 : -1.0) / ((double)k * k), 0);                            // Soft Saw: 12 dB an octave
                case 10: return (odd ? 1.0 / (k * Math.Sqrt(k)) : 0, 0);                             // Soft Square: 9 dB an octave
                case 11: return DoubleSine(k);                                                       // Double Sine
                case 12: return (k <= 8 ? Organ[k] : 0, 0);                                          // Organ
                case 13: return (k <= 9 ? Hollow[k] : 0, 0);                                         // Hollow
                case 14: return (Vowel(k), 0);                                                       // Vocal
                default: return (k <= 15 ? Glass[k] : 0, 0);                                         // Glass
            }
        }

        /// <summary>A pulse of the given width, centred on the middle of the first half cycle.</summary>
        static (double, double) Pulse(int k, double width)
        {
            double a = PortableMath.Sin(Math.PI * k * width) / k, at = 0.5 * Math.PI * k;
            return (a * PortableMath.Sin(at), a * PortableMath.Cos(at));
        }

        /// <summary>A whole sine in the first half of the cycle, silence in the second: ∫ over the half cycle of sin 2x · sin kx and cos kx.</summary>
        static (double, double) DoubleSine(int k)
        {
            if (k == 2) return (0.5, 0);
            return (k & 1) == 0 ? (0, 0) : (0, 4 / (Math.PI * (4 - (double)k * k)));
        }

        /// <summary>A saw's harmonics under two resonances, around the third and the ninth.</summary>
        static double Vowel(int k)
        {
            double a = (k - 3) / 1.2, b = (k - 9) / 1.8;
            return ((k & 1) != 0 ? 1 : -1) * (0.55 / k + 0.9 * PortableMath.Exp(-0.5 * a * a) + 0.45 * PortableMath.Exp(-0.5 * b * b)) / (1 + (double)k * k / 400);
        }

        static float[][][] Build()
        {
            var all = new float[Count - Classic][][];
            for (int w = Classic; w < Count; w++)
            {
                var sin = new double[MaxHarmonics + 1];
                var cos = new double[MaxHarmonics + 1];
                double power = 0;
                for (int k = 1; k <= MaxHarmonics; k++)
                {
                    (sin[k], cos[k]) = Harmonic(w, k);
                    power += 0.5 * (sin[k] * sin[k] + cos[k] * cos[k]);
                }
                double level = Math.Sqrt(0.5 / power);   // the sine's RMS, the same for every octave's table: the fundamental never steps
                var octaves = all[w - Classic] = new float[Octaves][];
                for (int octave = 0; octave < Octaves; octave++)
                {
                    // Sixteen points or more for a cycle of the highest harmonic: what reading between two points in a straight line adds stays inaudible.
                    int harmonics = MaxHarmonics >> octave, size = Math.Max(FmEngine.TableSize, 16 * harmonics);
                    var re = new double[size];
                    var im = new double[size];
                    for (int k = 1; k <= harmonics; k++)
                    {
                        re[k] = cos[k] * level * size;
                        im[k] = -sin[k] * level * size;
                    }
                    Fft.Transform(re, im, inverse: true);
                    var t = octaves[octave] = new float[size + 2];
                    for (int i = 0; i < size + 2; i++) t[i] = (float)re[i & (size - 1)];
                }
            }
            return all;
        }
    }
}
