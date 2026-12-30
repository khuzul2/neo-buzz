// The row under the editors of machines that can play a sample from the song's wavetable (Neo Space, Neo Amp, Neo Grain, Neo Groove). A plug-in has no
// wavetable window, so the row loads a WAV into the plug-in's own slots and points the machine at it. Neo Sampler has its own Load… button.
using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoExport
{
    /// <summary>Which parameters a machine names its samples with: the slot's index and what its value 0 means (1: slot 1, 0: none), the choice that makes it play a sample, a second slot.</summary>
    internal sealed class WaveUse
    {
        public int Slot, Source, SourceRaw, Second = -1;
        public string What = "Sample", SecondWhat = "";
    }

    internal sealed class WaveBar : StackPanel
    {
        readonly FakeWavetable table;
        readonly FakeMachine fake;
        readonly WaveUse use;
        readonly TextBlock name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12, FontFamily = NeoBuzz.Editor.Theme.FontFamily, Foreground = NeoBuzz.Editor.Theme.Text };

        public WaveBar(FakeWavetable table, FakeMachine fake, WaveUse use)
        {
            this.table = table; this.fake = fake; this.use = use;
            Orientation = Orientation.Horizontal;
            Margin = new Thickness(12, 6, 12, 10);
            Background = NeoBuzz.Editor.Theme.Panel;
            var accent = NeoColor.FromRgb(0x4C, 0x9A, 0xFF);
            var load = new ActionButton($"Load {use.What}…", accent, 120) { ToolTip = $"Load a WAV file as the {use.What.ToLowerInvariant()}; it is saved inside the set" };
            load.Click += () => Load(load, false);
            Children.Add(load);
            if (use.Second >= 0)
            {
                var second = new ActionButton($"Load {use.SecondWhat}…", accent, 120) { ToolTip = $"Load a WAV file as the {use.SecondWhat.ToLowerInvariant()}, blended with the first", Margin = new Thickness(6, 0, 0, 0) };
                second.Click += () => Load(second, true);
                Children.Add(second);
            }
            Children.Add(name);
            Refresh();
        }

        void Load(Control owner, bool second) => EditorFiles.Open(owner, "Load a Sample", "WAV files (*.wav)|*.wav|All files (*.*)|*.*", path =>
        {
            try { Put(FakeWavetable.Read(path), second); }
            catch (Exception e) { MessageBox.Show($"Couldn't load {Path.GetFileName(path)}: {e.Message}", "NeoBuzz Live"); }
        });

        /// <summary>The sample takes the slot the machine already names when nothing else is in use there, else the first empty one; the machine then plays it.</summary>
        internal void Put(PluginWave w, bool second)
        {
            int now = second ? fake.P(use.Second).Value : fake.P(use.Slot).Value + 1;
            int slot = now >= 1 && table[now] == null ? now : table.FirstEmpty();
            if (slot < 1) { MessageBox.Show("All 200 sample slots are full.", "NeoBuzz Live"); return; }
            table.Put(slot, w); table.Changed();
            fake.P(second ? use.Second : use.Slot).SetValue(0, second ? slot : slot - 1);
            fake.P(use.Source).SetValue(0, use.SourceRaw);
            Refresh();
        }

        public void Refresh()
        {
            string Of(int slot) => table[slot]?.Name;
            string a = Of(fake.P(use.Slot).Value + 1), b = use.Second >= 0 ? Of(fake.P(use.Second).Value) : null;
            string text = a == null && b == null ? "No sample loaded" : string.Join(" + ", new[] { a, b }.Where(x => x != null));
            if (name.Text != text) name.Text = text;
        }
    }
}
