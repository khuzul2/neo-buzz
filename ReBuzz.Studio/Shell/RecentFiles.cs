// Fork (docs/specs/studio-mvp.md S7): File ▸ Open Recent. The engine keeps the list in the
// registry ("Recent File List": File1…File10, newest first) when a song opens or saves, as
// ReBuzz.exe's File menu reads it.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using ReBuzz.Core;

namespace ReBuzz.Studio.Shell
{
    internal static class RecentFiles
    {
        const string Section = "Recent File List";

        /// <summary>The recent songs, newest first.</summary>
        public static IReadOnlyList<string> List(IRegistryEx registry) =>
            registry.ReadNumberedList<string>("File", Section).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();

        public static void Clear(IRegistryEx registry) => registry.DeleteCurrentUserSubKey(BuzzGUI.Common.Global.RegistryRoot + Section);

        /// <summary>The longest folder text a recent song shows before its middle is left out.</summary>
        public const int FolderWidth = 36;

        /// <summary>"Night Drive.nbl — ~/Music/…/Songs": the song's name, then its folder with the home folder as ~ and the middle left out when long.</summary>
        public static string Label(string path, string home = null)
        {
            // Split at the last separator by hand: Path.GetDirectoryName turns slashes into backslashes on Windows, and a song saved
            // on one system keeps its own separators in the list.
            int cut = path.LastIndexOfAny(new[] { '/', '\\' });
            string name = cut < 0 ? path : path.Substring(cut + 1);
            string folder = cut <= 0 ? (cut == 0 ? path.Substring(0, 1) : "") : ShortFolder(path.Substring(0, cut), home);
            return string.IsNullOrEmpty(folder) ? name : $"{name} — {folder}";
        }

        /// <summary>A folder in at most <see cref="FolderWidth"/> characters: its first folders and its last ones, joined by an ellipsis.</summary>
        public static string ShortFolder(string folder, string home = null)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            home ??= System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && folder.StartsWith(home, System.StringComparison.Ordinal) && (folder.Length == home.Length || folder[home.Length] is '/' or '\\'))
                folder = "~" + folder.Substring(home.Length);
            if (folder.Length <= FolderWidth) return folder;
            char sep = folder.Contains('/') ? '/' : '\\';
            var parts = folder.Split(sep);
            if (parts.Length < 4) return "…" + folder.Substring(folder.Length - (FolderWidth - 1));
            // The first folder stays (the drive or "~" or the top folder), then as many of the last ones as fit beside the ellipsis.
            string first = parts[0].Length == 0 && parts.Length > 1 ? sep + parts[1] : parts[0];
            int tailFrom = parts.Length - 1;
            string tail = parts[tailFrom];
            while (tailFrom > 1 && first.Length + 2 + tail.Length + 1 + parts[tailFrom - 1].Length <= FolderWidth)
                tail = parts[--tailFrom] + sep + tail;
            if (tail.Length + first.Length + 2 > FolderWidth) tail = tail.Substring(tail.Length - System.Math.Max(4, FolderWidth - first.Length - 2));
            return first + sep + "…" + sep + tail;
        }

        /// <summary>The submenu: one entry per song (missing ones greyed), then Clear Menu.</summary>
        public static IEnumerable<MenuEntry> Menu(IRegistryEx registry)
        {
            var files = List(registry);
            foreach (var file in files)
            {
                string path = file;
                yield return new MenuEntry
                {
                    // Song name first, its folder after, shortened in the middle (as the Mac's Open Recent does for clashes).
                    Header = Label(path).Replace("_", "__"),
                    Run = () => _ = SongFiles.Open(path),
                    CanRun = () => File.Exists(path),
                };
            }
            if (files.Count == 0) yield return new MenuEntry { Header = "No recent songs", Run = () => { }, CanRun = () => false };
            yield return MenuEntry.Separator;
            yield return new MenuEntry { Header = "Clear Menu", Run = () => Clear(registry), CanRun = () => files.Count > 0 };
        }
    }
}
