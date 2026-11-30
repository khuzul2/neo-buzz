// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Groove. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoGrooveShots(List<MachineCore> made)
        {
            // GRV1: Neo Groove with the built-in Heavy shuffle on 1/16 (the template drawn as a bar of steps: the offbeat sixteenths nudged late and quieter) and the lookahead at 20 ms.
            Try("835-neo-groove-editor", () =>
            {
                var m = Add(made, "Neo Groove", "Groove");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                Set("Groove", 3); Set("Grid", 1); Set("Bars", 0); Set("Timing", 100); Set("Velocity", 100); Set("Lookahead", 20);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "835-neo-groove-editor", "Neo Groove with the built-in Heavy shuffle on sixteenths over one bar: the template as a bar of steps (each step's nudge from its grid line, offbeats late, and its accent as a height), the source and grid on top, then Timing, Velocity, Length and the 20 ms lookahead with its note that live MIDI through it is that late.", "Add Neo Groove, pick the Heavy shuffle groove on 1/16, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
