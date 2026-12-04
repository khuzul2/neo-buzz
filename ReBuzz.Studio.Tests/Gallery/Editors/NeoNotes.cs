// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Notes. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoNotesShots(List<MachineCore> made)
        {
            Try("846-neo-notes-editor", () =>
            {
                var m = Add(made, "Neo Notes", "Notes");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Every section on: Natural minor in C (the notes moved to the nearest scale note), Up-down octaves over two octaves, a hard curve, a Clamp length, a dotted eighth
                // echo of four repeats and a little humanize. E, G and B are played through the machine's Work, as the host calls it, so that the strip shows what it sent.
                Set("Scale", 1); Set("Scale type", 2);
                Set("Spread", 1); Set("Range", 2); Set("Pattern", 2);
                Set("Velocity", 1); Set("Curve", 800);
                Set("Length", 1); Set("Mode", 2);
                Set("Echo", 1); Set("Repeats", 4); Set("Echo feel", 1);
                Set("Humanize", 1); Set("Humanize time", 12);
                var inst = m.ManagedMachine!;
                foreach (int note in new[] { 64, 67, 71 }) inst.GetType().GetMethod("MidiNote")!.Invoke(inst, new object[] { 0, note, 100 });
                var work = inst.GetType().GetMethod("Work")!;
                var output = new Buzz.MachineInterface.Sample[256];
                for (int b = 0; b < 40; b++) work.Invoke(inst, new object[] { output, 256, Buzz.MachineInterface.WorkModes.WM_WRITE });
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "846-neo-notes-editor", "Neo Notes with every section on (the notes E, G and B held): the keyboard strip with the notes held above and the notes sent below (moved into C minor, spread over octaves), then Transpose, Scale, Spread and Velocity, and Length, Echo and Humanize in a second row, each with its On switch at the right of its title.", "Add Neo Notes, switch its sections on, play notes into it, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
