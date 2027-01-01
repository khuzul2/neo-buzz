// Fork (docs/specs/ux-overhaul.md, #367): what "search everything" finds beside the menus: the song's tracks and machines, every control of every machine,
// the machines, plug-ins and presets to add, and the preference pages with their settings. Each runs what its own view does.

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Browser;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Shell.Commands
{
    internal static class SearchSources
    {
        /// <summary>The song's machines: picking one selects it and shows its device.</summary>
        public static IEnumerable<SearchItem> Machines(ReBuzzCore core, Action<IMachine> show)
        {
            foreach (var m in core.SongCore.MachinesList.Where(m => m != null && !m.Hidden && m.Ready).ToList())
            {
                string type = m.DLL?.Info?.Type == MachineType.Master ? "" : m.DLL?.Name ?? "";
                yield return new SearchItem { Title = m.Name, Detail = type.Length > 0 && type != m.Name ? "In this song · " + type : "In this song", Kind = "Track", Run = () => show(m) };
            }
        }

        /// <summary>Every control the Device panel shows, once per name and machine: picking one shows it there.</summary>
        public static IEnumerable<SearchItem> Controls(ReBuzzCore core, Action<IMachine, string> show)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in core.SongCore.MachinesList.Where(m => m != null && !m.Hidden && m.Ready).ToList())
            {
                seen.Clear();
                string detail = m.DLL?.Name is { Length: > 0 } type && type != m.Name ? m.Name + " · " + type : m.Name;
                foreach (var group in m.ParameterGroups)
                    foreach (var p in group.Parameters)
                    {
                        string name = p.Name;
                        if (string.IsNullOrWhiteSpace(name) || !DeviceLayout.IsShown(p) || !seen.Add(name)) continue;
                        yield return new SearchItem { Title = name, Detail = detail, Kind = "Control", Run = () => show(m, name) };
                    }
            }
        }

        /// <summary>The machines, plug-ins and presets to add, as the browser adds them.</summary>
        public static IEnumerable<SearchItem> Sounds(MachineBrowserModel model, Action<IMachine> added)
        {
            SearchItem Of(BrowserItem item, string title, string detail, string extra) => new SearchItem
            {
                Title = title,
                Detail = detail,
                Extra = extra,
                Kind = "Add",
                Run = () =>
                {
                    if (model.AddDropped(item.Drag, 0, 0, out _) is { } made) added(made);
                },
            };
            foreach (var i in model.MachineItems()) yield return Of(i, "Add " + i.Name, i.Group, string.Join(" ", i.Machine.Tags) + " " + i.Machine.UseFor);
            foreach (var i in model.PluginItems()) yield return Of(i, "Add " + i.Name, "Plug-in", i.Group);
            foreach (var i in model.PresetItems()) yield return Of(i, "Add " + i.Name, "Preset · " + i.Group, null);
        }

        /// <summary>The preference pages and every setting on them: picking one opens its page.</summary>
        public static IEnumerable<SearchItem> Settings(PrefsModel model, Action<string> open)
        {
            foreach (string page in Pages) yield return new SearchItem { Title = page, Detail = "Preferences", Kind = "Settings", Run = () => open(page) };
            if (model == null) yield break;
            foreach (var entry in model.Entries)
            {
                if (PrefsModel.IsExperimental(entry)) continue;
                string page = Pages.FirstOrDefault(p => Letters(p) == Letters(entry.Section));
                if (page == null) continue;
                yield return new SearchItem { Title = PrefsModel.Label(entry), Detail = "Preferences, " + page, Extra = PrefsModel.Help(entry), Kind = "Settings", Run = () => open(page) };
            }
        }

        internal static readonly string[] Pages =
        {
            PreferencesWindow.GeneralPageName, PreferencesWindow.AudioPageName, PreferencesWindow.MidiPageName, PreferencesWindow.ControllersPageName, PreferencesWindow.SyncPageName,
            PreferencesWindow.AppearancePageName, PreferencesWindow.AgentPageName, PreferencesWindow.SafetyPageName, "Plug-ins", "Stems", PreferencesWindow.AdvancedPageName,
        };

        static string Letters(string text) => new string((text ?? "").Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());
    }
}
