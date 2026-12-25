// Fork (docs/specs/machine-safety.md §3.5): the Song Notes tab, headless. Notes typed with the
// keyboard take formats from the toolbar and the keys and read as they look; every edit is a step on
// the song's undo history and marks the song modified; they save and open again in .nbl. Agents read and write
// the notes (song_notes_read, song_notes_write). Screenshots: song-notes*.png.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Notes;
using static ReBuzz.Studio.Tests.MachineViewTests;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public class SongNotesTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static SongNotesStore Notes => Core.SongNotes;

        DateTime clock;

        [SetUp]
        public void Fresh()
        {
            clock = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
            SongNotesStore.Now = () => clock;
        }

        MainWindow mainWindow;

        // Not a [TearDown]: each test runs it when it ends, failed or not (Studio.AfterTest).
        public void PutBack()
        {
            SongNotesWindow.Current?.Close();
            if (mainWindow != null)
            {
                Core.Modified = false;
                mainWindow.Close();
                mainWindow = null;
            }
            SongNotesStore.Now = () => DateTime.UtcNow;
            SongFiles.Picker = null;
            SongNotesView.OpenLink = null;
            Dialogs.Responder = null;
        }

        static string Folder(string name)
        {
            string dir = TestTemp.Path($"rebuzz-studio-notes-{Environment.ProcessId}", name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>A new song in a new window, opening the Song Notes window via F10.</summary>
        (Window Window, SongNotesView View) OpenNotes()
        {
            SongNotesWindow.Current?.Close();
            var (main, _) = OpenEmpty();
            mainWindow = main;
            Key(main, PhysicalKey.F10);
            Assert.That(SongNotesWindow.IsOpenNow, Is.True, "F10 opens the Song Notes window");
            var notesWin = SongNotesWindow.Current!;
            var view = notesWin.NotesView;
            view.Editor.Focus();
            Settle();
            return (notesWin, view);
        }

        static void Key(Window window, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, mods);
            window.KeyReleaseQwerty(key, mods);
            Settle();
        }

        static void Type(Window window, string text)
        {
            foreach (char c in text)
            {
                if (c == '\n') Key(window, PhysicalKey.Enter);
                else window.KeyTextInput(c.ToString());
            }
            Settle();
        }

        static void Select(SongNotesView view, string what, int nth = 0)
        {
            string t = view.Editor.Text ?? "";
            int at = -1;
            for (int i = 0; i <= nth; i++) at = t.IndexOf(what, at + 1, StringComparison.Ordinal);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), $"\"{what}\" is in the editor");
            view.Editor.SelectionStart = at;
            view.Editor.SelectionEnd = at + what.Length;
        }

        static void CaretToEnd(SongNotesView view)
        {
            int end = (view.Editor.Text ?? "").Length;
            view.Editor.SelectionStart = view.Editor.SelectionEnd = end;
            view.Editor.CaretIndex = end;
        }

        static void Undo(Window window) => Key(window, PhysicalKey.Z, Cmd);

        static void Redo(Window window)
        {
            if (OperatingSystem.IsMacOS()) Key(window, PhysicalKey.Z, Cmd | RawInputModifiers.Shift);
            else Key(window, PhysicalKey.Y, Cmd);
        }

        /// <summary>Edit ▸ <paramref name="header"/>: the menu bar's entry on a Mac, the window's menu item elsewhere.</summary>
        void Edit(Window window, string header)
        {
            var menuWin = window as MainWindow ?? mainWindow!;
            if (OperatingSystem.IsMacOS())
            {
                var entry = AppMenu.Find(menuWin.MenuModel(mac: true), "Edit/" + header.Replace("_", ""));
                Assert.That(entry, Is.Not.Null, $"the Edit menu has {header}");
                Assert.That(entry!.CanRun?.Invoke() ?? true, Is.True, $"{header} is enabled");
                entry.Run();
            }
            else
            {
                var item = menuWin.GetLogicalDescendants().OfType<MenuItem>().Single(m => m.Header as string == header);
                Assert.That(item.Command!.CanExecute(null), Is.True, $"{header} is enabled");
                item.Command.Execute(null);
            }
            Settle();
        }

        void Open(Window window, string path)
        {
            var host = window as MainWindow ?? mainWindow!;
            host.Activate();
            Settle();
            SongFiles.Picker = saving => saving ? null : path;
            Key(host, PhysicalKey.O, Cmd);
            Assert.That(Core.SongCore.SongName, Is.EqualTo(path), path + " opened");
            Settle();
        }

        void SaveAs(Window window, string path)
        {
            var host = window as MainWindow ?? mainWindow!;
            if (File.Exists(path)) File.Delete(path);
            SongFiles.Picker = saving => saving ? path : null;
            Key(host, PhysicalKey.S, Cmd | RawInputModifiers.Shift);
            Assert.That(File.Exists(path), Is.True, path + " saved");
            Assert.That(Core.Modified, Is.False, "saved");
        }

        void Close(Window window)
        {
            window?.Close();
            if (mainWindow != null && !ReferenceEquals(window, mainWindow))
            {
                Core.Modified = false;
                mainWindow.Close();
                mainWindow = null;
            }
            Settle();
        }

        /// <summary>The page's blocks as text: "H2 Mix notes | P Vocal **louder** | • Bass | …".</summary>
        static string Page(SongNotesView view)
        {
            var parts = new List<string>();
            foreach (var c in view.Page.Children)
            {
                switch (c)
                {
                    case SelectableTextBlock t when t.FontWeight == FontWeight.Bold && t.FontSize > 14:
                        parts.Add("H " + Plain(t));
                        break;
                    case SelectableTextBlock t:
                        parts.Add("P " + Plain(t));
                        break;
                    case Grid g:
                        var marker = g.Children.OfType<TextBlock>().First(x => x is not SelectableTextBlock).Text;
                        parts.Add(marker + " " + Plain(g.Children.OfType<SelectableTextBlock>().Single()));
                        break;
                    case TextBlock t:
                        parts.Add("(" + t.Text + ")");
                        break;
                    default:
                        parts.Add(c.GetType().Name);
                        break;
                }
            }
            return string.Join(" | ", parts);
        }

        /// <summary>A text block's runs, with bold as **, italic as *, underline as _, links as [text](url).</summary>
        static string Plain(SelectableTextBlock t)
        {
            var sb = new StringBuilder();
            foreach (var r in t.Inlines!.OfType<Run>())
            {
                string s = r.Text == "\n" ? "/" : r.Text;
                bool link = r.Foreground is ISolidColorBrush b && b.Color == Color.FromRgb(0x6C, 0xB4, 0xFF);
                if (r.FontWeight == FontWeight.Bold && t.FontWeight != FontWeight.Bold) s = "**" + s + "**";
                if (r.FontStyle == FontStyle.Italic) s = "*" + s + "*";
                if (!link && r.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true) s = "_" + s + "_";
                if (link) s = "[" + s + "]";
                sb.Append(s);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ typing and formats

        [AvaloniaTest]
        public void TypedNotesTakeFormatsAndReadAsTheyLook()
        {
            using var restore = Studio.AfterTest(PutBack);
            var (window, view) = OpenNotes();
            try
            {
                Assert.That(Notes.Text, Is.Empty, "a new song has no notes");
                Assert.That(Page(view), Is.EqualTo("(The notes appear here as they read.)"));

                Type(window, "Mix notes");
                view.ToolButton("H").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(Notes.Text, Is.EqualTo("# Mix notes"), "H makes the line a heading");
                Assert.That(Core.Modified, Is.True, "an edit marks the song");

                CaretToEnd(view);
                Type(window, "\n\nVocal louder in the chorus");
                Select(view, "louder");
                Key(window, PhysicalKey.B, Cmd);
                Assert.That(Notes.Text, Is.EqualTo("# Mix notes\n\nVocal **louder** in the chorus"), "Ctrl/Command+B");
                Select(view, "chorus");
                Key(window, PhysicalKey.I, Cmd);
                Select(view, "Vocal");
                Key(window, PhysicalKey.U, Cmd);

                CaretToEnd(view);
                Type(window, "\nBass\nDrums");
                Select(view, "Bass\nDrums");
                view.ToolButton("•").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                CaretToEnd(view);
                Type(window, "\nReference");
                Select(view, "Reference");
                Key(window, PhysicalKey.K, Cmd);
                Assert.That(view.Editor.SelectedText, Is.EqualTo("https://"), "the address is selected, to type over");
                Type(window, "https://example.com/ref");
                CaretToEnd(view);
                Type(window, "\nThen master it\nOne more pass");
                Select(view, "Then master it\nOne more pass");
                view.ToolButton("1.").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();

                Assert.That(Notes.Text, Is.EqualTo(
                    "# Mix notes\n\n<u>Vocal</u> **louder** in the *chorus*\n- Bass\n- Drums\n[Reference](https://example.com/ref)\n1. Then master it\n2. One more pass"));
                Assert.That(Page(view), Is.EqualTo(
                    "H Mix notes | P _Vocal_ **louder** in the *chorus* | • Bass | • Drums | P [Reference] | 1. Then master it | 2. One more pass"));
                Studio.Screenshot(window, "song-notes");

                // Again takes a format off.
                Select(view, "louder");
                Key(window, PhysicalKey.B, Cmd);
                Assert.That(Notes.Text, Does.Contain("Vocal</u> louder in"), "Ctrl/Command+B again: plain");
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void EditsAreStepsOnTheSongsUndoHistory()
        {
            using var restore = Studio.AfterTest(PutBack);
            var (window, view) = OpenNotes();
            try
            {
                Type(window, "first");
                clock += TimeSpan.FromSeconds(0.5);
                Type(window, " take");
                Assert.That(Notes.Text, Is.EqualTo("first take"));
                clock += TimeSpan.FromSeconds(5);           // a pause: the next typing is a step of its own
                Type(window, " here");
                Select(view, "first");
                Key(window, PhysicalKey.B, Cmd);
                Assert.That(Notes.Text, Is.EqualTo("**first** take here"));
                Assert.That(Core.Modified, Is.True);

                Undo(window);
                Assert.That(Notes.Text, Is.EqualTo("first take here"), "Ctrl/Command+Z: the format");
                Assert.That(view.Editor.Text, Is.EqualTo("first take here"), "the editor shows it");
                Undo(window);
                Assert.That(Notes.Text, Is.EqualTo("first take"), "then the typing after the pause");
                Undo(window);
                Assert.That(Notes.Text, Is.Empty, "then the first run of typing, as one step");
                Redo(window);
                Assert.That(Notes.Text, Is.EqualTo("first take"));
                Edit(window, "_Redo");
                Assert.That(Notes.Text, Is.EqualTo("first take here"), "Edit ▸ Redo, with the editor focused");
                Edit(window, "_Undo");
                Assert.That(Notes.Text, Is.EqualTo("first take"), "Edit ▸ Undo is the song's too");

                // The steps are the song's: its history undoes them, whoever asks.
                CaretToEnd(view);
                Type(window, "!");
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(Notes.Text, Is.EqualTo("first take"), "the song's history undoes the notes");
                Assert.That(view.Editor.Text, Is.EqualTo("first take"));
                Assert.That(Core.Modified, Is.True);
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ song files

        [AvaloniaTest]
        [TestCase(".nbl")]
        public void NotesSaveWithTheSongAndOpenAgain(string extension)
        {
            using var restore = Studio.AfterTest(PutBack);
            const string notes = "# Ideas\n\nA **bold** line, *italic*, <u>under</u>, ~~gone~~ and `code`\nnext line: ü € 音\n\n- one\n  - nested\n1. first\n> quoted\n" +
                                 "[ReBuzz](https://github.com/wasteddesign/ReBuzz) <span style=\"color:#ff8000\">orange</span>";
            var (window, view) = OpenNotes();
            try
            {
                Type(window, "x");
                Notes.Write(notes);
                Settle();
                Assert.That(view.Editor.Text, Is.EqualTo(notes), "the editor follows the notes");
                string path = Path.Combine(Folder("files"), "notes" + extension);
                SaveAs(window, path);

                SongFiles.New().Wait();
                Settle();
                Assert.That(Notes.Text, Is.Empty, "a new song has none");
                Assert.That(view.Editor.Text ?? "", Is.Empty);

                Open(window, path);
                Assert.That(Notes.Text, Is.EqualTo(notes), "the same notes");
                Assert.That(view.Editor.Text, Is.EqualTo(notes));
                Assert.That(Notes.JustImported, Is.Empty, "nothing imported");
                Assert.That(view.Banner.IsVisible, Is.False);
                Assert.That(Core.Modified, Is.False, "opening isn't an edit");
                Assert.That(Page(view), Does.StartWith("H Ideas | P A **bold** line, *italic*, _under_, gone and code/next line: ü € 音 | • one | ◦ nested | 1. first"));
                Studio.Screenshot(window, "song-notes-reopened" + extension.Replace('.', '-'));
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void ASongWithoutNotesSavesNoSubsection()
        {
            using var restore = Studio.AfterTest(PutBack);
            var (window, _) = OpenNotes();
            try
            {
                Assert.That(Notes.ToXml(), Is.Null);
                string path = Path.Combine(Folder("files"), "plain.nbl");
                Core.SaveSongCopy(path);
                Open(window, path);
                Assert.That(Notes.Text, Is.Empty, "a song without notes opens without any");
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void LinksInTheNotesOpen()
        {
            using var restore = Studio.AfterTest(PutBack);
            var (window, view) = OpenNotes();
            var opened = new List<string>();
            SongNotesView.OpenLink = uri =>
            {
                opened.Add(uri.ToString());
                return true;
            };
            try
            {
                Notes.Write("Go to [ReBuzz](https://github.com/wasteddesign/ReBuzz)\nor www.example.com/notes.");
                Settle();
                window.UpdateLayout();
                Settle();
                var links = view.LinkBounds().ToList();
                Assert.That(links.Select(l => l.Url), Is.EqualTo(new[] { "https://github.com/wasteddesign/ReBuzz", "https://www.example.com/notes" }));
                foreach (var (url, bounds) in links)
                {
                    var at = view.TranslatePoint(bounds.Center, window);
                    Assert.That(at, Is.Not.Null);
                    Click(window, at!.Value);
                }
                Assert.That(opened, Is.EqualTo(new[] { "https://github.com/wasteddesign/ReBuzz", "https://www.example.com/notes" }), "a click on a link opens it");
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ the agent

        /// <summary>A tool call on the studio's agent server (the UI thread runs it meanwhile): its result.</summary>
        static JsonObject Call(string tool, JsonObject args = null)
        {
            var message = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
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
            var r = task.GetAwaiter().GetResult()!;
            Assert.That(r["error"], Is.Null, r.ToJsonString());
            return r["result"]!.AsObject();
        }

        static JsonObject Ok(string tool, JsonObject args = null)
        {
            var result = Call(tool, args);
            Assert.That(result["isError"]?.GetValue<bool>() == true, Is.False, result.ToJsonString());
            return result["structuredContent"]!.AsObject();
        }

        [AvaloniaTest]
        public void AgentsReadAndWriteTheNotes()
        {
            using var restore = Studio.AfterTest(PutBack);
            var (window, view) = OpenNotes();
            string dir = Folder("agent");
            try
            {
                var empty = Ok("song_notes_read");
                Assert.That(empty["notes"]!.GetValue<string>(), Is.Empty);
                Assert.That(empty["format"]!.GetValue<string>(), Is.EqualTo("markdown"));

                Type(window, "My idea: **big** chorus");
                Core.Modified = false;
                var appended = Ok("song_notes_write", new JsonObject { ["text"] = "## Mix notes\n- vocal 2 dB louder", ["mode"] = "append" });
                Assert.That(appended["notes"]!.GetValue<string>(), Is.EqualTo("My idea: **big** chorus\n\n## Mix notes\n- vocal 2 dB louder"));
                Assert.That(Notes.Text, Is.EqualTo(appended["notes"]!.GetValue<string>()));
                Settle();
                Assert.That(view.Editor.Text, Is.EqualTo(Notes.Text), "the tab shows what the agent wrote");
                Assert.That(Core.Modified, Is.True, "an agent's edit marks the song");
                Studio.Screenshot(window, "song-notes-agent");

                var plain = Ok("song_notes_read", new JsonObject { ["format"] = "text" });
                Assert.That(plain["notes"]!.GetValue<string>(), Is.EqualTo("My idea: big chorus\nMix notes\n• vocal 2 dB louder"));

                Ok("undo");
                Assert.That(Notes.Text, Is.EqualTo("My idea: **big** chorus"), "one undo step");
                Ok("redo");
                Ok("song_notes_write", new JsonObject { ["text"] = "Replaced" });
                Assert.That(Notes.Text, Is.EqualTo("Replaced"));
                var bad = Call("song_notes_write", new JsonObject { ["text"] = new string('x', 200_001) });
                Assert.That(bad["isError"]!.GetValue<bool>(), Is.True, "too long");
                Assert.That(Notes.Text, Is.EqualTo("Replaced"), "a refused call changes nothing");
            }
            finally
            {
                Close(window);
            }
        }
    }
}
