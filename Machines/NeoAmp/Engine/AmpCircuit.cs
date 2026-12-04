#nullable disable
// Neo Amp (docs/specs/neo-amp.md §5b, the Circuit engine): the cabinet and the microphones made from the physics of a speaker and of a
// microphone in front of it, not from designed curves. Every response here is a magnitude on the FFT grid, turned into a minimum-phase impulse
// response the way the Classic cabinets are (real cepstrum), levelled the same way (gain 1 on a pink spectrum from 100 Hz to 5 kHz) and cut to at
// most 50 ms plus the microphones' time of flight. Built off the audio thread; portable maths only.
//
//   the speaker (one driver, free field, on axis, far away)
//     closed box        a second-order high-pass at the box's resonance: the driver's free-air resonance fs and Q (Qts) both rise by
//                       sqrt(1 + alpha), alpha being the driver's compliance over the box's (Small, "Closed-box loudspeaker systems",
//                       JAES 20, 1972);
//     open back         the driver's own resonance, and the front and back of the cone short-circuit each other where the baffle is small
//                       against the wavelength: a dipole, |sin(k d / 2)| smoothed to x / sqrt(1 + x²), x = k d / 2, d the path round the baffle;
//     voice-coil        a first-order low-pass (the coil's inductance), a second-order one for the cone and its dust cap;
//     cone breakup      resonant peaks and dips of the cone's vibration modes: frequency, Q and level in dB per mode (Frankort, "Vibration
//                       patterns and radiation behavior of loudspeaker cones", JAES 26, 1978);
//     several drivers   the microphone also hears the neighbouring drivers: coherent at low frequencies (their sound adds), not above about
//                       450 Hz (a coherence of 1 / (1 + (f / 450)^4)), each as a spherical wave from its own distance.
//   the microphone in front of the driver
//     near field        the pressure on the axis of a baffled piston at distance R, against the 1/R of its far field:
//                       2 |sin(k (sqrt(R² + a²) − R) / 2)| / (k a² / (2R))  (Kinsler, Frey, Coppens and Sanders, Fundamentals of Acoustics, the
//                       baffled piston; Beranek and Mellow, Acoustics: Sound Fields and Transducers, 2012);
//     off axis          the piston's directivity |2 J1(k a sin θ) / (k a sin θ)|, with a floor of -30 dB (a real cone is not a rigid piston);
//     the cone's size   a is the driver's radius up to its first breakup mode; above it the cone no longer moves as one piece and the radiating
//                       radius falls as fb / f down to the dust cap, and the near field is averaged over a spread of radii;
//     proximity         a pressure-gradient microphone with pressure fraction alpha: |1 + (1 − alpha) / (j k R)| in a spherical wave (Eargle, The
//                       Microphone Book, 2nd ed., 2005, the proximity effect); an omnidirectional part (alpha = 1) shows none;
//     the capsule       each type's own response (a high-pass, a presence peak, a roll-off), our own numbers.
//   position, distance and angle make the microphone's place: lateral = position × a + distance × sin(angle), height = distance × cos(angle);
//   its distance R and its angle from the axis follow.
//   two microphones   blended 1 − b : b; unaligned each keeps the time its sound takes (the nearer one first, the later one by the difference of
//                     their distances over c), so the sum has a comb of notches at odd multiples of c / (2 Δd); aligned the two responses add in
//                     phase. The phase they share is the minimum phase of their summed magnitudes (the speaker is one source; a microphone
//                     only changes how loud each frequency is and when it arrives).
//
// Nothing here is copied from a product, a capture or a table of another one: the numbers are ours.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    /// <summary>One microphone's place and kind.</summary>
    internal readonly struct MicSetting
    {
        /// <summary>From the centre of the cone (0) to its edge (1).</summary>
        public readonly double Pos;
        /// <summary>Distance, metres.</summary>
        public readonly double DistM;
        /// <summary>Degrees off the speaker's axis, 0 to 90.</summary>
        public readonly double AngleDeg;
        /// <summary>0 Dynamic cardioid, 1 Condenser cardioid, 2 Ribbon figure-of-eight, 3 Condenser omnidirectional.</summary>
        public readonly int Type;

        public MicSetting(double pos, double distM, double angleDeg, int type)
        {
            Pos = pos; DistM = distM; AngleDeg = angleDeg; Type = type;
        }
    }

    internal static class AmpCircuit
    {
        public const double SoundSpeed = 343.0;

        /// <summary>The microphone types: the pressure fraction (1 = omnidirectional, 0.5 cardioid, 0 figure-of-eight) and the capsule's own response.</summary>
        public static readonly string[] MicNames = { "Dynamic cardioid", "Condenser cardioid", "Ribbon figure-8", "Condenser omni" };

        public static double PressureFraction(int type) => type == 2 ? 0.0 : type == 3 ? 1.0 : 0.5;

        /// <summary>A built-in cabinet's driver and its box.</summary>
        internal sealed class Driver
        {
            public double Radius;                 // m, the cone's radiating radius below its first breakup mode
            public double Fs, Qts;                // free-air resonance (Hz) and total Q
            public double Alpha;                  // closed box: driver compliance over box compliance (Vas / Vb); open back: 0
            public bool OpenBack;
            public double BaffleM;                // open back: the path from the front of the cone to its back round the baffle, m
            public double CoilHz, CutHz, CutQ;    // the voice coil's low-pass, the cone's
            public double[] Neighbours;           // distances of the other drivers of the cabinet from this one, m
            public double[] Modes;                // (Hz, Q, dB) per breakup mode, in rising order
            /// <summary>The box resonance's frequency and Q (closed: the driver's raised by sqrt(1 + alpha); open back: the driver's own), the speaker's electrical resonance too.</summary>
            public double BoxFc, BoxQ;
            public double FirstMode => Modes[0];
        }

        static readonly Driver[] Drivers =
        {
            null,
            // Open 1x12: one 12-inch driver on an open baffle, thin lows, airy top.
            new Driver { Radius = 0.13, Fs = 80, Qts = 0.85, Alpha = 0, OpenBack = true, BaffleM = 0.9, CoilHz = 7500, CutHz = 5200, CutQ = 0.8, Neighbours = new double[0],
                Modes = new[] { 1300.0, 4.5, 3.0,   2400, 5.5, 5.0,   3600, 6.0, 3.0,   5400, 5.0, -5.0 } },
            // Closed 2x12: two 12-inch drivers in a closed box.
            new Driver { Radius = 0.13, Fs = 76, Qts = 0.85, Alpha = 0.75, BaffleM = 0, CoilHz = 6500, CutHz = 5000, CutQ = 0.85, Neighbours = new[] { 0.34 },
                Modes = new[] { 1200.0, 4.5, 2.5,   2300, 5.5, 5.5,   3500, 6.0, 3.5,   5600, 5.0, -5.0 } },
            // Closed 4x12: four 12-inch drivers in a closed box, deep and tight.
            new Driver { Radius = 0.13, Fs = 68, Qts = 0.9, Alpha = 0.55, BaffleM = 0, CoilHz = 5500, CutHz = 4600, CutQ = 0.9, Neighbours = new[] { 0.34, 0.34, 0.48 },
                Modes = new[] { 1200.0, 4.5, 2.5,   2500, 5.5, 6.0,   3700, 6.0, 3.0,   5900, 5.0, -6.0 } },
            // Bass 1x15: one 15-inch driver, a deep round bottom and a dark top.
            new Driver { Radius = 0.17, Fs = 34, Qts = 0.6, Alpha = 0.7, BaffleM = 0, CoilHz = 3200, CutHz = 3300, CutQ = 0.8, Neighbours = new double[0],
                Modes = new[] { 800.0, 4.5, 3.0,   1500, 5.5, 2.5,   2300, 6.0, 2.0 } },
            // Bass 4x10: four 10-inch drivers, firmer lows and a clear upper mid.
            new Driver { Radius = 0.105, Fs = 48, Qts = 0.6, Alpha = 0.6, BaffleM = 0, CoilHz = 8000, CutHz = 6200, CutQ = 0.8, Neighbours = new[] { 0.28, 0.28, 0.40 },
                Modes = new[] { 1000.0, 4.5, 2.0,   2100, 5.5, 3.0,   3000, 6.0, 4.5,   4700, 5.0, 2.0,   6900, 5.0, -4.0 } },
            // Bass 8x10: eight 10-inch drivers, a very deep loud bottom and a bright wide top.
            new Driver { Radius = 0.105, Fs = 40, Qts = 0.65, Alpha = 0.5, BaffleM = 0, CoilHz = 7000, CutHz = 5600, CutQ = 0.8, Neighbours = new[] { 0.28, 0.28, 0.40, 0.56, 0.56, 0.63, 0.63 },
                Modes = new[] { 1000.0, 4.5, 2.5,   1700, 5.5, 3.0,   2700, 6.0, 3.5,   5200, 5.0, -4.0 } },
        };

        static AmpCircuit()
        {
            foreach (var d in Drivers)
            {
                if (d == null) continue;
                double s = d.OpenBack ? 1.0 : Math.Sqrt(1 + d.Alpha);
                d.BoxFc = d.Fs * s;
                d.BoxQ = d.Qts * s;
            }
        }

        public static Driver DriverOf(int cab) => Drivers[cab];

        // ---- AMP2d: the speaker as parameters. A cabinet is a starting point: Size, Speakers, Back, Box resonance, Box damping, Breakup and Breakup tone
        // start at the cabinet's own values and the user bends them. A parameter that sits at its cabinet's own raw value gives the cabinet's exact own number
        // (the knob's resolution never changes a saved Circuit sound); any other value is used as it is.

        /// <summary>The cone radius of each Speaker size (8, 10, 12 and 15 inches), metres.</summary>
        public static readonly double[] SizeRadius = { 0.085, 0.105, 0.13, 0.17 };
        public static readonly int[] CountOf = { 1, 2, 4, 8 };

        /// <summary>The raw values of the speaker parameters.</summary>
        internal readonly struct SpeakerSetting : IEquatable<SpeakerSetting>
        {
            public readonly int Size, Count, Back, BoxFreq, BoxQ, Breakup, Tone;

            public SpeakerSetting(int size, int count, int back, int boxFreq, int boxQ, int breakup, int tone)
            {
                Size = size; Count = count; Back = back; BoxFreq = boxFreq; BoxQ = boxQ; Breakup = breakup; Tone = tone;
            }

            public bool Equals(SpeakerSetting o) => Size == o.Size && Count == o.Count && Back == o.Back && BoxFreq == o.BoxFreq && BoxQ == o.BoxQ && Breakup == o.Breakup && Tone == o.Tone;

            public long Pack() => Size | ((long)Count << 2) | ((long)Back << 4) | ((long)BoxFreq << 5) | ((long)BoxQ << 15) | ((long)Breakup << 25) | ((long)Tone << 36);

            public static SpeakerSetting Unpack(long p) => new SpeakerSetting((int)(p & 3), (int)((p >> 2) & 3), (int)((p >> 4) & 1), (int)((p >> 5) & 1023), (int)((p >> 15) & 1023),
                (int)((p >> 25) & 2047), (int)((p >> 36) & 1023));
        }

        /// <summary>The raw values of the speaker parameters that make cabinet <paramref name="cab"/> (1 to 6) exactly as it was before they existed.</summary>
        public static SpeakerSetting Own(int cab)
        {
            var d = Drivers[Math.Clamp(cab, 1, 6)];
            int size = d.Radius > 0.15 ? 3 : d.Radius > 0.12 ? 2 : d.Radius > 0.095 ? 1 : 0;
            int count = d.Neighbours.Length >= 7 ? 3 : d.Neighbours.Length >= 3 ? 2 : d.Neighbours.Length >= 1 ? 1 : 0;
            return new SpeakerSetting(size, count, d.OpenBack ? 1 : 0, Params.Table[P.BoxFreq].Raw(d.BoxFc), Params.Table[P.BoxQ].Raw(d.BoxQ), 1000, 500);
        }

        /// <summary>The neighbours of one driver in a grid of <paramref name="count"/> drivers of radius <paramref name="radius"/>: the distances to the others, metres.</summary>
        static double[] GridNeighbours(int count, double radius)
        {
            double s = 2.62 * radius;
            switch (count)
            {
                case 1: return new double[0];
                case 2: return new[] { s };
                case 4: return new[] { s, s, 1.4142 * s };
                default: return new[] { s, s, 1.4142 * s, 2 * s, 2 * s, 2.236 * s, 2.236 * s };
            }
        }

        /// <summary>The speaker's electrical load (resonance, Q of the box, voice-coil inductance) of cabinet <paramref name="cab"/> with the speaker parameters applied; no allocation.</summary>
        public static void LoadOf(int cab, in SpeakerSetting s, out double fres, out double qtc, out double le)
        {
            var b = Drivers[cab];
            var o = Own(cab);
            fres = s.BoxFreq != o.BoxFreq ? Params.Table[P.BoxFreq].Value(s.BoxFreq) : b.BoxFc;
            double q = s.BoxQ != o.BoxQ ? Params.Table[P.BoxQ].Value(s.BoxQ) : b.BoxQ;
            double radius = s.Size != o.Size ? SizeRadius[s.Size] : b.Radius;
            qtc = q;
            le = 0.9e-3 * radius / 0.13;
        }

        /// <summary>The driver of cabinet <paramref name="cab"/> with the speaker parameters applied.</summary>
        public static Driver Effective(int cab, in SpeakerSetting s)
        {
            var b = Drivers[cab];
            var o = Own(cab);
            if (s.Equals(o)) return b;
            var d = new Driver
            {
                Radius = b.Radius, Fs = b.Fs, Qts = b.Qts, Alpha = b.Alpha, OpenBack = b.OpenBack, BaffleM = b.BaffleM, CoilHz = b.CoilHz, CutHz = b.CutHz, CutQ = b.CutQ,
                Neighbours = b.Neighbours, Modes = b.Modes, BoxFc = b.BoxFc, BoxQ = b.BoxQ,
            };
            double scale = 1.0;
            int count = CountOf[s.Count];
            if (s.Size != o.Size)
            {
                d.Radius = SizeRadius[s.Size];
                scale = b.Radius / d.Radius;   // a bigger cone breaks up and rolls off lower
                d.CutHz = b.CutHz * scale;
                d.CoilHz = b.CoilHz * scale;
            }
            if (s.Size != o.Size || s.Count != o.Count) d.Neighbours = GridNeighbours(count, d.Radius);
            if (s.Back != o.Back)
            {
                d.OpenBack = s.Back == 1;
                d.BaffleM = d.OpenBack ? 0.9 * (d.Radius / 0.13) * Math.Sqrt(count) : 0;
            }
            else if (d.OpenBack && (s.Size != o.Size || s.Count != o.Count)) d.BaffleM = 0.9 * (d.Radius / 0.13) * Math.Sqrt(count);
            if (s.BoxFreq != o.BoxFreq) d.BoxFc = Params.Table[P.BoxFreq].Value(s.BoxFreq);
            if (s.BoxQ != o.BoxQ) d.BoxQ = Params.Table[P.BoxQ].Value(s.BoxQ);
            if (s.Breakup != o.Breakup || s.Tone != o.Tone || scale != 1.0)
            {
                double amount = s.Breakup / 1000.0;
                double shift = (s.Tone - 500) / 500.0;
                double f = PortableMath.Exp(0.6931471805599453 * shift) * scale;
                var m = new double[b.Modes.Length];
                for (int i = 0; i < m.Length; i += 3)
                {
                    m[i] = b.Modes[i] * f;
                    m[i + 1] = b.Modes[i + 1];
                    m[i + 2] = b.Modes[i + 2] * amount;
                }
                d.Modes = m;
            }
            return d;
        }

        // ---- the capsule: (Hz, dB, Q) peaks and the corners of the high-pass and the low-pass, per type

        static double Capsule(int type, double hz)
        {
            switch (type)
            {
                case 3:   // condenser omni: flat, a little air, a pressure microphone (no proximity effect, set by PressureFraction)
                    return AmpCabs.HighPass2(hz, 20, 0.7) * AmpCabs.Peak(hz, 12000, 2.0, 0.7) * AmpCabs.LowPass2(hz, 20000, 0.7);
                case 1:   // condenser: flat, a little air
                    return AmpCabs.HighPass2(hz, 30, 0.7) * AmpCabs.Peak(hz, 11000, 2.5, 0.7) * AmpCabs.LowPass2(hz, 20000, 0.7);
                case 2:   // ribbon: dark and smooth, a soft dip in the upper mids
                    return AmpCabs.HighPass2(hz, 45, 0.9) * AmpCabs.LowPass2(hz, 11000, 0.55) * AmpCabs.Peak(hz, 3000, -1.5, 0.5);
                default:  // dynamic: presence lift, a quick roll-off
                    return AmpCabs.HighPass2(hz, 70, 0.7) * AmpCabs.Peak(hz, 5000, 5.0, 1.4) * AmpCabs.LowPass2(hz, 14000, 0.6);
            }
        }

        /// <summary>The pressure-gradient microphone's low-frequency rise at distance <paramref name="r"/> metres: |1 + (1 − alpha) / (j k R)|.</summary>
        public static double Proximity(double alpha, double r, double hz)
        {
            double kr = 2 * Math.PI * hz / SoundSpeed * r;
            double g = (1 - alpha) / Math.Max(kr, 1e-9);
            return Math.Sqrt(1 + g * g);
        }

        // ---- the speaker

        /// <summary>The driver's own response, on axis, far away: its box, the voice coil, the cone and its breakup modes.</summary>
        public static double Speaker(Driver d, double hz)
        {
            double g;
            if (d.OpenBack)
            {
                double x = 2 * Math.PI * hz / SoundSpeed * d.BaffleM * 0.5;
                g = AmpCabs.HighPass2(hz, d.BoxFc, d.BoxQ) * x / Math.Sqrt(1 + x * x);
            }
            else g = AmpCabs.HighPass2(hz, d.BoxFc, d.BoxQ);
            g *= AmpCabs.LowPass1(hz, d.CoilHz) * AmpCabs.LowPass2(hz, d.CutHz, d.CutQ);
            g *= Modes(d, hz);
            return g;
        }

        /// <summary>The cone's breakup modes: the product of their peaks and dips.</summary>
        public static double Modes(Driver d, double hz)
        {
            double g = 1;
            for (int i = 0; i < d.Modes.Length; i += 3) g *= AmpCabs.Peak(hz, d.Modes[i], d.Modes[i + 2], d.Modes[i + 1]);
            return g;
        }

        // ---- the geometry

        /// <summary>Where the microphone is: its distance from the centre of the cone and its angle off the axis (radians).</summary>
        public static void Place(Driver d, MicSetting m, out double r, out double theta)
        {
            double a = m.AngleDeg * Math.PI / 180.0;
            double lateral = m.Pos * d.Radius + m.DistM * PortableMath.Sin(a);
            double height = m.DistM * PortableMath.Cos(a);
            r = Math.Sqrt(lateral * lateral + height * height);
            theta = PortableMath.Atan2(lateral, height);
        }

        /// <summary>The radiating radius at <paramref name="hz"/>: the driver's up to its first breakup mode, then falling as fb / f down to the dust cap.</summary>
        public static double EffectiveRadius(Driver d, double hz)
        {
            double fb = d.FirstMode;
            if (hz <= fb) return d.Radius;
            double q = fb / hz;
            return Math.Max(0.28 * d.Radius, d.Radius * q * Math.Sqrt(q));
        }

        /// <summary>
        /// The baffled piston's far-field directivity |2 J1(x) / x|, x = k a sin θ, with a floor of -30 dB, raised to w = 1 / (1 + F²), F = a² / (λ R) the
        /// Fresnel number: far away (F small) it is the far-field directivity itself; close to the cone the microphone hears the part of the cone in front
        /// of it and the directivity weighs down toward 1.
        /// </summary>
        public static double Directivity(double hz, double a, double theta, double r)
        {
            double x = 2 * Math.PI * hz / SoundSpeed * a * PortableMath.Sin(theta);
            double d = x < 1e-9 ? 1.0 : 2 * BesselJ1(x) / x;
            double dir = Math.Sqrt(d * d + 0.001);
            double fresnel = hz / SoundSpeed * a * a / r;
            double w = 1.0 / (1.0 + fresnel * fresnel);
            return PortableMath.Pow(dir, w);
        }

        /// <summary>The on-axis pressure of a baffled piston of radius a at distance r against the 1/r of its far field.</summary>
        public static double NearField(double hz, double a, double r)
        {
            double k = 2 * Math.PI * hz / SoundSpeed;
            double delta = Math.Sqrt(r * r + a * a) - r;
            double reference = k * a * a / (2 * r);
            return 2 * Math.Abs(PortableMath.Sin(0.5 * k * delta)) / Math.Max(reference, 1e-12);
        }

        /// <summary>The near field of a cone that is a piston up to its first mode and, above it, a spread of radii (the outer parts decouple).</summary>
        public static double NearFieldOfCone(Driver d, double hz, double r)
        {
            double aeff = EffectiveRadius(d, hz);
            double fb = d.FirstMode;
            double g = hz > fb ? 1 - fb / hz : 0;
            if (g <= 0) return NearField(hz, aeff, r);
            double sum = 0;
            for (int j = 0; j < 5; j++)
            {
                double u = j / 4.0;
                double aj = Math.Max(0.28 * d.Radius, aeff * (1 - 0.45 * u * g));
                double n = NearField(hz, aj, r);
                sum += n * n;
            }
            return Math.Sqrt(sum / 5);
        }

        /// <summary>The other drivers of the cabinet, as the microphone hears them: |1 + coherence × Σ (R / Rn) e^(-jk (Rn − R))|.</summary>
        public static double Array(Driver d, double hz, double r)
        {
            if (d.Neighbours.Length == 0) return 1;
            double k = 2 * Math.PI * hz / SoundSpeed;
            double q = hz / 450.0;
            double c = 1.0 / (1 + q * q * q * q);
            double re = 1, im = 0;
            for (int i = 0; i < d.Neighbours.Length; i++)
            {
                double s = d.Neighbours[i];
                double rn = Math.Sqrt(r * r + s * s);
                double amp = c * r / rn;
                double ph = -k * (rn - r);
                re += amp * PortableMath.Cos(ph);
                im += amp * PortableMath.Sin(ph);
            }
            return Math.Sqrt(re * re + im * im);
        }

        /// <summary>The whole response of one microphone in front of the cabinet (linear, not levelled) at <paramref name="hz"/>.</summary>
        public static double Magnitude(int cab, MicSetting m, double hz) => Magnitude(Drivers[cab], m, hz);

        public static double Magnitude(Driver d, MicSetting m, double hz)
        {
            Place(d, m, out double r, out double theta);
            double aeff = EffectiveRadius(d, hz);
            double g = Speaker(d, hz) * Array(d, hz, r) * NearFieldOfCone(d, hz, r) * Directivity(hz, aeff, theta, r);
            g *= Proximity(PressureFraction(m.Type), r, hz) * Capsule(m.Type, hz);
            g *= hz / Math.Sqrt(hz * hz + 400.0);   // a first-order high-pass at 20 Hz: no DC
            return g;
        }

        // ---- the impulse response

        /// <summary>A built-in cabinet with one or two microphones, at <paramref name="rate"/>: minimum phase, levelled, at most 50 ms plus the microphones' time of flight.</summary>
        public static float[] Build(int cab, MicSetting m1, bool two, MicSetting m2, double blend, bool align, double rate) =>
            Build(Drivers[cab], m1, two, m2, blend, align, rate);

        /// <summary>The cabinet of cabinet <paramref name="cab"/> with the speaker parameters applied.</summary>
        public static float[] Build(int cab, in SpeakerSetting speaker, MicSetting m1, bool two, MicSetting m2, double blend, bool align, double rate) =>
            Build(Effective(cab, speaker), m1, two, m2, blend, align, rate);

        public static float[] Build(Driver d, MicSetting m1, bool two, MicSetting m2, double blend, bool align, double rate)
        {
            int n = AmpCabs.GridSize(rate);
            var mag1 = MagnitudeGrid(d, m1, n, rate);
            Level(mag1, n, rate);
            if (!two) return AmpCabs.Finish(MinimumPhase(mag1, n), rate, AmpCabs.MaxSeconds);

            var mag2 = MagnitudeGrid(d, m2, n, rate);
            Level(mag2, n, rate);
            double w1 = 1 - blend, w2 = blend;
            // The common phase is the minimum phase of the two microphones' summed magnitudes (the speaker is one source): aligned, that is the whole
            // response; unaligned, each microphone's magnitude also carries the time its sound takes, so the sum has the comb.
            var sum = new double[mag1.Length];
            for (int k = 0; k < sum.Length; k++) sum[k] = Math.Max(1e-6, w1 * mag1[k] + w2 * mag2[k]);
            if (align) return AmpCabs.Finish(MinimumPhase(sum, n), rate, AmpCabs.MaxSeconds);
            Place(d, m1, out double r1, out _);
            Place(d, m2, out double r2, out _);
            double near = Math.Min(r1, r2);
            double t1 = (r1 - near) / SoundSpeed * rate, t2 = (r2 - near) / SoundSpeed * rate;   // samples
            MinimumPhaseSpectrum(sum, n, out var re, out var im);
            for (int k = 0; k < n; k++)
            {
                int kk = k <= n / 2 ? k : k - n;   // the signed bin
                int idx = k <= n / 2 ? k : n - k;
                double mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
                double ur = mag > 0 ? re[k] / mag : 1, ui = mag > 0 ? im[k] / mag : 0;
                double p1 = -2 * Math.PI * kk * t1 / n, p2 = -2 * Math.PI * kk * t2 / n;
                double cr = w1 * mag1[idx] * PortableMath.Cos(p1) + w2 * mag2[idx] * PortableMath.Cos(p2);
                double ci = w1 * mag1[idx] * PortableMath.Sin(p1) + w2 * mag2[idx] * PortableMath.Sin(p2);
                re[k] = ur * cr - ui * ci;
                im[k] = ur * ci + ui * cr;
            }
            Fft.Transform(re, im, true);
            return AmpCabs.Finish(re, rate, AmpCabs.MaxSeconds + Math.Max(t1, t2) / rate);
        }

        static double[] MagnitudeGrid(Driver d, MicSetting m, int n, double rate)
        {
            var mag = new double[n / 2 + 1];
            for (int k = 0; k <= n / 2; k++)
            {
                double hz = Math.Max(1.0, k * rate / n);
                mag[k] = Math.Max(1e-6, Magnitude(d, m, hz));
            }
            return mag;
        }

        /// <summary>Scales the magnitude so that its gain on a pink spectrum from 100 Hz to 5 kHz is 1.</summary>
        static void Level(double[] mag, int n, double rate)
        {
            double num = 0, den = 0;
            for (int k = 1; k < n / 2; k++)
            {
                double hz = k * rate / n;
                if (hz < 100 || hz > 5000) continue;
                double w = 1.0 / hz;
                num += w * mag[k] * mag[k];
                den += w;
            }
            double g = den > 0 && num > 0 ? 1.0 / Math.Sqrt(num / den) : 1.0;
            for (int k = 0; k < mag.Length; k++) mag[k] *= g;
        }

        /// <summary>The minimum-phase spectrum of a magnitude (real cepstrum folded onto the causal half), as a complex spectrum.</summary>
        static void MinimumPhaseSpectrum(double[] mag, int n, out double[] sr, out double[] si)
        {
            var re = new double[n];
            var im = new double[n];
            for (int k = 0; k <= n / 2; k++)
            {
                double l = PortableMath.Log(mag[k]);
                re[k] = l;
                if (k > 0 && k < n / 2) re[n - k] = l;
            }
            Fft.Transform(re, im, true);
            var fr = new double[n];
            var fi = new double[n];
            fr[0] = re[0];
            for (int i = 1; i < n / 2; i++) fr[i] = 2 * re[i];
            fr[n / 2] = re[n / 2];
            Fft.Transform(fr, fi, false);
            for (int k = 0; k < n; k++)
            {
                double e = PortableMath.Exp(fr[k]);
                double a = fi[k];
                fr[k] = e * PortableMath.Cos(a);
                fi[k] = e * PortableMath.Sin(a);
            }
            sr = fr;
            si = fi;
        }

        static double[] MinimumPhase(double[] mag, int n)
        {
            MinimumPhaseSpectrum(mag, n, out var sr, out var si);
            Fft.Transform(sr, si, true);
            return sr;
        }

        // ---- the Bessel function J1 (Abramowitz and Stegun 9.4.4 to 9.4.6: the polynomial approximations, error under 5e-8)

        public static double BesselJ1(double x)
        {
            double ax = Math.Abs(x);
            double v;
            if (ax <= 3.0)
            {
                double t = ax / 3.0, t2 = t * t;
                double p = 0.5 + t2 * (-0.56249985 + t2 * (0.21093573 + t2 * (-0.03954289 + t2 * (0.00443319 + t2 * (-0.00031761 + t2 * 0.00001109)))));
                v = ax * p;
            }
            else
            {
                double u = 3.0 / ax;
                double f1 = 0.79788456 + u * (0.00000156 + u * (0.01659667 + u * (0.00017105 + u * (-0.00249511 + u * (0.00113653 + u * -0.00020033)))));
                double th = ax - 2.35619449 + u * (0.12499612 + u * (0.00005650 + u * (-0.00637879 + u * (0.00074348 + u * (0.00079824 + u * -0.00029166)))));
                v = f1 * PortableMath.Cos(th) / Math.Sqrt(ax);
            }
            return x < 0 ? -v : v;
        }
    }
}
