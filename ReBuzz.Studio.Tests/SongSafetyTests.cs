// Fork (AUD2 CR1, #305): opening or saving a song never loses it. A song that can't be opened leaves the song in memory as it was (its
// machines, its unsaved flag, its autosave); a save that fails leaves the song unsaved (the flag, the autosave and the name kept), and
// whatever asks "may I go on?" (New, Open, Quit) hears no; "Don't Save" gives nothing up until the file to open is known; a damaged
// machine setting in a song skips that setting, with a warning, and not the open.
//
// A target nobody can write to: a directory where the file should be, and a "folder" that is a file. (A read-only folder doesn't stop a
// process running as root, which CI may be.)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core;
using ReBuzz.FileOps;
using ReBuzz.FileOps.Nbl;
using ReBuzz.Studio.Shell;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    public class SongSafetyTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static string Folder
        {
            get
            {
                string dir = TestTemp.Path("rebuzz-song-safety-" + Environment.ProcessId);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        static string Path_(string name) => Path.Combine(Folder, Guid.NewGuid().ToString("N")[..6] + "-" + name);

        static void Settle() { Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs(); }

        /// <summary>The answers the dialogs give, and the messages they were asked.</summary>
        static List<string> Answer(UserAnswer question)
        {
            var messages = new List<string>();
            Dialogs.Responder = (m, c, b) => { messages.Add(m); return b == UserButtons.Ok ? UserAnswer.Ok : question; };
            return messages;
        }

        /// <summary>A song with a Lead and a Pad, not modified, no file, autosaves in a folder of this test.</summary>
        static IDisposable Song(out string autosaves)
        {
            string folder = autosaves = Path_("autosave");
            string old = SongAutosave.Folder;
            SongAutosave.Folder = folder;
            Answer(UserAnswer.No);
            Core.Modified = false;
            SongFiles.New().Wait();
            Settle();
            Core.SongCore.CreateMachine("Neo Poly", null, "Lead", null, null, null, -1, 0.3f, 0.1f);
            Core.SongCore.CreateMachine("Neo Poly", null, "Pad", null, null, null, -1, 0.6f, 0.1f);
            Core.Modified = false;
            Core.Modified = true;
            return Studio.AfterTest(() =>
            {
                SongFiles.Picker = null;
                Dialogs.Responder = null;
                SongAutosave.Folder = old;
                Core.Modified = false;
                Core.SongCore.SongName = null;
                try { Directory.Delete(Folder, true); } catch (IOException) { }
            });
        }

        static string[] Machines() => Core.SongCore.MachinesList.Where(m => m.Name is "Lead" or "Pad").Select(m => m.Name).OrderBy(n => n).ToArray();

        /// <summary>Where a save can't go: a directory sits where the file should be.</summary>
        static string Blocked()
        {
            string path = Path_("blocked.nbl");
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>Where a save can't go either: the folder is a file.</summary>
        static string NoFolder()
        {
            string file = Path_("not-a-folder");
            File.WriteAllText(file, "x");
            return Path.Combine(file, "song.nbl");
        }

        static string Truncated(string name)
        {
            string good = Path_("good.nbl");
            Core.SaveSongCopy(good);
            var bytes = File.ReadAllBytes(good);
            string path = Path_(name);
            File.WriteAllBytes(path, bytes.Take(bytes.Length / 2).ToArray());
            return path;
        }

        static void AssertFlagAndAutosaveWork(string what)
        {
            Core.Modified = false;
            Core.Modified = true;
            Assert.That(Core.Modified, Is.True, what + ": the flag takes writes again");
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow.AddMinutes(10)), Is.True, what + ": the autosave writes");
            Assert.That(File.Exists(Core.Autosave.Current), Is.True, what + ": and its file is there");
        }

        // ------------------------------------------------------------------ opening

        [AvaloniaTest]
        public void ADamagedSongOpenedOverASongLeavesItsMachinesAndTheFlagAndAutosaveWork()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.No);
            Core.Modified = false;      // the song as the file the user is working on: saved
            string damaged = Truncated("damaged.nbl");

            Assert.That(Core.TryOpenSongFile(damaged), Is.False, "it doesn't open");
            Settle();

            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }), "the song in memory is the one it was");
            AssertFlagAndAutosaveWork("after the failed open");
        }

        [AvaloniaTest]
        public void AFileThatReadsButFailsToLoadStillLeavesTheFlagAndAutosaveWorking()
        {
            using var restore = Song(out _);
            var messages = Answer(UserAnswer.No);
            // A whole container (checksum, manifest and migrations are fine) whose machine section is nonsense: only loading it finds out.
            string path = Path_("nonsense-core.nbl");
            var blobs = new NblBlobSet();
            var manifest = NblFile.BuildManifest(Core, new List<(uint, byte[])> { ((uint)NblCoreSections.SectionType.MACH, new byte[] { 0xFF, 0xFF, 0xFF }) }, blobs, null);
            NblContainer.WriteAtomic(path, Encoding.UTF8.GetBytes(manifest.ToJsonString()), blobs);

            Assert.That(Core.TryOpenSongFile(path), Is.False);
            Settle();

            Assert.That(messages.Any(m => m.Contains("couldn't be opened")), Is.True, "the user is told: " + string.Join(" | ", messages));
            AssertFlagAndAutosaveWork("after the failed load");
        }

        [AvaloniaTest]
        public void AFailedRestoreLeavesTheSong()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.No);
            Core.Modified = false;

            Assert.That(Core.RestoreSongBytes(new byte[] { 1, 2, 3, 4, 5 }, null), Is.False, "nonsense isn't a snapshot");
            Settle();

            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }), "the song is back as it was");
            Assert.That(Core.Modified, Is.False, "and not marked modified by the attempt");
            AssertFlagAndAutosaveWork("after the failed restore");
        }

        [AvaloniaTest]
        public void MachineSettingsThatAreNullOrFromANewerBuildOpenWithAWarning()
        {
            using var restore = Song(out _);
            var messages = Answer(UserAnswer.No);
            string good = Path_("settings.nbl");
            Core.SaveSongCopy(good);
            Core.TryOpenSongFile(good);     // a song with a file: the open must not change it
            Settle();
            Assert.That(messages.Any(m => m.Contains("opened with warnings") || m.Contains("skipped")), Is.False, "a good song opens without a warning");

            string nulls = Edit(good, "params-null.nbl", m => m["machines"].AsArray().First(e => (string)e["name"] == "Lead")["params"] = null);
            string newer = Edit(good, "newer.nbl", m => m["machines"].AsArray().First(e => (string)e["name"] == "Pad")["stateVersion"] = 99);
            string typed = Edit(good, "typed.nbl", m => m["machines"].AsArray().First(e => (string)e["name"] == "Lead")["params"] = new JsonObject { ["x"] = "text" });

            messages.Clear();
            Assert.That(Core.TryOpenSongFile(nulls), Is.True, "\"params\": null opens");
            Settle();
            Assert.That(messages.Count, Is.EqualTo(1));
            Assert.That(messages[0], Does.Contain("Lead").And.Contain("skipped"), messages[0]);
            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }), "with its machines");

            messages.Clear();
            Assert.That(Core.TryOpenSongFile(typed), Is.True, "a setting that isn't a number opens");
            Settle();
            Assert.That(messages.Single(), Does.Contain("Lead").And.Contain("skipped"));

            messages.Clear();
            Assert.That(Core.TryOpenSongFile(newer), Is.True, "stateVersion 99 opens");
            Settle();
            Assert.That(messages.Single(), Does.Contain("Pad").And.Contain("newer version"), "and says why the machine kept what the core holds");
            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }));
        }

        /// <summary>The song file at <paramref name="from"/> with its manifest changed by <paramref name="edit"/>, written as a new file.</summary>
        static string Edit(string from, string name, Action<JsonObject> edit)
        {
            string path = Path_(name);
            using var reader = new NblContainer.Reader(from);
            var manifest = (JsonObject)JsonNode.Parse(reader.Manifest);
            edit(manifest);
            var blobs = new NblBlobSet();
            foreach (var h in reader.Hashes) blobs.Add(reader.Get(h));
            NblContainer.WriteAtomic(path, Encoding.UTF8.GetBytes(manifest.ToJsonString()), blobs);
            return path;
        }

        // ------------------------------------------------------------------ saving

        [AvaloniaTest]
        public void ASaveToAFileThatCantBeWrittenLeavesTheSongUnsaved()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.Yes);          // "Save changes?" Yes; the error says OK
            string target = Blocked();
            Core.SongCore.SongName = target;
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autosave = Core.Autosave.Current;

            Assert.That(Core.SaveSongFile(target), Is.False, "the engine says it failed");
            Assert.That(SongFiles.ConfirmDiscard().Result, Is.False, "so the caller (New, Open, Quit) is told to stay");

            Assert.That(Core.Modified, Is.True, "still unsaved");
            Assert.That(File.Exists(autosave), Is.True, "its autosave is still there");
            Assert.That(Core.SongCore.SongName, Is.EqualTo(target), "the name is unchanged");
            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }));
        }

        [AvaloniaTest]
        public void AFailedSaveAsKeepsTheOldNameAndTheAutosave()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.Yes);
            string own = Path_("own.nbl");
            Core.SongCore.SongName = own;
            Assert.That(Core.SaveSongFile(own), Is.True);
            Core.Modified = true;
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autosave = Core.Autosave.Current;
            SongFiles.Picker = saving => NoFolder();

            Assert.That(SongFiles.SaveAs().Result, Is.False, "save as to a folder that isn't one");

            Assert.That(Core.SongCore.SongName, Is.EqualTo(own), "the song keeps its own file");
            Assert.That(Core.Modified, Is.True);
            Assert.That(File.Exists(autosave), Is.True);
        }

        [AvaloniaTest]
        public void ACancelledSaveAsKeepsTheAutosave()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.Yes);
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autosave = Core.Autosave.Current;
            SongFiles.Picker = saving => null;

            Assert.That(SongFiles.SaveAs().Result, Is.False);

            Assert.That(File.Exists(autosave), Is.True, "nothing was saved, so nothing is discarded");
            Assert.That(Core.Modified, Is.True);
        }

        [AvaloniaTest]
        public void ASaveThatWorksClearsTheFlagAndTheAutosave()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.Yes);
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autosave = Core.Autosave.Current;
            string path = Path_("fine.nbl");
            SongFiles.Picker = saving => path;

            Assert.That(SongFiles.Save().Result, Is.True);
            Settle();

            Assert.That(File.Exists(path), Is.True);
            Assert.That(Core.Modified, Is.False);
            Assert.That(File.Exists(autosave), Is.False, "its autosave is gone");
            Assert.That(Core.SongCore.SongName, Is.EqualTo(path));
            Assert.That(SongFiles.ConfirmDiscard().Result, Is.True, "nothing to ask");
        }

        [AvaloniaTest]
        public void TheSongSaveToolPutsTheNameBackWhenTheSaveFails()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.Yes);
            string own = Path_("agent-own.nbl");
            Core.SongCore.SongName = own;
            Assert.That(Core.SaveSongFile(own), Is.True);
            Core.Modified = true;
            string blocked = Blocked();

            var failed = Tool("song_save", new JsonObject { ["path"] = blocked, ["overwrite"] = true });

            Assert.That(failed["isError"]?.GetValue<bool>(), Is.True, "the tool says it failed");
            Assert.That(Core.SongCore.SongName, Is.EqualTo(own), "and the song is still its own file's");
            Assert.That(Core.Modified, Is.True);
            var status = Tool("song_save");
            Assert.That(status["isError"]?.GetValue<bool>() ?? false, Is.False, "a plain song_save writes the song's own file");
            Assert.That(File.Exists(own), Is.True);
            Assert.That(Core.Modified, Is.False);
        }

        static JsonObject Tool(string tool, JsonObject args = null)
        {
            var message = new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() },
            };
            var task = Studio.Host.Agent.Host.Server.HandleAsync(message, new McpSession(), _ => Task.CompletedTask, CancellationToken.None);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (!task.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (DateTime.UtcNow > until) Assert.Fail($"{tool} didn't answer in time");
                Thread.Sleep(2);
            }
            return task.GetAwaiter().GetResult()["result"]!.AsObject();
        }

        // ------------------------------------------------------------------ Don't Save

        [AvaloniaTest]
        public void DontSaveThenCancellingThePickerKeepsTheChanges()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.No);          // "Save changes?" Don't Save
            SongFiles.Picker = saving => null;

            Assert.That(SongFiles.Open().Result, Is.False);

            Assert.That(Core.Modified, Is.True, "the song is still unsaved");
            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }));
        }

        [AvaloniaTest]
        public void DontSaveThenAFileThatCantBeOpenedKeepsTheSongAndItsFlag()
        {
            using var restore = Song(out _);
            Answer(UserAnswer.No);
            string damaged = Truncated("damaged-open.nbl");
            Core.Modified = true;
            SongFiles.Picker = saving => damaged;

            Assert.That(SongFiles.Open().Result, Is.False, "damaged");
            Settle();
            Assert.That(Core.Modified, Is.True, "still unsaved: the song in memory wasn't replaced");
            Assert.That(Machines(), Is.EqualTo(new[] { "Lead", "Pad" }));

            SongFiles.Picker = saving => Path_("missing.nbl");
            Assert.That(SongFiles.Open().Result, Is.False, "missing");
            Assert.That(Core.Modified, Is.True);

            string text = Path_("old.bmx");
            File.WriteAllText(text, "x");
            SongFiles.Picker = saving => text;
            Assert.That(SongFiles.Open().Result, Is.False, "not a .nbl");
            Assert.That(Core.Modified, Is.True);
        }

        [AvaloniaTest]
        public void DontSaveThenAGoodFileOpensWithoutAskingAgain()
        {
            using var restore = Song(out _);
            var asked = Answer(UserAnswer.No);
            string good = Path_("good-open.nbl");
            Core.SaveSongCopy(good);
            SongFiles.Picker = saving => good;

            Assert.That(SongFiles.Open().Result, Is.True);
            Settle();

            Assert.That(asked.Count(m => m.StartsWith("Save changes")), Is.EqualTo(1), "asked once");
            Assert.That(Core.Modified, Is.False, "the opened song is the file's");
        }
    }
}
