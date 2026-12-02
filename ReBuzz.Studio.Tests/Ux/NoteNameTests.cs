// UX15 (#254): one note name everywhere. MIDI 60 is "C3", "C4" or "C-5" as Preferences say, in the machine keyboard, in the parameter
// values of the Neo machines and in every Neo editor that prints a pitch. The editors take their names from NoteText, whose source the
// studio sets to BuzzGUI.Common.NoteNames; no editor keeps a table of letters or counts octaves itself (a source rule over the editors).

using System.Text.RegularExpressions;
using BuzzGUI.Common;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace ReBuzz.Studio.Tests.Ux
{
    [TestFixture]
    public class NoteNameTests
    {
        static readonly NoteNaming[] Namings = { NoteNaming.C3, NoteNaming.Scientific, NoteNaming.Buzz };

        // The editors that print a pitch: the pad texts, the chord's sent notes and keys, the notes strip, the keyboards and rolls.
        static readonly string[] Editors =
        {
            "Machines/NeoDrums/DrumsViews.cs", "Machines/NeoChord/NeoChordEditor.cs", "Machines/NeoHarmony/NeoHarmonyEditor.cs",
            "Machines/NeoMutate/NeoMutateEditor.cs", "Machines/NeoNotes/NeoNotesEditor.cs", "Machines/NeoTune/NeoTuneEditor.cs",
            "Machines/NeoVoiceToMidi/NeoVoiceToMidiEditor.cs", "Machines/NeoAudioToMidi/NeoAudioToMidiEditor.cs",
            "Machines/NeoFm6/Engine/FmText.cs",
        };

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            return null;
        }

        static void InEachNaming(Action<NoteNaming> check)
        {
            var was = NoteNames.Naming;
            try { foreach (var n in Namings) { NoteNames.Naming = n; check(n); } }
            finally { NoteNames.Naming = was; }
        }

        [Test]
        public void TheStudioGivesTheMachinesTheAppsNoteNames()
        {
            InEachNaming(n =>
            {
                string keyboard = KeyboardFace.NoteName(60);
                Assert.That(NoteText.Name(60), Is.EqualTo(keyboard), $"{n}: NoteText");
                Assert.That(Scales.Name(60), Is.EqualTo(keyboard), $"{n}: Scales.Name");
                Assert.That(NoteText.Name(61), Is.EqualTo(NoteNames.Name(61)), $"{n}: 61");
            });
            Assert.That(NoteText.Source, Is.Not.Null);
        }

        [Test]
        public void ANoteParameterShowsTheSameNameAsTheMachineKeyboard()
        {
            var asInt = new ParamDef(0, "root", "Root", 0, 127, 60, MapKind.Int, a: 0, unit: "note");
            var asLin = new ParamDef(0, "root", "Root", 0, 127, 60, MapKind.Linear, a: 0, b: 127, unit: "note", digits: 0);
            InEachNaming(n =>
            {
                Assert.That(asInt.Describe(60), Is.EqualTo(KeyboardFace.NoteName(60)), $"{n}: int");
                Assert.That(asLin.Describe(60), Is.EqualTo(KeyboardFace.NoteName(60)), $"{n}: lin");
            });
        }

        [TestCase("Machines/NeoShift/Params.def", "Root")]
        [TestCase("Machines/DyeEssence/Params.def", "ASmpRoot")]
        [TestCase("Machines/DyeEssence/Params.def", "BSmpRoot")]
        [TestCase("Machines/DyeEssence/Params.def", "CSmpRoot")]
        [TestCase("Machines/NeoHarmony/Params.def", "LowNote")]
        [TestCase("Machines/NeoHarmony/Params.def", "HighNote")]
        [TestCase("Machines/NeoFm6/Params.def", "O1Break")]
        [TestCase("Machines/NeoFm6/Params.def", "O6Break")]
        public void ARootParameterIsANoteNotAMidiNumber(string def, string id)
        {
            string root = RepoRoot();
            Assert.That(root, Is.Not.Null);
            var line = File.ReadAllLines(Path.Combine(root, def)).First(l => Regex.IsMatch(l, "^" + id + @"\s"));
            Assert.That(line, Does.Match(@"\sint (0|21) note\s"), "its unit is note");
            Assert.That(line, Does.Not.Contain("C4"), "its text names no octave");
        }

        [TestCaseSource(nameof(Editors))]
        public void AnEditorNamesPitchesThroughNoteText(string file)
        {
            string root = RepoRoot();
            Assert.That(root, Is.Not.Null);
            string code = File.ReadAllText(Path.Combine(root, file));
            Assert.That(code, Does.Contain("NoteText.Name("), file + " uses the one naming");
            Assert.That(code, Does.Not.Contain("\"C#\", \"D\""), file + " keeps no table of letters");
            Assert.That(code, Does.Not.Match(@"/ 12 - 1"), file + " counts no octaves itself (C4 = 60)");
            Assert.That(code, Does.Not.Match(@"""C"" \+ "), file + " writes no \"C\" + octave label");
        }
    }
}
