// Fork (docs/specs/studio-mvp.md S7): Preferences ▸ MIDI, as ReBuzz.exe's MIDI Input and MIDI
// Output pages: the devices the platform has (CoreMIDI on macOS; none on Linux), checked to open
// them, and the ones the settings remember that aren't connected now. The settings keep them by
// name ("MIDI In List", "MIDI Out List"), so a remembered device opens again when it is plugged in
// (the engine's hot-plug watcher); the page follows plugging while it shows. Below them, the MIDI
// settings (BuzzGUI's MIDISettings) as ReBuzz.exe's Settings ▸ MIDI has them.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using BuzzGUI.Common;
using ReBuzz.Common;
using ReBuzz.Core;
using ReBuzz.Midi;

namespace ReBuzz.Studio.Shell.Preferences
{
    internal sealed class MidiPage : PrefsPage
    {
        /// <summary>A device row: its name, whether it is connected and open, and its box.</summary>
        internal sealed record DeviceRow(string Name, bool Connected, bool Open, CheckBox Box);

        readonly MidiEngine midi;
        readonly IRegistryEx registry;
        readonly StackPanel inputPanel = new StackPanel { Spacing = 2 };
        readonly StackPanel outputPanel = new StackPanel { Spacing = 2 };
        readonly List<DeviceRow> inputRows = new List<DeviceRow>(), outputRows = new List<DeviceRow>();
        string shown;

        public MidiPage(MidiEngine midi, IRegistryEx registry, PrefsModel model) : base(model)
        {
            this.midi = midi;
            this.registry = registry;

            Heading("Inputs");
            Note("Checked inputs play the MIDI target, the machine chosen in MIDI to (top bar), and any armed Session View tracks.");
            Body.Children.Add(inputPanel);
            Heading("Outputs");
            Note("Checked outputs are where MIDI Out machines and the MIDI clock (Preferences ▸ Sync) send MIDI.");
            Body.Children.Add(outputPanel);
            if (OperatingSystem.IsMacOS())
                Note($"Other apps also reach {Product.Name} through its virtual \"{CoreMidiBackend.VirtualName}\" ports while it runs.");
            else if (midi.Backend is NoMidiBackend)
                Note($"This computer has no MIDI devices that {Product.Name} can use.");

            // Fork (ux-overhaul.md P6c, §9 row 15): the WPF toolbar's "Windows MIDI Tools…" and MIDI Glass, Microsoft's own programs from the
            // Windows MIDI Services SDK, started when they are installed (Windows only).
            if (WindowsMidiTools.Available().Count > 0)
            {
                Heading("Windows MIDI Services");
                Note("Programs that come with Windows MIDI Services: one sets up the MIDI endpoints Windows offers, the other shows the MIDI passing through them.");
                var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (var (label, path) in WindowsMidiTools.Available())
                {
                    string exe = path;
                    var button = new Button { Content = label, Tag = exe };
                    button.Click += (_, _) => WindowsMidiTools.Start(exe);
                    tools.Children.Add(button);
                }
                Body.Children.Add(tools);
            }

            Heading("Options");
            AddSection("midi");

            PollWhileShown(TimeSpan.FromSeconds(1));
        }

        public override string Title => "MIDI";

        /// <summary>Restore Defaults: the options (the devices a person checked stay checked).</summary>
        public override void RestoreOwn() { }

        internal IReadOnlyList<DeviceRow> Inputs => inputRows;
        internal IReadOnlyList<DeviceRow> Outputs => outputRows;

        protected override void OnShown()
        {
            shown = null;
            Refresh();
        }

        /// <summary>Rebuilds the lists when devices came, went, opened or closed.</summary>
        public override void Refresh()
        {
            var backend = midi.Backend;
            var ins = Enumerable.Range(0, backend.InputCount).Select(backend.InputName).ToList();
            var outs = Enumerable.Range(0, backend.OutputCount).Select(backend.OutputName).ToList();
            var openIns = midi.GetMidiInputDevices().Where(i => i < ins.Count).Select(i => ins[i]).ToHashSet();
            var openOuts = midi.GetMidiOuts().Select(o => o.Item2).ToHashSet();
            var savedIns = registry.ReadDictionary("MIDI In List").KeyValuesToStringInt();
            var savedOuts = registry.ReadDictionary("MIDI Out List").KeyValuesToStringInt();
            string state = string.Join("|", ins) + "#" + string.Join("|", outs) + "#" + string.Join("|", openIns) + "#" + string.Join("|", openOuts) +
                           "#" + string.Join("|", savedIns.Select(kv => kv.Key + kv.Value)) + "#" + string.Join("|", savedOuts.Select(kv => kv.Key + kv.Value));
            if (state == shown) return;
            shown = state;
            Fill(inputPanel, inputRows, ins, openIns, savedIns, input: true);
            Fill(outputPanel, outputRows, outs, openOuts, savedOuts, input: false);
        }

        /// <summary>
        /// The devices as a table (ux-overhaul.md P3f): a column to use the device (its name, a check box), a column for its state, a header
        /// above, and a rule between the rows.
        /// </summary>
        void Fill(StackPanel panel, List<DeviceRow> rows, List<string> connected, HashSet<string> open, Dictionary<string, int> saved, bool input)
        {
            panel.Children.Clear();
            rows.Clear();
            // Connected devices first, then the remembered ones that aren't (as ReBuzz.exe lists them).
            var names = connected.Distinct().Concat(saved.Keys.Where(k => !connected.Contains(k))).ToList();
            if (names.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = input ? "No MIDI inputs." : "No MIDI outputs.", Foreground = Dim, Margin = new Thickness(4, 2) });
                return;
            }
            var table = new Grid { ColumnDefinitions = new ColumnDefinitions("*,140"), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            void Cell(Avalonia.Controls.Control c, int row, int column)
            {
                Grid.SetRow(c, row);
                Grid.SetColumn(c, column);
                table.Children.Add(c);
            }
            Cell(new TextBlock { Text = "Device", Foreground = Dim, FontSize = 12, Margin = new Thickness(4, 2) }, 0, 0);
            Cell(new TextBlock { Text = "State", Foreground = Dim, FontSize = 12, Margin = new Thickness(4, 2) }, 0, 1);
            int r = 1;
            foreach (var name in names)
            {
                bool isConnected = connected.Contains(name);
                bool on = saved.TryGetValue(name, out int flags) && (flags & 1) != 0;
                var box = new CheckBox { Content = name, IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
                string state = !isConnected ? "not connected" : open.Contains(name) ? "open" : on ? "didn't open" : "closed";
                var status = new TextBlock { Text = state, Foreground = state == "didn't open" ? Problem : Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
                string device = name;
                box.IsCheckedChanged += (s, e) => Toggle(device, input, box.IsChecked == true);
                table.RowDefinitions.Add(new RowDefinition(new GridLength(28)));
                var rule = new Border { BorderBrush = ReBuzz.Studio.Shell.Design.StudioTokens.SurfaceBorderBrush, BorderThickness = new Thickness(0, 1, 0, 0) };
                Grid.SetColumnSpan(rule, 2);
                Cell(rule, r, 0);
                Cell(box, r, 0);
                Cell(status, r, 1);
                rows.Add(new DeviceRow(name, isConnected, open.Contains(name), box));
                r++;
            }
            panel.Children.Add(table);
        }

        /// <summary>
        /// A device on or off, saved by name; then the inputs (or outputs) open again as the
        /// settings say, as ReBuzz.exe's Preferences OK does.
        /// </summary>
        void Toggle(string name, bool input, bool on)
        {
            var flags = new Dictionary<string, int> { [name] = on ? 1 : 0 };
            if (input)
            {
                midi.SetMidiInputDevices(flags);
                midi.DisposeMidiIn();
                midi.OpenMidiInDevices();
            }
            else
            {
                midi.SetMidiOutputDevices(flags);
                midi.DisposeMidiOuts();
                midi.OpenMidiOutDevices();
            }
            Dispatcher.UIThread.Post(Refresh);
        }
    }

    /// <summary>The Windows MIDI Services SDK's tools, as the WPF toolbar starts them (ToolBarVM: midisettings.exe, midiglass.exe).</summary>
    internal static class WindowsMidiTools
    {
        internal static readonly (string Label, string Path)[] Tools =
        {
            ("Windows MIDI Settings…", @"C:\Program Files\Windows MIDI Services\Tools\midisettings.exe"),
            ("MIDI Monitor…", @"C:\Program Files\Windows MIDI Services\Tools\midiglass.exe"),
        };

        /// <summary>For tests: whether a file is there.</summary>
        internal static Func<string, bool> Exists = System.IO.File.Exists;

        /// <summary>The tools that are installed (none off Windows).</summary>
        public static List<(string Label, string Path)> Available() =>
            OperatingSystem.IsWindows() ? Tools.Where(t => Exists(t.Path)).ToList() : new List<(string, string)>();

        public static void Start(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception) { }
        }
    }
}
