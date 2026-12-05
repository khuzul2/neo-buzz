// Fork (docs/specs/ui-gallery.md): the UI gallery, the Arrangement (Sequence) View. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
using ReBuzz.Studio.Shell.Design;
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
        [AvaloniaTest, Order(10)]
        public void ClipEnvelopes()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open();
            try
            {
                var lead = (MachineCore)Core.Song.Machines.First(m => m.Name == "Bass");
                var hook = lead.Clips.First(p => p.Name == "Line A");
                var param = AutomationParams.List(lead).First(p => p.Name == "F1 cutoff");
                var env = ReBuzz.Core.ClipEnvelopes.Read(hook, param.Key);
                int span = param.Max - param.Min;
                int V(double f) => param.Min + (int)(span * f);
                var editor = new ReBuzz.Core.ClipEnvelopeEditor(Core);
                // A cutoff that opens over the first bar, closes in steps, and opens again.
                Assert.That(editor.Replace(env, new[]
                {
                    new AutoPoint(0, V(0.15), true), new AutoPoint(10 * 240, V(0.85), true), new AutoPoint(16 * 240, V(0.35), false),
                    new AutoPoint(22 * 240, V(0.6), false), new AutoPoint(28 * 240, V(0.2), true),
                }), Is.Null);
                Settle();

                Try("350-clip-envelope-lane", () =>
                {
                    window.Detail.ShowPage(true, true);
                    Settle();
                    Assert.That(ReBuzz.Studio.Views.Detail.EnvelopeOpener.Open(hook, param.Key), Is.True);
                    Wait(250);
                    var lane = ClipView.Page.Roll.Envelopes.LaneFor(param.Key);
                    Assert.That(lane, Is.Not.Null);
                    lane.SelectTimes(new[] { 16 * 240, 22 * 240 });
                    Settle();
                    // The pointer rests on the third point: its value tooltip.
                    window.MouseMove(lane.TranslatePoint(lane.PointOf(10 * 240), window)!.Value);
                    Wait(100);
                    Shot(window, "350-clip-envelope-lane", "The Detail panel's envelope lane (EV1) under the piano roll of Bass's Line A clip: the Envelopes header (the parameter chooser, + Envelope, Ramp and Step for the selection, the count), the F1 cutoff curve on the piano roll's own time axis (ramps are circles, steps squares), two points selected, and the value tooltip on the point under the pointer.",
                        "Double-click a curve on a clip; or Detail > Piano roll, then + Envelope.");
                });

                Try("351-arrangement-envelope-curves", () =>
                {
                    window.Detail.Close();
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    seq.Arrangement.Envelopes = true;
                    Settle();
                    Shot(window, "351-arrangement-envelope-curves", "The Arrangement with the Envelopes toggle on (EV1, key E): each clip of a track draws the parameter its header chose (the ∿ button; here Bass's F1 cutoff, the first parameter with data), read only, the repeats of a looped clip fainter.",
                        "The Arrangement, then the Envelopes button in the right panel (E).");
                    seq.Arrangement.Envelopes = false;
                    seq.SetArrangementMode(false);
                });

                Try("352-session-envelope-curves", () =>
                {
                    window.ShowView("Session");
                    var session = Tab<SessionView>(window, "Session");
                    session.Rebuild();
                    Settle();
                    Shot(window, "352-session-envelope-curves", "The Session View (EV1, FU2b): a slot whose clip holds an envelope draws it as a mini curve in a band along its bottom, on a plate with a halo, so the curve and the clip's name (now in the slot's top line) both read on any clip colour; the ∿ chip in the track header chooses the parameter.",
                        "Draw an envelope in the Detail panel's lane, then look at the Session View.");
                });

                Try("353-arrangement-roll-envelope-lanes", () =>
                {
                    window.ShowView("Sequence");
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    seq.SetArrangementMode(true);
                    seq.OpenPianoRoll(hook);
                    Settle();
                    Assert.That(seq.RollPanel.Roll.Envelopes?.Lanes.Count ?? 0, Is.GreaterThan(0), "the panel shows the clip's envelope lanes");
                    Shot(window, "353-arrangement-roll-envelope-lanes", "The Arrangement's piano roll panel (FU2b) with the envelope lanes the Piano roll view has: the F1 cutoff lane of Bass's Line A under the roll on its time axis, with the parameter chooser, + Envelope, Ramp and Step; one editing core serves it, the Detail panel's lane and the Tracker's lanes (Alt moves a point without snapping).",
                        "The Arrangement, double-click a clip, then the Envelopes bar under the roll.");
                    seq.RollPanel.Close();
                    seq.SetArrangementMode(false);
                });

                Try("354-piano-roll-slide-flag", () =>
                {
                    window.ShowView("Session");
                    window.Detail.ShowPage(true, true);
                    Settle();
                    Assert.That(ReBuzz.Studio.Views.Detail.EnvelopeOpener.Open(hook, param.Key), Is.True);
                    Wait(250);
                    var roll = ClipView.Page.Roll.Roll;
                    Assert.That(roll, Is.Not.Null);
                    var count = roll.Notes.Count;
                    Assert.That(count, Is.GreaterThan(2), "the clip has notes");
                    roll.SelectOnly(new[] { 1, count > 4 ? 4 : 2 });
                    Assert.That(roll.ToggleSlide(), Is.True);
                    roll.SelectOnly(new[] { 1 });
                    Settle();
                    Assert.That(ClipView.Page.Roll.SlideButton.IsEnabled, Is.True);
                    Shot(window, "354-piano-roll-slide-flag", "The Detail panel's piano roll with the per-note Slide flag (FU2b): Slide under More in the toolbar (or L) toggles it for the selected notes; a flagged note carries a rising wedge at its start (two notes of Bass's Line A here) and, in Neo Poly, glides into its pitch at the Slide time. In the tracker, Ctrl+L does the same in the Notes lanes.",
                        "Detail > Piano roll, select notes, then Slide (or L).");
                });
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        /// <summary>UX41 (A-032 to A-034): no header button cuts its glyph, M, S and the arm switch are one size, the arm switch has a 6 pt gap before it, and an armed track uses the record token.</summary>
        [AvaloniaTest, Order(11)]
        public void ArrangementHeaderGlyphsAreNotClippedAndArmedIsTheRecordToken()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open();
            try
            {
                window.ShowView("Sequence");
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(true);
                Settle();
                var headers = seq.Headers;
                headers.Rebuild();
                Settle();
                var buttons = headers.GetVisualDescendants().OfType<ContentControl>()
                    .Where(c => c is Avalonia.Controls.Primitives.TemplatedControl && c.Classes.Contains("icon") && c.Content is string).ToList();
                Assert.That(buttons.Count, Is.GreaterThan(6), "the headers have their glyph buttons");
                foreach (var b in buttons)
                {
                    string glyph = (string)b.Content;
                    var ft = new FormattedText(glyph, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(b.FontFamily), b.FontSize, Brushes.Black);
                    double room = b.Width - b.Padding.Left - b.Padding.Right - b.BorderThickness.Left - b.BorderThickness.Right;
                    Assert.That(ft.Width, Is.LessThanOrEqualTo(room), $"the glyph \"{glyph}\" ({ft.Width:0.0} pt) fits its {b.Width} pt button ({room:0.0} pt of room)");
                    Assert.That(b.MinWidth, Is.LessThanOrEqualTo(b.Width), $"the style's minimum width does not widen \"{glyph}\"");
                    Assert.That(b.Width, Is.EqualTo(ArrangementHeaders.ButtonWidth), $"\"{glyph}\" is the one button size");
                    Assert.That(b.Height, Is.EqualTo(ArrangementHeaders.ButtonHeight), $"\"{glyph}\" is the one button size");
                }
                var bass = Core.Song.Machines.First(m => m.Name == "Bass");
                var arm = headers.ArmOf(bass);
                Assert.That(arm, Is.Not.Null, "Bass's track has an arm switch");
                Assert.That(arm.Margin.Left, Is.EqualTo(ArrangementHeaders.ArmGap), "a gap before R");
                Assert.That(ArrangementHeaders.ArmGap, Is.EqualTo(6));
                Assert.That(arm.Resources["ToggleButtonBackgroundChecked"], Is.SameAs(StudioTokens.RecordBrush), "armed is the record token");
                Assert.That(arm.Resources["ToggleButtonBackgroundCheckedPointerOver"], Is.SameAs(StudioTokens.RecordBrush));
                Assert.That(arm.Styles, Is.Not.Empty, "a checked rule on the template's presenter");
                arm.IsChecked = true;
                Settle();
                var presenter = arm.GetVisualDescendants().OfType<ContentPresenter>().First();
                Assert.That(((ISolidColorBrush)presenter.Background).Color, Is.EqualTo(StudioTokens.Record), "the armed R is drawn in the record colour");
                arm.IsChecked = false;
                Assert.That(arm.Resources["ToggleButtonBackgroundCheckedPressed"], Is.SameAs(StudioTokens.RecordBrush));
                // A-033: the volume says its unit; the small bars say what they are.
                var strip = headers.MixerStrips.First(m => m.Machine == bass);
                strip.Refresh();
                ArrangementHeaders.Label(strip);
                Assert.That(strip.Fader.ValueText, Does.EndWith(" dB"), "the header's volume has its unit");
                Assert.That(strip.PanBar.Caption, Is.Empty, "UX55: the bar holds no word, so the centre tick does not run through it");
                var word = ((StackPanel)strip.PanBar.Parent!).Children.OfType<TextBlock>().Single(t => (t.Tag as string) == ArrangementHeaders.PanLabelTag);
                Assert.That(word.Text, Is.EqualTo("Pan"), "the word is beside the bar");
                Assert.That(((StackPanel)strip.PanBar.Parent!).Children.IndexOf(word), Is.EqualTo(((StackPanel)strip.PanBar.Parent!).Children.IndexOf(strip.PanBar) - 1));
                foreach (var send in strip.Sends) Assert.That(send.Caption, Is.Not.Empty, "a send names its return");
                seq.SetArrangementMode(false);
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        /// <summary>UX41 (A-035), UX61: a clip name with room for fewer than 2 characters and the ellipsis is hidden; a longer one that does not fit whole ends in "…", never in a bare cut.</summary>
        [AvaloniaTest]
        public void AClipLabelIsHiddenWhenFewerThanTwoCharactersAndTheEllipsisFit()
        {
            var two = new Avalonia.Media.FormattedText("ab\u2026", System.Globalization.CultureInfo.InvariantCulture, Avalonia.Media.FlowDirection.LeftToRight, new Avalonia.Media.Typeface(new Avalonia.Media.FontFamily("Segoe UI, Arial")), 12, Avalonia.Media.Brushes.Black).Width;
            Assert.That(two, Is.GreaterThan(10).And.LessThan(30), "two letters and the ellipsis fit in the room the test below calls enough");
            Assert.That(ArrangementCanvas.LabelFits(two * 0.5), Is.False, "less than two letters and the ellipsis");
            Assert.That(ArrangementCanvas.LabelFits(two * 1.5), Is.True, "two letters and the ellipsis fit");

            Assert.That(ArrangementCanvas.LabelFits(0), Is.False);
            Assert.That(ArrangementCanvas.LabelFits(6), Is.False, "room for one letter");
            Assert.That(ArrangementCanvas.LabelFits(10), Is.False, "room for about one");
            Assert.That(ArrangementCanvas.LabelFits(30), Is.True, "room for a few");
            Assert.That(ArrangementCanvas.LabelFits(200), Is.True);

            // UX55: the same rule in the tracker mode (SequenceCanvas, shot 346: "Bea"): a narrow clip writes no name and its tooltip names it; a wide one writes it.
            var core = Studio.Host.Core;
            core.ExecuteCommand(BuzzCommand.Stop);
            core.Modified = false;
            core.ExecuteCommand(BuzzCommand.NewFile);
            var song = core.SongCore;
            var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            song.CreateMachine("Neo Poly", null, "Lead", null, null, null, -1, -0.1f, 0.3f);
            var lead = song.MachinesList.Last(m => m.Name == "Lead");
            song.ConnectMachines(lead, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            song.AddSequence(lead, song.SequencesList.Count);
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                window.ShowView("Sequence");
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(false);
                Dispatcher.UIThread.RunJobs();
                var canvas = seq.Canvas;
                var narrow = canvas.Edits.NewClipAt(0, 0, 1);
                var wide = canvas.Edits.NewClipAt(0, 64, 64);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var geo = canvas.Geometry;
                var seqOfLead = core.Song.Sequences.First(q => q.Machine.Name == "Lead");
                var narrowRect = geo.BlockRect(0, 0, seqOfLead.Events[0]);
                var wideRect = geo.BlockRect(64, 0, seqOfLead.Events[64]);
                Assert.That(canvas.NameIsHidden(narrowRect), Is.True, "a one-tick clip has no room for 3 characters");
                Assert.That(canvas.NameIsHidden(wideRect), Is.False, "a 64-tick clip writes its name");
                Assert.That(canvas.TipAt(narrowRect.Center), Is.EqualTo(narrow.Name), "the tooltip names the clip whose label is hidden");
                Assert.That(canvas.TipAt(wideRect.Center), Is.Null, "no tooltip for a clip that shows its name");
            }
            finally { window.Close(); }
        }

        static void ArrangementShots(MainWindow window)
        {
            Try("030-sequence", () =>
            {
                window.ShowView("Sequence");
                Shot(window, "030-sequence", "Sequence: the 16-bar arrangement of the demo song, one track a generator, coloured clip boxes, the clip list on the right.", "F4, or the Sequence tab.");
            });
            Try("031-sequence-cursor", () =>
            {
                var seq = Tab<SequenceView>(window, "Arrangement");
                var geo = seq.Canvas.Geometry;
                Click(window, seq.Canvas.TranslatePoint(new Point(geo.XOf(8 * 16) + 6, geo.YOf(2) + geo.TrackHeight * 0.6), window)!.Value);
                Shot(window, "031-sequence-cursor", "Sequence with the cursor on Lead's Hook at bar 9 (selected clip, the clip list follows).", "Click a clip box.");
            });
            Try("032-sequence-arrangement", () =>
            {
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(true);
                Shot(window, "032-sequence-arrangement", "Sequence in Arrangement mode (daw-modes.md AR1): the Master's tempo and markers on top, a track for each machine with its lanes (each track header holds the mixer's Header density, MX1: the fader, meter, pan and sends of the same strip), clips with their previews in the track's colour, loop repeats and shared badges, the meter grid.", "The Sequence tab, then Arrange.");
                seq.SetArrangementMode(false);
            });
            Try("033-arrangement-piano-roll", () =>
            {
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.SetArrangementMode(true);
                var hook = Studio.Host.Core.Song.Machines.First(m => m.Name == "Lead").Clips.First(p => p.Name == "Hook");
                seq.OpenPianoRoll(hook);
                Shot(window, "033-arrangement-piano-roll", "A clip opened in the Arrangement mode (daw-modes.md AR2): its notes in the piano roll under the timeline, with the velocity lane (or a CC or pitch bend lane), key and scale, fold, step input and the ghosts of other clips.", "Double-click a clip, or P.");
                seq.RollPanel.Close();
                seq.SetArrangementMode(false);
            });
        }

        static void ArrangementColourShots(MainWindow window)
        {
            Try("346-sequence-machine-colours", () => WithMachineColours(() =>
            {
                window.ShowView("Sequence");
                Shot(window, "346-sequence-machine-colours", "The Arrangement with no colour picked on any clip (P3h): the blocks and the track headers' left strips take the machine's identity colour.", "Right-click a block ▸ Color ▸ Default.");
                window.ShowView("Session");
            }));
        }
    }
}
