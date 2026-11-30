// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Organ. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoOrganShots(List<MachineCore> made)
        {
            Try("847-neo-organ-editor", () =>
            {
                var m = Add(made, "Neo Organ", "Organ");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // A registration like the Church Full preset, set before the editor opens: the bars, percussion on, chorus, some drive, the speaker Fast.
                int[] bars = { 6, 5, 8, 6, 4, 5, 3, 2, 3 };
                string[] names = { "16'", "5 1/3'", "8'", "4'", "2 2/3'", "2'", "1 3/5'", "1 1/3'", "1'" };
                for (int i = 0; i < 9; i++) Set(names[i], bars[i]);
                Set("Percussion", 1);
                Set("Vibrato", 1);
                Set("Drive", 350);
                Set("Speed", 1);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "847-neo-organ-editor", "Neo Organ: the nine drawbars with their footage labels (set to a full registration), then Percussion, Key, Vibrato, Drive, Rotary (the Speed switch at Fast, with the two rotors' live speeds) and Output.", "Add Neo Organ, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
