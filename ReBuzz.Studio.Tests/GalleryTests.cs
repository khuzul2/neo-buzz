// Fork (docs/specs/ui-gallery.md): the studio's UI gallery for reviews. Every view, menu, context menu, window and
// dialog of the Mac app that can be reached headless, with the demo song (ReBuzz/AppViews/GallerySong.cs) loaded
// where content matters, drawn at 1440×900 logical points and scale 2 (a Retina Mac), as gallery/mac-NNN-*.png with
// gallery/index-mac.md (what each shows, how a user gets there, notes on the capture). Explicit: normal runs skip it.
//
//   dotnet test ReBuzz.Studio.Tests -c Release --filter TestCategory=Gallery     (GALLERY_DIR: where to; default
//   bin/…/screenshots/gallery)
//
// The window is drawn as macOS has it: no in-window menu (the Mac's menus are in the menu bar, which headless can't
// draw: the menu shots draw the same menu model as an in-window menu instead). Dialogs, which are windows of their
// own, are drawn over the main window, centred, as macOS shows a modal window. Each shot is taken whatever the others
// did: one that fails is listed (index-mac.md, the test's output) and the rest go on; the test then fails.

using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    [Category("Gallery")]
    [Explicit("The UI gallery for reviews (docs/specs/ui-gallery.md): dotnet test ReBuzz.Studio.Tests --filter TestCategory=Gallery")]
    public partial class GalleryTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        // ------------------------------------------------------------------ the gallery

        internal const double Width = 1440, Height = 900, Scale = 2;
        const int MaxBytes = 1_500_000;

        sealed record Row(string File, string What, string How, string Size, string Song, string Notes, string Checks);

        static readonly List<Row> rows = new();
        static readonly List<string> failures = new();
        static bool installed;
        static readonly List<Window> opened = new();
        static System.Action<Window> onOpened;

        /// <summary>The file prefix and the index's platform: "mac" (the default), or GALLERY_PREFIX=win on the Windows runner (ux-overhaul.md P6c,
        /// the package workflow's studio-windows job: the same headless gallery drawn with Windows' fonts; the file names are win-NNN-*.png).</summary>
        static string Prefix => System.Environment.GetEnvironmentVariable("GALLERY_PREFIX") is { Length: > 0 } p ? p : "mac";
        static string PlatformName => Prefix == "mac" ? "Mac" : Prefix == "win" ? "Windows" : Prefix;

        static string Folder
        {
            get
            {
                string dir = System.Environment.GetEnvironmentVariable("GALLERY_DIR") ?? Path.Combine(Studio.ScreenshotFolder, "gallery");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>Every window drawn at scale 2 from when it opens; the newest window kept (dialogs).</summary>
        static void Install()
        {
            if (installed) return;
            installed = true;
            // Fork (ux-overhaul.md P4b): GALLERY_THEME=light draws every screen in the Light theme (the dark theme is the default).
            if (System.Environment.GetEnvironmentVariable("GALLERY_THEME") is { } theme && theme.Equals("light", System.StringComparison.OrdinalIgnoreCase))
                ReBuzz.Studio.Shell.Design.StudioTheme.Kind = ReBuzz.Studio.Shell.Design.AppearanceTheme.Light;
            Window.WindowOpenedEvent.AddClassHandler<Window>((w, e) =>
            {
                opened.RemoveAll(x => !x.IsVisible);
                opened.Add(w);
                w.SetRenderScaling(Scale);
                onOpened?.Invoke(w);
            }, RoutingStrategies.Direct, handledEventsToo: true);
        }

        static void Settle()
        {
            for (int i = 0; i < 2; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Lets the views' timers run (meters, play cursors, the status line) for about <paramref name="ms"/>.</summary>
        static void Wait(int ms)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms)
            {
                Thread.Sleep(15);
                Settle();
            }
        }

        /// <summary>Run just before a frame is captured: a live input keeps feeding so its meter is lit in the shot.</summary>
        static System.Action LiveBeforeCapture;

        static Bitmap Frame(TopLevel top)
        {
            foreach (var v in top.GetVisualDescendants()) v.InvalidateVisual();
            Settle();
            LiveBeforeCapture?.Invoke();
            var frame = top.CaptureRenderedFrame();
            Assert.That(frame, Is.Not.Null, "the window drew");
            return frame!;
        }

        static string SizeText(TopLevel top, Bitmap frame) =>
            $"{top.ClientSize.Width:0}×{top.ClientSize.Height:0} pt, scale {top.RenderScaling:0.#} ({frame.PixelSize.Width}×{frame.PixelSize.Height} px)";

        static void Save(Bitmap frame, string file)
        {
            string path = Path.Combine(Folder, file);
            frame.Save(path);
            if (new FileInfo(path).Length > MaxBytes)
            {
                // Over the size a review page takes well: the same picture at three quarters (never seen at 2880×1800).
                var smaller = frame.CreateScaledBitmap(new PixelSize(frame.PixelSize.Width * 3 / 4, frame.PixelSize.Height * 3 / 4), BitmapInterpolationMode.HighQuality);
                smaller.Save(path);
            }
        }

        /// <summary>What the track selector holds and where its parts are, for a shot's note (the Mac run lost its chip: said here what the layout did).</summary>
        static string DescribeSelector(MainWindow window)
        {
            window.UpdateLayout();
            var t = window.Transport.Tracks;
            var parts = ((Avalonia.Controls.Panel)t.Child).Children.Select(c => $"{c.GetType().Name}[{(c as Avalonia.Controls.TextBlock)?.Text}] {c.Bounds.Width:0}x{c.Bounds.Height:0} vis {c.IsVisible}");
            return $"Selector '{t.NameText}' / chip '{t.FollowersText}' / notice '{t.FreeText}', {t.Bounds.Width:0} wide at {t.Bounds.X:0}, visible {t.IsVisible}: {string.Join("; ", parts)}.";
        }

        static void Record(string file, string what, string how, string size, string song, string notes, string checks)
        {
            rows.RemoveAll(r => r.File == file);
            rows.Add(new Row(file, what, how, size, song, notes, checks));
            WriteIndex();
        }

        static void WriteIndex()
        {
            static string Cell(string s) => (s ?? "").Replace("|", "\\|").Replace("\n", " ");
            var sb = new StringBuilder();
            sb.AppendLine("| App | File | What it shows | How a user reaches it | Window size and scale | Song | Notes | Checks |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var r in rows.OrderBy(r => r.File, System.StringComparer.Ordinal))
                sb.AppendLine($"| {PlatformName} ({Product.Name}, headless) | {Cell(r.File)} | {Cell(r.What)} | {Cell(r.How)} | {Cell(r.Size)} | {Cell(r.Song)} | {Cell(r.Notes)} | {Cell(r.Checks)} |");
            if (failures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Not captured:");
                foreach (var f in failures) sb.AppendLine("- " + f);
            }
            if (ratchetNew.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Gallery check violations:");
                foreach (var f in ratchetNew) sb.AppendLine("- " + f);
            }
            File.WriteAllText(Path.Combine(Folder, $"index-{Prefix}.md"), sb.ToString());
        }

        const string Headless = "Headless (Avalonia.Headless, Skia): the window's content only, no macOS title bar; text in the headless fallback font, greyscale-antialiased.";

        static void Shot(TopLevel top, string id, string what, string how, string song = GallerySong.Title, string notes = null)
        {
            string file = $"{Prefix}-{id}.png";
            var frame = Frame(top);
            Save(frame, file);
            Record(file, what, how, SizeText(top, frame), song, notes ?? "", Check(id, (top, frame)));
        }

        /// <summary>A dialog (a window of its own) drawn over the main window, centred, with a shadow, as macOS shows it.</summary>
        static void DialogShot(Window main, Window dialog, string id, string what, string how, string song = GallerySong.Title, string notes = null)
        {
            string file = $"{Prefix}-{id}.png";
            var back = Frame(main);
            var front = Frame(dialog);
            string checks = Check(id, (main, back), (dialog, front));
            var size = back.PixelSize;
            using var target = new RenderTargetBitmap(size, new Vector(96, 96));
            using (var dc = target.CreateDrawingContext())
            {
                // Source rectangles in pixels: the frames are 192 dpi, and DrawImage's default source (Size, in points) would take a quarter.
                dc.DrawImage(back, new Rect(0, 0, size.Width, size.Height), new Rect(0, 0, size.Width, size.Height));
                double x = System.Math.Round((size.Width - front.PixelSize.Width) / 2.0), y = System.Math.Round((size.Height - front.PixelSize.Height) / 3.0);
                var r = new Rect(x, y, front.PixelSize.Width, front.PixelSize.Height);
                for (int i = 1; i <= 12; i++)
                    dc.DrawRectangle(new SolidColorBrush(Colors.Black, 0.035), null, r.Inflate(i * 2).Translate(new Vector(0, i)), 12 + i, 12 + i);
                dc.DrawImage(front, new Rect(0, 0, front.PixelSize.Width, front.PixelSize.Height), r);
                dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), 2), r);
            }
            Save(target, file);
            Record(file, what, how, $"{SizeText(main, back)}; dialog {SizeText(dialog, front)}", song,
                (notes == null ? "" : notes + " ") + "The dialog is its own window: drawn here over the main window, centred, with a shadow (the harness's composite; macOS adds its title bar).", checks);
        }

        static void Try(string id, System.Action shot)
        {
            // GALLERY_ONLY=059,061: only the shots whose id starts with one of these (a quick look at a new screen; unset in CI).
            if (System.Environment.GetEnvironmentVariable("GALLERY_ONLY") is { Length: > 0 } only && !only.Split(',').Any(p => id.StartsWith(p))) return;
            try
            {
                shot();
            }
            catch (System.Exception e)
            {
                string why = $"{Prefix}-{id}: {e.GetType().Name}: {e.Message.Split('\n')[0]}";
                failures.Add(why);
                TestContext.Out.WriteLine("[gallery] not captured: " + why + "\n" + e.StackTrace);
                WriteIndex();
            }
            finally
            {
                foreach (var w in Popups().ToList()) w.Close();
                CloseMenus();
                ResetViewState();
                Settle();
            }
        }

        /// <summary>
        /// What a shot typed or opened must not show in the next (mac-341 showed the device view's search still holding "cutoff"): the device
        /// view's search and the browser's search are emptied after every shot, whether it was taken or failed.
        /// </summary>
        static void ResetViewState()
        {
            foreach (var w in mains.OfType<MainWindow>().ToList())
            {
                try
                {
                    if (w.Detail?.DevicePage is ReBuzz.Studio.Views.Device.DeviceDock { Page: { } page } && page.Parameters.Query.Length > 0) page.Parameters.Query = "";
                    if (w.Browser?.Search is { } search && (search.Text ?? "").Length > 0) search.Text = "";
                }
                catch (System.Exception e)
                {
                    TestContext.Out.WriteLine("[gallery] view state not reset: " + e.Message);
                }
            }
        }

        /// <summary>Runs shots with the song's clip and track colours at "none" (what P3h gives the machine's identity colour), then puts them back.</summary>
        static void WithMachineColours(System.Action shots)
        {
            var layout = Core.SessionLayout;
            var doc = layout.Ensure();
            var clips = Core.SongCore.Machines.SelectMany(m => m.Clips).ToList();
            var colours = clips.ToDictionary(p => p, p => ReBuzz.Core.Session.ClipColors.Get(p));
            var tracks = Enumerable.Range(0, doc.Tracks.Count).Select(t => doc.Tracks[t].ColorIndex).ToList();
            foreach (var p in clips) layout.SetClipColor(p, -1);
            for (int t = 0; t < tracks.Count; t++) layout.SetTrackColor(t, -1);
            Settle();
            try
            {
                shots();
            }
            finally
            {
                foreach (var (p, c) in colours) layout.SetClipColor(p, c);
                for (int t = 0; t < tracks.Count; t++) layout.SetTrackColor(t, tracks[t]);
                Settle();
            }
        }

        static List<Window> mains = new();

        /// <summary>Dialogs and tool windows a shot left open (not main windows or Preferences).</summary>
        static IEnumerable<Window> Popups() => opened.Where(w => w.IsVisible && w is not MainWindow && w is not PreferencesWindow).ToList();

        /// <summary>
        /// A dialog that <paramref name="trigger"/> opens, drawn over <paramref name="main"/> as soon as it opens and then
        /// closed (Cancel): from inside the dialog's own modal frame where it has one (the engine's questions wait in one).
        /// </summary>
        static void DialogOnOpen(Window main, System.Action trigger, string id, string what, string how, string song = GallerySong.Title, string notes = null)
        {
            System.Exception error = null;
            bool done = false;
            onOpened = w =>
            {
                onOpened = null;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        CloseMenus();           // the menu that opened it has gone by the time a user sees the dialog
                        Settle();
                        DialogShot(main, w, id, what, how, song, notes);
                    }
                    catch (System.Exception e)
                    {
                        error = e;
                    }
                    finally
                    {
                        w.Close();
                        done = true;
                    }
                }, DispatcherPriority.Background);
            };
            try
            {
                trigger();
                for (int i = 0; i < 40 && !done; i++) Settle();
            }
            finally
            {
                onOpened = null;
            }
            if (error != null) throw error;
            if (!done) throw new AssertionException("the dialog didn't open");
        }

        static readonly List<ContextMenu> menus = new();

        static void CloseMenus()
        {
            foreach (var m in menus) m.Close();
            menus.Clear();
            foreach (var w in mains) foreach (var mi in w.GetVisualDescendants().OfType<MenuItem>().Where(i => i.IsSubMenuOpen)) mi.Close();
        }

        /// <summary>Closes every menu still open on the main windows, those of buttons too (their menus are not in <see cref="menus"/>).</summary>
        static void CloseAllPopups()
        {
            CloseMenus();
            foreach (var w in mains)
            {
                var layer = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(w);
                if (layer == null) continue;
                foreach (var cm in layer.GetVisualDescendants().OfType<MenuItem>().Select(i => i.FindAncestorOfType<ContextMenu>()).Where(c => c != null).Distinct().ToList()) cm!.Close();
            }
            Settle();
        }

        static int failuresBefore;

        /// <summary>At a test's start: its failures are the ones listed after this.</summary>
        static void BeforeAll()
        {
            failuresBefore = failures.Count;
            ratchetBefore = ratchetNew.Count;
        }

        static void AfterAll()
        {
            WriteIndex();
            TestContext.Out.WriteLine($"[gallery] {rows.Count} shots in {Folder}");
            var mine = failures.Skip(failuresBefore).ToList();
            if (mine.Count > 0) Assert.Fail($"{mine.Count} shot(s) not captured:\n" + string.Join("\n", mine));
            var fresh = ratchetNew.Skip(ratchetBefore).ToList();
            if (fresh.Count > 0) Assert.Fail($"{fresh.Count} gallery check violation(s) (trimmed text, the default accent pixel):\n" + string.Join("\n", fresh));
        }

        // ------------------------------------------------------------------ the main window and the song

        static WorkManager work;
        static readonly float[] buffer = new float[512];

        /// <summary>Renders whole ticks offline (no audio device here), as the audio thread would.</summary>
        static void RunTicks(int ticks)
        {
            work = Studio.Live(work, () => new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            for (int i = 0; i < ticks; i++)
            {
                var mi = ReBuzzCore.masterInfo;
                int frames = System.Math.Max(1, mi.SamplesPerTick - mi.PosInTick);
                while (frames > 0)
                {
                    int n = System.Math.Min(frames, buffer.Length / 2);
                    lock (ReBuzzCore.AudioLock) work.MainAudioFillBuffer(buffer, 0, n * 2);
                    frames -= n;
                }
            }
            Dispatcher.UIThread.RunJobs();
        }

        static string SongFolder
        {
            get
            {
                string dir = TestTemp.Path("rebuzz-gallery-" + System.Environment.ProcessId);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>A task's result, the dispatcher running meanwhile (a blocking wait could deadlock on the UI thread); up to a minute.</summary>
        static T Await<T>(System.Threading.Tasks.Task<T> task)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && clock.Elapsed.TotalSeconds < 60)
            {
                Thread.Sleep(10);
                Settle();
            }
            Assert.That(task.IsCompleted, Is.True, "it finished within a minute");
            return task.Result;
        }

        static void NewSong()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Recording = false;
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Settle();
            Dialogs.Responder = null;
        }

        /// <summary>
        /// The demo song, built in a new song and saved as "Night Drive.nbl" (the title names it). Not opened again: the
        /// notes moved onto the note lanes show in the Clip View as they are written (they showed only once the song was
        /// opened again before; ui-gallery.md).
        /// </summary>
        static GallerySong.Song LoadDemo()
        {
            NewSong();
            var built = GallerySong.Build(Core);
            foreach (var p in built.Problems) TestContext.Out.WriteLine("[gallery] demo song: " + p);
            string path = Path.Combine(SongFolder, GallerySong.Title + ".nbl");
            SongFiles.Picker = _ => path;
            try
            {
                Assert.That(Await(SongFiles.SaveAs()), Is.True, "the demo song saved");
            }
            finally
            {
                SongFiles.Picker = null;
            }
            Core.Modified = false;
            File.Copy(path, Path.Combine(Folder, GallerySong.Title + ".nbl"), true);      // beside the pictures (the Mac job opens it in the app)
            Settle();
            return GallerySong.Find(Core);
        }

        /// <summary>The main window at 1440×900, scale 2, as on a Mac: no in-window menu (the menu bar has it).</summary>
        static MainWindow Open(string view = "Machines")
        {
            Install();
            var window = new MainWindow(Studio.Host) { Width = Width, Height = Height };
            window.Show();
            window.SetRenderScaling(Scale);
            if (window.WindowMenu != null) window.WindowMenu.IsVisible = false;
            mains.Add(window);
            Settle();
            window.ShowView(view);
            Settle();
            window.RefreshNow();
            return window;
        }

        static void Close(MainWindow window)
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            foreach (var w in Popups().ToList()) w.Close();
            PreferencesWindow.Current?.Close();
            window.Close();
            mains.Remove(window);
            Settle();
            Dialogs.Responder = null;
            Dialogs.TextResponder = null;
        }

        /// <summary>Whether the machine's DLL has a GUI factory, which is what an editor window is made from. Asked of a machine: the entries of
        /// Core.MachineDLLs are not the DLLs machines use, and their factory is always null (UX62).</summary>
        static bool HasEditorWindow(MachineCore machine)
        {
            try { return machine?.DLL?.GUIFactory != null; }
            catch { return false; }
        }

        static T Tab<T>(MainWindow window, string title) where T : class =>
            window.Tabs.Items.OfType<TabItem>().First(t => (string)t.Header == title).Content as T;

        static void Click(TopLevel top, Point p, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None)
        {
            top.MouseMove(p, mods);
            top.MouseDown(p, button, mods);
            top.MouseUp(p, button, mods);
            Settle();
        }

        static Point Centre(Control c, TopLevel top, double fx = 0.5, double fy = 0.5)
        {
            top.UpdateLayout();
            // Fork (AUD2 CR12, UI-21): a control that is not in the window's tree (a stale one, or its view not shown) has no point in it: say which, not "Nullable object must have a value".
            var point = c.TranslatePoint(new Point(c.Bounds.Width * fx, c.Bounds.Height * fy), top);
            if (point == null)
                throw new System.InvalidOperationException($"{c.GetType().Name} '{c.Name}' is not in the window's visual tree (visible {c.IsVisible}, in a window {TopLevel.GetTopLevel(c) != null}, bounds {c.Bounds}): the view it is in was not shown, or the control is a stale one.");
            return point.Value;
        }

        static void Key(TopLevel top, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
        {
            top.KeyPressQwerty(key, mods);
            top.KeyReleaseQwerty(key, mods);
            Settle();
        }

        /// <summary>Hovers a menu item (its submenu opens), as the pointer would.</summary>
        static void Hover(MenuItem item)
        {
            var top = TopLevel.GetTopLevel(item)!;
            top.UpdateLayout();
            var p = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
            top.MouseMove(p);
            Settle();
            if (item.ItemCount > 0 && !item.IsSubMenuOpen) item.IsSubMenuOpen = true;
            Settle();
        }

        static MenuItem ItemOf(ItemsControl menu, string header) =>
            menu.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Tag as string ?? i.Header as string) == header || i.Header as string == header)
            ?? throw new AssertionException($"no item {header} (there are {string.Join(", ", menu.Items.OfType<MenuItem>().Select(i => i.Header))})");

        static Window WaitForWindow(System.Func<Window, bool> which)
        {
            for (int i = 0; i < 20; i++)
            {
                Settle();
                var w = opened.LastOrDefault(x => x.IsVisible && which(x));
                if (w != null) return w;
            }
            throw new AssertionException("the window didn't open");
        }

        /// <summary>The clip grid focused and its cursor on the first note lane (Tab), which scrolls the lanes into view.</summary>
        static void ToNotes(MainWindow window)
        {
            dynamic view = ClipView.Page.EditorControl;
            ((Control)view.TrackerGrid.Body).Focus();
            Settle();
            Key(window, PhysicalKey.Tab);
            Wait(100);
        }

        // ------------------------------------------------------------------ 0xx: start, views, transport

        [AvaloniaTest, Order(1)]
        public void Views()
        {
            BeforeAll();
            using var restore = Studio.AfterTest(() => { SessionCore.Timestamp = System.Diagnostics.Stopwatch.GetTimestamp; Core.ExecuteCommand(BuzzCommand.Stop); Core.Recording = false; });
            NewSong();
            var window = Open();
            try
            {
                StartShots(window);
            }
            finally
            {
                Close(window);
            }

            var demo = LoadDemo();
            window = Open();
            SessionCore.Timestamp = () => 1_000_000;
            try
            {
                var machines = Tab<MachineView>(window, "Machines");
                MachinesShots(window, demo, machines);
                DeviceDockShots(window, demo);
                MachinesWiresShots(window, demo, machines);
                MixerShots(window);
                MidiShots(window, demo);
                ArrangementShots(window);
                SessionShots(window);
                var session = Tab<SessionView>(window, "Session");
                SessionMoreShots(window, session);
                ExportShots(window);
                SessionColourShots(window);
                ArrangementColourShots(window);
                MachinesMeterShots(window, demo);
                TopBarMeterShots(window);
                SessionClipShots(window, demo, session);
                TrackerShots(window, demo);
                TrackerMenuShots(window);
                RollShots(window, demo);
                NotesShots(window);
                TransportShots(window);
            }
            finally
            {
                Core.ExecuteCommand(BuzzCommand.Stop);
                Close(window);
            }
            AfterAll();
        }

        // ------------------------------------------------------------------ 2xx: context menus

        [AvaloniaTest, Order(3)]
        public void ContextMenus()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open("Machines");
            try
            {
                MachineMenuShots(window, demo);
                ArrangementMenuShots(window);
                SessionMenuShots(window);
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        // ------------------------------------------------------------------ 3xx: windows and dialogs

        [AvaloniaTest, Order(4)]
        public void WindowsAndDialogs()
        {
            BeforeAll();
            using var restore = Studio.AfterTest(() =>
            {
                AudioPage.OutputSource = null;
                AudioPage.InputSource = null;
                AudioPage.ReopenHook = null;
                Dialogs.Responder = null;
                Dialogs.TextResponder = null;
                ArrangementInsertDialog.Responder = null;
            });
            var demo = LoadDemo();
            var window = Open("Machines");
            try
            {
                PreferencesShots();
                HelpDialogShots(window);
                ToolShots(window);
                SongDialogShots(window, demo);
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }

        // ------------------------------------------------------------------ 4xx: machine windows

        [AvaloniaTest, Order(5)]
        public void MachineWindows()
        {
            BeforeAll();
            var demo = LoadDemo();
            var window = Open("Machines");
            var made = new List<MachineCore>();
            // The machine windows on the Mac the gallery draws (1440 × 900 pt, less its 25 pt menu bar): the headless
            // platform's screen is 1920 × 1280, and it cuts windows off at 1080. They keep inside the work area and scroll.
            var workArea = MachineWindowFit.WorkArea;
            MachineWindowFit.WorkArea = _ => new Size(Width, Height - 25);
            try
            {
                AutoEditors(demo, made);
                NeoTuneShots(made);
                NeoPatchShots(made);
                SyncShots(made);
                NeoPatchSyncShots(made);
                NeoFilterShots(made);
                ModulationMatrixShots();
                SamplesViewShots();
                NeoPolyShots(demo, made);
                NeoFm6Shots(demo, made);
                NeoDrumsShots(demo, made);
                FxAmountMixShots(made);
                ParameterWindowShots(demo);
                ParameterMenuShots(demo);
                DevicePanelShots(made);
                NeoOrganShots(made);
                NeoRandomShots(made);
                NeoFollowShots(made);
                NeoArpShots(made);
                NeoPulseShots(made);
                NeoMutateShots(made);
                NeoHarmonyShots(made);
                NeoMalletShots(made);
                NeoKeysShots(made);
                NeoEnvelopeShots(made);
                NeoGrainShots(made);
                NeoMalletResonatorShots(made);
                NeoGrainLiveShots(made);
                NeoLoFiShots(made);
                NeoChipShots(made);
                NeoDelayShots(made);
                NeoChordShots(made);
                NeoNotesShots(made);
                NeoLooperShots(made);
                NeoGrooveShots(made);
                NeoChopShots(made);
                NeoPrismShots(made);
                NeoStepShots(made);
                NeoChopSyncShots(made);
                NeoChipSyncShots(made);
                NeoPrismSyncShots(made);
                DyeEssenceSyncShots(made);
                NeoShiftShots(made);
                NeoSpaceShots(made);
                NeoVocoderShots(made);
                NeoAmpShots(made);
                NeoSplitShots(made);
                DeviceListShots();
                DeviceKnobMenuShots();
                DeviceEditShots();
                PresetsDialogShots();
                InspectorShots();
                NeoPolyKeyboardShots(demo);
            }
            finally
            {
                MachineWindowFit.WorkArea = workArea;
                foreach (var m in made) Core.UiHost.ReleaseMachine(m);
                Close(window);
            }
            AfterAll();
        }

    }
}
