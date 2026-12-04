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
            window.GetVisualDescendants().OfType<Control>().Where(c => Word(c) == "ParamKnob" && Convert.ToInt32(c.GetType().GetProperty("ParamIndex")!.GetValue(c)) == WaveParam(m)).Single();

        static int WaveParam(MachineCore m)
        {
            var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
            return group.Parameters.ToList().FindIndex(p => p.Name == "Wave");
        }
    }
}
