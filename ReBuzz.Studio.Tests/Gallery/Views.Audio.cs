// Fork (docs/specs/ui-gallery.md): the UI gallery, audio clips, their pages, inputs, takes and the converters. A part of GalleryTests: the harness and the test methods that call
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
        /// <summary>Two seconds of a drum loop (a kick on every beat of 120 BPM, a hat between), as a float WAV the song's rate: something with a shape to draw.</summary>
        static string DrumLoop(string name, int rate = 44100)
        {
            string path = Path.Combine(SongFolder, name);
            int n = rate * 4;
            var inter = new float[n * 2];
            var rnd = new System.Random(7);
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)rate, beat = t * 2, inBeat = (beat - System.Math.Floor(beat)) * 0.5;
                double kick = System.Math.Sin(2 * System.Math.PI * (55 + 90 * System.Math.Exp(-inBeat * 30)) * inBeat) * System.Math.Exp(-inBeat * 9) * 0.9;
                double off = ((beat + 0.5) % 1) * 0.5;
                double hat = (rnd.NextDouble() * 2 - 1) * System.Math.Exp(-off * 60) * 0.25;
                inter[2 * i] = inter[2 * i + 1] = (float)(kick + hat);
            }
            using var f = libsndfile.SoundFile.Create(path, rate, 2, libsndfile.Format.SF_FORMAT_WAV | libsndfile.Format.SF_FORMAT_FLOAT);
            f.WriteFloat(inter, 0, n);
            return path;
        }

        [AvaloniaTest, Order(7)]
        public void AudioArrangement()
        {
            BeforeAll();
            LoadDemo();
            var window = Open();
            try
            {
                Try("036-arrangement-audio-clips", () =>
                {
                    var layout = Core.SessionLayout;
                    layout.Ensure();
                    var drums = layout.NewAudioTrack("Drum Loop");
                    var vox = layout.NewAudioTrack("Chops");
                    var laneD = Core.Song.Sequences.First(s => s.Machine == drums);
                    var laneV = Core.Song.Sequences.First(s => s.Machine == vox);
                    var editor = new ClipEditor(Core);
                    string file = DrumLoop("drum-loop.wav");
                    IClip Import(IMachine m)
                    {
                        var clip = layout.ImportAudio(layout.FirstTrackOf(m), 0, file, out string error);
                        Assert.That(clip, Is.Not.Null, error);
                        return clip;
                    }
                    ClipItem At(ISequence lane, int time) => editor.Read(lane).First(i => i.Time == time);
                    // Drums: a loop with fades, a second one crossfaded under it, the last turned down.
                    var first = Import(drums);
                    Assert.That(editor.Place(laneD, first, 16 * 4), Is.Null);
                    int end = At(laneD, 16 * 4).End;
                    Assert.That(editor.Fade(At(laneD, 16 * 4), 12, 24), Is.Null);
                    Assert.That(editor.Place(laneD, Import(drums), end - 12), Is.Null);        // overlaps the first: a crossfade
                    var third = At(laneD, end - 12);
                    Assert.That(editor.Place(laneD, Import(drums), third.End + 16), Is.Null);
                    Assert.That(editor.SetGain(At(laneD, third.End + 16), -9), Is.Null);
                    // Chops: one stretched to twice its length, one backwards.
                    Assert.That(editor.Place(laneV, Import(vox), 16 * 4 + 8), Is.Null);
                    var chop = At(laneV, 16 * 4 + 8);
                    Assert.That(editor.Stretch(chop, chop.Time + (chop.End - chop.Time) * 2), Is.Null);
                    chop = At(laneV, 16 * 4 + 8);
                    Assert.That(editor.Place(laneV, Import(vox), chop.End + 16), Is.Null);
                    Assert.That(editor.Reverse(At(laneV, chop.End + 16)), Is.Null);
                    Settle();
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    Settle();
                    Click(window, seq.Arrangement.TranslatePoint(new Point(seq.Arrangement.Geometry.XOf(16 * 4 + 20), seq.Arrangement.YOf(seq.Arrangement.RowOf(laneD)) + 28), window)!.Value);
                    Shot(window, "036-arrangement-audio-clips", "Neo Audio clips in the Arrangement (neo-audio.md, NA2): waveforms drawn along the beats from a peak cache, warp markers, fade corners and the gain handle on the selected clip, a crossfade where two clips overlap, a clip stretched with Alt+drag of its right edge, a reversed clip (the \"rev\" badge), a turned-down clip.", "Drag a WAV onto the Arrangement, or audio_import; the handles on a selected clip.");
                    seq.SetArrangementMode(false);
                });
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        [AvaloniaTest, Order(7)]
        public void AudioPages()
        {
            BeforeAll();
            LoadDemo();
            var window = Open();
            try
            {
                var layout = Core.SessionLayout;
                layout.Ensure();
                var drums = layout.NewAudioTrack("Drum Loop");
                var vox = layout.NewAudioTrack("Chops");
                string file = DrumLoop("page-loop.wav");
                IClip Import(IMachine m, int scene)
                {
                    var clip = layout.ImportAudio(layout.FirstTrackOf(m), scene, file, out string error);
                    Assert.That(clip, Is.Not.Null, error);
                    return clip;
                }
                var inSession = Import(drums, 0);
                Import(drums, 1);
                var chops = Import(vox, 0);
                Import(vox, 2);
                var arranged = Import(drums, 2);
                layout.SetSlot(layout.FirstTrackOf(drums), 2, null);
                var laneV = Core.Song.Sequences.First(q => q.Machine == drums);   // the Arrangement's clip is on the visible Drum Loop lane
                var editor = new ClipEditor(Core);
                Assert.That(editor.Place(laneV, arranged, 16 * 4), Is.Null);
                var asset = layout.ViewOf(inSession).Asset;
                for (int i = 0; i < 300 && asset.Peaks == null; i++) { asset.PeaksOrBuild(); System.Threading.Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
                Settle();

                Try("039-session-audio-slots", () =>
                {
                    window.ShowView("Session");
                    Settle();
                    Shot(window, "039-session-audio-slots", "The Session grid with audio clips (neo-audio.md, NA3): each slot of an audio clip draws a mini waveform from the peak cache through its warp, scaled by its gain, with the playing position over it.", "Drop or import audio into a slot.");
                });
                // Fork (docs/specs/pitch.md section 9): Convert to MIDI, from the clip's menu.
                Try("048-convert-menu", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    Settle();
                    Click(window, Centre(session.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5), MouseButton.Right);
                    var menu = session.LastMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a right click on an audio clip opens its menu");
                    menus.Add(menu!);
                    Hover(ItemOf(menu!, "Convert to MIDI"));
                    Shot(window, "048-convert-menu", "Session: an audio clip's menu with Convert to MIDI ▸ Melody…, Harmony…, Drums… (pitch.md section 9); the Arrangement's clip menu and the Audio page's MIDI button offer the same three.", "Right-click an audio clip ▸ Convert to MIDI.");
                    CloseMenus();
                });
                Try("049-convert-dialog", () =>
                {
                    var source = layout.ConvertSourceOfClip(inSession, out string error);
                    Assert.That(source, Is.Not.Null, error);
                    foreach (var (id, mode, what) in new[]
                    {
                        ("049-convert-dialog-melody", ConvertMode.Melody, "Convert to MIDI ▸ Melody…: what to listen for (any melody instrument, voice, guitar or bass), pitch bends, and the quantize grid and strength; Convert starts the job on a worker."),
                        ("049-convert-dialog-drums", ConvertMode.Drums, "Convert to MIDI ▸ Drums…: the sensitivity and the quantize grid and strength; the result is a new Neo Drums track with the hits as General MIDI notes."),
                    })
                    {
                        var dialog = new ReBuzz.Studio.Shell.ConvertFlow.ConvertWindow(layout, source, mode);
                        dialog.Show();
                        Settle();
                        try { DialogShot(window, dialog, id, what, "Right-click an audio clip ▸ Convert to MIDI ▸ " + mode + "…."); }
                        finally { dialog.Close(); }
                    }
                });
                Try("049-convert-progress", () =>
                {
                    var source = layout.ConvertSourceOfClip(inSession, out string error);
                    Assert.That(source, Is.Not.Null, error);
                    var dialog = new ReBuzz.Studio.Shell.ConvertFlow.ConvertWindow(layout, source, ConvertMode.Harmony);
                    dialog.Show();
                    dialog.Bar.IsVisible = true;
                    dialog.Bar.Value = 0.4;
                    dialog.GoButton.IsEnabled = false;
                    Settle();
                    try { DialogShot(window, dialog, "049-convert-progress", "Convert to MIDI while the job runs (here: Harmony, 40 %): the options locked, a progress bar; Cancel stops it and changes nothing.", "Convert in the dialog."); }
                    finally { dialog.Close(); }
                });
                // Fork (docs/specs/audio-to-midi.md section 10): Slice to new MIDI track, from the same menu.
                Try("049-slice-menu", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    Settle();
                    Click(window, Centre(session.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5), MouseButton.Right);
                    var menu = session.LastMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a right click on an audio clip opens its menu");
                    menus.Add(menu!);
                    Hover(ItemOf(menu!, "Slice to new MIDI track"));
                    Shot(window, "049-slice-menu", "Session: an audio clip's menu with Slice to new MIDI track... next to Convert to MIDI (audio-to-midi.md section 10); the Arrangement's clip menu and the Audio page offer it too.", "Right-click an audio clip ▸ Slice to new MIDI track….");
                    CloseMenus();
                });
                Try("049-slice-dialog", () =>
                {
                    var source = layout.SliceSourceOfClip(inSession, out string error);
                    Assert.That(source, Is.Not.Null, error);
                    var dialog = new ReBuzz.Studio.Shell.SliceFlow.SliceWindow(layout, source);
                    dialog.Show();
                    for (int i = 0; i < 400 && dialog.Plans == null; i++) { System.Threading.Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
                    Settle();
                    try { DialogShot(window, dialog, "049-slice-dialog", "Slice to new MIDI track...: what to slice by (Transients, Warp markers, 1 bar, 1/4, 1/8, 1/16), the number of slices (the limit is Neo Sampler's 16 zones; a grid that would make more is disabled, with its count in the tooltip) and the waves and keys it will use; Slice puts the waves, a Neo Sampler track and a MIDI clip in the song, one undo step.", "Right-click an audio clip ▸ Slice to new MIDI track…."); }
                    finally { dialog.Close(); }
                });
                Try("049-slice-result", () =>
                {
                    var source = layout.SliceSourceOfClip(inSession, out string error);
                    Assert.That(source, Is.Not.Null, error);
                    var plan = source.Plan(ReBuzz.Core.Clips.SliceBy.Transients);
                    Assert.That(plan.Ok, plan.Why);
                    Assert.That(ReBuzz.Studio.Shell.SliceFlow.Apply(layout, source, plan), Is.True, ReBuzz.Studio.Shell.SliceFlow.LastSummary);
                    window.ShowView("Session");
                    Settle();
                    try { Shot(window, "049-slice-result", "Session after Slice to new MIDI track (Transients): a new MIDI track \"" + ReBuzz.Studio.Shell.SliceFlow.LastOutcome.Machine.Name + "\" with a Neo Sampler in Kit mode and a MIDI clip of one note per slice in the source's scene; the slices are the first free song waves.", "Slice to new MIDI track… ▸ Slice."); }
                    finally { Core.SongCore.ActionStack.Undo(); Settle(); }
                });
                Try("038-session-audio-page", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    Click(window, Centre(session.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5));
                    window.Detail.ShowAudio();
                    Settle();
                    Shot(window, "038-session-audio-page", "The Audio page of the clip panel for a Session clip (NA3): the waveform with its loop and region handles, warp mode, tempo with halve, double and detect, transpose, detune, gain, reverse and loop, the start and loop region in bars, beats and ticks. UX21: the warp block is a form (Auto-warp, Markers, Segment and the live hint share a label column and a control column), the fades are dimmed with an \"Applies when the clip is on the Arrangement\" tooltip, and the envelope hint is one short line with a ? popover.", "Select an audio clip in the Session, then the Audio button of the detail panel, or double-click the clip.");
                });
                Try("037-arrangement-audio-page", () =>
                {
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    Settle();
                    var item = editor.Read(laneV).First();
                    var r = seq.Arrangement.ClipRect(item);
                    // UX21: the clip is chosen on the canvas, not by a click: with the detail panel open under the arrangement the clip's rectangle can lie below the visible part.
                    seq.Arrangement.Select(item);
                    window.Detail.ShowAudio();
                    Settle();
                    Shot(window, "037-arrangement-audio-page", "The same Audio page for a clip selected in the Arrangement (NA3): the fades are here and lit (UX21), and the clip's own loop and region are the arranged clip's.", "Select an audio clip in the Arrangement; the Audio page follows the selection.");
                    seq.SetArrangementMode(false);
                });
                Try("461-warp-marker-editing", () =>
                {
                    var session = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Session");
                    var sv = Tab<SessionView>(window, "Session");
                    Click(window, Centre(sv.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5));
                    window.Detail.ShowAudio();
                    Settle();
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    page.Refresh(force: true);
                    Settle();
                    var wave = page.Wave;
                    wave.SetZoom(40);
                    Settle();
                    Point At(double beat) => Centre(wave, window, 0, 0.5) + new Vector(wave.X(beat) - wave.Bounds.Width / 2 * 0, 0);
                    void Double(Point p) { MachineViewTests.DoubleClick(window, p); Settle(); }
                    Double(At(1.1));
                    Double(At(3.2));
                    Double(At(5.0));
                    var marks = layout.AudioOf(inSession).Markers.OrderBy(m => m.Beat).ToList();
                    if (marks.Count > 3)
                    {
                        // Drag the second marker a beat on, as a user warps it.
                        var from = At(marks[2].Beat);
                        window.MouseMove(from); window.MouseDown(from, MouseButton.Left);
                        for (int i = 1; i <= 4; i++) window.MouseMove(from + new Vector(wave.PixelsPerBeat * 0.25 * i, 0), RawInputModifiers.LeftMouseButton);
                        window.MouseUp(from + new Vector(wave.PixelsPerBeat, 0), MouseButton.Left);
                        Settle();
                    }
                    Shot(window, "461-warp-marker-editing", "Editing warp markers on the Audio page (NA3): double-click adds a marker pinned to a transient when one is near, a drag warps the audio between markers and snaps to the grid (" + (OperatingSystem.IsMacOS() ? "Option" : "Alt") + " moves it freely, Shift slides the audio under it), double-click or Del removes one.", "Double-click the waveform; drag a marker; Del.");
                });
                Try("462-warp-ghost-marker", () =>
                {
                    CloseMenus();
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    var wave = page.Wave;
                    Point Mid(double x) => Centre(wave, window, 0, 0.5) + new Vector(x - wave.Bounds.Width / 2 * 0, 0);
                    var marked = Enumerable.Range(0, wave.Markers.Count).Select(k => wave.MarkerX(k)).ToList();
                    var clear = layout.TransientsOf(inSession).Select(t => wave.TransientX(t)).Where(x => x > 30 && x < wave.Bounds.Width - 30 && marked.All(m => Math.Abs(m - x) > 40)).ToList();
                    window.MouseMove(Mid(clear.Count > 0 ? clear[clear.Count / 2] : 200));
                    Settle();
                    Shot(window, "462-warp-ghost-marker", "Warp markers (WM1): hovering a transient shows a ghost marker; dragging it makes the marker and warps the audio in one undo step. The line under the tools names what a drag will do.", "Hover a transient on the waveform, then drag.");
                });
                Try("463-warp-selection-segment-tempo", () =>
                {
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    var wave = page.Wave;
                    Point Mid(double x) => Centre(wave, window, 0, 0.5) + new Vector(x, 0);
                    int n = wave.Markers.Count;
                    Click(window, Mid(wave.MarkerX(Math.Min(1, n - 1))));
                    if (n > 3) Click(window, Mid(wave.MarkerX(2)), MouseButton.Left, RawInputModifiers.Shift);
                    Settle();
                    Shot(window, "463-warp-selection-segment-tempo", "Warp markers (WM1): a click selects a marker, Shift or " + (OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl") + "+click adds more (a drag on the waveform selects a time range); the tempo of the segments before and after it is shown in the strip above the wave and is editable in the Segment row, with halve and double.", "Click a marker, Shift+click another.");
                });
                Try("464-warp-context-menu", () =>
                {
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    var wave = page.Wave;
                    CloseAllPopups();   // UX42: no flyout of an earlier shot is left open under this menu
                    Click(window, Centre(wave, window, 0, 0.6) + new Vector(wave.X(6.4), 0), MouseButton.Right);
                    menus.Add(wave.LastMenu!);
                    Settle();
                    MenuFits(wave.LastMenu!, window, "464");
                    Assert.That(wave.LastMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string), Does.Contain("Convert to MIDI"), "the waveform's menu has the Convert to MIDI submenu");
                    Shot(window, "464-warp-context-menu", "Warp markers (WM1): the waveform's menu (Set bar 1 here, Warp from here (auto-warp from that moment: it follows the tempo changes, AW1), Warp from here, straight (one tempo), Warp as a loop of N bars, markers at the transients or on every bar, Delete, Remove all, Quantize), each one undo step with its key beside it.", "Right-click the waveform.");
                    CloseMenus();
                });
                // Fork (neo-audio.md, AW5): Auto-warp from the clip's menu in every view, its options, the page's controls and a range.
                Try("465-autowarp-session-menu", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    Settle();
                    Click(window, Centre(session.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5));
                    window.Detail.ShowAudio();
                    Settle();
                    Click(window, Centre(session.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5), MouseButton.Right);
                    var menu = session.LastMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a right click on an audio clip opens its menu");
                    menus.Add(menu!);
                    Hover(ItemOf(menu!, "Auto-warp"));
                    Shot(window, "465-autowarp-session-menu", "Session: an audio clip's menu with Auto-warp ▸ Follow the beat, To grid (with the clip's grid and the song's strength) and Options… (AW5). The Arrangement's clip menu and the Audio page's waveform menu offer the same; the Audio page behind it shows the toolbar hint at its right end.", "Right-click an audio clip ▸ Auto-warp.");
                    CloseAllPopups();
                });
                Try("466-autowarp-arrangement-menu", () =>
                {
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    Settle();
                    var item = editor.Read(laneV).First();
                    Point Clip() { var r = seq.Arrangement.ClipRect(item); return seq.Arrangement.TranslatePoint(new Point(r.X + r.Width * 0.3, r.Y + r.Height * 0.8), window)!.Value; }
                    window.Detail.ShowAudio();
                    Settle();
                    // The clip's lane is further down: scroll it into view.
                    var rect0 = seq.Arrangement.ClipRect(item);
                    var geo0 = seq.Arrangement.Geometry;
                    seq.Arrangement.ScrollTo(System.Math.Max(0, geo0.ScrollX + rect0.X - 120), System.Math.Max(0, geo0.ScrollY + rect0.Y - 40));
                    Settle();
                    Click(window, Clip());
                    Click(window, Clip(), MouseButton.Right);
                    Assert.That(seq.OpenMenu?.IsOpen, Is.True, "a right click on an arranged clip opens its menu");
                    menus.Add(seq.OpenMenu!);
                    Hover(ItemOf(seq.OpenMenu!, "Auto-warp"));
                    Shot(window, "466-autowarp-arrangement-menu", "Arrangement: an audio clip's menu with Auto-warp ▸ Follow the beat, To grid and Options… (AW5); it works on the selected clip, in one undo step.", "Right-click an audio clip in the Arrangement ▸ Auto-warp.");
                    CloseAllPopups();
                    seq.SetArrangementMode(false);
                });
                Try("467-autowarp-options", () =>
                {
                    CloseAllPopups();
                    var start = new ReBuzz.Studio.Shell.AutoWarpFlow.AutoWarpChoice { ToGrid = true, Grid = "1/16", Strength = 100, Sensitivity = 60, Reach = 40, LeaveSustained = true };
                    var options = new ReBuzz.Studio.Shell.AutoWarpFlow.OptionsWindow(new[] { inSession }, null, start);
                    options.Show();
                    Settle();
                    try
                    {
                        DialogShot(window, options, "467-autowarp-options", "Auto-warp ▸ Options… (AW5): Follow the beat or To grid; the grid (1/4, 1/8, 1/16, 1/32 and triplets), the strength (the song's Quantize strength), the sensitivity, the reach (a share of a step) and \"leave long notes and pauses alone\". The clip's saved options are shown; Auto-warp runs from here as one undo step.", "Right-click an audio clip ▸ Auto-warp ▸ Options….");
                    }
                    finally { options.Close(); Settle(); }
                });
                Try("468-autowarp-audio-page", () =>
                {
                    window.ShowView("Session");
                    var sv = Tab<SessionView>(window, "Session");
                    Click(window, Centre(sv.SlotAt(layout.FirstTrackOf(drums), 0), window, 0.6, 0.5));
                    window.Detail.ShowAudio();
                    Settle();
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    page.Refresh(force: true);
                    Settle();
                    ReBuzz.Studio.Shell.AutoWarpFlow.Run(new[] { inSession }, true);
                    page.Refresh(force: true);
                    var wave = page.Wave;
                    wave.SetZoom(40);
                    Settle();
                    var kinds = Enumerable.Range(0, wave.Markers.Count).Where(k => wave.MarkerKind(k) == "attack").ToList();
                    Point Mid(double x) => Centre(wave, window, 0, 0.5) + new Vector(x, 0);
                    if (kinds.Count > 0) window.MouseMove(Mid(wave.MarkerX(kinds[kinds.Count / 2])));
                    Settle();
                    Shot(window, "468-autowarp-audio-page", "The Audio page after Auto-warp ▸ To grid (AW5): the split button \"Auto-warp: To grid ▾\", the summary of the clip's options (grid · strength · reach) as plain text beside it, amber diamonds for beats, blue circles for attacks snapped to the grid, hollow circles for attacks left alone beyond the reach, \"Long note: no markers\" over sustained sounds, and the live hint on the last row of the warp form (here over a marker); the segment tempos are drawn in the strip above the wave, never over the audio (UX21).", "Audio page ▸ Auto-warp ▸ To grid.");
                });
                Try("469-autowarp-range-menu", () =>
                {
                    CloseAllPopups();
                    var page = (ReBuzz.Studio.Views.Audio.AudioClipPage)window.Detail.AudioPage;
                    var wave = page.Wave;
                    wave.SelectRange(1.6, 5.2);
                    Settle();
                    var busy = Enumerable.Range(0, wave.Markers.Count).Select(k => wave.MarkerX(k)).ToList();
                    double rx = Enumerable.Range((int)wave.X(2.0), (int)(wave.X(5.0) - wave.X(2.0))).Select(x => (double)x).Where(x => busy.All(m => Math.Abs(m - x) > 8)).DefaultIfEmpty(wave.X(3.0)).First();
                    Point Px(double x) => Centre(wave, window, 0, 0.6) + new Vector(x, 0);
                    Assert.That(wave.Range, Is.Not.Null, "a range is selected");
                    CloseAllPopups();   // UX42: no flyout of an earlier shot is left open under this menu
                    Click(window, Px(rx), MouseButton.Right);
                    menus.Add(wave.LastMenu!);
                    MenuFits(wave.LastMenu!, window, "469");
                    Hover(ItemOf(wave.LastMenu!, "Auto-warp selection"));
                    Shot(window, "469-autowarp-range-menu", "A range selected on the waveform (AW5): the menu reads Auto-warp selection ▸ Follow the beat, To grid, Options…; only the markers inside the range change, its two ends are pinned, one undo step. The toolbar hint says what the selection offers.", "Drag on the waveform to select a range, then right-click it.");
                    CloseAllPopups();
                    wave.Focus();
                    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                    window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                    Settle();
                });
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        [AvaloniaTest, Order(8)]
        public void TrackInputs()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open();
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, BuzzGUI.Common.Global.EngineSettings));
            var buffer = new float[512];
            long fed = 0;
            // The input device is simulated: four inputs with a driver's names, a voice on the first.
            void Feed(int frames)
            {
                for (int done = 0; done < frames; done += 256)
                {
                    var data = new float[256 * 4];
                    for (int i = 0; i < 256; i++)
                    {
                        double t = (fed + i) / 44100.0;
                        double swell = 0.35 + 0.25 * System.Math.Sin(t * 2.3);
                        data[i * 4] = (float)(swell * System.Math.Sin(2 * System.Math.PI * 196 * t));
                    }
                    fed += 256;
                    Core.EngineInput.Push(data, 256, 4);
                    work.MainAudioFillBuffer(buffer, 0, 512);
                }
                System.Threading.Thread.Sleep(25);
                foreach (var v in window.GetVisualDescendants().OfType<ReBuzz.Studio.Views.Session.TrackInputView>()) v.Poll();
            }
            LiveBeforeCapture = () => { ReBuzz.Studio.Views.Session.TrackInputView.PausePolling = false; Feed(2048); ReBuzz.Studio.Views.Session.TrackInputView.PausePolling = true; };
            try
            {
                Core.EngineInput.Configure(4, new[] { "Mic 1", "Mic 2", "Line 3", "Line 4" }, 44100, 128);
                var layout = Core.SessionLayout;
                layout.Ensure();
                var voice = (MachineCore)layout.NewAudioTrack("Voice");
                layout.SetAudioFrom(voice, AudioFrom.Mono(0));
                layout.SetMonitor(voice, 1);
                layout.SetMidiFrom(demo.Lead, MidiFromKind.Device, "USB Keyboard");
                layout.SetMachineArmed(voice, true);
                layout.SetMachineArmed(demo.Lead, true);
                Settle();
                Try("560-machine-arm-dot", () =>
                {
                    var view = Tab<MachineView>(window, "Machines");
                    window.ShowView("Machines");
                    Settle();
                    window.RefreshNow();
                    Shot(window, "560-machine-arm-dot", "Machine View: a dot at the foot of every machine that can be armed (Neo Audio and generators): red on Voice and Lead (armed), grey on the others. Click it to arm; right-click it for the Input menu.", "The dot on a machine's box.");
                    var dot = view.FromCanvas(MachineGeometry.ArmDot(view.Canvas.BoxOf(voice)).Center, window);
                    Click(window, dot, MouseButton.Right);
                    var menu = view.Canvas.OpenMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a right click on the dot opens the Input menu");
                    var audio = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == "Audio From");
                    audio.IsSubMenuOpen = true;
                    Settle();
                    Shot(window, "561-machine-input-menu", "The Input menu of Voice's dot: Arm, Audio From (None, the device's inputs by the driver's names, In 1/2 pairs, the other tracks, Wired inputs), MIDI From, Channel, Monitor.", "Right-click the dot.");
                    menu.Close();
                    Settle();
                });
                Try("562-session-io-row", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    layout.SetShowMixer(true);
                    layout.SetShowIO(true);
                    Settle();
                    window.RefreshNow();
                    session.RefreshState();
                    Feed(11025);
                    System.Threading.Thread.Sleep(80);
                    session.RefreshState();
                    Settle();
                    Feed(2048);
                    Shot(window, "562-session-io-row", "Session: the I/O row under the mixer strips (the toolbar's I/O button): Audio From, MIDI From, the arm dot and the MIDI channel, Monitor (In, Auto, Off) and the input meter, live while the track is armed or monitored (Voice listens to Mic 1 and its meter moves; Lead takes MIDI from one device).", "The toolbar's I/O button.");
                });
                Try("563-arrangement-header-inputs", () =>
                {
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    Settle();
                    Feed(4096);
                    Shot(window, "563-arrangement-header-inputs", "Arrangement: an expanded track header of a machine that can be armed has its input chooser (Audio From for an audio track, MIDI From for a generator) and the input meter under the buttons; the R arms, as every other dot does.", "The track header.");
                    seq.SetArrangementMode(false);
                });
                Try("564-inspector-input", () =>
                {
                    window.ShowView("Machines");
                    window.Inspector.Open();
                    window.Inspector.ShowTab(ReBuzz.Studio.Views.Inspector.InspectorPanel.SelectionTab);
                    StudioSelection.For(Core).Set(voice, null, window);
                    Settle();
                    window.RefreshNow();
                    Feed(4096);
                    Shot(window, "564-inspector-input", "The Inspector's Input section for the selected machine (Voice): the arm dot, Audio From, MIDI From and channel, Monitor and the input meter.", "Select a track's machine; the Inspector's Selection tab.");
                });
                Try("570-voice-to-midi-editor", () =>
                {
                    Core.SongCore.CreateMachine("Neo Voice to MIDI", null, "Voice MIDI", null, null, null, -1, 0.5f, 0.8f);
                    var vm = Core.SongCore.MachinesList.First(m => m.Name == "Voice MIDI");
                    var inst = vm.ManagedMachine!;
                    inst.GetType().GetMethod("SetTarget")!.Invoke(inst, new object[] { demo.Lead.Name });
                    vm.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Chords").SetValue(0, 1);
                    // A sung phrase: A3, C4, E4 (the machine's Work, as the host calls it), so that the pitch line, the key and the chord show.
                    var work = inst.GetType().GetMethod("Work")!;
                    var input = new Buzz.MachineInterface.Sample[256];
                    var output = new Buzz.MachineInterface.Sample[256];
                    long frame = 0;
                    foreach (double hz in new[] { 220.0, 261.63, 329.63 })
                        for (int b = 0; b < 44100 * 0.5 / 256; b++)
                        {
                            for (int k = 0; k < 256; k++, frame++)
                            {
                                double t = frame / 44100.0, v = 0;
                                for (int h = 1; h <= 8; h++) v += System.Math.Sin(2 * System.Math.PI * hz * h * t) / h;
                                input[k].L = input[k].R = (float)(v * 0.25 * 32768);
                            }
                            work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                        }
                    Core.UiHost.OpenGui(vm, null);
                    var w = StudioMachineUiHost.GuiWindowOf(vm);
                    Assert.That(w, Is.Not.Null, "Neo Voice to MIDI's editor opened");
                    Wait(200);
                    Shot(w!, "570-voice-to-midi-editor", "Neo Voice to MIDI's editor after a sung phrase (A, C, E): the pitch line on the piano roll with the key's notes lit, the chord under it, the key and scale keyboard, the pitch knobs, the eight sound pads with the Train panel, the chords and the expression lanes, and where the MIDI goes.", "Open the machine's window.");
                    Core.UiHost.CloseWindows(vm);
                });
                Try("571-session-midi-from-machine", () =>
                {
                    layout.SetMidiFrom(demo.Lead, MidiFromKind.Machine, "Voice MIDI");
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    layout.SetShowMixer(true);
                    layout.SetShowIO(true);
                    Settle();
                    window.RefreshNow();
                    session.RefreshState();
                    Settle();
                    Shot(window, "571-session-midi-from-machine", "Session: the I/O row with Lead's MIDI From set to a machine (Machine: Voice MIDI, Neo Voice to MIDI): an armed synth track records what the voice plays.", "Session > I/O row > MIDI From > Machine: Voice MIDI.");
                });
                Try("574-audio-to-midi-melody", () =>
                {
                    Core.SongCore.CreateMachine("Neo Audio to MIDI", null, "Audio MIDI", null, null, null, -1, 0.5f, 0.8f);
                    var am = Core.SongCore.MachinesList.First(m => m.Name == "Audio MIDI");
                    var inst = am.ManagedMachine!;
                    inst.GetType().GetMethod("SetTarget")!.Invoke(inst, new object[] { demo.Lead.Name });
                    // A plucked phrase (E2 G2 A2 B2 D3 A2 as decaying harmonic tones), through the machine's Work as the host calls it.
                    var work = inst.GetType().GetMethod("Work")!;
                    var input = new Buzz.MachineInterface.Sample[256];
                    var output = new Buzz.MachineInterface.Sample[256];
                    long frame = 0;
                    foreach (double hz in new[] { 82.41, 98.0, 110.0, 123.47, 146.83, 110.0 })
                        for (int b = 0; b < 44100 * 0.45 / 256; b++)
                        {
                            for (int k = 0; k < 256; k++, frame++)
                            {
                                double t = (b * 256 + k) / 44100.0, v = 0;
                                for (int h = 1; h <= 6; h++) v += System.Math.Sin(2 * System.Math.PI * hz * h * t) / h * System.Math.Exp(-t * (2.5 + h));
                                input[k].L = input[k].R = (float)(v * 0.5 * 32768);
                            }
                            work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                        }
                    Core.UiHost.OpenGui(am, null);
                    var w = StudioMachineUiHost.GuiWindowOf(am);
                    Assert.That(w, Is.Not.Null, "Neo Audio to MIDI's editor opened");
                    Wait(200);
                    Shot(w!, "574-audio-to-midi-melody", "Neo Audio to MIDI's editor in Melody mode after a plucked bass phrase (E, G, A, B, D, A): the input's pitch as a line on the piano roll and the notes sent as bars, the key and scale keyboard, the melody knobs, the drum pads and the MIDI-to buttons.", "Add Neo Audio to MIDI (an effect); open its editor.");
                    Core.UiHost.CloseWindows(am);
                });
                Try("575-audio-to-midi-drums", () =>
                {
                    var am = Core.SongCore.MachinesList.First(m => m.Name == "Audio MIDI");
                    var inst = am.ManagedMachine!;
                    am.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Mode").SetValue(0, 1);
                    var work = inst.GetType().GetMethod("Work")!;
                    var input = new Buzz.MachineInterface.Sample[256];
                    var output = new Buzz.MachineInterface.Sample[256];
                    var rng = new System.Random(5);
                    // Two bars of a beat at 120 bpm: kick, hat, snare, hat (a kick as a falling sine, a snare as noise over a shell tone, a hat as high noise).
                    int total = (int)(44100 * 2.0), hit = 0;
                    var clip = new (double T, int Cls)[] { (0.0, 0), (0.25, 2), (0.5, 1), (0.75, 2), (1.0, 0), (1.25, 2), (1.5, 1), (1.75, 2), (1.875, 2) };
                    var signal = new float[total + 44100];
                    foreach (var (t0, cls) in clip)
                    {
                        int at = (int)(t0 * 44100) + 4410;
                        for (int i = 0; i < 9000 && at + i < signal.Length; i++)
                        {
                            double t = i / 44100.0, v = 0;
                            if (cls == 0) v = System.Math.Sin(2 * System.Math.PI * (50 + 110 * System.Math.Exp(-t / 0.025)) * t) * System.Math.Exp(-t / 0.09) * 0.8;
                            else if (cls == 1) v = (System.Math.Sin(2 * System.Math.PI * 190 * t) * 0.6 + (rng.NextDouble() * 2 - 1) * 0.5) * System.Math.Exp(-t / 0.06);
                            else v = (rng.NextDouble() * 2 - 1) * System.Math.Exp(-t / 0.02) * 0.35;
                            signal[at + i] += (float)v;
                        }
                        hit++;
                    }
                    for (int pos = 0; pos + 256 <= signal.Length; pos += 256)
                    {
                        for (int k = 0; k < 256; k++) input[k].L = input[k].R = signal[pos + k] * 32768f * 0.8f;
                        work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                    }
                    Core.UiHost.OpenGui(am, null);
                    var w = StudioMachineUiHost.GuiWindowOf(am);
                    Assert.That(w, Is.Not.Null, "Neo Audio to MIDI's editor opened in Drums mode");
                    Wait(200);
                    Shot(w!, "575-audio-to-midi-drums", "Neo Audio to MIDI's editor in Drums mode after two bars of a beat (kick, hat, snare, hat): a lane for each drum with the hits it played, the kick, snare and hat pads with the Calibrate panel and each drum's note, velocity, sensitivity and interval.", "Set Mode to Drums; open the editor; Calibrate takes five hits of the chosen drum.");
                    Core.UiHost.CloseWindows(am);
                });
            }
            finally
            {
                LiveBeforeCapture = null;
                ReBuzz.Studio.Views.Session.TrackInputView.PausePolling = false;
                Core.EngineInput.Close();
                Close(window);
            }
            AfterAll();
        }

        [AvaloniaTest, Order(9)]
        public void AudioTakes()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open();
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, BuzzGUI.Common.Global.EngineSettings));
            var buffer = new float[512];
            long fed = 0;
            string takes = Path.Combine(SongFolder, "takes");
            ReBuzz.Core.Clips.TakeFile.Directory = takes;
            Core.EngineInput.Configure(2, new[] { "In 1", "In 2" }, 44100, 128);
            void Feed(int frames)
            {
                for (int done = 0; done < frames; done += 256)
                {
                    var data = new float[256 * 2];
                    for (int i = 0; i < 256; i++)
                    {
                        double t = (fed + i) / 44100.0;
                        double swell = 0.45 + 0.35 * System.Math.Sin(t * 3.1);
                        data[i * 2] = data[i * 2 + 1] = (float)(swell * System.Math.Sin(2 * System.Math.PI * 220 * t));
                    }
                    fed += 256;
                    Core.EngineInput.Push(data, 256, 2);
                    work.MainAudioFillBuffer(buffer, 0, 512);
                }
                Core.SessionLayout.PollTakes();
                System.Threading.Thread.Sleep(30);
            }
            try
            {
                var layout = Core.SessionLayout;
                layout.Ensure();
                Core.OutputLatencySamples = 0;
                Core.BPM = 120;
                var voice = (MachineCore)layout.NewAudioTrack("Voice");
                layout.SetAudioFrom(voice, AudioFrom.Stereo(0));
                layout.SetMachineArmed(voice, true);
                Settle();
                Try("590-session-recording-slot", () =>
                {
                    var session = Tab<SessionView>(window, "Session");
                    window.ShowView("Session");
                    layout.SetRecordBars(2);
                    var take = layout.RecordTake(layout.FirstTrackOf(voice), 0);
                    Assert.That(take, Is.Not.Null);
                    Core.Playing = true;
                    for (int i = 0; i < 60; i++) Feed(2048);
                    Settle();
                    window.RefreshNow();
                    session.RefreshState();
                    // PL1: the slot shows the take's name (not "∿ 00"), and its waveform is in the lower half.
                    var recSlot = session.SlotAt(layout.FirstTrackOf(voice), 0);
                    Assert.That(recSlot.LabelText, Is.EqualTo("Voice take 1"), "the recording slot names the take");
                    Assert.That(recSlot.LiveWave?.LowerHalf, Is.True, "the growing waveform is in the lower half");
                    Shot(window, "590-session-recording-slot", "Session: an armed audio track records into its slot (the record button or the slot's record): the slot is red with the record dot and the waveform grows as the take is written to a temp file, so a long take never sits in memory. It becomes a normal, unwarped clip with the tempo it was played at.", "Arm the track, then the record button.");
                    for (int i = 0; i < 200 && layout.IsRecordingClip(take); i++) Feed(4096);
                    Core.Playing = false;
                    Feed(2048);
                });
                Try("591-arrangement-recording-takes", () =>
                {
                    var seq = Tab<SequenceView>(window, "Arrangement");
                    window.ShowView("Sequence");
                    seq.SetArrangementMode(true);
                    Core.SongCore.SongEnd = 64;
                    Core.SongCore.LoopStart = 0;
                    Core.SongCore.LoopEnd = 64;
                    Core.SongCore.PlayPosition = 0;
                    var rec = Core.Arrangement.Takes;
                    rec.SetArmed(voice, true);
                    Assert.That(rec.Start(true), Is.Null);
                    var entry = Core.SessionCore.ArrangementAudio.Single();
                    for (int guard = 0; entry.MarkCount < 1 && guard < 800; guard++) Feed(2048);
                    for (int i = 0; i < 90; i++) Feed(2048);
                    Settle();
                    window.RefreshNow();
                    Shot(window, "591-arrangement-recording-takes", "Arrangement: loop recording an armed audio track. The second pass is drawn growing in red over the loop; each finished pass is already a take.", "Arrange mode, arm the track, loop on, record.");
                    for (int guard = 0; entry.MarkCount < 3 && guard < 800; guard++) Feed(2048);
                    Assert.That(rec.Stop(), Is.Null);
                    Core.Playing = false;
                    Settle();
                    window.RefreshNow();
                    Shot(window, "592-arrangement-take-lanes", "Arrangement: the three takes under the track, the newest on the track itself (it plays). The track header's take button toggles the lanes, deletes the unused takes and flattens the comp.", "The take button in the track header.");
                });
                Try("593-arrangement-comp", () =>
                {
                    var editor = new ClipEditor(Core);
                    Assert.That(editor.CompRanges(voice, new[] { (1, 0, 32), (3, 32, 64) }), Is.Null);
                    Settle();
                    window.RefreshNow();
                    Shot(window, "593-arrangement-comp", "Arrangement: a comp of take 1 for the first half of the loop and take 3 for the second, joined by a short crossfade at the cut. Non-destructive: the takes stay on their lanes and Undo brings the old comp back.", "Shift-drag a range on a take lane, or the takes tool.");
                    Tab<SequenceView>(window, "Arrangement").SetArrangementMode(false);
                });
            }
            finally
            {
                Core.EngineInput.Close();
                Close(window);
            }
            AfterAll();
        }

        static void SamplesViewShots()
        {
            Try("495-samples-view", () =>
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gallery-samples-" + System.Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(dir);
                try
                {
                    string[] names = { "Kick", "Snare", "Pad A3" };
                    for (int n = 0; n < names.Length; n++)
                    {
                        const int rate = 22050;
                        int frames = rate * (n + 1) / 2;
                        var data = new float[frames * 2];
                        for (int i = 0; i < frames; i++) data[2 * i] = data[2 * i + 1] = (float)(0.7 * System.Math.Sin(i * 2 * System.Math.PI * (110 + 55 * n) / rate) * System.Math.Exp(-3.0 * i / frames));
                        string path = System.IO.Path.Combine(dir, names[n] + ".wav");
                        ReBuzz.Agent.Audio.Wav.WriteStereoFloat(path, data, frames, rate);
                        Assert.That(ReBuzz.Agent.WaveEdits.Load(Core, path, n == 2 ? 9 : n, null, true, out _), Is.Null);
                    }
                    ReBuzz.Agent.WaveEdits.SetLoop(Core, 2, true, 2000, 9000);
                    var w = ReBuzz.Studio.Views.Samples.SamplesWindow.Open();
                    Settle();
                    w.Selected = 2;
                    Settle();
                    w.Selected = 9;
                    Settle();
                    Shot(w, "495-samples-view", "The Samples view (P5b): the song's wavetable with slots numbered in decimal (1 … 200; a Hex box switches to 01 … C8) and their names; the chosen wave's name, length, rate, root note, loop points, waveform with the loop shaded, and Replace, Clear, Play.", "View ▸ Samples; drag an audio file into the window to load it.");
                    // While a file is being read (CR38): the window says so, shows a bar, and the Load, Clear and Play buttons and the slot list wait.
                    w.SetLoading(true, "Long Pad.wav");
                    Settle();
                    Shot(w, "496-samples-loading", "The Samples view while a long file is being read (off the audio lock and off the UI thread): the message says what is loading, an animated bar runs, and the slot list, Load, Clear and Play wait until the wave is placed.", "View ▸ Samples ▸ Load…; the window stays alive while the file is read.");
                    w.SetLoading(false, null);
                    w.Close();
                    for (int n = 0; n < 10; n++) if (Core.SongCore.Wavetable.Waves[n] != null) Core.SongCore.Wavetable.LoadWave(n, null, null, false);
                }
                finally { try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { } }
            });
        }
    }
}
