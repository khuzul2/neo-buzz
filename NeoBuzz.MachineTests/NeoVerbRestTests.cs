using NeoBuzz.Dsp;
using NeoBuzz.Verb;

namespace NeoBuzz.MachineTests
{
    /// <summary>CR6 (#310): Neo Verb must not go to rest while a short hit is still travelling through its pre-delay.</summary>
    [TestFixture]
    public class NeoVerbRestTests
    {
        const int Rate = Measure.Rate;

        internal static VerbEngine Make(double preDelayMs)
        {
            var v = new ParamValues(Params.Table);
            v.Set(P.Mix, 1000);
            v.Set(P.PreDelay, Params.Table[P.PreDelay].Raw(preDelayMs));
            v.Set(P.Early, 0);
            var e = new VerbEngine(v);
            e.SetSampleRate(Rate);
            return e;
        }

        /// <summary>The machine's Work loop (NeoVerb.cs) on a mono signal, in 256-sample blocks: input gate (0.03), rest test, process, activity.</summary>
        static float[] Work(VerbEngine e, float[] x, bool allowRest, out int restedAt) => WorkStereo(e, x, allowRest ? Rule.Now : Rule.Never, out restedAt).L;

        internal enum Rule { Never, Legacy, Now }

        /// <summary>The same loop with the rest rule of before CR6 (17 quiet blocks), the new one (<see cref="VerbEngine.Idle"/>), or none.</summary>
        internal static (float[] L, float[] R) WorkStereo(VerbEngine e, float[] x, Rule rule, out int restedAt)
        {
            const int B = VerbEngine.MaxBlock;
            var y = new float[x.Length];
            var yr = new float[x.Length];
            int quietBlocks = 0;
            var l = new float[B];
            var r = new float[B];
            restedAt = -1;
            for (int pos = 0; pos < x.Length; pos += B)
            {
                int n = Math.Min(B, x.Length - pos);
                bool hasInput = false;
                for (int i = 0; i < n; i++) if (Math.Abs(x[pos + i]) > 0.03f) hasInput = true;
                if (hasInput)
                {
                    Array.Copy(x, pos, l, 0, n);
                    Array.Copy(x, pos, r, 0, n);
                }
                else
                {
                    if (rule == Rule.Now && e.Idle || rule == Rule.Legacy && quietBlocks > 16) { if (restedAt < 0) restedAt = pos; continue; }
                    Array.Clear(l, 0, n);
                    Array.Clear(r, 0, n);
                }
                e.Process(l, r, n);
                bool sound = false;
                for (int i = 0; i < n; i++)
                {
                    y[pos + i] = l[i];
                    yr[pos + i] = r[i];
                    if (Math.Abs(l[i]) > 1e-6f || Math.Abs(r[i]) > 1e-6f) sound = true;
                }
                e.NoteActivity(sound || hasInput, n);
                quietBlocks = sound || hasInput ? 0 : quietBlocks + 1;
            }
            return (y, yr);
        }

        internal static float[] Burst(double burstMs, double seconds)
        {
            var x = new float[(int)(seconds * Rate)];
            int len = (int)(burstMs * 0.001 * Rate);
            for (int i = 0; i < len; i++)
                x[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000.0 * i / Rate) * 0.5 * (1 - Math.Cos(2 * Math.PI * (i + 0.5) / len)));
            return x;
        }

        static double Energy(float[] x, double fromMs, double toMs)
        {
            double s = 0;
            for (int i = (int)(fromMs * 0.001 * Rate); i < (int)(toMs * 0.001 * Rate) && i < x.Length; i++) s += (double)x[i] * x[i];
            return s;
        }

        [Test]
        public void ABurstAtLongPreDelayStillGetsItsReverb()
        {
            var x = Burst(10, 2.0);
            var y = Work(Make(250), x, true, out int restedAt);
            var reference = Work(Make(250), x, false, out _);

            double e = Energy(y, 250, 600), eRef = Energy(reference, 250, 600), before = Energy(y, 0, 240);
            var clicks = ClickDetector.Find(y);
            Measure.Report($"Neo Verb rest: energy 250-600 ms {e:G4} (never resting {eRef:G4}), before the pre-delay {before:G3}, rested at {(restedAt < 0 ? -1 : restedAt * 1000.0 / Rate):F0} ms, clicks {clicks.Count}");
            Assert.That(e, Is.GreaterThan(1e-3), "the reverb arrives between 250 and 600 ms");
            Assert.That(e, Is.EqualTo(eRef), "bit-identical to a machine that never rests while the tail rings");
            Assert.That(before, Is.LessThan(1e-9), "nothing before the pre-delay at Mix 100%");
            Assert.That(clicks.Count, Is.EqualTo(0));
            Assert.That(restedAt < 0 || restedAt * 1000.0 / Rate > 250 + 150, "it rests only after pre-delay plus the longest line");
        }

        [Test]
        public void ItStillRestsOnceTheTailIsGone()
        {
            var x = Burst(10, 12.0);
            Work(Make(250), x, true, out int restedAt);
            Assert.That(restedAt, Is.GreaterThan(0), "it rests after the tail has died away");
        }

        [Test]
        public void ContinuousInputNeverRests()
        {
            var x = new float[Rate];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 220.0 * i / Rate));
            var a = Work(Make(250), x, true, out int restedAt);
            var b = Work(Make(250), x, false, out _);
            Assert.That(restedAt, Is.EqualTo(-1));
            Assert.That(a, Is.EqualTo(b), "bit-identical on continuous input");
        }
    }
}
