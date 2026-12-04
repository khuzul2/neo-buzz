// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Mutate. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoMutateShots(List<MachineCore> made)
        {
            Try("845-neo-mutate-editor", () =>
            {
                var m = Add(made, "Neo Mutate", "Mutate");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Lead: Wide Leaps (sixteen steps of minor pentatonic over three octaves, a little change) played for six beats so that the ring is lit and the roll holds the last notes.
                Set("Loop", 16); Set("Change", 20); Set("Scale type", 11); Set("Range", 3); Set("Density", 80); Set("Accent", 70); Set("Seed", 42);
                Core.Playing = true;
                RunTicks(24);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "845-neo-mutate-editor", "Neo Mutate: the register as a ring of sixteen lights (the loop length marked, the newest bit lit) with the Mutate, Reset, Write 1, Write 0 and Keep buttons under it, the last sixteen notes as a small piano roll with the scale's notes shaded, and the Clock, Loop, Pitch, Rhythm and Output groups below, every row as wide as the top one.", "Add Neo Mutate, set Loop 16, Change 20, Minor pentatonic over three octaves, play six beats and open its editor");
                Core.Playing = false;
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
