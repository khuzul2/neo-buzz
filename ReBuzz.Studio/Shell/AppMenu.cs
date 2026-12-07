// Fork (docs/specs/studio-mvp.md S7): the studio's menus as one model, shown two ways: as the
// macOS menu bar (Avalonia's NativeMenu: the app menu with About and Preferences…, then File, Edit,
// Transport, View, Window and Help), and elsewhere as the window's own menu.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace ReBuzz.Studio.Shell
{
    /// <summary>A menu command, a submenu or a separator.</summary>
    internal sealed class MenuEntry
    {
        /// <summary>Its text, with an access key ("_File"); the menu bar drops the underscore.</summary>
        public string Header { get; set; }

        public Action Run { get; init; }

        public Func<bool> CanRun { get; set; }

        /// <summary>A check mark, read when the menu opens.</summary>
        public Func<bool> IsChecked { get; init; }

        /// <summary>Its shortcut, shown beside it.</summary>
        public KeyGesture Gesture { get; init; }

        /// <summary>
        /// Whether the macOS menu bar takes <see cref="Gesture"/> as its key equivalent. Off for
        /// keys a view also uses (F2 renames in the Session View): the window's handler has them.
        /// </summary>
        public bool NativeKey { get; init; } = true;

        /// <summary>A submenu, built each time it opens (recent files change).</summary>
        public Func<IEnumerable<MenuEntry>> Items { get; set; }

        public bool IsSeparator { get; init; }

        /// <summary>The key is written in <see cref="Header"/> ("Record (R)", the Mac's way for a key the menu bar mustn't take): not shown again beside it.</summary>
        public bool KeyInText { get; init; }

        /// <summary>
        /// What <see cref="KeyInText"/> added to <see cref="Header"/> (" (R)"). The macOS menu bar has no right-aligned hint, so it keeps
        /// the key in the text; the window's own menu (and the gallery's drawing of the Mac's) shows it right-aligned and leaves it out of the text.
        /// </summary>
        public string KeySuffix { get; init; }

        /// <summary>The header as the window's own menu shows it: without the key written into it, which sits right-aligned instead.</summary>
        public string DisplayHeader => KeyInText && !string.IsNullOrEmpty(KeySuffix) && Header != null && Header.EndsWith(KeySuffix) ? Header.Substring(0, Header.Length - KeySuffix.Length) : Header;

        /// <summary>The macOS Services submenu (the system fills it).</summary>
        public bool IsServices { get; init; }

        /// <summary>
        /// The entries as they are while no export owns the song (CR22, UI-7): every command (and, under each submenu, the commands in it)
        /// can run only when no render does. The sheet disables the windows, but the macOS menu bar and its key equivalents stay live.
        /// </summary>
        public static IEnumerable<MenuEntry> UnlessRendering(IEnumerable<MenuEntry> entries) => entries.Select(e =>
        {
            if (e.IsSeparator) return e;
            var copy = (MenuEntry)e.MemberwiseClone();
            if (e.Items != null) copy.Items = () => UnlessRendering(e.Items());
            else
            {
                var can = e.CanRun;
                copy.CanRun = () => !ExportSheet.Rendering && (can?.Invoke() ?? true);
            }
            return copy;
        });

        public static MenuEntry Separator => new MenuEntry { IsSeparator = true };

        /// <summary>The header without its access key ("__" is a plain underscore).</summary>
        public string Text => Header?.Replace("__", "\0").Replace("_", "").Replace("\0", "_");
    }

    internal static class AppMenu
    {
        /// <summary>The window's own menu (Windows, Linux).</summary>
        public static Menu ToMenu(IEnumerable<MenuEntry> top)
        {
            var menu = new Menu();
            foreach (var entry in top) menu.Items.Add(ToItem(entry));
            return menu;
        }

        static object ToItem(MenuEntry entry)
        {
            if (entry.IsSeparator) return new Separator();
            var item = new MenuItem { Header = entry.DisplayHeader, InputGesture = entry.Gesture, Tag = entry.Text };
            if (entry.Items != null)
            {
                Fill(item, entry);
                // Built again as it opens (and the commands' state with it).
                item.SubmenuOpened += (s, e) =>
                {
                    if (e.Source == item) Fill(item, entry);
                };
            }
            else
            {
                item.Command = new Command(entry.Run, entry.CanRun);
                if (entry.IsChecked != null)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = entry.IsChecked();
                }
            }
            return item;
        }

        static void Fill(MenuItem item, MenuEntry entry)
        {
            item.Items.Clear();
            foreach (var child in entry.Items()) item.Items.Add(ToItem(child));
        }

        /// <summary>A menu for the macOS menu bar (the app's menu, or a window's).</summary>
        public static NativeMenu ToNativeMenu(IEnumerable<MenuEntry> entries)
        {
            var menu = new NativeMenu();
            foreach (var entry in entries) menu.Items.Add(ToNativeItem(entry));
            // Its items' enabled states as it opens (a submenu is built again then; the app menu is this menu itself).
            menu.NeedsUpdate += (s, e) =>
            {
                foreach (var item in menu.Items.OfType<NativeMenuItem>()) (item.Command as Command)?.Refresh();
            };
            return menu;
        }

        static NativeMenuItemBase ToNativeItem(MenuEntry entry)
        {
            if (entry.IsSeparator) return new NativeMenuItemSeparator();
            var item = new NativeMenuItem { Header = entry.Text, Gesture = entry.NativeKey ? entry.Gesture : null };
            if (entry.Items != null)
            {
                var sub = new NativeMenu();
                if (entry.IsServices && ServicesProperty != null) sub.SetValue(ServicesProperty, true);
                FillNative(sub, entry);
                // macOS asks before it shows the menu: recent files and enabled states then.
                sub.NeedsUpdate += (s, e) => FillNative(sub, entry);
                item.Menu = sub;
            }
            else
            {
                item.Command = new Command(entry.Run, entry.CanRun);
                if (entry.IsChecked != null)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = entry.IsChecked();
                }
            }
            return item;
        }

        /// <summary>
        /// Avalonia's mark for the Services submenu (an attached property of an internal class, found by its name once the
        /// macOS platform has registered it); null elsewhere, and the menu is then an empty submenu.
        /// </summary>
        static AvaloniaProperty ServicesProperty =>
            AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(typeof(NativeMenu)).FirstOrDefault(p => p.Name == "IsServicesSubmenu" && p.PropertyType == typeof(bool));

        static void FillNative(NativeMenu menu, MenuEntry entry)
        {
            menu.Items.Clear();
            foreach (var child in entry.Items()) menu.Items.Add(ToNativeItem(child));
        }

        /// <summary>The entry at a path of texts ("File/Open Recent"), for tests.</summary>
        public static MenuEntry Find(IEnumerable<MenuEntry> top, string path)
        {
            MenuEntry found = null;
            IEnumerable<MenuEntry> items = top;
            foreach (var name in path.Split('/'))
            {
                found = items?.FirstOrDefault(e => !e.IsSeparator && e.Text == name);
                if (found == null) return null;
                items = found.Items?.Invoke();
            }
            return found;
        }
    }
}

namespace ReBuzz.Studio.Shell
{
    /// <summary>Help ▸ the guide, Report a Problem… and Show Log Folder (UX44, A-072): what they open, with the launchers tests replace.</summary>
    internal static class HelpActions
    {
        /// <summary>The guide to the studio, the machines and the agent.</summary>
        public const string GuideUrl = "https://github.com/khuzul2/neo-buzz#readme";

        /// <summary>Where a new problem report starts.</summary>
        public const string ReportUrl = "https://github.com/khuzul2/neo-buzz/issues/new";

        /// <summary>Opens a link (the window's launcher); tests replace it.</summary>
        public static Action<TopLevel, Uri> LaunchLink { get; set; } = (top, uri) => _ = top?.Launcher.LaunchUriAsync(uri);

        /// <summary>Opens a folder in the system's file manager; tests replace it.</summary>
        public static Action<TopLevel, string> LaunchFolder { get; set; } = (top, folder) => _ = top?.Launcher.LaunchUriAsync(new Uri(System.IO.Path.GetFullPath(folder) + System.IO.Path.DirectorySeparatorChar));

        /// <summary>The new report's address: this version and system in its text, nothing about the person.</summary>
        public static Uri ReportLink()
        {
            string version = typeof(HelpActions).Assembly.GetName().Version?.ToString() ?? "unknown";
            string body = $"What happened:\n\n\nWhat I expected:\n\n\n{Product.Name} {version}\n{System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n";
            return new Uri($"{ReportUrl}?title={Uri.EscapeDataString("Problem: ")}&body={Uri.EscapeDataString(body)}");
        }

        public static void OpenGuide(TopLevel top) => LaunchLink(top, new Uri(GuideUrl));

        public static void ReportProblem(TopLevel top) => LaunchLink(top, ReportLink());

        /// <summary>Whether there is a folder to show (the agent's log folder exists once the studio has started).</summary>
        public static bool HasLogFolder(string folder) => !string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder);

        public static void ShowLogFolder(TopLevel top, string folder)
        {
            if (HasLogFolder(folder)) LaunchFolder(top, folder);
        }
    }
}
