// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Sync. A part of GalleryTests: the harness and the test methods that call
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
        static void SyncShots(List<MachineCore> made)
        {
            // SYN1c (docs/sdk/tempo-sync.md): the tempo-time control of the six machines in Sync (the editor shots above show them Free), and Neo Patch's
            // node inspector with a synced Delay and a synced LFO selected.
            void SyncShot(string id, string gear, (string Name, int Value)[] sets, string what)
            {
                Try(id, () =>
                {
                    var m = Add(made, gear, gear.Replace("Neo ", "") + " sync");
                    foreach (var (name, value) in sets)
                        m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, value);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    var busy = m.ManagedMachine?.GetType().GetProperty("Busy");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (busy?.GetValue(m.ManagedMachine) is true && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
                    Wait(200);
                    Shot(editor!, id, what + KeyboardUnder(m), "Set the timing's Free | Sync switch to Sync and pick a division and a Feel.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            if (Core.MachineDLLs.ContainsKey("Neo Keys"))
            {
                SyncShot("837-neo-keys-sync", "Neo Keys", new[] { ("Tremolo depth", 700), ("Tremolo sync", 7), ("Tremolo feel", 1) }, "Neo Keys with the tremolo in Sync on a dotted eighth: the knob reads the division, the Feel picker is live.");
                SyncShot("842-neo-mallet-sync", "Neo Mallet", new[] { ("Tremolo depth", 700), ("Tremolo sync", 7), ("Tremolo feel", 1) }, "Neo Mallet with the tremolo in Sync on a dotted eighth.");
                SyncShot("831-neo-fm6-sync", "Neo FM6", new[] { ("LFO time", 7), ("LFO feel", 1) }, "Neo FM6 with the LFO in Sync on a dotted eighth (its LFO sync switch is the key restart, a separate control).");
                SyncShot("880-neo-verb-sync", "Neo Verb", new[] { ("Pre-delay sync", 8), ("Pre-delay feel", 1) }, "Neo Verb with the pre-delay in Sync on a dotted sixteenth.");
                SyncShot("868-neo-space-sync", "Neo Space", new[] { ("Pre-delay sync", 8), ("Pre-delay feel", 1) }, "Neo Space with the pre-delay in Sync on a dotted sixteenth.");
            }
        }

        // SYN1b: the five machines' editors with a timing on show, Free and Sync (the page is picked by its tab's name before the shot).
        static void SyncPageShot(List<MachineCore> made, string id, string gear, string machineName, (string Param, int Raw)[] values, string page, string text)
        {
            Try(id, () =>
            {
                var m = Add(made, gear, machineName);
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                foreach (var (paramName, rawVal) in values) group.Parameters.First(p => p.Name == paramName).SetValue(0, rawVal);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                if (page != null)
                    foreach (var pages in editor!.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "Pages"))
                    {
                        var names = (System.Collections.Generic.IReadOnlyList<string>)pages.GetType().GetProperty("Names")!.GetValue(pages)!;
                        for (int k = 0; k < names.Count; k++)
                            if (names[k] == page) pages.GetType().GetProperty("Selected")!.SetValue(pages, k);
                    }
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, id, text, "Add " + gear + "; set its timing; open its editor" + (page != null ? " and pick the " + page + " page." : "."));
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
