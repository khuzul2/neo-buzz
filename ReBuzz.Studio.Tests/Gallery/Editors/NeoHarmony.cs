// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Harmony. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoHarmonyShots(List<MachineCore> made)
        {
            // HAR1: Neo Harmony with three voices on (a third and a fifth above, a third below): the keyboard, the sections and the voice columns.
            Try("836-neo-harmony-editor", () =>
            {
                var m = Add(made, "Neo Harmony", "Harmony");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                Set("V2 on", 1); Set("V3 on", 1);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "836-neo-harmony-editor", "Neo Harmony: Harmonies (Mode, Key, Scale, No chord, Note channel), Tracker (Range, Lowest, Highest) and Output (Amount, Mix, Glide, Expression, Dry level) over a four-octave keyboard, as wide as the editor, that shows the sung note and each voice's note, and the four voice panels, each with a dot in its voice's color that the keyboard repeats (On, Interval, Octave, Level, Pan, Detune, Delay, Formant).", "Double-click the machine in the Machine View.");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
