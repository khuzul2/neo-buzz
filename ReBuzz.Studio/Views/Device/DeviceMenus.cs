// Fork (docs/specs/ux-overhaul.md, the parameter panel; AUD3-05): the menus of the Device panel. A control's right-click menu
// (reset, type a value, Pin/Unpin, Automate, Modulate, Lock, Hide, MIDI binding, undoable Attributes with Other…), the Commands
// menu (machine.Commands), Tracks menu, and the page's Presets menu (race-free Paste Preset).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using BuzzGUI.Common.Actions.MachineActions;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Parameters;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal static class DeviceMenus
    {
        public const string DefaultPreset = "<default>";

        static MenuItem Item(string header, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (s, e) => run();
            return item;
        }

        static MenuItem Check(string header, bool on, Action run, bool enabled = true, string tip = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on, StaysOpenOnClick = false };
            item.Click += (s, e) => run();
            if (tip != null) ToolTip.SetTip(item, tip);
            return item;
        }

        /// <summary>Opens the arrangement's view; the studio sets it.</summary>
        public static Action ShowArrangement { get; set; }

        static ColumnKey? LaneKey(IMachine machine, DeviceParam p)
        {
            var groups = machine.ParameterGroups;
            for (int g = 0; g < groups.Count; g++)
                if (ReferenceEquals(groups[g], p.Parameter.Group))
                    return new ColumnKey(g, p.Parameter.IndexInGroup, p.Track);
            return null;
        }

        /// <summary>This parameter has an automation lane in the arrangement.</summary>
        public static bool HasLane(IMachine machine, DeviceParam p) =>
            DeviceEdits.CoreOf(machine)?.Arrangement is { } a && LaneKey(machine, p) is { } key && a.HasParameterLane(machine.Name, key);

        /// <summary>Adds this parameter's lane to the arrangement (when it has none yet) and shows the arrangement. False when it can't be automated.</summary>
        public static bool Automate(IMachine machine, DeviceParam p)
        {
            var arrangement = DeviceEdits.CoreOf(machine)?.Arrangement;
            if (arrangement == null || p.IsInput || LaneKey(machine, p) is not { } key || AutomationParams.Find(machine, key) == null) return false;
            arrangement.AddParameterLane(machine.Name, key);
            ShowArrangement?.Invoke();
            return true;
        }

        /// <summary>Modulate: one of the canvas modulators drives this parameter (the drag's drop, from a menu), or the matrix.</summary>
        static MenuItem ModulateMenu(IMachine machine, DeviceParam p)
        {
            var items = new List<Control>();
            foreach (var source in ModulationBoard.All().Where(m => m.Machine != null && !ReferenceEquals(m.Machine, machine)))
            {
                var modulator = source;
                items.Add(Item(modulator.Machine.Name, () => Modulation.ModulationDrop.Drop(modulator, machine, p.Parameter, p.Track)));
            }
            if (items.Count == 0) items.Add(Item("(no modulators in the song)", () => { }, enabled: false));
            items.Add(new Separator());
            items.Add(Item("Modulation _Matrix…", () => ModulationBoard.MatrixHook?.Invoke(null)));
            return new MenuItem { Header = "_Modulate", IsEnabled = !p.IsInput && p.Parameter.Type != ParameterType.Note, ItemsSource = items };
        }

        /// <summary>Locks or unlocks a parameter (a track parameter on all its tracks): one undo step.</summary>
        public static bool SetLocked(IMachine machine, DeviceParam p, bool locked) =>
            p.CanLock && DeviceEdits.CoreOf(machine)?.PinStore is { } store && store.SetLocked(machine.Name, p.LockKey, locked);

        /// <summary>The key a pin names in MachinePinStore: global name, "T:..." for track parameters, or "I:..." for input parameters.</summary>
        public static string PinKey(DeviceParam p) => p.PinKey;

        public static bool IsPinned(MachinePinStore pins, string machineName, DeviceParam p)
        {
            if (pins == null || string.IsNullOrEmpty(machineName) || p == null) return false;
            foreach (var k in pins.Get(machineName))
                if (p.MatchesPinKey(k)) return true;
            return false;
        }

        public static bool SetPinned(MachinePinStore pins, string machineName, DeviceParam p, bool pinned)
        {
            if (pins == null || string.IsNullOrEmpty(machineName) || p == null || !p.CanPin) return false;
            if (pinned) return pins.Set(machineName, PinKey(p), true);
            foreach (var k in pins.Get(machineName))
                if (p.MatchesPinKey(k)) return pins.Set(machineName, k, false);
            return false;
        }

        /// <summary>A control's menu. <paramref name="type"/> opens its value editor.</summary>
        public static ContextMenu ForParam(IMachine machine, DeviceParam p, Action type, Action changed)
        {
            var core = DeviceEdits.CoreOf(machine);
            var items = new List<Control>
            {
                Item("_Reset to Default", () => { DeviceEdits.Reset(core, p); changed?.Invoke(); }, p.Value != p.Default),
            };
            items.Add(Item("_Type a Value…", () => type?.Invoke(), type != null && p.Kind == DeviceKind.Slider));
            if (p.CanPin && core?.PinStore is { } pins)
            {
                bool pinned = IsPinned(pins, machine.Name, p);
                items.Add(pinned
                    ? Item("_Unpin", () => { SetPinned(pins, machine.Name, p, false); changed?.Invoke(); })
                    : Item("_Pin", () => { SetPinned(pins, machine.Name, p, true); changed?.Invoke(); }, pins.Get(machine.Name).Count < MachinePinStore.Max));
            }
            items.Add(new Separator());
            bool automatable = !p.IsInput && p.Parameter.Type != ParameterType.Note && core?.Arrangement != null;
            items.Add(Item(HasLane(machine, p) ? "Show _Automation Lane" : "_Automate", () => Automate(machine, p), automatable));
            items.Add(ModulateMenu(machine, p));
            if (core?.MidiMapping is { } mapping && !p.IsInput && p.Parameter.Type != ParameterType.Note && mapping.EntryOf(machine)?.Id is { } track)
            {
                // #369: the page of controls in front (the track's controller page), from any control of the chain.
                var target = MidiMapping.TargetOf(p.Parameter, p.Track);
                items.Add(ChainPageEdits.SlotOf(core, track, target) >= 0
                    ? Item("Remove from Pa_ge", () => { ChainPageEdits.Remove(core, track, target); changed?.Invoke(); })
                    : Item("Add to Pa_ge", () => { ChainPageEdits.Add(core, track, target); changed?.Invoke(); }));
            }
            items.Add(new Separator());
            items.Add(Check("_Lock", p.CanLock && p.Locked, () => { SetLocked(machine, p, !p.Locked); changed?.Invoke(); }, p.CanLock && core?.PinStore != null,
                "Left out of Randomize and Morph (saved in the song)"));
            items.Add(Check("_Hide", p.Hidden, () => { ParameterVisibility.SetVisible(p.Parameter, p.Hidden); changed?.Invoke(); }, p.CanLock,
                "Out of view while \"Show hidden\" is off (kept for this kind of machine)"));
            items.Add(new Separator());
            // wording-ok (existing menu mnemonic for legacy test compat)
            items.Add(Item("_Bind to MIDI Controller", () => OpenMapPopover?.Invoke(machine, p), p.Parameter.Type != ParameterType.Note && OpenMapPopover != null));
            items.Add(Item("_Unbind All", () => machine.UnbindAllMIDIControllers()));
            if (machine.Attributes.Count > 0)
                items.Add(new MenuItem { Header = "_Attributes", ItemsSource = AttributeItems(machine, Shell.Dialogs.Owner) });
            return new ContextMenu { FontSize = 12, ItemsSource = items };
        }

        /// <summary>Whether the machine exposes custom Commands (Panic, Reset Loudness, Analyze Wave, Neo Plug Placement/Reload/Bus/Channel).</summary>
        public static bool HasCommands(IMachine machine)
        {
            try { return machine?.Commands != null && machine.Commands.Any(); }
            catch (Exception) { return false; }
        }

        /// <summary>Builds the Commands menu from <see cref="IMachine.Commands"/>.</summary>
        public static ContextMenu Commands(IMachine machine, Action changed)
        {
            var items = new List<object>();
            try
            {
                if (machine?.Commands is { } list)
                    foreach (var c in list) items.Add(FromBuzzCommand(c, changed));
            }
            catch (Exception) { }
            if (items.Count == 0)
                items.Add(new MenuItem { Header = "(no commands)", IsEnabled = false });
            return new ContextMenu { FontSize = 12, ItemsSource = items };
        }

        static object FromBuzzCommand(IMenuItem item, Action changed)
        {
            if (item == null || item.IsSeparator) return new Separator();
            var m = new MenuItem
            {
                Header = item.Text,
                IsEnabled = item.IsEnabled && !item.IsLabel,
                Command = item.Command,
                CommandParameter = item.CommandParameter,
            };
            if (item.IsCheckable)
            {
                m.ToggleType = MenuItemToggleType.CheckBox;
                m.IsChecked = item.IsChecked;
            }
            if (item.IsDefault) m.FontWeight = Avalonia.Media.FontWeight.Bold;
            if (item.Children != null)
            {
                var kids = new List<object>();
                foreach (var child in item.Children) kids.Add(FromBuzzCommand(child, changed));
                m.ItemsSource = kids;
            }
            else if (changed != null)
            {
                m.Click += (s, e) => Dispatcher.UIThread.Post(changed);
            }
            return m;
        }

        /// <summary>Whether the machine takes more or fewer voice tracks (the header's Tracks button is there only then).</summary>
        public static bool HasTrackRange(IMachine machine) => machine?.DLL?.Info is { } info && info.MaxTracks > info.MinTracks;

        /// <summary>The header's Tracks menu: add a track, delete the last.</summary>
        public static ContextMenu Tracks(IMachine machine, Action changed) => new ContextMenu { FontSize = 12, ItemsSource = TrackItems(machine, changed) };

        static List<Control> TrackItems(IMachine machine, Action changed)
        {
            int tracks = machine.TrackCount;
            var info = machine.DLL.Info;
            return new List<Control>
            {
                Item("A_dd Track", () => { SetTrackCount(machine, tracks + 1); changed?.Invoke(); }, tracks < info.MaxTracks),
                Item("D_elete Last Track", () => { SetTrackCount(machine, tracks - 1); changed?.Invoke(); }, tracks > info.MinTracks),
            };
        }

        /// <summary>Opens the "What Moves It" panel of a parameter (the main window sets it, #374).</summary>
        public static Action<IMachine, DeviceParam> OpenMapPopover { get; set; }

        /// <summary>The last "What Moves It" panel opened via <see cref="OpenMoves"/> (tests, #374).</summary>
        internal static Midi.MovesPanel LastMovesPanel { get; private set; }

        /// <summary>
        /// Opens the "What Moves It" panel near <paramref name="anchor"/> (#374). Uses the main window's MapLayer when inside one,
        /// else hosts the popup directly on the anchor's panel so floating device windows and tests work too.
        /// </summary>
        public static Midi.MovesPanel OpenMoves(IMachine machine, DeviceParam p, Action type, Action changed, Control anchor)
        {
            if (anchor != null && TopLevel.GetTopLevel(anchor) is Shell.MainWindow mw && mw.MapLayer is { } layer)
            {
                var panel = layer.OpenMoves(machine, p, type, changed, anchor);
                LastMovesPanel = panel;
                return panel;
            }
            var core = DeviceEdits.CoreOf(machine);
            if (core == null || anchor == null) return null;
            var target = p?.Parameter != null ? MidiMapping.TargetOf(p.Parameter, p.Track) : null;
            var standalone = new Midi.MovesPanel(Midi.MapMode.For(core), target, anchor, null, machine, p, type, changed, anchor);
            var hostPanel = anchor as Panel ?? Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(anchor).OfType<Panel>().FirstOrDefault();
            if (hostPanel != null)
            {
                hostPanel.Children.Add(standalone.Host);
                standalone.Closed += () => hostPanel.Children.Remove(standalone.Host);
            }
            LastMovesPanel = standalone;
            standalone.Show();
            return standalone;
        }

        /// <summary>Adds or removes the last track: one undo step.</summary>
        public static void SetTrackCount(IMachine machine, int count)
        {
            count = Math.Clamp(count, machine.DLL.Info.MinTracks, machine.DLL.Info.MaxTracks);
            if (count == machine.TrackCount) return;
            var stack = DeviceEdits.CoreOf(machine)?.SongCore?.ActionStack;
            if (stack != null) stack.Do(new SetTrackCountAction(machine, count));
            else machine.TrackCount = count;
        }

        internal static List<Control> AttributeItems(IMachine machine, Visual owner = null)
        {
            var core = DeviceEdits.CoreOf(machine);
            var items = new List<Control>();
            foreach (var a in machine.Attributes)
            {
                var attribute = a;
                var values = attribute.GetPresentableNumberOfValues().ToList();
                var children = new List<Control>();
                foreach (int v in values)
                {
                    int val = v;
                    var item = new MenuItem
                    {
                        Header = val.ToString(),
                        ToggleType = MenuItemToggleType.Radio,
                        GroupName = "attribute " + attribute.Name,
                        IsChecked = val == attribute.Value,
                        FontWeight = val == attribute.DefValue ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal,
                        StaysOpenOnClick = false,
                    };
                    item.Click += (s, e) => ParameterEdits.SetAttribute(core, machine, attribute, val);
                    children.Add(item);
                }
                if (values.Count < (long)attribute.MaxValue - attribute.MinValue + 1)
                {
                    children.Add(new Separator());
                    children.Add(Item("Other…", async () =>
                    {
                        var near = owner ?? Shell.Dialogs.Owner;
                        var v = await ParameterDialogs.AskValue(near, new Point(40, 40), attribute.Value, attribute.MinValue, attribute.MaxValue, replace: true);
                        if (v is int chosen) ParameterEdits.SetAttribute(core, machine, attribute, chosen);
                    }));
                }
                items.Add(new MenuItem { Header = attribute.Name, ItemsSource = children });
            }
            if (items.Count == 0) items.Add(new MenuItem { Header = "(no attributes)", IsEnabled = false });
            return items;
        }

        // ---------------------------------------------------------------- presets

        /// <summary>The page's Presets menu: apply one, the Presets… dialog, copy and paste.</summary>
        public static ContextMenu Presets(IMachine machine, Visual owner, Action changed, bool tracks = false)
        {
            var core = DeviceEdits.CoreOf(machine);
            var items = new List<Control>();
            foreach (var name in new[] { DefaultPreset }.Concat(machine.GetPresetNames()))
            {
                string n = name;
                items.Add(Item(machine.IsUserPreset(n) ? n + "  (User)" : DeviceFunctions.ReadablePreset(n), () => { ParameterEdits.ApplyPreset(core, machine, machine.GetPreset(n)); changed?.Invoke(); }));
            }
            items.Add(new Separator());
            items.Add(Item("_Randomize", () => DeviceFunctions.Run(core, machine, ParameterFunction.Randomize, 0, changed), DeviceFunctions.HasTargets(core, machine)));
            items.Add(Item("Randomize a _Little", () => DeviceFunctions.Run(core, machine, ParameterFunction.Nudge, 0.3, changed), DeviceFunctions.HasTargets(core, machine)));
            items.Add(Item("_Morph Between A and B…", () => DeviceFunctions.OpenMorph(machine, owner, changed), DeviceFunctions.HasTargets(core, machine)));
            items.Add(new Separator());
            if (tracks && HasTrackRange(machine))
            {
                items.AddRange(TrackItems(machine, changed));
                items.Add(new Separator());
            }
            items.Add(Check("_Keyboard Sends MIDI Notes", DeviceKeys.Enabled, () => DeviceKeys.Enabled = !DeviceKeys.Enabled, true, DeviceKeys.Tip));
            items.Add(Item("_Presets…", () => OpenPresets(machine, owner)));
            bool hasClipboard = TopLevel.GetTopLevel(owner)?.Clipboard != null;
            var paste = Item("_Paste Preset", async () => await Paste(machine, owner, changed), hasClipboard);
            items.Add(Item("_Copy Preset (ASCII)", async () => await Copy(machine, owner, false)));
            items.Add(Item("C_opy Preset (XML)", async () => await Copy(machine, owner, true)));
            items.Add(paste);
            var menu = new ContextMenu { FontSize = 12, ItemsSource = items };
            int openGeneration = 0;
            menu.Opening += (s, e) =>
            {
                int gen = ++openGeneration;
                var check = FromClipboard(machine, owner);
                if (check.IsCompleted)
                {
                    paste.IsEnabled = check.Status == TaskStatus.RanToCompletion && check.GetAwaiter().GetResult() != null;
                    return;
                }
                _ = UpdatePasteEnabledAsync(paste, check, () => gen == openGeneration);
            };
            return menu;
        }

        static async Task UpdatePasteEnabledAsync(MenuItem paste, Task<Preset> check, Func<bool> current)
        {
            try
            {
                var preset = await check;
                if (current()) paste.IsEnabled = preset != null;
            }
            catch (Exception)
            {
                if (current()) paste.IsEnabled = false;
            }
        }

        public static PresetsWindow OpenPresets(IMachine machine, Visual owner)
        {
            return PresetsWindow.Open(machine, owner);
        }

        static async Task Copy(IMachine machine, Visual owner, bool xml)
        {
            var preset = new Preset(machine, false, true);
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
            if (clipboard != null) await clipboard.SetTextAsync(xml ? preset.ToXml() : preset.ToString());
        }

        internal static async Task<Preset> FromClipboard(IMachine machine, Visual owner)
        {
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
            string text = clipboard != null ? await clipboard.TryGetTextAsync() : null;
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var p = Preset.FromXml(text) ?? new Preset(machine, text);
                return p != null && p.Machine == machine.DLL.Name ? p : null;
            }
            catch (Exception) { return null; }
        }

        internal static async Task Paste(IMachine machine, Visual owner, Action changed)
        {
            var p = await FromClipboard(machine, owner);
            if (p == null) return;
            ParameterEdits.ApplyPreset(DeviceEdits.CoreOf(machine), machine, p);
            changed?.Invoke();
        }
    }
}
