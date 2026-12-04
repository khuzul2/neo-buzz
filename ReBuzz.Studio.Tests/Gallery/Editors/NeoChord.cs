// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Chord. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoChordShots(List<MachineCore> made)
        {
            Try("817-neo-chord-editor", () =>
            {
                var m = Add(made, "Neo Chord", "Chord");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Diatonic seventh chords in C major, voiced Drop 2 over a root an octave down, a slow strum up; a held G (the V chord) is played through the machine's Work,
                // as the host calls it, so that the keyboard shows the chord it sent.
                Set("Mode", 1);
                Set("Diatonic chord", 1);
                Set("Spread", 2);
                Set("Bass note", 1);
                Set("Strum", 1);
                Set("Strum time", 800);
                var inst = m.ManagedMachine!;
                inst.GetType().GetMethod("MidiNote")!.Invoke(inst, new object[] { 0, 67, 100 });
                var work = inst.GetType().GetMethod("Work")!;
                var output = new Buzz.MachineInterface.Sample[256];
                for (int b = 0; b < 90; b++) work.Invoke(inst, new object[] { output, 256, Buzz.MachineInterface.WorkModes.WM_WRITE });
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "817-neo-chord-editor", "Neo Chord: the chord type and Mode on top (Diatonic, in C major with seventh chords), the keyboard, as wide as the editor, lit with the chord sent for a held G (G7 voiced Drop 2 over a bass G), then Voicing, Velocity and Strum (up over 200 ms).", "Add Neo Chord, set Mode to Diatonic, play a note into it, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
