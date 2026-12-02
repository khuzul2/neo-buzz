using System.Security.Cryptography;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// AMP2d changes nothing for the Circuit engine of AMP2c (docs/specs/neo-amp.md, "One engine, a switch per section"): a state saved with Engine on Circuit
    /// (version 1: 37 values) loads as Tube + Push-pull + Physical, with the speaker and the Tube preamp at the saved cabinet's and voicing's own values, and renders
    /// the same bits as AMP2c's engine did. The hashes (SHA-256, first 24 hex of the float32 render) were taken on AMP2c's head (8e552697c) before AMP2d; no audio
    /// is stored. Regenerate only on purpose: NEO_AMP_PRINT_GOLDEN=1 dotnet test --filter NeoAmpCircuitUnchanged.
    /// </summary>
    [TestFixture]
    public class NeoAmpCircuitUnchangedTests
    {
        const double Seconds = 2.5;
        const int V1Count = 37;

        /// <summary>A state of version 1 (the first 37 parameters, set with the code below), migrated to the current table as a song saved then is.</summary>
        static ParamValues V1(Action<ParamValues> setup)
        {
            var v = new ParamValues(Params.Table);
            setup(v);
            var saved = new int[V1Count];
            for (int i = 0; i < V1Count; i++) saved[i] = v[i];
            var migrated = AmpMigrations.Chain.MigrateGlobals(1, saved);
            var r = new ParamValues(Params.Table);
            for (int i = 0; i < migrated.Length && i < Params.Table.Length; i++) r.Set(i, migrated[i]);
            return r;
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
            w.Put(1, "a burst", Burst(0.08, 0.03, 5), null);
            w.Put(3, "another burst", Burst(0.12, 0.05, 9), Burst(0.12, 0.05, 11));
            return w;
        }

        const int E = P.EngineKind;

        static IEnumerable<(string Name, Action<ParamValues> Setup, int Block, bool Waves)> Cases()
        {
            for (int vc = 0; vc < 8; vc++)
            {
                int c = vc;
                yield return ($"voicing{c}", v => { v.Set(E, 1); v.Set(P.Voicing, c); v.Set(P.Cabinet, 3); }, 256, false);
            }
            for (int q = 0; q < 3; q++)
            {
                int c = q;
                yield return ($"quality{c}", v => { v.Set(E, 1); v.Set(P.Quality, c); v.Set(P.Voicing, 5); v.Set(P.Master, 900); }, 256, false);
            }
            for (int cab = 0; cab <= 6; cab++)
            {
                int c = cab;
                yield return ($"cabinet{c}", v => { v.Set(E, 1); v.Set(P.Voicing, 2); v.Set(P.Cabinet, c); }, 256, false);
            }
            yield return ("mic far angled", v => { v.Set(E, 1); v.Set(P.Voicing, 4); v.Set(P.Cabinet, 1); v.Set(P.MicDist, 800); v.Set(P.MicAngle, 600); v.Set(P.MicType, 2); }, 256, false);
            yield return ("mic condenser", v => { v.Set(E, 1); v.Set(P.Voicing, 3); v.Set(P.Cabinet, 6); v.Set(P.MicType, 1); v.Set(P.MicPos, 100); }, 256, false);
            yield return ("two mics comb", v => { v.Set(E, 1); v.Set(P.Voicing, 4); v.Set(P.Cabinet, 3); v.Set(P.Mic2, 1); v.Set(P.Mic2Align, 0); }, 256, false);
            yield return ("two mics aligned", v => { v.Set(E, 1); v.Set(P.Voicing, 4); v.Set(P.Cabinet, 4); v.Set(P.Mic2, 1); v.Set(P.Mic2Align, 1); v.Set(P.MicBlend, 300); v.Set(P.Mic2Type, 2); }, 256, false);
            yield return ("wave1", v => { v.Set(E, 1); v.Set(P.Cabinet, AmpCabs.WaveCab); v.Set(P.CabWave, 0); }, 256, true);
            yield return ("two waves", v => { v.Set(E, 1); v.Set(P.Cabinet, AmpCabs.WaveCab); v.Set(P.CabWave, 0); v.Set(P.Wave2, 3); v.Set(P.WaveBlend, 350); }, 256, true);
            yield return ("wave missing", v => { v.Set(E, 1); v.Set(P.Cabinet, AmpCabs.WaveCab); v.Set(P.CabWave, 8); v.Set(P.MicDist, 200); }, 256, true);
            yield return ("mix amount", v => { v.Set(E, 1); v.Set(P.Voicing, 3); v.Set(P.Mix, 600); v.Set(P.Amount, 1500); }, 256, false);
            yield return ("block64", v => { v.Set(E, 1); v.Set(P.Voicing, 1); v.Set(P.Cabinet, 2); }, 64, false);
            yield return ("block100", v => { v.Set(E, 1); v.Set(P.Voicing, 6); v.Set(P.Cabinet, 4); }, 100, false);
            yield return ("defaults circuit", v => { v.Set(E, 1); }, 256, false);
        }

        static readonly Dictionary<string, string> Golden = new()
        {
            // GOLDEN-BEGIN
            ["voicing0"] = "062df728e621cc0d4d409fc4",
            ["voicing1"] = "de4d91db10d1dfadc9a02baf",
            ["voicing2"] = "2288cb5aa491d2a1df9f212c",
            ["voicing3"] = "5fd000e8508a1ce352a116a6",
            ["voicing4"] = "730f8bcb77e1fb35dcaf36f6",
            ["voicing5"] = "f6fcb84baed8731fa59c802d",
            ["voicing6"] = "b62622590b489e16dcc3fbdc",
            ["voicing7"] = "8ad8b73f4e8e871b912265fa",
            ["quality0"] = "14988ee4f77bcf6ce6526d80",
            ["quality1"] = "656a26f9774873d04337f17f",
            ["quality2"] = "5ae8494a4cf2ce5dfaccdf95",
            ["cabinet0"] = "21dc3b73030dcca2c2b0d4fd",
            ["cabinet1"] = "fc185eac709fc06fc9e041e8",
            ["cabinet2"] = "439e606d23041d593057553b",
            ["cabinet3"] = "2288cb5aa491d2a1df9f212c",
            ["cabinet4"] = "5fa982c3406336b2d77400b5",
            ["cabinet5"] = "39728bfe68fbcf7db21a22aa",
            ["cabinet6"] = "178af7fde2bed595f3eb0513",
            ["mic far angled"] = "3932047539a9491a7d053ce9",
            ["mic condenser"] = "15f496205ee8ba149bd29a3d",
            ["two mics comb"] = "6924b5bf9999d27a1fcff124",
            ["two mics aligned"] = "2efc6766d465ed57f62429bf",
            ["wave1"] = "384462dcaabe550e28ead422",
            ["two waves"] = "5636b4d891fc11a9d72017a3",
            ["wave missing"] = "82dc99d440de6876eaee524f",
            ["mix amount"] = "d7916835057c5471219abf7d",
            ["block64"] = "ff3560f654f418a539d5d3eb",
            ["block100"] = "807d29443f856f658ac7209e",
            ["defaults circuit"] = "5fd000e8508a1ce352a116a6",
            ["preset Clean — Glassy"] = "5014b2eade20df5046223808",
            ["preset Clean — Warm Jazz"] = "f23753e9d2770bb9cd650400",
            ["preset Crunch — Edge of Breakup"] = "903534ff3c1e82bceb2b158e",
            ["preset Crunch — Classic Rock"] = "8a5d1f13fb78aa585821d71d",
            ["preset Lead — Singing Sustain"] = "4d55bbaa667f5e62dae821f9",
            ["preset High Gain — Tight Rhythm"] = "b82183f3a96cf6e5e2984894",
            ["preset Bass — Round Clean"] = "ba562ceb34774ceb91ee83fc",
            ["preset Bass — Growl"] = "352dc8ee742cf89bfc2e12a6",
            // GOLDEN-END
        };

        /// <summary>The eight factory presets as AMP2c re-voiced them on the Circuit engine (the first 37 values by position): AMP2d ships main's presets again.</summary>
        internal static readonly Dictionary<string, string> CircuitPresets = new()
        {
            // PRESETS-BEGIN
            ["Clean — Glassy"] = "0=2;1=500;2=0;3=589;4=1;5=400;6=500;7=520;8=420;9=150;10=400;11=200;12=350;13=1;14=1;15=0;16=150;17=463;18=1000;19=0;20=25;21=488;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Clean — Warm Jazz"] = "0=2;1=500;2=0;3=589;4=0;5=1000;6=680;7=550;8=280;9=300;10=50;11=450;12=750;13=1;14=2;15=0;16=600;17=0;18=439;19=0;20=25;21=148;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Crunch — Edge of Breakup"] = "0=2;1=500;2=0;3=589;4=2;5=375;6=450;7=620;8=620;9=400;10=450;11=250;12=550;13=1;14=2;15=0;16=300;17=418;18=1000;19=0;20=25;21=562;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Crunch — Classic Rock"] = "0=2;1=500;2=167;3=589;4=3;5=600;6=550;7=680;8=520;9=550;10=400;11=400;12=700;13=1;14=3;15=0;16=250;17=0;18=1000;19=0;20=25;21=498;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Lead — Singing Sustain"] = "0=2;1=500;2=250;3=589;4=4;5=700;6=420;7=750;8=480;9=500;10=300;11=350;12=620;13=1;14=3;15=0;16=400;17=0;18=574;19=0;20=25;21=444;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["High Gain — Tight Rhythm"] = "0=2;1=500;2=417;3=458;4=5;5=825;6=550;7=250;8=680;9=100;10=600;11=550;12=550;13=1;14=3;15=0;16=200;17=502;18=1000;19=0;20=25;21=462;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Bass — Round Clean"] = "0=2;1=500;2=0;3=589;4=6;5=225;6=620;7=480;8=380;9=300;10=150;11=600;12=450;13=1;14=4;15=0;16=400;17=0;18=512;19=0;20=25;21=665;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Bass — Growl"] = "0=2;1=500;2=0;3=589;4=7;5=550;6=500;7=700;8=350;9=400;10=400;11=450;12=650;13=1;14=5;15=0;16=200;17=0;18=1000;19=0;20=25;21=442;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            // PRESETS-END
        };

        internal static ParamValues CircuitPreset(string name)
        {
            return V1(v => { foreach (var pair in CircuitPresets[name].Split(';')) { var a = pair.Split('='); v.Set(int.Parse(a[0]), int.Parse(a[1])); } });
        }

        [Test]
        public void CircuitRendersWhatAmp2cRendered()
        {
            var riff = AmpSources.Riff(Seconds);
            var now = new List<(string Name, string Hash)>();
            foreach (var c in Cases())
            {
                var v = V1(c.Setup);
                now.Add((c.Name, Hash(Run(Engine(v, c.Waves ? SongWaves() : null), riff, c.Block))));
            }
            if (Environment.GetEnvironmentVariable("NEO_AMP_PRINT_GOLDEN") == "1")
            {
                foreach (var n in now) TestContext.Out.WriteLine($"            [\"{n.Name}\"] = \"{n.Hash}\",");
                foreach (var p in PresetTests.AllPresets().Where(q => q.Machine == "Neo Amp"))
                {
                    var pv = new ParamValues(Params.Table);
                    foreach (var kv in p.Values) if (kv.Key >= 0) pv.Set(kv.Key, kv.Value);
                    TestContext.Out.WriteLine($"PRESET            [\"{p.Preset}\"] = \"{string.Join(";", Enumerable.Range(0, V1Count).Select(i => i + "=" + pv[i]))}\",");
                    now.Add(("preset " + p.Preset, Hash(Run(Engine(pv), AmpSources.ForPreset(p.Preset, Seconds)))));
                    TestContext.Out.WriteLine($"            [\"preset {p.Preset}\"] = \"{now[^1].Hash}\",");
                }
                Assert.Inconclusive("printed");
            }
            foreach (var kv in CircuitPresets) now.Add(("preset " + kv.Key, Hash(Run(Engine(CircuitPreset(kv.Key)), AmpSources.ForPreset(kv.Key, Seconds)))));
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
    }
}
