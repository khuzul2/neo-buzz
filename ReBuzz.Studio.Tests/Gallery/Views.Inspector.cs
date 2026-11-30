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
        }
    }
}
