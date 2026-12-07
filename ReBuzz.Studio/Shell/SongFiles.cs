// Fork (docs/specs/studio-mvp.md S0): new, open, save and save as, with the studio's own
// questions (async) before the engine acts, so the engine never has to ask.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using ReBuzz.Core;

namespace ReBuzz.Studio.Shell
{
    internal static class SongFiles
    {
        static readonly FilePickerFileType Nbl = new FilePickerFileType("NeoBuzz Live song (.nbl)") { Patterns = new[] { "*.nbl" } };

        /// <summary>Tests choose here instead of a picker: (saving?) → a path, or null to cancel.</summary>
        public static System.Func<bool, string> Picker { get; set; }

        static ReBuzzCore Core => StudioHost.Current?.Core;

        static IStorageProvider Storage => Dialogs.Owner?.StorageProvider;

        public static async Task<string> PickOpen()
        {
            if (Picker != null) return Picker(false);
            if (Storage == null) return null;
            var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open song", FileTypeFilter = new[] { Nbl }, AllowMultiple = false });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }

        public static async Task<string> PickSave(string suggested)
        {
            if (Picker != null) return Picker(true);
            if (Storage == null) return null;
            var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save song",
                SuggestedFileName = suggested ?? "Untitled.nbl",
                FileTypeChoices = new[] { Nbl },
                DefaultExtension = "nbl",
            });
            return file?.TryGetLocalPath();
        }

        /// <summary>
        /// Unsaved changes: save them, drop them or stay. True when the caller may go on (and the
        /// engine then won't ask again).
        /// </summary>
        public static async Task<bool> ConfirmDiscard() => (await Decide()).Go;

        /// <summary>Go: the caller may carry on. Dropped: the changes were given up with "Don't Save" (the flag is cleared so the engine doesn't ask again); a caller whose next step can still fail puts the flag back.</summary>
        static async Task<(bool Go, bool Dropped)> Decide()
        {
            var core = Core;
            if (core == null || !core.Modified) return (true, false);
            string name = core.SongCore.SongName == null ? "Untitled" : System.IO.Path.GetFileName(core.SongCore.SongName);
            var answer = await Dialogs.Ask($"Save changes to {name}?", Product.Name, UserButtons.YesNoCancel, DialogChoices.SaveChanges);
            if (answer == UserAnswer.Cancel) return (false, false);
            if (answer == UserAnswer.Yes) return (await Save(), false);     // a save that failed (or was cancelled) keeps the song: the caller stops
            core.Modified = false;
            return (true, true);
        }

        public static async Task New()
        {
            if (Core == null || !await ConfirmDiscard()) return;
            Core.ExecuteCommand(BuzzGUI.Interfaces.BuzzCommand.NewFile);
        }

        public static async Task<bool> Open(string path = null)
        {
            if (Core == null) return false;
            // The file is chosen and checked before anything is given up: cancelling the picker, a missing file or another kind of file leaves the song and its flag alone (CR1, UI-2).
            path ??= await PickOpen();
            if (path == null) return false;
            if (System.IO.File.Exists(path) && !ReBuzz.FileOps.NblFile.IsNative(path))
            {
                // Not a song this app opens: name the file in the title and the format in the message, then OK (UX4, A-092).
                string file = System.IO.Path.GetFileName(path);
                await Dialogs.Ask(ReBuzzCore.OpenNblOnlyMessage, Product.Name, UserButtons.Ok, new DialogChoices { Title = $"\u201C{file}\u201D can't be opened" });
                Core.DCWriteLine($"Not opened: {path}: {ReBuzzCore.OpenNblOnlyMessage}", BuzzGUI.Interfaces.DCLogLevel.Warning);
                return false;
            }
            if (!System.IO.File.Exists(path)) return false;
            var (go, dropped) = await Decide();
            if (!go) return false;
            bool opened = Core.TryOpenSongFile(path);
            if (!opened && dropped) Core.Modified = true;       // the song is still the one in memory (the engine checks the file first): its changes are still unsaved
            return opened;
        }

        public static async Task<bool> Save()
        {
            var core = Core;
            if (core == null) return false;
            if (core.SongCore.SongName == null) return await SaveAs();
            return core.SaveSongFile(core.SongCore.SongName);       // true only when the file was written
        }

        public static async Task<bool> SaveAs()
        {
            var core = Core;
            if (core == null) return false;
            string path = await PickSave(core.SongCore.SongName == null ? null : System.IO.Path.GetFileName(core.SongCore.SongName));
            if (path == null) return false;
            StudioHost.Current.SaveChoice.Next = path;
            return core.SaveSongFile(null);          // the engine takes the name, as from its own dialog
        }
    }
}
