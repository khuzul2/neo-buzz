// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: the Arrangement: Vertical, an automation lane, the loop brace. A part of GalleryTests:
// the harness and the other test methods are in GalleryTests.cs; the test method that calls these shots is in Coverage.cs.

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
using BuzzGUI.Interfaces;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Parameters;
using ReBuzz.Studio.Shell;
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
        /// <summary>UX50: an automation lane and the dual-zone loop brace.</summary>
        static void CoverArrangement(MainWindow window, GallerySong.Song demo)
        {
            Try("995-arrangement-tracks", () =>
            {
                window.ShowView("Arrangement");
                window.Detail.Close();
                var seq = Tab<SequenceView>(window, "Arrangement");
                seq.Arrangement.OpenTrackHeader(Core.Song.Machines.First(m => m.Name == "Bass"));
                Settle();
                CoverShot(window, "995-arrangement-tracks", "The Arrangement (#372): each track is its name over mute, solo, arm and its level; Bass, whose name was clicked, shows its level, pan, sends, inputs and automation buttons too.", "Click a track's name, or drag the bottom edge of its header.");
            });
            Try("996-arrangement-automation-mode", () =>
            {
                window.ShowView("Arrangement");
                var seq = Tab<SequenceView>(window, "Arrangement");
                var bass = Core.Song.Machines.First(m => m.Name == "Bass");
                var key = ReBuzz.Core.AutomationParams.List(bass).First(p => p.Name == "F1 cutoff").Key;
                int steps = 0;
                try
                {
                    seq.Arrangement.OpenTrackHeader(null);
                    Core.Arrangement.SetEnvelopeChoice("Bass", key);
                    seq.Arrangement.AutomationMode = true;
                    Settle();
                    var row = seq.Arrangement.Rows.First(r => r.IsFirstLane && r.Machine == bass);
                    var item = seq.Arrangement.ItemsOf(row.Lane).First();
                    foreach (var (at, down) in new[] { (0.1, 0.8), (0.5, 0.15), (0.85, 0.6) })
                    {
                        row = seq.Arrangement.Rows.First(r => r.IsFirstLane && r.Machine == bass);
                        var area = seq.Arrangement.ParameterArea(row);
                        double x = seq.Arrangement.Geometry.XOf(item.Time) + at * (item.End - item.Time) * seq.Arrangement.Geometry.TickWidth;
                        Click(window, seq.Arrangement.TranslatePoint(new Point(x, area.Y + down * area.Height), window)!.Value);
                        steps++;
                        Settle();
                    }
                    CoverShot(window, "996-arrangement-automation-mode", "Automation mode (#372): every track shows one parameter's curve over its clips, and its header says which; mute, solo and arm stay.", "A, or the Automation button; click to add a point, drag to move it.");
                }
                finally
                {
                    seq.Arrangement.AutomationMode = false;
                    for (int i = 0; i < steps && Core.SongCore.ActionStack.CanUndo; i++) Core.SongCore.ActionStack.Undo();
                    Core.Arrangement.SetEnvelopeChoice("Bass", null);
                    Settle();
                }
            });
            Try("997-arrangement-ruler-menu", () =>
            {
                var seq = Tab<SequenceView>(window, "Arrangement");
                var at = seq.Arrangement.TranslatePoint(new Point(SequenceGeometry.HeaderWidth + 300, SequenceGeometry.LoopLaneHeight + 6), window)!.Value;
                window.MouseDown(at, MouseButton.Right);
                window.MouseUp(at, MouseButton.Right);
                Settle();
                Assert.That(seq.OpenMenu, Is.Not.Null);
                try { CoverShot(window, "997-arrangement-ruler-menu", "The ruler's menu (#372): follow, the bar length, the Tempo and Markers rows, curves and zoom.", "Right-click the Arrangement's ruler."); }
                finally { seq.OpenMenu.Close(); Settle(); }
            });
            Try("681-arrangement-automation-lane", () =>
            {
                window.ShowView("Arrangement");
                var seq = Tab<SequenceView>(window, "Arrangement");
                Settle();
                try
                {
                    seq.Arrangement.OpenTrackHeader(Core.Song.Machines.First(m => m.Name == "Bass"));
                    Settle();
                    Click(window, Centre(seq.Headers.Find<Button>("Add automation lane for Bass")!, window));
                    Assert.That(seq.Headers.LastPicker, Is.Not.Null, "the A button offers the parameter list");
                    Assert.That(seq.Headers.LastPicker.Choose("F1 cutoff"), Is.True, "F1 cutoff is in the list");
                    Settle();
                    CoverShot(window, "681-arrangement-automation-lane", "The Arrangement with an automation lane open on Bass (F1 cutoff): the lane's header under the track and its empty curve area on the timeline.", "The A button on a track header, then a parameter.");
                }
                finally
                {
                    foreach (var lane in Core.Arrangement.ParameterLanes.ToList()) Core.Arrangement.RemoveParameterLane(lane.Machine, lane.Key);
                    Settle();
                }
            });
            Try("682-arrangement-loop-brace", () =>
            {
                window.ShowView("Arrangement");
                var seq = Tab<SequenceView>(window, "Arrangement");
                var song = Core.Song;
                int start = song.LoopStart, end = song.LoopEnd;
                song.LoopStart = 4 * 16;
                song.LoopEnd = 12 * 16;
                Settle();
                seq.Arrangement.InvalidateVisual();
                try { CoverShot(window, "682-arrangement-loop-brace", "The Arrangement with the song's loop set from bar 5 to bar 13: the dual-zone loop brace on the top ruler and the lines down the timeline.", "Drag or draw the loop brace on the top ruler."); }
                finally { song.LoopStart = start; song.LoopEnd = end; Settle(); }
            });
        }
    }
}
