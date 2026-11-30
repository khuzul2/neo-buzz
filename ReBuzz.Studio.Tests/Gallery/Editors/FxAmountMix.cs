// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Fx Amount Mix. A part of GalleryTests: the harness and the test methods that call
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
        static void FxAmountMixShots(List<MachineCore> made)
        {
            // FX1 (machines.md, "Mix and Amount"): every Neo effect's editor has Amount and Mix, Amount first, in its Output (or last) section.
            // Set off their defaults (the values before the editor opens) so the knobs and the graphs show them.
            void FxShot(string id, string gear, string name, (string Param, int Raw)[] values, string what)
            {
                Try(id, () =>
                {
                    var m = Add(made, gear, name);
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    foreach (var (param, raw) in values) group.Parameters.First(p => p.Name == param).SetValue(0, raw);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, what, "Double-click the effect; Amount and Mix are the last two knobs of its Output section.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            FxShot("818-editor-neo-comp-amount-mix", "Neo Comp", "FX Comp", new[] { ("Amount", 1500), ("Mix", 700) },
                "Neo Comp's editor with Amount at 150 % and Mix at 70 %: the Output section has Amount and Mix side by side (Amount first) above Makeup and Character; the static curve shows the steeper ratio the Amount makes.");
            FxShot("826-editor-neo-eq-amount-mix", "Neo EQ", "FX EQ", new[] { ("B2 gain", 360), ("Amount", 500), ("Mix", 1000) },
                "Neo EQ's editor with band 2 at +12 dB and Amount at 50 %: the curve shows the +6 dB the Amount makes; Amount and Mix in the Output section.");
            FxShot("881-editor-neo-verb-amount-mix", "Neo Verb", "FX Verb", new[] { ("Amount", 1500), ("Mix", 300) },
                "Neo Verb's editor with Amount at 150 % and its own Mix at 30 %: Amount and Mix in the Output section (Width moved beside Shimmer); the decay picture follows the Amount.");
            FxShot("879-editor-neo-utility-amount-mix", "Neo Utility", "FX Utility", new[] { ("Amount", 1000), ("Mix", 500) },
                "Neo Utility's editor with Mix at 50 %: Amount and Mix after the channel controls, the same size and order as every Neo effect's.");
            // EXT3: Neo Drive's Mode list with its ten characters, the last one (Transformer) chosen, so the whole list shows in the window.
            FxShot("823-editor-neo-drive-ten-modes", "Neo Drive", "FX Drive", new[] { ("Mode", 9), ("Drive", 600) },
                "Neo Drive's editor with Mode at Transformer: all ten characters in the Mode list (Tape to Fold, then Overdrive, Fuzz, Hard clip, Rectify and Transformer), with Drive at 21.6 dB.");
        }
    }
}
