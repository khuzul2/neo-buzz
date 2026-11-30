// Neo Script's gates (docs/specs/neo-script.md §9).
using NeoBuzz.Dsp;
using NeoBuzz.Script;
using System.IO;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class NeoScriptTests
    {
        const string Floor = @"
grid: 1/16
on_step:
  - every: 4
    do:
      - note: {pitch: C1, vel: 110, len: 0.5}
";

        [Test]
        public void ASimpleScriptPlaysOnTheGrid()
        {
            var rig = new ScriptRig(Floor);
            rig.RunBars(2);
            var ons = rig.Ons.ToList();
            Assert.That(ons.Count, Is.EqualTo(8));
            Assert.That(ons.Select(o => o.Note).Distinct(), Is.EqualTo(new[] { 36 }));
            // 120 bpm at 48 kHz: a beat is 24000 samples; every fourth sixteenth is a beat
            Assert.That(ons.Select(o => o.At), Is.EqualTo(Enumerable.Range(0, 8).Select(i => (long)i * 24000)));
            Assert.That(ScriptRig.Balance(rig.Log), Is.Empty);
        }

        /// <summary>The factory presets' script texts, read from Presets.txt (a line break is written \n there).</summary>
        public static List<(string Name, string Text)> PresetScripts()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "ReBuzz.sln"))) dir = Path.GetDirectoryName(dir);
            var list = new List<(string, string)>();
            string name = null;
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "Machines", "NeoScript", "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name = line.Substring(8).TrimEnd('"');
                else if (line.StartsWith("state Script = ")) list.Add((name, line.Substring(15).Replace("\\n", "\n")));
            }
            return list;
        }

        [Test]
        public void EveryPresetCompilesAndPlaysSomethingDifferent()
        {
            var presets = PresetScripts();
            Assert.That(presets.Count, Is.EqualTo(8));
            var hashes = new HashSet<ulong>();
            foreach (var (name, text) in presets)
            {
                var r = ScriptCompiler.Compile(text);
                Assert.That(r.Ok, Is.True, name + ": " + r.Error);
                var rig = new ScriptRig(text);
                rig.NoteOn(0, 60, 100); rig.NoteOn(100, 64, 100); rig.NoteOn(200, 67, 100);
                rig.RunBars(8);
                rig.Playing = false; rig.Run(4800); // the stop lets every sounding note go
                Assert.That(rig.Ons.Count(), Is.GreaterThan(16), name);
                Assert.That(ScriptRig.Balance(rig.Log), Is.Empty, name);
                Assert.That(hashes.Add(rig.Hash()), Is.True, name + " plays the same as another preset");
            }
        }
    }
}
