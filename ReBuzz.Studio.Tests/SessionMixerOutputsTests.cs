// Fork (docs/specs/multi-output.md, MODFU3 #176): the Session View's mixer gives each wired extra output of a column's machine a sub-strip under it,
// "machine · output", acting on the wire the Compact mixer's strip acts on. Against the tests' Multi Test machine (three outputs: Low, Mid, High).
// The test marked Gallery draws the shots the Mac run keeps (GALLERY_DIR), dark and light.

using Avalonia;
using Avalonia.Headless.NUnit;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Views.Mixer;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Tests
{
    public class SessionMixerOutputsTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>Multi Test as a track, its outputs 2 and 3 (Mid, High) wired to an effect each, and a plain Neo Poly track beside it.</summary>
        static (MachineCore Multi, MachineCore[] Chain, MachineCore Plain) Song(SessionRig rig)
        {
            var multi = rig.Add("Multi Test", "Multi");
            var chain = new[] { rig.Add("Neo Utility", "Chain 2", track: false), rig.Add("Neo Utility", "Chain 3", track: false) };
            for (int k = 0; k < 2; k++)
                Core.SongCore.ConnectMachines(multi, chain[k], new[] { k + 1 }, new[] { 0 }, 0x4000, 0x4000);
            var plain = rig.Add("Neo Poly", "Plain");
            return (multi, chain, plain);
        }

        static IMachineConnection WireTo(IMachine from, IMachine to) => from.Outputs.Single(o => o.Destination == to);

        static void Undo(SessionRig rig)
        {
            Core.SongCore.ActionStack.Undo();
            rig.Settle();
        }

        [AvaloniaTest]
        public void EachWiredExtraOutputHasASubStripUnderItsMachinesColumn()
        {
            using var rig = new SessionRig();
            var (multi, chain, plain) = Song(rig);
            var view = rig.Show(1100, 760);

            var outputs = view.MixerStrips.Where(s => s.Spec.Kind == StripKind.Output).ToList();
            Assert.That(outputs.Select(s => s.Spec.Name), Is.EqualTo(new[] { "Multi · Mid", "Multi · High" }), "named as the Compact mixer names them");
            Assert.That(outputs.Select(s => s.Spec.Wire), Is.EqualTo(new[] { WireTo(multi, chain[0]), WireTo(multi, chain[1]) }).Using<IMachineConnection>((a, b) => ReferenceEquals(a, b) ? 0 : 1),
                "each strip acts on its connection itself");
            Assert.That(view.MixerStrips.Count(s => s.Spec.Kind == StripKind.Output && s.Spec.Machine == plain), Is.EqualTo(0), "a machine with one output has none");

            // Under the machine's own strip, in its column.
            var own = view.MixerStrips.Single(s => s.Spec.Kind == StripKind.Track && s.Spec.Machine == multi);
            var first = outputs[0];
            var ownBox = own.TranslatePoint(new Point(0, 0), rig.Window)!.Value;
            var subBox = first.TranslatePoint(new Point(0, 0), rig.Window)!.Value;
            Assert.That(subBox.X, Is.EqualTo(ownBox.X).Within(1), "in the same column");
            Assert.That(subBox.Y, Is.GreaterThan(ownBox.Y + own.Bounds.Height - 1), "under the machine's strip");

            // One model: the Compact mixer builds the same strips.
            var model = MixerModel.OutputSpecs(Core.SessionLayout.Document, multi, new HashSet<IMachine>(), 0, "");
            Assert.That(model.Select(s => (s.Id, s.Name)), Is.EqualTo(outputs.Select(s => (s.Spec.Id, s.Spec.Name))));
        }

        [AvaloniaTest]
        public void ASubStripsFaderPanMuteAndSoloAreItsWiresAndUndoable()
        {
            using var rig = new SessionRig();
            var (multi, chain, _) = Song(rig);
            var view = rig.Show(1100, 760);
            // The view may rebuild its strips after an edit or an undo: ask for the strip each time.
            MixerStripView Strip() => view.MixerStrips.Single(s => s.Spec.Kind == StripKind.Output && s.Spec.Name == "Multi · High");
            var strip = Strip();
            var wire = (MachineConnectionCore)WireTo(multi, chain[1]);
            var mine = (MachineConnectionCore)WireTo(multi, rig.Master);
            int ownAmp = mine.Amp;

            // The wire's amp is read ...
            wire.Amp = 0x2000;
            strip.Refresh();
            Assert.That(strip.Fader.Value, Is.EqualTo(SessionMixer.FaderOf(0x2000)).Within(0.01));

            // ... and written, as one undo step, leaving the machine's own output alone.
            int before = wire.Amp, steps = Core.SongCore.ActionStack.Actions.Count();
            rig.Drag(strip.Fader, 12, 0);
            Assert.That(wire.Amp, Is.Not.EqualTo(before), "the fader moves the wire's amp");
            Assert.That(mine.Amp, Is.EqualTo(ownAmp), "not the machine's own output");
            Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
            Undo(rig);
            Assert.That(wire.Amp, Is.EqualTo(before), "undo puts it back");
            strip = Strip();

            // Mute and solo are the wire's own.
            rig.Click(strip.Mute);
            strip = Strip();
            Assert.That(wire.Muted, Is.True, "On off mutes the wire");
            Assert.That(multi.IsMuted, Is.False, "not the machine");
            Undo(rig);
            Assert.That(wire.Muted, Is.False);
            strip = Strip();
            rig.Click(strip.Solo);
            Assert.That(wire.Soloed, Is.True);
            Undo(rig);
            Assert.That(wire.Soloed, Is.False);
            strip = Strip();

            // The pan.
            if (wire.HasPan)
            {
                int pan = wire.Pan;
                rig.Drag(strip.PanBar, 20, 0);
                Assert.That(wire.Pan, Is.Not.EqualTo(pan), "the pan bar moves the wire's pan");
                Undo(rig);
                Assert.That(wire.Pan, Is.EqualTo(pan));
            }
        }

        [AvaloniaTest]
        public void AWireMadeOrRemovedRebuildsTheSubStrips()
        {
            using var rig = new SessionRig();
            var (multi, chain, _) = Song(rig);
            var view = rig.Show(1100, 760);
            int Count() => view.MixerStrips.Count(s => s.Spec.Kind == StripKind.Output);
            Assert.That(Count(), Is.EqualTo(2));

            Core.SongCore.DisconnectMachines(WireTo(multi, chain[0]));
            for (int i = 0; i < 25; i++) view.RefreshState();
            rig.Settle();
            Assert.That(Count(), Is.EqualTo(1), "it goes with its wire");

            Core.SongCore.ConnectMachines(multi, chain[0], new[] { 1 }, new[] { 0 }, 0x4000, 0x4000);
            for (int i = 0; i < 25; i++) view.RefreshState();
            rig.Settle();
            Assert.That(Count(), Is.EqualTo(2), "and comes back with it");
        }

        [AvaloniaTest]
        public void AMachineWithOneOutputLooksAsItDid()
        {
            using var rig = new SessionRig("Drums", "Bass");
            var view = rig.Show(1100, 760);
            Assert.That(view.MixerStrips.Count(s => s.Spec.Kind == StripKind.Output), Is.EqualTo(0));
            Assert.That(view.MixerStrips.Select(s => s.Spec.Kind), Is.EqualTo(new[] { StripKind.Track, StripKind.Track, StripKind.Master }));
            Assert.That(view.MixerStrips[0].VerticalAlignment, Is.EqualTo(Avalonia.Layout.VerticalAlignment.Stretch), "the strips fill the row, as before");
        }

        [AvaloniaTest, Category("Gallery")]
        public void TheGalleryShotOfTheSessionMixerWithSeveralOutputs()
        {
            // As GalleryTests: GALLERY_THEME=light draws the shot in the Light theme (the Mac job runs the gallery in both).
            var theme = ReBuzz.Studio.Shell.Design.StudioTheme.Kind;
            using var restore = Studio.AfterTest(() => ReBuzz.Studio.Shell.Design.StudioTheme.Kind = theme);
            if (Environment.GetEnvironmentVariable("GALLERY_THEME") is { } t && t.Equals("light", StringComparison.OrdinalIgnoreCase))
                ReBuzz.Studio.Shell.Design.StudioTheme.Kind = ReBuzz.Studio.Shell.Design.AppearanceTheme.Light;
            using var rig = new SessionRig();
            var (multi, _, _) = Song(rig);
            rig.Clip(multi, "Split", Bar, (0, 48));
            rig.Clip(rig.Machine("Plain"), "Line", Bar, (0, 60));
            rig.Layout.Ensure();
            var view = rig.Show(1100, 760);
            string path = rig.Screenshot("session-mixer-outputs");
            if (Environment.GetEnvironmentVariable("GALLERY_DIR") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                File.Copy(path, Path.Combine(dir, "session-mixer-outputs.png"), true);
            }
        }

        const int Bar = SessionRig.Bar;
    }
}
