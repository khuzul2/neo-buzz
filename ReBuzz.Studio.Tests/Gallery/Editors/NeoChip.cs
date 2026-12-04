// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Chip. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoChipShots(List<MachineCore> made)
        {
            void ChipShot(string id, string name, (string Param, int Raw)[] presetValues, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Chip", name);
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    foreach (var (paramName, rawVal) in presetValues)
                        group.Parameters.First(p => p.Name == paramName).SetValue(0, rawVal);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Chip; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            ChipShot("808-neo-chip-editor", "Gallery Neo Chip",
                new[]
                {
                    ("P1 duty", 0), ("P2 duty", 0), ("P3 duty", 1),
                    ("Env attack", 81), ("Env decay", 622), ("Env sustain", 12), ("Env release", 499),
                    ("Arp mode", 1), ("Arp steps", 3), ("Arp step 1", 24), ("Arp step 2", 28), ("Arp step 3", 31), ("Arp sync", 3),
                    ("Stereo spread", 850), ("Volume", 870),
                },
                "Neo Chip with preset \"Arp — Major sparkle\" loaded: Channels (Pulse 1–3 and Noise strips), Envelope (live 16-step ADSR picture), Arpeggio & Motion, and Output.");
            ChipShot("809-neo-chip-hardware", "Gallery Neo Chip 2",
                new[]
                {
                    ("Voice mode", 2), ("Detune", 520), ("Raw", 1), ("Lo-res DAC", 1),
                    ("P1 duty", 3), ("P2 duty", 0), ("P3 duty", 1),
                    ("Env mode", 1), ("Env sync", 5), ("Env release", 514),
                    ("Stereo spread", 800), ("Volume", 859),
                },
                "Neo Chip with preset \"Raw — Lo-res grit\" loaded: repeating Saw down hardware envelope staircase picture, Unison mode, Raw and Lo-res DAC lit.");
        }

        static void NeoChipSyncShots(List<MachineCore> made)
        {
            SyncPageShot(made, "810-neo-chip-sync", "Neo Chip", "Chip 3", new[] { ("Env mode", 1), ("Env sync", 5), ("Env feel", 1), ("Arp mode", 1), ("Arp sync", 5), ("Arp feel", 2), ("P1 PWM sync", 6), ("P1 PWM feel", 2), ("Vib sync", 5), ("Vib feel", 3) }, null,
                "Neo Chip with every timing in Sync: the envelope period (a dotted sixteenth), the arpeggio (a triplet sixteenth), the pulse 1 PWM LFO and the vibrato.");
        }
    }
}
