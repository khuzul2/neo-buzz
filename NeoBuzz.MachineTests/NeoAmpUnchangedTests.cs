using System.Security.Cryptography;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// AMP2a changes nothing for what existed (docs/specs/neo-amp.md, "The Engine switch"): with Engine on Classic every factory preset of main (kept as a table of its values, because AMP2c re-voiced the shipped ones on the Circuit engine) and a set of
    /// settings (every voicing, quality and cabinet, the mic position and the cuts, a wave as the cabinet, Mix, Amount, odd block sizes, the tuner)
    /// render the same bits as on origin/main. The hashes below (SHA-256, first 24 hex of the float32 render) were taken on origin/main (commit
    /// d8772b403) before the change; no audio is stored. An old song (version 0: 24 saved values, no Engine) goes through the migration to the
    /// same bits. Regenerate only on purpose: NEO_AMP_PRINT_GOLDEN=1 dotnet test --filter NeoAmpUnchanged.
    /// </summary>
    [TestFixture]
    public class NeoAmpUnchangedTests
    {
        const double Seconds = 2.5;

        /// <summary>The values of version 0 (what a song saved before AMP2 holds): the 24 parameters of origin/main.</summary>
        static ParamValues Old(Action<ParamValues> setup = null)
        {
            var v = new ParamValues(Params.Table);
            v.Set(P.EngineKind, 0);   // CAPTURE-STRIP
            setup?.Invoke(v);
            return v;
        }

        static string Hash(float[] y)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(y.AsSpan()));
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()[..24];
        }

        static FakeWaves SongWaves()
        {
            var w = new FakeWaves();
            var burst = Burst(0.08, 0.03, 5);
            w.Put(1, "a burst", burst, null);
            w.Put(3, "another burst", Burst(0.12, 0.05, 9), Burst(0.12, 0.05, 11));
            return w;
        }

        static IEnumerable<(string Name, Action<ParamValues> Setup, int Block, bool Waves)> Cases()
        {
            for (int vc = 0; vc < 8; vc++)
            {
                int c = vc;
                yield return ($"voicing{c}", v => { Voicing(v, c); Cabinet(v, 3); }, 256, false);
            }
            for (int q = 0; q < 3; q++)
            {
                int c = q;
                yield return ($"quality{c}", v => { v.Set(P.Quality, c); Pct(v, P.Master, 90); }, 256, false);
            }
            for (int cab = 0; cab <= 6; cab++)
            {
                int c = cab;
                yield return ($"cabinet{c}", v => { Voicing(v, 2); Cabinet(v, c); }, 256, false);
            }
            foreach (int pos in new[] { 0, 500, 1000 })
            {
                int p = pos;
                yield return ($"mic{p}", v => { Voicing(v, 4); Cabinet(v, 1); v.Set(P.MicPos, p); }, 256, false);
            }
            yield return ("cuts", v => { Voicing(v, 5); Cabinet(v, 5); v.Set(P.LowCut, 400); v.Set(P.HighCut, 600); }, 256, false);
            yield return ("wave1", v => { Cabinet(v, AmpCabs.WaveCab); WaveSlot(v, 1); }, 256, true);
            yield return ("wave3 stereo", v => { Cabinet(v, AmpCabs.WaveCab); WaveSlot(v, 3); v.Set(P.MicPos, 800); }, 256, true);
            yield return ("wave missing", v => { Cabinet(v, AmpCabs.WaveCab); WaveSlot(v, 9); }, 256, true);
            yield return ("mix amount", v => { Voicing(v, 3); v.Set(P.Mix, 600); v.Set(P.Amount, 1500); }, 256, false);
            yield return ("gate", v => { Voicing(v, 5); v.Set(P.GateThresh, 400); v.Set(P.GateRelease, 300); Pct(v, P.Gain, 80); }, 256, false);
            yield return ("block64", v => { Voicing(v, 1); Cabinet(v, 2); }, 64, false);
            yield return ("block100", v => { Voicing(v, 6); Cabinet(v, 4); }, 100, false);
            yield return ("tuner", v => { v.Set(P.Tuner, 1); }, 256, false);
            yield return ("defaults", v => { }, 256, false);
        }

        /// <summary>The 24 values (position=raw) of each of main's eight factory presets as origin/main shipped them. AMP2c re-voiced the factory presets on the Circuit
        /// engine, so the presets as Classic played them are kept here: they, not Presets.txt, are what must still render the bits of origin/main.</summary>
        internal static readonly Dictionary<string, string> MainPresets = new()
        {
            ["Clean — Glassy"] = "0=2;1=500;2=0;3=589;4=1;5=225;6=380;7=520;8=720;9=150;10=600;11=200;12=350;13=1;14=1;15=0;16=150;17=463;18=1000;19=0;20=25;21=592;22=1000;23=1000",
            ["Clean — Warm Jazz"] = "0=2;1=500;2=0;3=589;4=0;5=250;6=680;7=550;8=280;9=300;10=50;11=450;12=450;13=1;14=2;15=0;16=600;17=0;18=439;19=0;20=25;21=802;22=1000;23=1000",
            ["Crunch — Edge of Breakup"] = "0=2;1=500;2=0;3=589;4=2;5=375;6=450;7=620;8=620;9=400;10=450;11=250;12=550;13=1;14=2;15=0;16=300;17=418;18=1000;19=0;20=25;21=515;22=1000;23=1000",
            ["Crunch — Classic Rock"] = "0=2;1=500;2=167;3=589;4=3;5=600;6=550;7=680;8=520;9=550;10=400;11=400;12=700;13=1;14=3;15=0;16=250;17=0;18=1000;19=0;20=25;21=452;22=1000;23=1000",
            ["Lead — Singing Sustain"] = "0=2;1=500;2=250;3=589;4=4;5=700;6=420;7=750;8=480;9=500;10=300;11=350;12=620;13=1;14=3;15=0;16=400;17=0;18=574;19=0;20=25;21=444;22=1000;23=1000",
            ["High Gain — Tight Rhythm"] = "0=2;1=500;2=417;3=458;4=5;5=825;6=550;7=250;8=680;9=100;10=600;11=550;12=550;13=1;14=3;15=0;16=200;17=502;18=1000;19=0;20=25;21=402;22=1000;23=1000",
            ["Bass — Round Clean"] = "0=2;1=500;2=0;3=589;4=6;5=225;6=620;7=480;8=380;9=300;10=150;11=600;12=450;13=1;14=4;15=0;16=400;17=0;18=512;19=0;20=25;21=665;22=1000;23=1000",
            ["Bass — Growl"] = "0=2;1=500;2=0;3=589;4=7;5=550;6=500;7=700;8=580;9=400;10=500;11=450;12=650;13=1;14=5;15=0;16=200;17=0;18=1000;19=0;20=25;21=308;22=1000;23=1000",
        };

        static IEnumerable<(string Name, ParamValues Values, float[] Source)> PresetCases()
        {
            foreach (var kv in MainPresets)
            {
                var v = Old();
                foreach (var pair in kv.Value.Split(';')) { var a = pair.Split('='); v.Set(int.Parse(a[0]), int.Parse(a[1])); }
                yield return ("preset " + kv.Key, v, AmpSources.ForPreset(kv.Key, Seconds));
            }
        }

        static readonly Dictionary<string, string> Golden = new()
        {
            // GOLDEN-BEGIN
            ["block100"] = "9b59684c9c5570252dbeab15",
            ["block64"] = "2123431fcc1c611810ee51f1",
            ["cabinet0"] = "6385c11b077d197ed0d1c116",
            ["cabinet1"] = "58f799307b8e4aa55d24f272",
            ["cabinet2"] = "00accc30eb2a8d04e418598c",
            ["cabinet3"] = "5cd523379ae0816c156d9563",
            ["cabinet4"] = "21592e34da85ca11aa8cf495",
            ["cabinet5"] = "c8a73c668c389b716084d70f",
            ["cabinet6"] = "7ed95bac9d8529a4f811bfc4",
            ["cuts"] = "0d58d9e1861730f96c5b8812",
            ["defaults"] = "e320c0a1ee917eb2fde2f06c",
            ["gate"] = "b91cc312867f72444819afee",
            ["mic0"] = "357fd63f80baa5e8be155689",
            ["mic1000"] = "c22ad7bbe5fd2766eabe6a0d",
            ["mic500"] = "26264d39bacc05638de227d4",
            ["mix amount"] = "a7429fc49ac54a6cd760f252",
            ["preset Bass — Growl"] = "c0fbf8d998292d4061ad918d",
            ["preset Bass — Round Clean"] = "22b656a1e10eda443eb0c708",
            ["preset Clean — Glassy"] = "6c4de3abbdcf4dfdbf74f76e",
            ["preset Clean — Warm Jazz"] = "b7926f49dfa7350ea53ae196",
            ["preset Crunch — Classic Rock"] = "d2bdd92b5cfade49457b0216",
            ["preset Crunch — Edge of Breakup"] = "dbf7d4e06af7893710ea4021",
            ["preset High Gain — Tight Rhythm"] = "058081d1e8d50aec00e327ce",
            ["preset Lead — Singing Sustain"] = "f0e709aa7c42617d8cec407b",
            ["quality0"] = "e51555b1467cdb51d72452a4",
            ["quality1"] = "7f110cdebdf8d49a34251133",
            ["quality2"] = "206b065af18477633e9e5eaf",
            ["tuner"] = "a6219352feb61f3026348bde",
            ["voicing0"] = "3db5e539e1f0ff1504e34560",
            ["voicing1"] = "d27e3b58e426669bdfdce4af",
            ["voicing2"] = "5cd523379ae0816c156d9563",
            ["voicing3"] = "e320c0a1ee917eb2fde2f06c",
            ["voicing4"] = "bd04744af53d15e0b0314a15",
            ["voicing5"] = "f9582bc11993bbd758a0293f",
            ["voicing6"] = "f59ea15eb502a44163da17d3",
            ["voicing7"] = "f0755ce1adc76a32fb0ae8fa",
            ["wave missing"] = "e320c0a1ee917eb2fde2f06c",
            ["wave1"] = "771323ad6f0ca95e70c279b9",
            ["wave3 stereo"] = "b9a2a2c2dbb275f7d8820dab",
            // GOLDEN-END
        };

        [Test]
        public void ClassicRendersWhatOriginMainRendered()
        {
            var riff = AmpSources.Riff(Seconds);
            var now = new List<(string Name, string Hash)>();
            foreach (var c in Cases())
            {
                var v = Old(c.Setup);
                var y = Run(Engine(v, c.Waves ? SongWaves() : null), riff, c.Block);
                now.Add((c.Name, Hash(y)));
            }
            foreach (var (name, v, x) in PresetCases()) now.Add((name, Hash(Run(Engine(v), x))));
            if (Environment.GetEnvironmentVariable("NEO_AMP_PRINT_GOLDEN") == "1")
            {
                foreach (var n in now) TestContext.Out.WriteLine($"            [\"{n.Name}\"] = \"{n.Hash}\",");
                Assert.Inconclusive("printed");
            }
            var problems = new List<string>();
            foreach (var n in now)
            {
                if (!Golden.TryGetValue(n.Name, out var old)) problems.Add(n.Name + ": not in the golden list");
                else if (old != n.Hash) problems.Add(n.Name + ": the render changed");
            }
            Assert.That(Golden.Count, Is.EqualTo(now.Count));
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            TestContext.Out.WriteLine($"{now.Count} renders compared");
        }

        [Test]
        public void AnOldSongLoadsAsClassicThroughTheMigrationAndRendersTheSameBits()
        {
            // A song saved at version 0: the 24 values of origin/main by position, nothing for the parameters AMP2 appended.
            var table = Params.Table;
            int old = AmpMigrations.Version0.Length;
            Assert.That(old, Is.EqualTo(24));
            var saved = new int[old];
            var source = new ParamValues(table);
            Voicing(source, 2); Cabinet(source, 3); Pct(source, P.Gain, 70); source.Set(P.MicPos, 650); source.Set(P.LowCut, 200); source.Set(P.Quality, 0);
            for (int i = 0; i < old; i++) saved[i] = source[i];
            Assert.That(AmpMigrations.Chain.Current, Is.EqualTo(2));
            var migrated = AmpMigrations.Chain.MigrateGlobals(0, saved);
            var v = new ParamValues(table);
            for (int i = 0; i < migrated.Length && i < table.Length; i++) v.Set(i, migrated[i]);
            Assert.That(v[P.EngineKind], Is.EqualTo(0), "an old song is Classic");
            Assert.That(new ParamValues(table)[P.EngineKind], Is.EqualTo(0), "the default is Classic: a song, preset or map that names no Engine plays as it did");

            var riff = AmpSources.Riff(Seconds);
            var viaSong = Hash(Run(Engine(v), riff));
            var direct = Old(s => { Voicing(s, 2); Cabinet(s, 3); Pct(s, P.Gain, 70); s.Set(P.MicPos, 650); s.Set(P.LowCut, 200); s.Set(P.Quality, 0); });
            Assert.That(viaSong, Is.EqualTo(Hash(Run(Engine(direct), riff))));
            for (int i = 0; i < old; i++) Assert.That(v[i], Is.EqualTo(saved[i]), table[i].Name);
        }

        [Test]
        public void AUserPresetSavedOnMainNamesNoEngineAndPlaysOnClassicAsItDid()
        {
            // Preset.Apply gives a parameter the preset does not name its default (machines.md section 3.3): the 24 values main's presets name, nothing
            // else, and the default for the rest. That must be Classic, and the render the bits origin/main made of the same values.
            var table = Params.Table;
            Assert.That(table[P.EngineKind].Default, Is.EqualTo(0), "Engine's default is Classic");
            int checkedPresets = 0;
            foreach (var kv in MainPresets)
            {
                var v = new ParamValues(table);   // every parameter at its default, as Preset.Apply leaves one the preset does not name
                foreach (var pair in kv.Value.Split(';')) { var a = pair.Split('='); v.Set(int.Parse(a[0]), int.Parse(a[1])); }
                Assert.That(v[P.EngineKind], Is.EqualTo(0), kv.Key);
                var y = Run(Engine(v), AmpSources.ForPreset(kv.Key, Seconds));
                Assert.That(Hash(y), Is.EqualTo(Golden["preset " + kv.Key]), kv.Key + " renders what origin/main rendered");
                checkedPresets++;
            }
            Assert.That(checkedPresets, Is.EqualTo(8));
        }
    }
}
