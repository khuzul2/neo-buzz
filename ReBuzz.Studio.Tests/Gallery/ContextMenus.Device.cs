// Fork (docs/specs/ui-gallery.md): the UI gallery, the Device panel and parameter window menus. A part of GalleryTests: the harness and the test methods that call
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
        static void ParameterMenuShots(GallerySong.Song demo)
        {
            Try("453-parameters-menu", () =>
            {
                Core.UiHost.OpenParameterWindow(demo.Bass, null);
                var w = StudioMachineUiHost.ParameterWindowOf(demo.Bass)!;
                Settle();
                var knob = w.GetVisualDescendants().OfType<ReBuzz.Studio.Views.Device.DeviceCell>().First().Face;
                Click(w, DeviceTestKit.Centre(w, knob), MouseButton.Right);
                Shot(w, "453-parameters-menu", "A parameter's menu in the Device window (right-click on a knob).", "Right-click a knob in the Device window.");
                Core.UiHost.CloseWindows(demo.Bass);
            });
        }

        static void DeviceKnobMenuShots()
        {
            Try("458-device-knob-menu", () =>
            {
                var m = Core.SongCore.MachinesList.First(x => x.Name == "Gallery Dye Essence");
                var page = new ReBuzz.Studio.Views.Device.DevicePage(m, floating: true);
                page.SetEditor(false, remember: false);
                var w = new Window { Width = 900, Height = 700, Content = page };
                w.Show();
                Settle();
                var cell = page.Parameters.Cards.Shown.SelectMany(s => s.Card.Knobs).Take(2).Select(p => page.Parameters.Cards.Cell(p)!).Last();
                Click(w, DeviceTestKit.Centre(w, cell.Face), MouseButton.Right);
                Shot(w, "458-device-knob-menu", "A knob's menu: Reset, Type a Value, Pin to Inspector, Automate (adds the parameter's arrangement lane), Modulate (a modulator or the matrix), Lock and Hide (ticks), MIDI binding. Keyboard Sends MIDI Notes is now in the bar and the Presets menu. The List rows have the same menu.", "Right-click a knob or a row in the Device panel.");
                w.Close();
            });
        }
    }
}
