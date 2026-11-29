// SYN1b (docs/sdk/tempo-sync.md): the agent says the timing of Dye Essence, Neo Chip, Neo Step, Neo Chop and Neo Prism the way a person does,
// through each machine's manifest `timings`: "1/8 dotted", "1/16 quintuplet", "1 bar triplet", the lists' own legacy words and "raw:3".

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using ReBuzz.Agent.Mcp;
using ReBuzz.Agent.Model;
using V = ReBuzz.Agent.Model.ValueResolver;

namespace ReBuzz.AgentTests
{
    public class Syn1bTimingTests
    {
        static ParamInfo Info(ManifestParameter p) => new()
        {
            Name = p.Name, Index = p.Index, Min = p.Min, Max = p.Max, Default = p.Default, Mapping = p.Mapping,
            Describe = r => p.Mapping.Names[r - p.Min],
        };

        static string RepoRoot()
        {
            string root = AppContext.BaseDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "Machines", "NeoLfo"))) root = Path.GetDirectoryName(root);
            Assert.That(root, Is.Not.Null, "the repository");
            return root!;
        }

        static readonly (string Folder, int Timings)[] Machines =
        {
            ("NeoStep", 1), ("NeoChip", 6), ("NeoChop", 7), ("NeoPrism", 2), ("DyeEssence", 6),
        };

        [Test]
        public void EveryTimingTakesDivisionsAndFeelsInWords()
        {
            foreach (var (folder, count) in Machines)
            {
                var manifest = MachineManifest.Load(Directory.GetFiles(Path.Combine(RepoRoot(), "Machines", folder), "*.machine.json").Single())!;
                Assert.That(manifest.Timings, Has.Count.EqualTo(count), folder);
                foreach (var t in manifest.Timings)
                {
                    var division = Info(manifest.Parameters.Single(p => p.Name == t.Division));
                    var feel = Info(manifest.Parameters.Single(p => p.Name == t.Feel));
                    var f = manifest.Parameters.Single(p => p.Name == t.Feel);
                    Assert.That(f.Mapping.Names.Take(4), Is.EqualTo(new[] { "Straight", "Dotted", "Triplet", "Quintuplet" }.Take(f.Mapping.Names.Count)), folder + " " + t.Feel);
                    if (t.Rate.Length > 0) Assert.That(manifest.Parameters.Any(p => p.Name == t.Rate), Is.True, folder + ": " + t.Division + "'s free knob " + t.Rate);
                    var names = division.Mapping.Names;
                    string what = folder + " " + t.Division;

                    // The list's own words are taken as they are (legacy "1/8 dotted", "1/16T").
                    for (int i = 0; i < names.Count; i++)
                        Assert.That(V.ResolveTiming(division, feel, JsonValue.Create(names[i]), 0, out int? own), Is.EqualTo(division.Min + i), what + " " + names[i]);

                    // A plain division with every Feel the picker has; the division's index is the plain entry, the Feel is the feel's index.
                    foreach (string plain in new[] { "1/16", "1/8", "1/4", "1 bar" })
                    {
                        int at = names.ToList().IndexOf(plain);
                        if (at < 0) continue;
                        string[] words = { "dotted", "triplet", "quintuplet" };
                        for (int w = 0; w < words.Length; w++)
                        {
                            string phrase = plain + " " + words[w];
                            int own = names.ToList().IndexOf(phrase);
                            int raw = V.ResolveTiming(division, feel, JsonValue.Create(phrase), 0, out int? fr);
                            if (own >= 0) { Assert.That(raw, Is.EqualTo(own), what + " " + phrase + " is the list's own word"); continue; }
                            if (w + 1 < f.Mapping.Names.Count) { Assert.That(raw, Is.EqualTo(division.Min + at), what + " " + phrase); Assert.That(fr, Is.EqualTo(w + 1), what + " " + phrase); }
                        }
                    }

                    // Free is a word of the list, a number is a raw value, and "raw:" is too.
                    int free = names.ToList().IndexOf("Free");
                    if (free >= 0) Assert.That(V.ResolveTiming(division, feel, JsonValue.Create("free"), 0, out _), Is.EqualTo(division.Min + free), what);
                    Assert.That(V.ResolveTiming(division, feel, JsonValue.Create("raw:3"), 0, out _), Is.EqualTo(3), what);
                    Assert.That(V.ResolveTiming(division, feel, JsonValue.Create(2), 0, out _), Is.EqualTo(2), what + ": a number is the raw value");
                    Assert.Throws<ToolError>(() => V.ResolveTiming(division, feel, JsonValue.Create("1/7 dotted"), 0, out _), what);
                }
            }
        }

        [Test]
        public void NeoStepSaysBarsAndSixtyFourths()
        {
            var manifest = MachineManifest.Load(Directory.GetFiles(Path.Combine(RepoRoot(), "Machines", "NeoStep"), "*.machine.json").Single())!;
            var rate = Info(manifest.Parameters.Single(p => p.Name == "Rate"));
            var feel = Info(manifest.Parameters.Single(p => p.Name == "Feel"));
            int Say(string text, out int? f) => V.ResolveTiming(rate, feel, JsonValue.Create(text), 0, out f);
            Assert.That(Say("8 bars", out _), Is.EqualTo(rate.Mapping.Names.ToList().IndexOf("8 bars")));
            Assert.That(Say("1/64", out _), Is.EqualTo(rate.Mapping.Names.ToList().IndexOf("1/64")));
            Assert.That(Say("1 bar triplet", out int? f1), Is.EqualTo(rate.Mapping.Names.ToList().IndexOf("1 bar")));
            Assert.That(f1, Is.EqualTo(2));
            Assert.That(Say("1/16 quintuplet", out int? f2), Is.EqualTo(rate.Mapping.Names.ToList().IndexOf("1/16")));
            Assert.That(f2, Is.EqualTo(3));
        }
    }
}
