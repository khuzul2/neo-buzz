// Fork (docs/specs/ui-gallery.md): the UI gallery, the Tracker (clip) view. A part of GalleryTests: the harness and the test methods that call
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
        static void TrackerShots(MainWindow window, GallerySong.Song demo)
        {
            Core.BPM = 124;                 // the Drop scene's tempo, put back
            Core.SongCore.PlayPosition = 0;
            Try("050-clip", () =>
            {
                window.Detail.Show(true);       // the Tracker over the window, as the tab was
                ClipView.Edit(demo.LineA);
                window.ShowView("Clip");
                Wait(200);
                ToNotes(window);
                Shot(window, "050-clip", "Clip: Bass's Line A in the Modern Pattern Editor (machine and clip choosers, toolbar, the global columns, the notes on the MIDI note lanes on the right).",
                    "F2 (the Tracker over the window), or double-click a clip in the Sequence View.");
            });
            Try("051-clip-drums", () =>
            {
                ClipView.Edit(demo.Beat);
                Wait(200);
                ToNotes(window);
                Shot(window, "051-clip-drums", "Clip: Drums' Beat (kick, snare, clap and hats on Neo Drums' MIDI note lanes).", "Choose Drums and Beat in the Clip tab's choosers.");
            });
            Try("052-clip-selection", () =>
            {
                ClipView.Edit(demo.Chords);
                Wait(200);
                ToNotes(window);
                for (int i = 0; i < 6; i++) Key(window, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                for (int i = 0; i < 2; i++) Key(window, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
                Shot(window, "052-clip-selection", "Clip: Pad's Chords with a block selected (Shift + arrows).", "Shift + arrow keys (or a drag) in the clip grid.");
            });
            Try("053-clip-long-scrolled", () =>
            {
                ClipView.Edit(demo.Arp);
                Wait(200);
                ToNotes(window);
                for (int i = 0; i < 4; i++) Key(window, PhysicalKey.PageDown);
                Wait(150);
                Shot(window, "053-clip-long-scrolled", "Clip: Lead's 8-bar Arp (128 rows), scrolled down with the cursor past the middle.", "Page Down in a long clip.");
            });
            Try("054-clip-notes-lanes", () =>
            {
                // A take as a session records it: notes in the clip's MIDI column, seen in the tracker as lanes (daw-modes.md AR3).
                var lead = (MachineCore)Studio.Host.Core.Song.Machines.First(m => m.Name == "Lead");
                lead.CreateClip("Take", 16);
                var take = lead.Clips.First(p => p.Name == "Take");
                ClipEvent N(int row, int rows, int midi, int vel, int shift = 0) => new ClipEvent(row * 240 + shift, 0x90 | (midi << 8) | (vel << 16), rows * 240);
                ReBuzz.Core.Session.SessionLayout.EnsureMidiColumn(take).SetEvents(new[]
                {
                    N(0, 2, 60, 100), N(0, 4, 64, 90, 0), N(2, 2, 67, 100, 61), N(4, 4, 62, 80), N(4, 4, 65, 70), N(4, 4, 69, 60), N(8, 3, 60, 110), N(10, 6, 55, 95), N(12, 2, 72, 127, 100),
                }, true);
                try
                {
                    ClipView.Edit(take);
                    Wait(200);
                    dynamic v = ClipView.Page.EditorControl;
                    ((Control)v.TrackerGrid.Body).Focus();
                    Settle();
                    Shot(window, "054-clip-notes-lanes", "Clip: a take recorded in the session shows in the tracker at once (daw-modes.md AR3): the clip's MIDI column as Notes lanes, a voice for each overlapping note with its note, velocity, delay and cut, edited with the keys as a step of the song's history.", "Record a take in the Session View, or draw notes in a piano roll, then open the clip in the Tracker.");
                }
                finally
                {
                    var other = lead.Clips.FirstOrDefault(p => p != take);
                    if (other != null) { ClipView.Edit(other); Wait(100); }
                    lead.DeleteClip(take);
                    Settle();
                }
            });

            Try("068-clip-note-columns", () =>
            {
                // CU6b (notes.md section 9): a chord clip with two note+velocity column pairs, a note and velocity pair for each voice of the chord.
                var lead = (MachineCore)Studio.Host.Core.Song.Machines.First(m => m.Name == "Lead");
                lead.CreateClip("Chords", 16);
                var chords = lead.Clips.First(p => p.Name == "Chords");
                ClipEvent N(int row, int rows, int midi, int vel) => new ClipEvent(row * 240, 0x90 | (midi << 8) | (vel << 16), rows * 240);
                ReBuzz.Core.Session.SessionLayout.EnsureMidiColumn(chords).SetEvents(new[]
                {
                    N(0, 4, 57, 100), N(0, 4, 64, 90), N(4, 4, 55, 100), N(4, 4, 62, 85), N(8, 4, 53, 100), N(8, 4, 60, 80), N(12, 4, 55, 110), N(12, 4, 59, 95),
                }, true);
                try
                {
                    ClipView.Edit(chords);
                    Wait(200);
                    Studio.Host.Core.SongCore.ActionStack.Do(new BuzzGUI.Common.Actions.ClipActions.NoteColumnsAction(chords, null, 2));
                    dynamic v = ClipView.Page.EditorControl;
                    ((Control)v.TrackerGrid.Body).Focus();
                    Settle();
                    Shot(window, "068-clip-note-columns", "Clip: a chord clip with two note+velocity column pairs (CU6b): each chord is one note on each pair, a pair added with Alt++ or Add Note Column in the grid's menu, taken off with Alt+- (never while it would hide a note), saved with the clip and one undo step each.", "Right click a column header, then Add Note Column; or Alt++ in the Tracker.");
                }
                finally
                {
                    var other = lead.Clips.FirstOrDefault(p => p != chords);
                    if (other != null) { ClipView.Edit(other); Wait(100); }
                    lead.DeleteClip(chords);
                    Settle();
                }
            });

            Try("067-clip-lanes", () =>
            {
                // T2: two parameter columns of Lead's clip with their envelope lanes open, on a clip with steps and ramps written through the store.
                var lead = (MachineCore)Studio.Host.Core.Song.Machines.First(m => m.Name == "Lead");
                lead.CreateClip("Lanes", 16);
                var clip = lead.Clips.First(p => p.Name == "Lanes");
                var two = ReBuzz.Core.AutomationParams.List(lead).Where(p => p.Parameter.Group.Type == ParameterGroupType.Global && p.Max - p.Min >= 60 && p.Max - p.Min <= 1000).Take(2).ToList();
                Assert.That(two.Count, Is.EqualTo(2), "two global parameters with a range worth drawing");
                ClipEvent[] Written(ReBuzz.Core.AutoParam q, bool first)
                {
                    int lo = q.Min, span = q.Max - q.Min;
                    int At(double f) => lo + (int)System.Math.Round(span * f);
                    const int T = ClipEvent.TimeBase;
                    return first
                        ? new[] { new ClipEvent(0, At(0.15), 6 * T), new ClipEvent(6 * T, At(0.85), 0), new ClipEvent(9 * T, At(0.4), 0), new ClipEvent(12 * T, At(0.7), 3 * T), new ClipEvent(15 * T, At(0.2), 0) }
                        : new[] { new ClipEvent(1 * T, At(0.5), 0), new ClipEvent(4 * T, At(0.9), 0), new ClipEvent(5 * T, At(0.1), 0), new ClipEvent(8 * T, At(0.2), 6 * T), new ClipEvent(14 * T, At(0.95), 0) };
                }
                for (int i = 0; i < 2; i++)
                    ReBuzz.Core.Notes.StoreLanes.OwnLane(clip, two[i].Key, create: true).SetEvents(Written(two[i], i == 0), true);
                try
                {
                    window.Detail.Show(true);
                    ClipView.Edit(clip);
                    Wait(200);
                    dynamic v = ClipView.Page.EditorControl;
                    foreach (var q in two) v.ShowAutomation(q.Name);
                    Settle();
                    dynamic vm = v.Editor.SelectedMachine.SelectedClip;
                    foreach (var q in two)
                        for (int i = 0; i < ((System.Collections.ICollection)vm.ColumnSets).Count; i++)
                            for (int j = 0; j < ((System.Collections.ICollection)vm.ColumnSets[i].Columns).Count; j++)
                                if ((string)vm.ColumnSets[i].Columns[j].Label == q.Name) v.TrackerGrid.SetLane(i, j, true);
                    Settle();
                    v.TrackerGrid.ScrollSideways(0.0);
                    ((Control)v.TrackerGrid.Body).Focus();
                    Wait(200);
                    string what = $"Clip: the Tracker with two envelope lanes open, beside the {two[0].Name} and {two[1].Name} columns of Lead's clip (steps and ramps written into the clip; a lane is one row of the grid for one row of the strip, values from the parameter's minimum on the left to its maximum on the right, and it scrolls with the grid).";
                    string how = "The small curve button under a parameter column's name (the Tracker's header) shows or hides its lane; click in a lane to add a point, drag to move it, R switches ramp and step, Delete removes.";
                    Shot(window, "067-clip-lanes-200", what + " Drawn at 200 %.", how);
                    window.SetRenderScaling(1);
                    Wait(250);
                    Shot(window, "067-clip-lanes-100", what + " Drawn at 100 %.", how);
                }
                finally
                {
                    window.SetRenderScaling(Scale);
                    var other = lead.Clips.FirstOrDefault(p => p != clip);
                    if (other != null) { ClipView.Edit(other); Wait(100); }
                    lead.DeleteClip(clip);
                    Settle();
                }
            });
        }
    }
}
