#nullable disable
using System.Xml.Serialization;
using NeoBuzz.Dsp;
using NeoBuzz.Groove;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo Groove's host-free core (docs/specs/neo-groove.md §5, §6): the analysis on its own thread, the saved template, the song that plays the same without the wave.</summary>
    [TestFixture]
    public class NeoGrooveCoreTests
    {
        const int Rate = 48000;

        static void Set(ParamValues v, int p, double value) => v.Set(p, Params.Table[p].Raw(value));
        static void Pick(ParamValues v, int p, string name) => v.Set(p, Array.IndexOf(Params.Table[p].Names, name));

        static float[] SwungLoop(out int length)
        {
            double step = 60.0 / 120 * Rate / 4;
            length = (int)Math.Round(step * 16);
            var x = new float[length];
            var rnd = new Random(9);
            var burst = new float[2000];
            for (int i = 0; i < burst.Length; i++) burst[i] = (float)((rnd.NextDouble() * 2 - 1) * Math.Exp(-i / 600.0));
            for (int s = 0; s < 16; s++)
            {
                int at = (int)Math.Round((s + ((s & 1) == 1 ? 0.3 : 0)) * step);
                double amp = (s % 4 == 0) ? 0.7 : 0.3;
                for (int i = 0; i < burst.Length && at + i < x.Length; i++) x[at + i] += (float)(amp * burst[i]);    // a loop: a tail past its end is cut
            }
            return x;
        }

        static GrooveCore Make(Action<ParamValues> setup)
        {
            var v = new ParamValues(Params.Table);
            setup?.Invoke(v);
            var c = new GrooveCore(v);
            c.Engine.SetSampleRate(Rate);
            return c;
        }

        /// <summary>Straight sixteenths through the engine for 4 beats; returns what was sent as (time, kind, note, velocity).</summary>
        static List<(long T, int Kind, int Note, int Vel)> Play(GrooveCore c, Action<int> beforeBlock = null)
        {
            var sent = new List<(long, int, int, int)>();
            const int block = 128;
            long pos = 0;
            double spb = 24000;
            var input = new List<(long T, bool On, int Note)>();
            for (int k = 0; k < 16; k++) { input.Add((k * 6000L, true, 60)); input.Add((k * 6000L + 3000, false, 60)); }
            int next = 0;
            c.Engine.SamplesPerBeat = spb;
            c.Engine.Playing = true;
            while (pos < 16 * 6000 + 30000)
            {
                beforeBlock?.Invoke((int)(pos / block));
                c.TakeFresh();
                c.Engine.Beat = pos / spb;
                while (next < input.Count && input[next].T < pos + block)
                {
                    c.Engine.Input(new GrooveEvent { Offset = (int)(input[next].T - pos), Kind = input[next].On ? GrooveEvent.On : GrooveEvent.Off, Data1 = (byte)input[next].Note, Data2 = 100 });
                    next++;
                }
                foreach (var e in c.Engine.Process(block)) sent.Add((pos + e.Offset, e.Kind, e.Data1, e.Data2));
                pos += block;
            }
            return sent;
        }

        [Test]
        public void TheAnalysisRunsOnItsOwnThread_AndTheAudioThreadKeepsWorking()
        {
            var c = Make(v => { Pick(v, P.Source, "Wave"); Pick(v, P.Grid, "1/16"); Pick(v, P.Bars, "1"); });
            var x = SwungLoop(out int len);
            long audioThread = Environment.CurrentManagedThreadId;
            Task task = null;
            var sent = Play(c, block => { if (block == 10) task = c.Analyse(new GrooveClip("loop", x, Rate, 3)); });
            task.Wait();
            Assert.That(c.AnalysisRuns, Is.EqualTo(1));
            Assert.That(c.AnalysisThreadId, Is.Not.EqualTo(audioThread), "the analysis ran off the thread that processes blocks");
            Assert.That(c.Status, Is.EqualTo(GrooveStatus.Done));
            Assert.That(sent.Count(s => s.Kind == GrooveEvent.On), Is.EqualTo(16), "blocks went on while it ran");
            // processing alone never analyses
            int runs = c.AnalysisRuns;
            c.TakeFresh();
            Play(c);
            Assert.That(c.AnalysisRuns, Is.EqualTo(runs));
            Assert.That(c.Engine.Stored, Is.Not.Null);
            Assert.That(c.Engine.Stored.Offset[1], Is.GreaterThan(2500).And.LessThan(3500), "the offbeat sixteenth is 0.3 of a step late");
        }

        [Test]
        public void ATemplateThatCouldNotBeMadeLeavesTheOldOneAndSaysWhy()
        {
            var c = Make(v => Pick(v, P.Source, "Wave"));
            var made = SwungLoop(out int len);
            c.Analyse(new GrooveClip("loop", made, Rate, 1)).Wait();
            c.TakeFresh();
            var before = c.Engine.Stored;
            c.Analyse(new GrooveClip("silence", new float[Rate * 3], Rate, 2)).Wait();
            c.TakeFresh();
            Assert.That(c.Status, Is.EqualTo(GrooveStatus.Failed));
            Assert.That(c.Reason, Is.Not.Empty);
            Assert.That(c.Engine.Stored, Is.SameAs(before));
            Assert.That(c.Origin.Slot, Is.EqualTo(1), "the song still says where the template came from");
        }

        [Test]
        public void TheSongPlaysTheSameAfterAReloadWithTheWaveRemoved()
        {
            Action<ParamValues> setup = v => { Pick(v, P.Source, "Wave"); Pick(v, P.Grid, "1/16"); Pick(v, P.Bars, "1"); Set(v, P.Timing, 100); Set(v, P.Velocity, 100); Set(v, P.Lookahead, 20); };
            var first = Make(setup);
            var x = SwungLoop(out int len);
            first.Analyse(new GrooveClip("break", x, Rate, 7)).Wait();
            first.TakeFresh();
            var played = Play(first);

            // The song is saved (state as XML, as ReBuzz saves a machine's state) and opened again: no wave reader, no wave, no analysis.
            var saved = first.Save();
            var xml = new XmlSerializer(typeof(GrooveState));
            GrooveState loaded;
            using (var w = new StringWriter()) { xml.Serialize(w, saved); using var r = new StringReader(w.ToString()); loaded = (GrooveState)xml.Deserialize(r); }
            var second = Make(setup);
            second.Load(loaded);
            var again = Play(second);

            Assert.That(second.Engine.Stored.SameContent(first.Engine.Stored), Is.True, "the template round-trips");
            Assert.That(again, Is.EqualTo(played), "the song plays the same");
            Assert.That(second.AnalysisRuns, Is.EqualTo(0));
            Assert.That(loaded.Slot, Is.EqualTo(7));
            Assert.That(loaded.WaveName, Is.EqualTo("break"));
            Assert.That(played.Count(s => s.Kind == GrooveEvent.On), Is.EqualTo(16));
        }

        [Test]
        public void ANewerOrBrokenTemplateIsLeftAlone_AndABuiltInPlays()
        {
            var c = Make(v => Pick(v, P.Source, "Wave"));
            c.Load(new GrooveState { Template = "not base64!!" });
            Assert.That(c.Engine.Stored, Is.Null);
            c.Load(new GrooveState { Template = Convert.ToBase64String(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 }) });
            Assert.That(c.Engine.Stored, Is.Null);
            Assert.That(c.Engine.Active, Is.Not.Null, "Source Wave with no template plays a straight groove");
            Assert.That(c.Engine.Active.Offset.All(o => o == 0));
            c.Load(null);
            Assert.That(c.Save().Template, Is.Empty);
        }

        [Test]
        public void ChangingTheTemplateMidSongLeavesNothingHanging()
        {
            var c = Make(v => { Pick(v, P.Source, "Wave"); Set(v, P.Lookahead, 20); Pick(v, P.LengthMode, "Follow groove"); });
            var x = SwungLoop(out int len);
            var sent = Play(c, block => { if (block % 40 == 7) c.Analyse(new GrooveClip("loop", x, Rate, 1)).Wait(); });
            Assert.That(sent.Count(s => s.Kind == GrooveEvent.On), Is.EqualTo(sent.Count(s => s.Kind == GrooveEvent.Off)));
            Assert.That(c.Engine.SoundingKeys, Is.EqualTo(0));
            Assert.That(c.Engine.Pending, Is.EqualTo(0));
        }
    }
}
