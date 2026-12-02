// Fork (docs/specs/ui-gallery.md): the UI gallery, the Inspector. A part of GalleryTests: the harness and the test methods that call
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
        static void InspectorShots()
        {
            Try("457-inspector-macros-and-pins", () =>
            {
                var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery Neo Poly");
                var layout = ReBuzz.Studio.Views.Device.DeviceLayout.Build(m);
                foreach (var p in layout.All.Where(p => p.CanPin).Take(4)) Core.PinStore.Set(m.Name, p.Parameter.Name, true);
                var device = new ReBuzz.Studio.Views.Inspector.InspectorDevice(Core);
                var w = new Window { Width = 320, Height = 420, Content = new Border { Padding = new Thickness(12), Background = ReBuzz.Studio.Shell.Design.StudioTokens.SurfacePanelBrush, Child = device } };
                w.Show();
                device.Show(m);
                Settle();
                Shot(w, "457-inspector-macros-and-pins", "The Inspector's machine card: the eight macros, then the parameters pinned to it (pin from a knob's right-click menu).", "Select a machine; the Inspector's Selection tab.");
                w.Close();
                Core.PinStore.Clear();
            });

            // UX18: the inspector follows the click. A scene (a row of the Session) selected: its section first, its Tempo and Beats/bar with their placeholders.
            Try("879-inspector-scene-selected", () =>
            {
                var window = mains.OfType<MainWindow>().Last();
                window.ShowView("Session");
                Settle();
                var lead = Core.SongCore.MachinesList.First(x => x.Name == "Lead");
                var selection = ReBuzz.Studio.Views.StudioSelection.For(Core);
                window.Inspector.Open();
                selection.Set(lead, null, window, scene: 1);
                Settle();
                window.RefreshNow();
                Settle();
                Shot(window, "879-inspector-scene-selected", "The inspector with a scene selected in the Session (UX18): the clip's and scene's section comes first, above the machine's; the scene's Tempo and Beats/bar say what empty means.", "Select a slot in the Session View.");
                selection.Clear(window);
                Settle();
            });

            // UX18: History once there is something: the steps, and the snapshots as a list with their actions on each row.
            Try("880-inspector-history-entries", () =>
            {
                var window = mains.OfType<MainWindow>().Last();
                string root = Path.Combine(Path.GetTempPath(), "ux18-gallery-snapshots-" + System.Environment.ProcessId);
                string old = ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot;
                ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot = root;
                int bpm = Core.BPM;
                var made = new System.Collections.Generic.List<string>();
                try
                {
                    Core.Snapshots.Bind(null);
                    made.Add(Core.Snapshots.Capture("Before the drop").Id);
                    ReBuzz.Core.Actions.TransportEdits.SetTempo(Core, bpm + 8);
                    ReBuzz.Core.Actions.TransportEdits.SetTempo(Core, bpm + 4);
                    made.Add(Core.Snapshots.Capture("Chorus idea").Id);
                    Core.Snapshots.Flush();
                    window.Inspector.ShowTab(ReBuzz.Studio.Views.Inspector.InspectorPanel.HistoryTabName);
                    window.Inspector.History.Rebuild();
                    window.Inspector.History.Snapshots.Select(made[0]);
                    Settle();
                    Shot(window, "880-inspector-history-entries", "The inspector's History with entries (UX18): the snapshots as a list, each row with its own Restore and a menu, the A/B switch from two snapshots on; the steps below, newest first.", "Alt+Cmd+I, then History.");
                }
                finally
                {
                    window.Inspector.ShowTab(ReBuzz.Studio.Views.Inspector.InspectorPanel.SelectionTab);
                    foreach (var id in made) Core.Snapshots.Delete(id);
                    ReBuzz.Core.Actions.TransportEdits.SetTempo(Core, bpm);
                    ReBuzz.Core.SongHistory.SongSnapshots.UntitledRoot = old;
                    try { Directory.Delete(root, true); } catch (System.Exception) { }
                }
            });
        }
    }
}
