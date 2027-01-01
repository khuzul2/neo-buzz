// #369: "+" flyout between chain boxes. Filters installed note effects or audio effects by all typed words,
// supports keyboard navigation, inserts at the exact slot in one undo step, selects the new machine, and shows
// any failure reason inline without closing.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Agent.Model;
using ReBuzz.Core;
using ReBuzz.Core.Drop;
using ReBuzz.Core.NoteWires;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Machines;

namespace ReBuzz.Studio.Views.Device
{
    internal enum ChainAddKind { NoteEffect, AudioEffect }

    internal sealed class ChainAddItem
    {
        public ChainAddItem(IInstrument instrument, string displayName)
        {
            Instrument = instrument;
            DisplayName = displayName;
        }

        public IInstrument Instrument { get; }
        public string DisplayName { get; }

        public override string ToString() => DisplayName;
    }

    internal sealed class ChainAddFlyout
    {
        public Flyout Flyout { get; init; }
        public TextBox SearchBox { get; init; }
        public ListBox ItemsList { get; init; }
        public TextBlock ErrorText { get; init; }
    }

    internal static class ChainAdd
    {
        /// <summary>Display name in the "+" list: uses the shared GearNames.DisplayName (#373).</summary>
        public static string DisplayNameOf(IInstrument inst) => GearNames.DisplayName(inst);

        static bool IsNoteInsert(IInstrument inst) =>
            SongModel.Manifest(inst?.MachineDLL) is { NoteIn: true, NoteOut: true };

        /// <summary>Every installed machine that fits the slot kind, sorted by display name.</summary>
        public static IReadOnlyList<ChainAddItem> Candidates(ReBuzzCore core, ChainAddKind kind)
        {
            if (core?.Instruments == null) return Array.Empty<ChainAddItem>();
            var list = new List<ChainAddItem>();
            foreach (var inst in core.Instruments)
            {
                if (inst?.MachineDLL?.Info == null) continue;
                if (inst.MachineDLL.IsMissing || inst.MachineDLL.IsCrashed) continue;
                if (MachineEdits.HideFromBrowser?.Invoke(inst) == true) continue;
                if (inst.MachineDLL.Info.Type == MachineType.Master) continue;
                if (inst.MachineDLL.Info.Flags.HasFlag(MachineInfoFlags.PATTERN_EDITOR)) continue;

                bool match = kind == ChainAddKind.NoteEffect
                    ? IsNoteInsert(inst)
                    : inst.Type == InstrumentType.Effect;
                if (!match) continue;
                list.Add(new ChainAddItem(inst, DisplayNameOf(inst)));
            }
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
            return list;
        }

        /// <summary>Case-insensitive filter matching every typed word.</summary>
        public static IReadOnlyList<ChainAddItem> Filter(IReadOnlyList<ChainAddItem> all, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return all;
            var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<ChainAddItem>();
            foreach (var item in all)
            {
                bool ok = true;
                foreach (var w in words)
                {
                    if (!item.DisplayName.Contains(w, StringComparison.OrdinalIgnoreCase))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) result.Add(item);
            }
            return result;
        }

        /// <summary>Inserts <paramref name="inst"/> at <paramref name="slotIndex"/> in one undo step (with optional preset, #373) and selects it.</summary>
        public static bool Insert(ReBuzzCore core, ChainInfo info, int slotIndex, ChainAddKind kind, IInstrument inst, out IMachine created, out string error, string presetName = null)
        {
            created = null;
            error = null;
            var song = core?.SongCore;
            if (song == null || info == null || inst?.MachineDLL == null)
            {
                error = "No device selected.";
                return false;
            }
            if (inst.MachineDLL.IsMissing) { error = DisplayNameOf(inst) + " is missing."; return false; }
            if (inst.MachineDLL.IsCrashed) { error = DisplayNameOf(inst) + " crashed and is switched off."; return false; }

            int actionsBefore = song.ActionStack.Actions.Count();
            try
            {
                using (MachineEdits.Group(core))
                {
                    if (kind == ChainAddKind.NoteEffect)
                        created = InsertNoteEffect(core, song, info, slotIndex, inst, out error);
                    else
                        created = InsertAudioEffect(core, song, info, slotIndex, inst, out error);

                    if (error == null && created != null && !string.IsNullOrEmpty(presetName))
                    {
                        var preset = created.GetPreset(presetName);
                        if (preset != null)
                            ReBuzz.Studio.Parameters.ParameterEdits.ApplyPreset(core, created, preset);
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                created = null;
            }

            if (error != null || created == null)
            {
                error ??= "Could not add " + DisplayNameOf(inst) + ".";
                if (song.ActionStack.Actions.Count() > actionsBefore && song.ActionStack.CanUndo)
                    song.ActionStack.Undo();
                created = null;
                return false;
            }

            StudioSelection.For(core).SelectMachine(created, null);
            return true;
        }

        static IMachine InsertNoteEffect(ReBuzzCore core, SongCore song, ChainInfo info, int slotIndex, IInstrument inst, out string error)
        {
            error = null;
            if (info.Instrument == null)
            {
                error = "Note effects can only be added before an instrument.";
                return null;
            }
            int have = core.NoteWires.State.ChainOf(info.Instrument.Name).Count;
            float x = NoteInsertLayout.X(info.Instrument.Position.Item1, Math.Clamp(slotIndex, 0, have), have + 1, 0.35f);
            float y = info.Instrument.Position.Item2;
            var created = CreateAt(song, inst, x, y);
            if (created == null) { error = "Could not create " + DisplayNameOf(inst) + "."; return null; }

            string why = core.NoteWires.AddInsert(info.Instrument.Name, created.Name, slotIndex);
            if (why != null) { error = why; return null; }
            return created;
        }

        static IMachine InsertAudioEffect(ReBuzzCore core, SongCore song, ChainInfo info, int slotIndex, IInstrument inst, out string error)
        {
            error = null;
            var machines = info.Machines;
            if (machines.Count == 0) { error = "No track chain to insert into."; return null; }

            // Slot 0 before first effect (Group / Return / MasterChain / Master).
            if (slotIndex == 0)
            {
                var first = machines[0];
                var incoming = first.Inputs.Where(ChainModel.IsMainAudioWire).ToList();
                var created = CreateAt(song, inst, first.Position.Item1 - 0.12f, first.Position.Item2);
                if (created == null) { error = "Could not create " + DisplayNameOf(inst) + "."; return null; }

                foreach (var w in incoming)
                {
                    var src = w.Source;
                    var srcCh = w.SourceChannels.ToArray();
                    int amp = w.Amp, pan = w.HasPan ? w.Pan : 0x4000;
                    song.DisconnectMachines(w);
                    if (song.CanConnectMachines(src, created))
                        song.ConnectMachines(src, created, srcCh, new[] { 0 }, amp, pan);
                }
                if (!song.CanConnectMachines(created, first))
                {
                    error = $"{created.Name} cannot feed {first.Name}.";
                    return null;
                }
                song.ConnectMachines(created, first, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                return created;
            }

            // Middle slot: between prev and next.
            if (slotIndex < machines.Count)
            {
                var prev = machines[slotIndex - 1];
                var next = machines[slotIndex];
                var wire = prev.Outputs.FirstOrDefault(c => ReferenceEquals(c.Destination, next) && ChainModel.IsMainAudioWire(c));
                if (wire != null)
                    return InsertIntoWire(song, wire, inst, out error);

                var created = CreateAt(song, inst, 0.5f * (prev.Position.Item1 + next.Position.Item1), 0.5f * (prev.Position.Item2 + next.Position.Item2));
                if (created == null) { error = "Could not create " + DisplayNameOf(inst) + "."; return null; }
                if (!song.CanConnectMachines(prev, created)) { error = $"{prev.Name} cannot feed {created.Name}."; return null; }
                song.ConnectMachines(prev, created, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                if (song.CanConnectMachines(created, next))
                    song.ConnectMachines(created, next, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                return created;
            }

            // End slot: after the last machine in the chain.
            var last = machines[^1];
            var outWire = PickMainOutputWire(last, info);
            if (outWire != null)
                return InsertIntoWire(song, outWire, inst, out error);

            var added = CreateAt(song, inst, last.Position.Item1 + 0.12f, last.Position.Item2 + 0.08f);
            if (added == null) { error = "Could not create " + DisplayNameOf(inst) + "."; return null; }
            if (!song.CanConnectMachines(last, added)) { error = $"{last.Name} cannot feed {added.Name}."; return null; }
            song.ConnectMachines(last, added, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            return added;
        }

        static IMachineConnection PickMainOutputWire(IMachine last, ChainInfo info)
        {
            var mainOuts = last.Outputs.Where(ChainModel.IsMainAudioWire).ToList();
            if (mainOuts.Count == 0) return null;
            if (mainOuts.Count == 1) return mainOuts[0];

            // Prefer the wire going to GoesToMachine (group or Master Chain), then Master, else any non-send wire.
            if (info.GoesToMachine != null)
            {
                var toMain = mainOuts.FirstOrDefault(c => ReferenceEquals(c.Destination, info.GoesToMachine));
                if (toMain != null) return toMain;
            }
            var toMaster = mainOuts.FirstOrDefault(c => c.Destination?.DLL?.Info?.Type == MachineType.Master);
            if (toMaster != null) return toMaster;

            var sendTargets = new HashSet<IMachine>(info.SendsTo.Select(s => s.Target));
            return mainOuts.FirstOrDefault(c => !sendTargets.Contains(c.Destination)) ?? mainOuts[0];
        }

        static IMachine InsertIntoWire(SongCore song, IMachineConnection wire, IInstrument inst, out string error)
        {
            error = null;
            var before = song.Machines.ToHashSet();
            var p1 = wire.Source.Position;
            var p2 = wire.Destination.Position;
            var (x, y) = MachinePlacement.Free(song.Machines, 0.5f * (p1.Item1 + p2.Item1), 0.5f * (p1.Item2 + p2.Item2));
            song.InsertMachine(wire, inst.MachineDLL.Name, inst.Name, x, y);
            var created = song.Machines.FirstOrDefault(m => !before.Contains(m));
            if (created == null) error = "Could not insert " + DisplayNameOf(inst) + ".";
            return created;
        }

        static IMachine CreateAt(SongCore song, IInstrument inst, float x, float y)
        {
            var before = song.Machines.ToHashSet();
            (x, y) = MachinePlacement.Free(song.Machines, x, y);
            song.CreateMachine(inst.MachineDLL.Name, inst.Name, null, null, null, null, -1, x, y);
            return song.Machines.FirstOrDefault(m => !before.Contains(m));
        }

        /// <summary>Opens the "+" flyout anchored to <paramref name="anchor"/>.</summary>
        public static ChainAddFlyout Open(Button anchor, ReBuzzCore core, ChainInfo info, int slotIndex, ChainAddKind kind)
        {
            var all = Candidates(core, kind);

            var search = new TextBox
            {
                PlaceholderText = kind == ChainAddKind.NoteEffect ? "Search note effects" : "Search effects",
                MinHeight = 0,
                Height = 26,
                FontSize = StudioTokens.FontBody,
                Margin = new Thickness(0, 0, 0, 4),
            };
            AutomationProperties.SetName(search, "Search devices");

            var errorText = new TextBlock
            {
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.ErrorTextBrush,
                TextWrapping = TextWrapping.Wrap,
                IsVisible = false,
                Margin = new Thickness(0, 0, 0, 4),
            };

            var list = new ListBox
            {
                MaxHeight = 220,
                ItemsSource = all,
                SelectedIndex = all.Count > 0 ? 0 : -1,
                Background = StudioTokens.SurfaceBaseBrush,
            };
            AutomationProperties.SetName(list, kind == ChainAddKind.NoteEffect ? "Note effects" : "Audio effects");

            var flyout = new Flyout
            {
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Transient,
            };

            void Refilter()
            {
                var filtered = Filter(all, search.Text);
                list.ItemsSource = filtered;
                list.SelectedIndex = filtered.Count > 0 ? 0 : -1;
                errorText.IsVisible = false;
            }

            void Commit(ChainAddItem item)
            {
                if (item == null) return;
                if (Insert(core, info, slotIndex, kind, item.Instrument, out _, out string err))
                {
                    flyout.Hide();
                }
                else
                {
                    errorText.Text = err;
                    errorText.IsVisible = true;
                }
            }

            void MoveSelection(int delta)
            {
                int count = list.ItemCount;
                if (count <= 0) return;
                int next = Math.Clamp(list.SelectedIndex + delta, 0, count - 1);
                list.SelectedIndex = next;
                list.ScrollIntoView(next);
            }

            search.TextChanged += (s, e) => Refilter();

            void OnKey(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Down) { MoveSelection(1); e.Handled = true; }
                else if (e.Key == Key.Up) { MoveSelection(-1); e.Handled = true; }
                else if (e.Key == Key.Enter) { Commit(list.SelectedItem as ChainAddItem); e.Handled = true; }
                else if (e.Key == Key.Escape) { flyout.Hide(); e.Handled = true; }
            }

            search.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            list.PointerReleased += (s, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left && list.SelectedItem is ChainAddItem item)
                    Commit(item);
            };

            var body = new StackPanel
            {
                Width = 240,
                Children = { search, errorText, list },
            };
            flyout.Content = new Border
            {
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6),
                Child = body,
            };

            flyout.Opened += (s, e) =>
            {
                search.Focus();
                Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Input);
            };

            flyout.ShowAt(anchor);
            return new ChainAddFlyout { Flyout = flyout, SearchBox = search, ItemsList = list, ErrorText = errorText };
        }
    }
}
