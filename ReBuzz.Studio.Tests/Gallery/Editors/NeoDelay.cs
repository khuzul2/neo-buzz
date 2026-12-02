// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Delay. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoDelayShots(List<MachineCore> made)
        {
            void DelayTapsShot(string id, string name, int tracks, int page, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Delay", name);
                    m.TrackCount = tracks;
                    var levels = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == "Tap level");
                    var pans = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == "Tap pan");
                    var syncs = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == "Tap sync");
                    for (int t = 0; t < tracks; t++)
                    {
                        levels.SetValue(t, 108 + 2 * (t % 4) - 6 * (t / 4));
                        pans.SetValue(t, t % 2 == 0 ? 40 + 5 * t : 160 - 5 * t);
                        syncs.SetValue(t, 3 + t % 4);
                    }
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    var neo = editor!.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "NeoDelayEditor");
                    var pages = neo.GetType().GetProperty("Pages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(neo)!;
                    var tabs = pages.GetType().GetProperty("Tabs")!.GetValue(pages)!;
                    tabs.GetType().GetProperty("Selected")!.SetValue(tabs, page);
                    var taps = pages.GetType().GetProperty("Taps")!.GetValue(pages)!;
                    taps.GetType().GetMethod("Poll", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.Invoke(taps, null);
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor, id, text, "Add Neo Delay; add tracks (each is a tap); open its editor and pick the Taps tab.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            DelayTapsShot("819-neo-delay-taps-none", "Gallery Delay Taps 0", 0, 1, "Neo Delay's Taps page with no track: no row yet, Add tap to start.");
            DelayTapsShot("820-neo-delay-taps-3", "Gallery Delay Taps 3", 3, 1, "Neo Delay's Taps page with 3 tracks: a row for each tap (on, sync, feel, time, level, pan, feedback, tone).");
            DelayTapsShot("821-neo-delay-taps-8", "Gallery Delay Taps 8", 8, 1, "Neo Delay's Taps page with all 8 taps.");
            DelayTapsShot("822-neo-delay-main", "Gallery Delay Taps Main", 3, 0, "Neo Delay's Main page with the Main | Taps tabs, at its usual window size.");
        }
    }
}
