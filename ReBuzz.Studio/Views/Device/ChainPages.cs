// Fork (docs/specs/ux-overhaul.md SU3, #369): pages of controls for a device chain. "Main" is the chain itself; the others are the track's own
// controller pages (docs/specs/midi-mapping.md), so what is on a page here is what the knobs of a controller move, and the other way around.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    /// <summary>The edits of a page (no controls).</summary>
    internal static class ChainPageEdits
    {
        static MidiMapping Of(ReBuzzCore core) => core?.MidiMapping;

        /// <summary>The names of a track's pages; empty when it has none yet.</summary>
        public static IReadOnlyList<string> Names(ReBuzzCore core, string trackId) =>
            trackId == null ? Array.Empty<string>() : Of(core)?.PagesOf(trackId)?.Pages.Select((p, i) => string.IsNullOrWhiteSpace(p.Name) ? "Page " + (i + 1) : p.Name).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

        /// <summary>The slot a parameter has on the track's page in front, or -1.</summary>
        public static int SlotOf(ReBuzzCore core, string trackId, MapTarget target)
        {
            var page = trackId == null || target == null ? null : Of(core)?.PagesOf(trackId)?.CurrentPage;
            if (page == null) return -1;
            foreach (var kv in page.Slots) if (target.Equals(kv.Value.Target)) return kv.Key;
            return -1;
        }

        /// <summary>Puts a parameter on the page in front, on its first free knob. Null: done, else why not.</summary>
        public static string Add(ReBuzzCore core, string trackId, MapTarget target)
        {
            var mm = Of(core);
            if (mm == null || trackId == null) return "This machine is on no track, so it has no pages.";
            if (SlotOf(core, trackId, target) >= 0) return null;
            var pages = mm.PagesOf(trackId);
            var taken = pages?.CurrentPage?.Slots.Keys.ToHashSet() ?? new HashSet<int>();
            int free = Enumerable.Range(0, 64).FirstOrDefault(i => !taken.Contains(i), -1);
            return free < 0 ? "This page is full." : mm.SetSlot(trackId, pages?.Current ?? 0, free, target).Error;
        }

        public static string Remove(ReBuzzCore core, string trackId, MapTarget target)
        {
            int slot = SlotOf(core, trackId, target);
            return slot < 0 ? null : Of(core).SetSlot(trackId, Of(core).PagesOf(trackId).Current, slot, null).Error;
        }
    }

    /// <summary>One page's controls, from every device of the chain, in the order of the knobs.</summary>
    internal sealed class ChainPagePanel : Border
    {
        readonly ReBuzzCore core;
        readonly string trackId;
        readonly WrapPanel wrap = new();
        readonly TextBlock hint;
        readonly List<DeviceCell> cells = new();
        string signature;

        public ChainPagePanel(ReBuzzCore core, string trackId)
        {
            this.core = core;
            this.trackId = trackId;
            Padding = new Thickness(12, 8);
            CornerRadius = new CornerRadius(6);
            Background = StudioTokens.SurfacePanelBrush;
            AutomationProperties.SetName(this, "Page of controls");
            hint = new TextBlock { Text = "This page is empty. Right-click a control in Main and choose Add to Page.", FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextSecondaryBrush };
            Child = new StackPanel { Children = { hint, wrap } };
            Poll();
        }

        public IReadOnlyList<DeviceCell> Cells => cells;
        public bool HintShown => hint.IsVisible;

        /// <summary>The chain's one timer calls this: rebuilds when the page changed, else only shows the values.</summary>
        public void Poll()
        {
            var slots = core.MidiMapping?.PagesOf(trackId)?.CurrentPage?.Slots.Where(kv => kv.Value.Target != null && !kv.Value.Target.IsCommand && !kv.Value.Target.IsMixer).OrderBy(kv => kv.Key).ToList()
                ?? new List<KeyValuePair<int, MapDrive>>();
            string key = string.Join("\n", slots.Select(kv => kv.Key + "|" + kv.Value.Target.Machine + "|" + kv.Value.Target.Param + "|" + kv.Value.Target.Track));
            if (key == signature)
            {
                foreach (var c in cells) if (!c.Busy) c.Sync();
                return;
            }
            signature = key;
            cells.Clear();
            wrap.Children.Clear();
            var layouts = new Dictionary<string, DeviceLayout>();
            foreach (var (slot, drive) in slots)
            {
                var target = drive.Target;
                var machine = core.SongCore.MachinesList.FirstOrDefault(m => m.Name == target.Machine);
                if (machine == null) continue;
                if (!layouts.TryGetValue(machine.Name, out var layout)) layouts[machine.Name] = layout = DeviceLayout.Build(machine);
                var param = layout.All.FirstOrDefault(p => p.Parameter != null && target.Equals(MidiMapping.TargetOf(p.Parameter, p.Track)));
                if (param == null) continue;
                var cell = new DeviceCell(machine, param, core, DeviceColour.Of(machine), c => DeviceMenus.ForParam(machine, param, c.BeginType, Poll).Open(c), null, param.MacroLabel ?? param.FullName);
                cells.Add(cell);
                var from = new TextBlock { Text = $"{slot + 1} · {machine.Name}", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, MaxWidth = Math.Max(DeviceCell.CellWidth, cell.Width) - 4, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Left };
                ToolTip.SetTip(from, $"Knob {slot + 1} of a controller · {machine.Name}");
                wrap.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 4, 6), Children = { from, cell } });
            }
            hint.IsVisible = cells.Count == 0;
        }
    }
}
