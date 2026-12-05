// Fork (docs/specs/ui-gallery.md): the UI gallery, the piano roll. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        /// <summary>Takes a shot, or lists why not and goes on.</summary>
        /// <summary>A machine of the gear with a clip of notes, shown in the piano roll maximised, Fold: playable chosen (the note-map shots).</summary>
        static object NoteMapShot(MainWindow window, string gear, string name, System.Action<MachineCore, System.Action<MachineCore, string, int>> setup, (int Tick, int Key)[] notes, int extra = -1)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.First(m => m.Name == name);
            setup(machine, (m, p, v) => m.ParameterGroups[1].Parameters.First(x => x.Name == p).SetValue(0, v));
            machine.CreateClip(name + " beat", 16);
            window.Detail.ShowPage(true, true);
            ClipView.Edit(machine.ClipsList.First(p => p.Name == name + " beat"));
            Wait(250);
            var roll = ClipView.Page.Roll;
            roll.Poll();
            foreach (var (tick, key) in notes) roll.Roll.AddNote(tick * ClipEvent.TimeBase, key);
            if (extra >= 0) roll.Roll.AddNote(12 * ClipEvent.TimeBase, extra);
            Wait(150);
            roll.FoldBox.SelectedIndex = 3;
            Wait(250);
            return machine;
        }

        /// <summary>TM1: a Neo Sampler in Tracker mode with nine named song waves and a break of notes, each on its sample; what: 0 roll, 1 picker, 2 mixed selection, 3 Sample lane, 4 zoomed out.</summary>
        static void SampleRollShot(MainWindow window, string id, int what)
        {
            string dir = NeoBuzz.TestSupport.TestTemp.Path("gallery-samples-" + System.Environment.ProcessId);
            System.IO.Directory.CreateDirectory(dir);
            string[] names = { "Break · kick", "Break · snare", "Break · snare roll", "Break · hat", "Break · kick and hat", "Break · ride", "Break · crash tail", "Break · ghost snare", "Stab · A minor" };
            int existing = Core.SongCore.Wavetable.Waves.Count(w => w != null);
            if (existing == 0)
                for (int i = 0; i < names.Length; i++)
                    ReBuzz.Agent.WaveEdits.Load(Core, SamplerPickerTests.Wav(dir, "g" + i, 0.08 + 0.06 * (i % 5), i + 11), -1, names[i], false, out _);
            string name = "Breaks" + what;
            Core.SongCore.CreateMachine("Neo Sampler", null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.First(m => m.Name == name);
            machine.ParameterGroups[1].Parameters.First(x => x.Name == "Mode").SetValue(0, 2);
            machine.CreateClip("Jungle", 16);
            window.Detail.ShowPage(true, true);
            ClipView.Edit(machine.ClipsList.First(p => p.Name == "Jungle"));
            Wait(250);
            var roll = ClipView.Page.Roll;
            roll.Poll();
            var busy = machine.ManagedMachine?.GetType().GetProperty("Busy");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (busy?.GetValue(machine.ManagedMachine) is true && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
            const int TB = ClipEvent.TimeBase;
            var line = new ClipNote[]
            {
                new(0, TB * 2, 48, 112, 0, 1), new(TB * 2, TB, 48, 100, 0, 4), new(TB * 3, TB, 48, 100, 0, 4), new(TB * 4, TB * 2, 50, 110, 0, 2),
                new(TB * 6, TB, 48, 90, 0, 8), new(TB * 7, TB, 48, 100, 0, 3), new(TB * 8, TB * 2, 48, 112, 0, 5), new(TB * 10, TB, 53, 100, 0, 4),
                new(TB * 11, TB, 53, 96, 0, 6), new(TB * 12, TB * 2, 55, 110, 0, 7), new(TB * 14, TB, 48, 100, 0, 9), new(TB * 15, TB, 48, 100, 0, 2),
            };
            ReBuzz.Core.Notes.SongNotes.For(Core, machine.ClipsList.First(p => p.Name == "Jungle")).Edit(null, line);
            Wait(150);
            roll.Poll();
            roll.FoldBox.SelectedIndex = 1;
            Wait(250);
            string text = "Neo Sampler in Tracker mode, the Jungle clip: a chip on every note names its sample, and the colour follows the sample.";
            if (what == 0) { }
            else if (what == 1) { roll.Roll.SelectOnly(new[] { 1 }); roll.Roll.RequestPicker(); text += " The picker is open on the snare."; }
            else if (what == 2) { roll.Roll.SelectOnly(new[] { 0, 1, 2, 3 }); roll.Roll.RequestPicker(); text += " The picker over a mixed selection: it applies to four notes with different samples."; }
            else if (what == 3) { roll.LowerBox.SelectedIndex = roll.LowerBox.Items.Cast<object>().ToList().FindIndex(o => o.ToString() == "Sample"); text += " The Sample lane under the roll."; }
            else { roll.Roll.TickWidth = 3; text += " Zoomed out: the notes are too short for a chip and keep their colour."; }
            Wait(300);
            Shot(window, id, text, "Open a Neo Sampler's clip in the Piano roll with the sampler's Mode set to Tracker; S opens the picker, the lane box picks the Sample lane.");
        }

        static void RollShots(MainWindow window, GallerySong.Song demo)
        {
            // The piano roll in the detail panel (ux-overhaul.md P3b): the same clip as the Tracker above, as a note grid.
            Try("058-piano-roll", () =>
            {
                window.Detail.ShowPage(true, true);
                ClipView.Edit(demo.LineA);
                Wait(250);
                var roll = ClipView.Page.Roll;
                roll.Poll();
                roll.Roll?.SelectAll();
                Wait(100);
                Shot(window, "058-piano-roll", "Piano roll: Bass's Line A, the same clip as the Tracker (the notes of its MIDI lanes), maximised over the window, all notes selected.",
                    "The Piano roll button in the detail bar (Alt+Cmd+4), after choosing a clip.");
                window.Detail.SetPage(false);
            });

            // UX45: the Session's ⌘ double-click opens this same roll; floated it is a window of its own (047, the old shot of the Session's second roll).
            Try("047-session-piano-roll", () =>
            {
                window.Detail.SetPage(true);
                ClipView.Edit(demo.Hook);
                Wait(250);
                var floated = window.Detail.FloatRoll();
                Wait(250);
                floated.Roll.Poll();
                Shot(floated, "047-session-piano-roll", "The piano roll of Lead's Hook clip floated in a window of its own: the detail panel's one roll, with Grid, Snap, Quantize, Key, Fold, Ghosts and the lane chooser.",
                    "⌘ + double-click a clip in the Session View, then Float in the detail bar.");
                floated.Close();
                window.Detail.SetPage(false);
            });

            // Note maps (daw-modes.md §8.9, NM1): the key column names the rows of a machine that says which keys play, and Fold: playable
            // shows those keys (and any key that holds notes): a Neo Sampler kit of six zones, and Neo Drums.
            Try("059-piano-roll-note-map-kit", () =>
            {
                NoteMapShot(window, "Neo Sampler", "Kit", (m, set) =>
                {
                    set(m, "Mode", 1);
                    set(m, "Kit base", 36);
                    int[] waves = { 201, 203, 204, 206, 207, 205 };
                    for (int z = 0; z < 16; z++) set(m, $"Z{z + 1} wave", z < waves.Length ? waves[z] : 0);
                }, new (int, int)[] { (0, 36), (4, 41), (8, 36), (8, 37), (12, 39), (14, 39), (2, 39), (6, 39), (10, 39), (10, 41) }, extra: 61);
                Shot(window, "059-piano-roll-note-map-kit", "Piano roll on a Neo Sampler kit of six zones (Kick, Snare, Clap, Closed hat, Open hat, Rim): the key column names each row with its key, and Fold: playable shows the six keys that make a sound plus the one row that holds a note on a key with no sound (dimmed, 61).",
                    "Open a Neo Sampler's clip in the Piano roll; the fold box ▸ Fold: Playable Keys.");
                window.Detail.SetPage(false);
            });
            Try("061-piano-roll-note-map-drums", () =>
            {
                NoteMapShot(window, "Neo Drums", "Drums", (m, set) => { },
                    new (int, int)[] { (0, 36), (4, 38), (8, 36), (12, 38), (0, 42), (2, 42), (4, 42), (6, 42), (8, 42), (10, 42), (12, 42), (14, 46), (15, 49) });
                Shot(window, "061-piano-roll-note-map-drums", "Piano roll on Neo Drums: its voices by name on their keys (kick, snare, hats, toms, cymbals), Fold: playable showing only the keys the drum machine plays.",
                    "Open a Neo Drums clip in the Piano roll; the fold box ▸ Fold: Playable Keys.");
                window.Detail.SetPage(false);
            });

            // A sample per note (TM1): a Neo Sampler in Tracker mode, the roll with a chip on every note, the picker, the Sample lane.
            Try("062-sample-roll", () =>
            {
                SampleRollShot(window, "062-sample-roll", 0);
                window.Detail.SetPage(false);
            });
            Try("063-sample-picker", () =>
            {
                SampleRollShot(window, "063-sample-picker", 1);
                window.Detail.SetPage(false);
            });
            Try("064-sample-picker-mixed", () =>
            {
                SampleRollShot(window, "064-sample-picker-mixed", 2);
                window.Detail.SetPage(false);
            });
            Try("065-sample-lane", () =>
            {
                SampleRollShot(window, "065-sample-lane", 3);
                window.Detail.SetPage(false);
            });
            Try("066-sample-roll-zoomed-out", () =>
            {
                SampleRollShot(window, "066-sample-roll-zoomed-out", 4);
                window.Detail.SetPage(false);
            });
        }
    }
}
