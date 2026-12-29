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
            Try("681-arrangement-automation-lane", () =>
            {
                window.ShowView("Arrangement");
                var seq = Tab<SequenceView>(window, "Arrangement");
                Settle();
                try
                {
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
