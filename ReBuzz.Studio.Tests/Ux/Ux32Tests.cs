// UX32 (issue #280, AUD1 B-038, B-039, B-040, B-067): the Space, Groove, Vocoder and Split editors, headless. The Wave knob of Neo Space and
// Neo Groove reads the slot and the wave's name; Neo Split names its bands in a strip under the plot, has an accent of its own and a Mid / Side
// panel as tall as the window, its meters write the true minus; Neo Vocoder has a Synth envelope section whose controls dim under another carrier.

using System;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    public class Ux32Tests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static MachineCore Add(string type, string name)
        {
            Core.SongCore.CreateMachine(type, null, name, null, null, null, -1, 0.2f, 0.4f);
            return Core.SongCore.MachinesList.First(m => m.Name == name);
        }

        static void Remove(MachineCore m)
        {
            Core.UiHost.CloseWindows(m);
            Core.UiHost.ReleaseMachine(m);
            Core.SongCore.DeleteMachines(new[] { m });
        }

        /// <summary>Sets a global parameter by name, for the engine and for the editor.</summary>
        static void Set(MachineCore m, string name, int raw)
        {
            var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
            group.Parameters.First(p => p.Name == name).SetValue(0, raw);
        }

        static Window Open(MachineCore m)
        {
            Core.UiHost.OpenGui(m, null);
            var window = StudioMachineUiHost.GuiWindowOf(m)!;
            Pump();
            window.UpdateLayout();
            Pump();
            return window;
        }

        static string Word(Control c) => c.GetType().Name;

        // ------------------------------------------------------------------ B-038: the Wave knob

        /// <summary>The slot the knob names: it is wave slot 1 to 200 (the parameter is 0 to 199).</summary>
        static int PutWave(string name)
        {
            var wavetable = Core.SongCore.Wavetable;
            int index = Enumerable.Range(0, wavetable.Waves.Count).First(i => wavetable.Waves[i] == null);
            var audio = Enumerable.Range(0, 4800).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * 300 * i / 48000.0))).ToArray();
            wavetable.AllocateWave(index, "", name, audio.Length, WaveFormat.Float32, false, 65, false, true);
            var layer = wavetable.Waves[index].Layers[0];
            layer.SampleRate = 48000;
            layer.SetDataAsFloat(audio, 0, 1, 0, 0, audio.Length);
            return index;
        }

        static void ClearWave(int index)
        {
            try { Core.SongCore.Wavetable.AllocateWave(index, "", "", 0, WaveFormat.Float32, false, 65, false, true); } catch (Exception) { }
        }

        static string ReadoutOf(MachineCore m, string editorType, int slot) =>
            (string)m.ManagedMachine.GetType().Assembly.GetTypes().First(t => t.Name == editorType)
                .GetMethod("WaveReadout", Any)!.Invoke(null, new object[] { m.ManagedMachine, slot })!;

        [AvaloniaTest]
        [TestCase("Neo Space", "NeoSpaceEditor", "Room", 9, 5)]
        [TestCase("Neo Groove", "NeoGrooveEditor", "Source", 1, 0)]
        public void TheWaveKnobReadsTheSlotAndTheWavesNameOrNone(string machine, string editor, string selector, int waveValue, int otherValue)
        {
            var m = Add(machine, "Fit " + machine);
            int index = -1;
            try
            {
                Set(m, selector, waveValue);
                index = PutWave("Bells");
                Assert.That(ReadoutOf(m, editor, index + 1), Is.EqualTo($"{index + 1:00} Bells"), "the slot and the name");
                Assert.That(ReadoutOf(m, editor, 200), Is.EqualTo("None"), "an empty slot");
                Assert.That(ReadoutOf(m, editor, 0), Is.EqualTo("None"), "a slot the song has no wave for");

                int longIndex = PutWave("A very long wave name");
                try { Assert.That(ReadoutOf(m, editor, longIndex + 1), Does.StartWith($"{longIndex + 1:00} A very").And.EndWith("…").And.Length.LessThanOrEqualTo(12), "cut to fit the knob"); }
                finally { ClearWave(longIndex); }

                var window = Open(m);
                var knob = WaveKnobOf(window, m);
                string text = (string)knob.GetType().GetProperty("ValueText")!.GetValue(knob)!;
                Assert.That(text, Does.Not.Contain("wave"), "no more \"1 wave\"");
                Assert.That(text, Is.EqualTo("None").Or.Match(@"^\d\d( .*)?$"), "the slot and the name, or None");
                Assert.That(knob.Opacity, Is.EqualTo(1), $"{selector} on its wave value: the knob applies");
                // (the knob follows the machine's values as the editor opens, as Neo Filter's controls do)
                var other = Add(machine, "Fit other " + machine);
                try
                {
                    Set(other, selector, otherValue);
                    var dimmed = WaveKnobOf(Open(other), other);
                    Assert.That(dimmed.Opacity, Is.EqualTo(Tokens.DimmedOpacity).Within(1e-6), $"{selector} on another value: the Wave knob is dimmed");
                    Assert.That(dimmed.IsHitTestVisible, Is.True, "and keeps its pointer");
                }
                finally { Remove(other); }
            }
            finally
            {
                if (index >= 0) ClearWave(index);
                Remove(m);
            }
        }

        static Control WaveKnobOf(Window window, MachineCore m) =>
            window.GetVisualDescendants().OfType<Control>().Where(c => Word(c) is "ParamKnob" or "WaveSlotPicker" && Convert.ToInt32(c.GetType().GetProperty("ParamIndex")!.GetValue(c)) == WaveParam(m)).Single();

        static int WaveParam(MachineCore m)
        {
            var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
            return group.Parameters.ToList().FindIndex(p => p.Name == "Wave");
        }

        // ------------------------------------------------------------------ B-039, B-067: Neo Split

        static (uint[] Pixels, int Width, int Height) Frame(Window window)
        {
            foreach (var v in window.GetVisualDescendants()) v.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
            var bitmap = window.CaptureRenderedFrame();
            Assert.That(bitmap, Is.Not.Null);
            using var fb = bitmap!.Lock();
            int w = fb.Size.Width, h = fb.Size.Height;
            bool rgba = fb.Format == Avalonia.Platform.PixelFormat.Rgba8888;
            var pixels = new uint[w * h];
            var row = new int[w];
            for (int y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, w);
                for (int x = 0; x < w; x++)
                {
                    uint p = (uint)row[x];
                    pixels[y * w + x] = rgba ? ((p & 0xFF) << 16) | (p & 0xFF00) | ((p >> 16) & 0xFF) : p & 0xFFFFFF;
                }
            }
            return (pixels, w, h);
        }

        static Control Strip(Window window) => window.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "InteractiveGraph");

        [AvaloniaTest]
        public void NeoSplitsMetersWriteTheTrueMinusAndTheUnitRules()
        {
            var m = Add("Neo Split", "Fit Split");
            try
            {
                var text = m.ManagedMachine.GetType().Assembly.GetTypes().First(t => t.Name == "NeoSplitEditor").GetMethod("LevelText", Any)!;
                string At(double db) => (string)text.Invoke(null, new object[] { db })!;
                Assert.That(At(-20.8), Is.EqualTo("\u221220.8\u00a0dB"), "the true minus, a no-break space before the unit");
                Assert.That(At(-120), Is.EqualTo("\u2212\u221e\u00a0dB"), "silence is minus infinity, not \"-inf\"");
                Assert.That(At(0), Is.EqualTo("0.0\u00a0dB"));
                var window = Open(m);
                var strip = Strip(window);
                Assert.That(strip.Bounds.Height, Is.GreaterThan(176), "the strip has room for the names under the plot");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NeoSplitsAccentIsNotTheUtilityGrey()
        {
            var m = Add("Neo Split", "Fit Split accent");
            try
            {
                var field = m.ManagedMachine.GetType().Assembly.GetTypes().First(t => t.Name == "NeoSplitEditor").GetField("AccentColor", Any)!.GetValue(null)!;
                uint Rgb(object c) => (Convert.ToUInt32(c.GetType().GetField("R")?.GetValue(c) ?? c.GetType().GetProperty("R")!.GetValue(c)) << 16)
                    | (Convert.ToUInt32(c.GetType().GetField("G")?.GetValue(c) ?? c.GetType().GetProperty("G")!.GetValue(c)) << 8)
                    | Convert.ToUInt32(c.GetType().GetField("B")?.GetValue(c) ?? c.GetType().GetProperty("B")!.GetValue(c));
                var utility = NeoBuzz.Editor.Tokens.Dark.Identity[(int)NeoBuzz.Editor.MachineCategory.Utility];
                var identity = NeoBuzz.Editor.Tokens.Dark.Identity[(int)NeoBuzz.Editor.MachineCategory.Control];
                uint accent = Rgb(field);
                Assert.That(accent, Is.Not.EqualTo(((uint)utility.R << 16) | ((uint)utility.G << 8) | utility.B), "not the Utility grey, which reads as disabled");
                Assert.That(accent, Is.EqualTo(((uint)identity.R << 16) | ((uint)identity.G << 8) | identity.B), "an identity colour");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NeoSplitNamesItsBandsInAStripUnderThePlotInTheirColours()
        {
            var m = Add("Neo Split", "Fit Split names");
            try
            {
                Set(m, "Mode", 0);
                Set(m, "Bands", 2);
                var window = Open(m);
                var strip = Strip(window);
                var at = strip.TranslatePoint(new Point(0, 0), window)!.Value;
                var f = Frame(window);
                int top = (int)at.Y, bottom = (int)(at.Y + strip.Bounds.Height), left = (int)at.X, right = (int)(at.X + strip.Bounds.Width);
                int NamesTop = bottom - 22;
                for (int b = 0; b < 4; b++)
                {
                    var c = NeoBuzz.Editor.Tokens.Series[b];
                    uint rgb = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                    int inStrip = 0, onPlot = 0;
                    for (int y = top; y < bottom; y++)
                        for (int x = left; x < right; x++)
                        {
                            uint p = f.Pixels[y * f.Width + x];
                            if (p != rgb) continue;
                            if (y >= NamesTop) inStrip++; else onPlot++;
                        }
                    Assert.That(inStrip, Is.GreaterThan(30), $"band {b + 1}: its swatch and name in the strip under the plot");
                }
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NeoSplitsMidSidePanelIsAsTallAsTheBandsPage()
        {
            var m = Add("Neo Split", "Fit Split page");
            try
            {
                Set(m, "Mode", 0);
                var strip = Strip(Open(m));
                double bandsPage = strip.GetVisualParent()!.Bounds.Height;
                Core.UiHost.CloseWindows(m);
                var side = Add("Neo Split", "Fit Split side");
                try
                {
                    Set(side, "Mode", 2);
                    var window = Open(side);
                    var notes = window.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "GraphView" && c.IsEffectivelyVisible && c.Bounds.Width > 400).ToList();
                    Assert.That(notes, Has.Count.EqualTo(1), "the one note of the Mid / Side page");
                    Assert.That(notes[0].Bounds.Height, Is.EqualTo(bandsPage).Within(2), "as tall as the Bands page, not a half-height box over a blank area");
                }
                finally { Remove(side); }
            }
            finally { Remove(m); }
        }

        // ------------------------------------------------------------------ B-040: Neo Vocoder

        static Control SectionNamed(Window window, string title) =>
            window.GetVisualDescendants().OfType<Control>().Single(c => Word(c) == "Section" && Avalonia.Automation.AutomationProperties.GetName(c) == title);

        static string[] KnobLabels(Control parent) =>
            parent.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob").Select(c => (string)c.GetType().GetProperty("Label")!.GetValue(c)!).ToArray();

        [AvaloniaTest]
        public void NeoVocodersSynthEnvelopeIsASectionOfFourShortLabels()
        {
            var m = Add("Neo Vocoder", "Fit Vocoder envelope");
            try
            {
                var window = Open(m);
                Assert.That(KnobLabels(SectionNamed(window, "Synth Envelope")), Is.EqualTo(new[] { "Attack", "Decay", "Sustain", "Release" }), "no \"Synth attack|Synth decay\" labels touching");
                Assert.That(KnobLabels(SectionNamed(window, "Carrier")), Is.EqualTo(new[] { "Wave", "Noise Blend", "Detune", "Glide" }), "the carrier keeps the tone");
                Assert.That(KnobLabels(SectionNamed(window, "Followers")), Is.EqualTo(new[] { "Attack", "Release" }));
                Assert.That(window.GetVisualDescendants().OfType<Control>().Count(c => Word(c) == "Meter"), Is.EqualTo(2), "the two meters (captioned In and Out by the kit)");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        [TestCase(0, true)]    // Synth
        [TestCase(1, false)]   // Sidechain
        [TestCase(2, false)]   // Noise
        public void NeoVocodersSynthControlsDimUnlessTheCarrierIsTheSynth(int carrier, bool lit)
        {
            var m = Add("Neo Vocoder", "Fit Vocoder dim " + carrier);
            try
            {
                Set(m, "Carrier", carrier);
                var window = Open(m);
                var all = window.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob").ToList();
                foreach (var label in new[] { "Wave", "Noise Blend", "Detune", "Glide" })
                    AssertLit(all.Single(k => (string)k.GetType().GetProperty("Label")!.GetValue(k)! == label && SectionNamed(window, "Carrier").IsVisualAncestorOf(k)), lit, label);
                foreach (var k in KnobsIn(SectionNamed(window, "Synth Envelope"))) AssertLit(k, lit, "Synth envelope");
                foreach (var k in KnobsIn(SectionNamed(window, "Voice"))) AssertLit(k, true, "Voice");
                foreach (var k in KnobsIn(SectionNamed(window, "Followers"))) AssertLit(k, true, "Followers");
            }
            finally { Remove(m); }
        }

        static System.Collections.Generic.IEnumerable<Control> KnobsIn(Control parent) => parent.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob");

        static void AssertLit(Control knob, bool lit, string what)
        {
            Assert.That(knob.Opacity, Is.EqualTo(lit ? 1.0 : Tokens.DimmedOpacity).Within(1e-6), what + (lit ? " is lit" : " is dimmed"));
            Assert.That(knob.IsHitTestVisible, Is.True, what + " keeps its pointer, lit or dimmed");
        }
    }
}
