// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Follow. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoFollowShots(List<MachineCore> made)
        {
            Try("832-neo-follow-editor", () =>
            {
                // A Neo Poly playing a clip of short notes goes through Neo Follow to the master: the follower listens to what it passes on, so the meter and the output
                // scope show a followed level, and Neo Poly's own F1 cutoff is the target.
                var poly = AudioHygieneTests.AddPoly("Follow Poly");
                poly.CreateClip("00", 16);
                var clip = (ReBuzz.Core.ClipCore)poly.Clips.First();
                const int tb = BuzzGUI.Interfaces.ClipEvent.TimeBase;
                Core.SessionLayout.EditNotes(clip, null, Enumerable.Range(0, 16).Select(i => new ReBuzz.Core.Session.ClipNote(i * tb, tb / 4, 48 + (i * 5) % 12, 100)).ToArray());
                AudioHygieneTests.Arrange(poly, clip);
                var fol = Add(made, "Neo Follow", "Follow");
                var song = Core.SongCore;
                var master = song.MachinesList[0];
                song.DisconnectMachines(poly.Outputs.First(c => c.Destination == master));
                song.ConnectMachines(poly, fol, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.ConnectMachines(fol, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                void Set(string name, int raw) => fol.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Envelope mode on the Auto Wah settings (a fast attack and release, a raised floor, a negative curve).
                Set("Attack", 318);      // ~1.5 ms
                Set("Release", 596);     // ~160 ms
                Set("Floor", 380);       // -42 dB
                Set("Curve", 400);       // -20 %
                Set("Write glide", 301); // ~8 ms
                var mod = ModulationBoard.Of(fol)!;
                var cutoff = poly.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "F1 cutoff");
                Assert.That(ReBuzz.Agent.ModulationEdits.Add(Core, mod, poly, cutoff, 0, 70, bipolar: false), Is.Null);
                Core.Playing = true;
                RunTicks(30);
                Core.UiHost.OpenGui(fol, null);
                var editor = StudioMachineUiHost.GuiWindowOf(fol);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "832-neo-follow-editor", "Neo Follow in Envelope mode (Listen to Input, Peak, a 1.5 ms attack, a 160 ms release, floor -42 dB, curve -20 %) with a Neo Poly clip of short notes played through it: the mode tabs on top, the Envelope controls, Shape and Behaviour, the live meter and the output scope, and Neo Poly's F1 cutoff in the targets list.", "Add Neo Follow, play audio through it, add a target, open its editor");
                Core.Playing = false;
                Core.UiHost.CloseWindows(fol);
            });
        }
    }
}
