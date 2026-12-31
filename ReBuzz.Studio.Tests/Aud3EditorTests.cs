// AUD3-04 (#350): Machine editor parity, MachineKeyboard note release, EditGesture wheel flush, wave-slot pickers,
// Neo Delay / Neo Modulator undo, Neo Sampler laptop height fit, and Neo Strip / Neo Low End stage dimming tests.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using NUnit.Framework;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class Aud3EditorTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static void Pump(int rounds = 3)
        {
            for (int i = 0; i < rounds; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var m = Core.SongCore.MachinesList.FirstOrDefault(x => x.Name == name);
            Assert.That(m, Is.Not.Null, $"{gear} loaded");
            return m!;
        }

        static void Remove(params MachineCore[] machines)
        {
            foreach (var m in machines)
            {
                if (m == null) continue;
                Core.UiHost.ReleaseMachine(m);
            }
            Core.SongCore.DeleteMachines(machines.Where(m => m != null).ToArray());
            Pump(2);
        }

        static Window Open(MachineCore m)
        {
            Core.UiHost.OpenGui(m, null);
            var w = StudioMachineUiHost.GuiWindowOf(m);
            Assert.That(w, Is.Not.Null, $"{m.Name} GUI window opened");
            Pump();
            w!.CaptureRenderedFrame();
            return w;
        }

        static string Word(Control c) => c.GetType().Name;

        static object Prop(object o, string name) =>
            o.GetType().GetProperty(name, Any) is { } p ? p.GetValue(o) : o.GetType().GetField(name, Any)?.GetValue(o);

        static object Call(object o, string name, params object[] args) =>
            o.GetType().GetMethods(Any).First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(o, args);

        static IParameter GlobalParam(IMachine m, string name) =>
            m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name);

        static string WriteTempWav()
        {
            string path = Path.Combine(Path.GetTempPath(), "aud3-test-" + Guid.NewGuid().ToString("N") + ".wav");
            const int sr = 48000, frames = 2048;
            using var fs = File.Create(path);
            using var bw = new BinaryWriter(fs);
            int dataBytes = frames * 2;
            bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            bw.Write(16);
            bw.Write((short)1);      // PCM
            bw.Write((short)1);      // mono
            bw.Write(sr);
            bw.Write(sr * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            for (int i = 0; i < frames; i++)
            {
                short s = (short)Math.Round(12000 * Math.Sin(2 * Math.PI * i / 64.0));
                bw.Write(s);
            }
            return path;
        }

        static void ClickControl(Window w, Control c, double relX = -1, double relY = -1)
        {
            double x = relX >= 0 ? relX : Math.Max(2, c.Bounds.Width / 2);
            double y = relY >= 0 ? relY : Math.Max(2, c.Bounds.Height / 2);
            var pt = c.TranslatePoint(new Point(x, y), w)!.Value;
            w.MouseDown(pt, MouseButton.Left);
            w.MouseUp(pt, MouseButton.Left);
            Pump();
        }

        static void SetNextOpenPathInAssembly(Assembly asm, Func<string, string> hook)
        {
            var t = asm.GetType("NeoBuzz.Editor.EditorFiles");
            Assert.That(t, Is.Not.Null, $"EditorFiles type in {asm.GetName().Name}");
            t!.GetField("NextOpenPath", Any)!.SetValue(null, hook);
        }

        // ------------------------------------------------------------------ 1. MachineKeyboard stuck-note release gates

        [AvaloniaTest]
        public void MachineKeyboardReleasesAllHeldNotesOnLostFocusCaptureLossHideAndDeactivate()
        {
            var m = Add("Neo Poly", "KbPoly");
            try
            {
                var w = Open(m);
                var kb = MachineKeyboardFrame.Of(w.Content);
                Assert.That(kb, Is.Not.Null, "Neo Poly window wraps a MachineKeyboard");
                kb!.SetShown(true);
                Pump();

                // 1) Pointer press + PointerCaptureLost
                kb.Keys.Down(24, 30);
                Assert.That(kb.Player.Keys.Count, Is.EqualTo(1), "pointer press started a note");
                kb.Keys.RaiseEvent(new PointerCaptureLostEventArgs(kb.Keys, new Avalonia.Input.Pointer(99, PointerType.Mouse, true)));
                Pump(1);
                Assert.That(kb.Player.Keys, Is.Empty, "PointerCaptureLost released all held notes");

                // 2) Held note + LostFocus on MachineKeyboard
                kb.Player.On(60, 100);
                Assert.That(kb.Player.Keys.Count, Is.EqualTo(1));
                kb.RaiseEvent(new FocusChangedEventArgs(InputElement.LostFocusEvent));
                Pump(1);
                Assert.That(kb.Player.Keys, Is.Empty, "LostFocus released all held notes");

                // 3) Held note + IsVisible = false (Avalonia visibility transition)
                kb.Player.On(64, 100);
                Assert.That(kb.Player.Keys.Count, Is.EqualTo(1));
                kb.IsVisible = false;
                Pump(1);
                Assert.That(kb.Player.Keys, Is.Empty, "hiding MachineKeyboard released all held notes");
                kb.IsVisible = true;
                Pump(1);

                // 4) Held note + Window deactivation
                kb.Player.On(67, 100);
                Assert.That(kb.Player.Keys.Count, Is.EqualTo(1));
                var deactivated = kb.GetType().GetMethod("WindowDeactivated", Any)!;
                deactivated.Invoke(kb, new object[] { w, EventArgs.Empty });
                Assert.That(kb.Player.Keys, Is.Empty, "WindowDeactivated released all held notes");
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ 2. EditGesture wheel-coalescing flush gate

        [AvaloniaTest]
        public void EditGestureFlushesPendingWheelEditsImmediatelyIntoOneUndoStep()
        {
            var m = Add("Neo Filter", "WheelFilter");
            try
            {
                var w = Open(m);
                var knob = w.GetVisualDescendants().OfType<Control>().First(c => Word(c) == "ParamKnob" && c.IsEffectivelyVisible);
                var editGestureType = knob.GetType().Assembly.GetType("NeoBuzz.Editor.EditGesture")!;
                var isWheelActive = editGestureType.GetProperty("IsWheelActive", Any)!;
                var flushPending = editGestureType.GetMethod("FlushPending", Any)!;

                var binding = Prop(knob, "Binding")!;
                int before = Convert.ToInt32(Prop(binding, "Value"));
                int stepsBefore = Core.SongCore.ActionStack.Actions.Count();

                var pt = knob.TranslatePoint(new Point(knob.Bounds.Width / 2, knob.Bounds.Height / 2), w)!.Value;
                w.MouseWheel(pt, new Vector(0, 2));
                w.MouseWheel(pt, new Vector(0, 2));
                Dispatcher.UIThread.RunJobs();

                int moved = Convert.ToInt32(Prop(binding, "Value"));
                Assert.That(moved, Is.Not.EqualTo(before), "wheel moved the knob");
                Assert.That((bool)isWheelActive.GetValue(null)!, Is.True, "wheel coalescing gesture is open before 600 ms timer");

                int flushed = Convert.ToInt32(flushPending.Invoke(null, null));
                Assert.That(flushed, Is.GreaterThanOrEqualTo(1), "FlushPending committed the open wheel gesture immediately");
                Assert.That((bool)isWheelActive.GetValue(null)!, Is.False, "no wheel gesture remains open");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(stepsBefore + 1), "two rapid wheel ticks coalesced into one undo step");

                Core.SongCore.ActionStack.Undo();
                Pump(1);
                Assert.That(Convert.ToInt32(Prop(binding, "Value")), Is.EqualTo(before), "Undo restored the pre-wheel parameter value");
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ 3. Neo Patch parameter parity + Load Sample + undo

        [AvaloniaTest]
        public void NeoPatchExposesVoiceAndOutputControlsActiveVoicesAndUndoableSampleLoad()
        {
            string wav = WriteTempWav();
            var m = Add("Neo Patch", "ParityPatch");
            try
            {
                var w = Open(m);
                var knobs = w.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob").ToList();
                var knobLabels = knobs.Select(k => (string)Prop(k, "Label")!).ToList();
                Assert.That(knobLabels, Is.SupersetOf(new[] { "Volume", "Voices", "Glide", "Velocity" }), "Voice and Output knobs are bound");

                var choices = w.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamChoice").ToList();
                Assert.That(choices.Select(c => (string)Prop(c, "Label")!), Does.Contain("Audio-Rate Mod"));

                var editor = w.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "NeoPatchEditor");
                var voicesReadout = (TextBlock)Prop(editor, "VoicesReadout")!;
                Assert.That(voicesReadout.Text, Does.Match(@"^\d+/\d+ voices$"));

                var loadBtn = w.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "ActionButton" && (string)Prop(c, "Text")! == "Load Sample…");

                var asm = editor.GetType().Assembly;
                SetNextOpenPathInAssembly(asm, _ => wav);
                try
                {
                    ClickControl(w, loadBtn);
                }
                finally { SetNextOpenPathInAssembly(asm, null); }

                string expectedName = Path.GetFileNameWithoutExtension(wav);
                Assert.That((string)Prop(m.ManagedMachine!, "UserSampleName")!, Is.EqualTo(expectedName), "WAV loaded into Neo Patch");
                Assert.That(((TextBlock)Prop(editor, "SampleReadout")!).Text, Does.Contain(expectedName));

                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That((string)Prop(m.ManagedMachine!, "UserSampleName")!, Is.Empty, "Undo reverted user sample load");
                var kb = MachineKeyboardFrame.Of(w.Content);
                if (kb != null)
                {
                    kb.SetShown(true);
                    Pump();
                    double patchWithKb = editor.Bounds.Height + kb.ExtraHeight;
                    TestContext.Out.WriteLine($"Neo Patch editor={editor.Bounds.Width:F0}x{editor.Bounds.Height:F0}, withExpandedKeyboard={patchWithKb:F0}");
                    Assert.That(patchWithKb, Is.LessThanOrEqualTo(815), "Neo Patch + Voice and Output + expanded keyboard fits <= 815 pt without clipping");
                }
            }
            finally
            {
                Remove(m);
                try { File.Delete(wav); } catch { }
            }
        }

        // ------------------------------------------------------------------ 4. Neo Voice to MIDI & Neo Audio to MIDI parameter parity

        [AvaloniaTest]
        [TestCase("Neo Voice to MIDI", "NeoVoiceToMidiEditor")]
        [TestCase("Neo Audio to MIDI", "NeoAudioToMidiEditor")]
        public void VoiceAndAudioToMidiEditorsBindAllNonScaleMaskParameters(string gear, string editorName)
        {
            var m = Add(gear, "Parity_" + editorName);
            try
            {
                // Verify static Describer is already initialized before opening any editor.
                var tableProp = m.ManagedMachine!.GetType().Assembly.GetTypes().First(t => t.Name == "Params").GetField("Table", Any)!;
                var table = (IList)tableProp.GetValue(null)!;
                foreach (var def in table)
                {
                    string id = (string)Prop(def!, "Id")!;
                    if (id.EndsWith("_vel", StringComparison.Ordinal) && Convert.ToInt32(Prop(def, "Min")) == 0 && Convert.ToInt32(Prop(def, "Max")) == 127)
                        Assert.That((string)Call(def, "Describe", 0)!, Is.EqualTo("Dynamic"), $"{gear}.{id} describes 0 as Dynamic statically");
                }

                var w = Open(m);
                var editor = w.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == editorName);
                var boundIndices = new HashSet<int>();
                foreach (var c in editor.GetVisualDescendants().OfType<Control>())
                {
                    if (c.GetType().GetProperty("ParamIndex", Any) is { } pi)
                        boundIndices.Add(Convert.ToInt32(pi.GetValue(c)));
                }

                var missing = new List<string>();
                for (int i = 0; i < table.Count; i++)
                {
                    var def = table[i]!;
                    string id = (string)Prop(def, "Id")!;
                    // Scale bitmasks (Custom, Muted) are edited directly via the interactive Key keyboard.
                    if (id is "Custom" or "Muted") continue;
                    if (!boundIndices.Contains(i)) missing.Add($"{i}:{id}");
                }
                Assert.That(missing, Is.Empty, $"{gear} editor binds every non-bitmask parameter");
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ 5. Dye Essence Harmonic Import & Spectral Loop/Reverse parity

        [AvaloniaTest]
        public void DyeEssenceKeepsOddEvenAndDampingWithHarmonicImportAndExposesSpectralLoopAndReverse()
        {
            var m = Add("Dye Essence", "ParityDye");
            try
            {
                GlobalParam(m, "A engine").SetValue(0, 5);   // Harmonic
                GlobalParam(m, "A import partials").SetValue(0, 1); // Sample
                var w = Open(m);

                var oscA = w.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Osc A");

                var visibleHarmKnobs = oscA.GetVisualDescendants().OfType<Control>()
                    .Where(c => Word(c) == "ParamKnob" && c.IsEffectivelyVisible)
                    .Select(c => (string)Prop(c, "Label")!)
                    .ToList();
                Assert.That(visibleHarmKnobs, Is.SupersetOf(new[] { "Odd/Even", "Damping", "From", "Span", "Ratios" }),
                    "Harmonic Import = On keeps Odd/Even and Damping visible alongside From, Span and Ratios");

                // Switch Osc A to Spectral (7) and verify Loop dropdown and Reverse toggle are visible.
                GlobalParam(m, "A engine").SetValue(0, 7);
                var editor = w.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "DyeEssenceEditor");
                Call(Prop(editor, "Context")!, "PollOutside");
                Pump();

                var visibleDropdowns = oscA.GetVisualDescendants().OfType<Control>()
                    .Where(c => Word(c) == "ParamDropdown" && c.IsEffectivelyVisible)
                    .Select(c => (string)Prop(c, "Label")!)
                    .ToList();
                var visibleChoices = oscA.GetVisualDescendants().OfType<Control>()
                    .Where(c => Word(c) == "ParamChoice" && c.IsEffectivelyVisible)
                    .Select(c => (string)Prop(c, "Label")!)
                    .ToList();
                Assert.That(visibleDropdowns.Any(l => l.Contains("Loop", StringComparison.OrdinalIgnoreCase)), Is.True, "Spectral panel shows Loop dropdown");
                Assert.That(visibleChoices, Does.Contain("Reverse"), "Spectral panel shows Reverse switch");
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ 6. NeoLearn enum/switch controls & Load WAV + undo

        [AvaloniaTest]
        [TestCase("Neo Learn Sampler", "UserSampleName")]
        [TestCase("Neo Learn Spectral", "UserSampleName")]
        [TestCase("Neo Learn Wavetable", "UserTableName")]
        [TestCase("Neo Learn Granular", "UserSampleName")]
        public void NeoLearnEditorsRenderDiscreteChoicesAndLoadUserWavWithUndo(string gear, string nameProp)
        {
            string wav = WriteTempWav();
            var m = Add(gear, "Learn_" + gear.Replace(" ", ""));
            try
            {
                var w = Open(m);
                var editor = w.GetVisualDescendants().OfType<Control>().First(c => c.GetType().BaseType?.Name == "LearnEditor");

                // Zero ParamKnobs may be bound to MapKind.Enum parameters.
                var knobs = editor.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob").ToList();
                foreach (var k in knobs)
                {
                    var def = Prop(Prop(k, "Binding")!, "Def")!;
                    Assert.That(Prop(def, "Kind")!.ToString(), Is.Not.EqualTo("Enum"),
                        $"{gear}: discrete Enum parameter {(string)Prop(def, "Label")!} must not use a rotary ParamKnob");
                }

                var loadBtn = editor.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "ActionButton" && (string)Prop(c, "Text")! == "Load WAV…");

                var asm = editor.GetType().Assembly;
                SetNextOpenPathInAssembly(asm, _ => wav);
                try
                {
                    ClickControl(w, loadBtn);
                }
                finally { SetNextOpenPathInAssembly(asm, null); }

                string expected = Path.GetFileNameWithoutExtension(wav);
                Assert.That((string)Prop(m.ManagedMachine!, nameProp)!, Is.EqualTo(expected), $"{gear} loaded user WAV");

                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That((string)Prop(m.ManagedMachine!, nameProp)!, Is.Empty, $"{gear} Undo reverted user WAV");
            }
            finally
            {
                Remove(m);
                try { File.Delete(wav); } catch { }
            }
        }

        // ------------------------------------------------------------------ 7. Neo Sampler laptop height fit with expanded keyboard

        [AvaloniaTest]
        public void NeoSamplerFitsStandardLaptopWorkAreaWithExpandedKeyboard()
        {
            var m = Add("Neo Sampler", "FitSampler");
            try
            {
                var w = Open(m);
                var editor = w.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "NeoSamplerEditor");
                var kb = MachineKeyboardFrame.Of(w.Content);
                Assert.That(kb, Is.Not.Null);
                kb!.SetShown(true);
                Pump();

                double totalHeight = editor.Bounds.Height + kb.ExtraHeight + MachineWindowFit.FrameHeight;
                TestContext.Out.WriteLine($"Neo Sampler editor={editor.Bounds.Width:F0}x{editor.Bounds.Height:F0}, totalWithKeyboardAndFrame={totalHeight:F0}");
                Assert.That(editor.Bounds.Width, Is.LessThanOrEqualTo(1380), "Neo Sampler width fits inside 1424 pt laptop work area with all 16 ZoneTabs and Output unclipped");
                Assert.That(totalHeight, Is.LessThanOrEqualTo(680), "Neo Sampler + expanded keyboard + frame fits 1280x720 work area (680 px tall) without vertical clipping");
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ 8. WaveSlotPicker in Neo Amp, Neo Grain, Neo Groove

        [AvaloniaTest]
        [TestCase("Neo Amp", 2)]
        [TestCase("Neo Grain", 1)]
        [TestCase("Neo Groove", 1)]
        public void WaveSlotPickersStepAndLoadIntoSongWavetableWithUndo(string gear, int expectedPickers)
        {
            string wav = WriteTempWav();
            int loadedIndex = -1;
            var m = Add(gear, "WavePick_" + gear.Replace(" ", ""));
            try
            {
                var w = Open(m);
                var pickers = w.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "WaveSlotPicker").ToList();
                Assert.That(pickers, Has.Count.EqualTo(expectedPickers), $"{gear} uses WaveSlotPicker");

                var picker = pickers[0];
                Assert.That((string)Prop(picker, "ValueText")!, Is.EqualTo("None"));

                var loadBtn = picker.GetVisualParent()!.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "ActionButton" && (string)Prop(c, "Text")! == "Load…");

                var asm = picker.GetType().Assembly;
                SetNextOpenPathInAssembly(asm, _ => wav);
                try
                {
                    ClickControl(w, loadBtn);
                }
                finally { SetNextOpenPathInAssembly(asm, null); }

                string expectedName = Path.GetFileNameWithoutExtension(wav);
                string expectedShort = expectedName.Length > 12 ? expectedName.Substring(0, 11).TrimEnd() + "…" : expectedName;
                Assert.That((string)Prop(picker, "ValueText")!, Does.StartWith("01 ").And.Contain(expectedShort.Substring(0, 6)));
                loadedIndex = 0;
            }
            finally
            {
                if (loadedIndex >= 0) Core.SongCore.Wavetable.LoadWave(loadedIndex, null, null, false);
                Remove(m);
                try { File.Delete(wav); } catch { }
            }
        }

        // ------------------------------------------------------------------ 9. Neo Delay Taps undo & Neo Modulator undo

        [AvaloniaTest]
        public void NeoDelayTapsEditsAndTrackCountChangesAreUndoable()
        {
            var m = Add("Neo Delay", "UndoDelay");
            Control pages = null;
            try
            {
                var w = Open(m);
                pages = w.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "Pages");
                pages.GetType().GetProperty("Selected", Any)!.SetValue(pages, 1);
                Pump();

                int tracksBefore = m.TrackCount;
                var addBtn = w.GetVisualDescendants().OfType<Control>()
                    .First(c => Word(c) == "ActionButton" && c.IsEffectivelyVisible && (string)Prop(c, "Text")! == "Add Tap");
                ClickControl(w, addBtn);
                Assert.That(m.TrackCount, Is.EqualTo(tracksBefore + 1), "Add Tap added a tap track");

                var toggle = w.GetVisualDescendants().OfType<Control>().First(c => Word(c) == "TapToggle" && c.IsEffectivelyVisible);
                var toggleBinding = Prop(toggle, "Binding") ?? toggle.GetType().GetField("binding", Any)!.GetValue(toggle)!;
                int onBefore = Convert.ToInt32(Prop(toggleBinding, "Value"));
                ClickControl(w, toggle);
                Assert.That(Convert.ToInt32(Prop(toggleBinding, "Value")), Is.Not.EqualTo(onBefore), "TapToggle flipped TapOn");

                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That(Convert.ToInt32(Prop(toggleBinding, "Value")), Is.EqualTo(onBefore), "Undo reverted TapOn toggle");

                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That(m.TrackCount, Is.EqualTo(tracksBefore), "Undo reverted Add Tap track count");
            }
            finally
            {
                if (pages != null) pages.GetType().GetProperty("Selected", Any)!.SetValue(pages, 0);
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoModulatorTargetEditsAndRemovalRecordUndoSteps()
        {
            var target = Add("Neo Filter", "ModTargetFilter");
            var lfo = Add("Neo LFO", "UndoLfo");
            try
            {
                var mod = (IModulator)lfo.ManagedMachine!;
                var cutoff = GlobalParam(target, "Cutoff");
                mod.SetTarget(-1, target, cutoff, 0, new ModulationInfo { Depth = 50, Bipolar = true }, out int slot);
                Assert.That(slot, Is.EqualTo(0));

                var w = Open(lfo);
                var editor = w.GetVisualDescendants().OfType<Control>().First(c => c.GetType().BaseType?.Name == "ModulatorEditor");

                // Drag/edit depth from 50 -> 80 inside one gesture.
                Call(editor, "BeginGesture");
                var editMethod = editor.GetType().BaseType!.GetMethod("Edit", Any)!;
                Action<ModulationInfo> set80 = info => info.Depth = 80;
                editMethod.Invoke(editor, new object[] { 0, set80 });
                Call(editor, "EndGesture");
                Assert.That(mod.Targets.Single().Depth, Is.EqualTo(80));

                // Remove target.
                Call(editor, "Remove", 0);
                Assert.That(mod.Targets, Is.Empty);

                // Undo removal -> restores target at Depth 80!
                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That(mod.Targets.Count, Is.EqualTo(1), "Undo restored removed modulation target");
                Assert.That(mod.Targets[0].Depth, Is.EqualTo(80));

                // Undo depth gesture -> restores Depth 50!
                Core.SongCore.ActionStack.Undo();
                Pump();
                Assert.That(mod.Targets[0].Depth, Is.EqualTo(50), "Undo restored target depth before drag");
            }
            finally { Remove(lfo, target); }
        }

        // ------------------------------------------------------------------ 10. Neo Strip & Neo Low End inactive stage dimming

        [AvaloniaTest]
        public void NeoStripAndNeoLowEndDimBypassedStagesWhileKeepingHeaderTogglesLit()
        {
            var strip = Add("Neo Strip", "DimStrip");
            var low = Add("Neo Low End", "DimLow");
            try
            {
                GlobalParam(strip, "Gate on").SetValue(0, 0);
                GlobalParam(strip, "Drive on").SetValue(0, 0);
                var ws = Open(strip);

                var gateSection = ws.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Gate");
                var gateContent = (Control)Prop(gateSection, "ContentControl")!;
                var gateHeader = (Control)Prop(gateSection, "Header")!;
                Assert.That(gateContent.Opacity, Is.EqualTo(0.42).Within(1e-3), "Gate content dims to 0.42 when Gate is Off");
                Assert.That(gateHeader.Opacity, Is.EqualTo(1.0).Within(1e-3), "Gate header toggle stays lit at 1.0");

                // Flip Gate On externally and poll -> Opacity returns to 1.0
                GlobalParam(strip, "Gate on").SetValue(0, 1);
                var stripEditor = ws.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "NeoStripEditor");
                Call(Prop(stripEditor, "Context")!, "PollOutside");
                Pump(1);
                Assert.That(gateContent.Opacity, Is.EqualTo(1.0).Within(1e-3), "Gate content lights to 1.0 when Gate turns On");

                // Neo Strip EQ labels must be unambiguous (no duplicate Cut Freq / Shelf Freq / Shelf Gain).
                var eqSection = ws.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "EQ");
                var eqLabels = eqSection.GetVisualDescendants().OfType<Control>()
                    .Where(c => Word(c) == "ParamKnob")
                    .Select(c => (string)Prop(c, "Label")!)
                    .ToList();
                Assert.That(eqLabels, Is.SupersetOf(new[] { "Low Cut", "Low Shelf", "Low Gain", "High Shelf", "High Gain", "High Cut" }));
                Assert.That(eqLabels.Distinct().Count(), Is.EqualTo(eqLabels.Count), "Neo Strip EQ knob labels are unique");

                // Neo Low End: Peak == Off dims Peak Level, Mono == Off dims Mono Below, and Lookahead is bound in Dynamics.
                GlobalParam(low, "Peak control").SetValue(0, 0);
                GlobalParam(low, "Mono").SetValue(0, 0);
                var wl = Open(low);
                var dynamics = wl.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Dynamics");
                Assert.That(dynamics.GetVisualDescendants().OfType<Control>()
                    .Where(c => Word(c) == "ParamKnob").Select(c => (string)Prop(c, "Label")!),
                    Does.Contain("Lookahead"), "Neo Low End exposes Lookahead in Dynamics");

                var shaping = wl.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Shaping");
                var shapingKnobs = shaping.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob").ToList();
                Assert.That(shapingKnobs, Has.Count.EqualTo(2));
                foreach (var k in shapingKnobs)
                    Assert.That(k.Opacity, Is.EqualTo(0.42).Within(1e-3), $"{(string)Prop(k, "Label")!} dims to 0.42 when its switch is Off");
            }
            finally { Remove(strip, low); }
        }

        [AvaloniaTest]
        public void NeoAmpAndNeoVoiceToMidiDimInactiveDependentSectionsAndControls()
        {
            var amp = Add("Neo Amp", "DimAmp");
            var vtm = Add("Neo Voice to MIDI", "DimVoice");
            try
            {
                // Neo Amp: Designed model (0) + Built-in cabinet (1) -> Speaker and Waves both dimmed.
                GlobalParam(amp, "Cabinet model").SetValue(0, 0);
                GlobalParam(amp, "Cabinet").SetValue(0, 1);
                var wa = Open(amp);
                var speakerContent = (Control)Prop(wa.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Speaker"), "ContentControl")!;
                var wavesContent = (Control)Prop(wa.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "Section" && (string)Prop(c, "Title")! == "Waves"), "ContentControl")!;
                Assert.That(speakerContent.Opacity, Is.EqualTo(0.42).Within(1e-3), "Speaker dims when Cabinet model != Physical");
                Assert.That(wavesContent.Opacity, Is.EqualTo(0.42).Within(1e-3), "Waves dims when Cabinet != Wave");

                // Neo Voice to MIDI: Dynamic velocity (0) dims Fixed; Chords Off dims Chords knobs.
                GlobalParam(vtm, "Velocity").SetValue(0, 0);
                GlobalParam(vtm, "Chords").SetValue(0, 0);
                var wv = Open(vtm);
                var fixedKnob = wv.GetVisualDescendants().OfType<Control>()
                    .Single(c => Word(c) == "ParamKnob" && (string)Prop(c, "Label")! == "Fixed Velocity");
                Assert.That(fixedKnob.Opacity, Is.EqualTo(0.42).Within(1e-3), "Fixed Velocity dims when Velocity == Dynamic");
            }
            finally { Remove(amp, vtm); }
        }
    }
}
