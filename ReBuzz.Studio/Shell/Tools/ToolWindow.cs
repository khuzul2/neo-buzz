// Fork (docs/specs/ux-overhaul.md P6b): the base of the studio's small tool windows (CPU monitor, Signal Analysis, Hard Disk Recorder,
// debug console, MIDI bindings, Song Properties): one window per tool, shown or brought to the front, on the tokens (Light and Dark),
// with a timer and engine subscriptions that exist only while the window is open (Attach when it opens, Detach when it closes), so a
// closed window holds nothing (WindowLifetimeTests' rule). Position and size are remembered like the main window's.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;

namespace ReBuzz.Studio.Shell.Tools
{
    /// <summary>
    /// Shared studio shortcuts for secondary windows (tool windows and floating editors): Space plays and stops,
    /// Undo/Redo reach the song's history, Save writes the song, Cmd/Ctrl+W closes the window, and Edit commands
    /// reach an <see cref="IStudioEditTarget"/> (with macOS NativeMenu items so the system menu bar routes them too).
    /// </summary>
    internal static class StudioWindowShortcuts
    {
        public static void Attach(Window window, Func<ReBuzzCore> coreOf, Func<IStudioEditTarget> editTarget = null)
        {
            if (window == null || coreOf == null) return;
            _ = new TransportKeys(window, coreOf, () => false);

            bool TypingInUndoableBox()
            {
                var el = window.FocusManager?.GetFocusedElement() as Visual;
                for (var v = el; v != null; v = v.GetVisualParent())
                    if (v is TextBox tb) return tb.IsUndoEnabled;
                return false;
            }

            bool TypingInAnyBox()
            {
                var el = window.FocusManager?.GetFocusedElement() as Visual;
                for (var v = el; v != null; v = v.GetVisualParent())
                    if (v is TextBox) return true;
                return false;
            }

            void DoUndo()
            {
                if (TypingInUndoableBox()) return;
                if (editTarget?.Invoke()?.Undo() == true) return;
                var stack = coreOf()?.SongCore?.ActionStack;
                if (stack?.CanUndo == true) stack.Undo();
            }

            void DoRedo()
            {
                if (TypingInUndoableBox()) return;
                if (editTarget?.Invoke()?.Redo() == true) return;
                var stack = coreOf()?.SongCore?.ActionStack;
                if (stack?.CanRedo == true) stack.Redo();
            }

            bool CanUndo() => !TypingInUndoableBox() && (coreOf()?.SongCore?.ActionStack?.CanUndo == true);
            bool CanRedo() => !TypingInUndoableBox() && (coreOf()?.SongCore?.ActionStack?.CanRedo == true);

            void Bind(string id, Action run, Func<bool> can = null)
            {
                var cmd = new Command(run, can);
                foreach (var g in StudioKeymap.Get(id).Gestures())
                    window.KeyBindings.Add(new KeyBinding { Gesture = g, Command = cmd });
            }

            Bind("file.save", () => _ = SongFiles.Save());
            Bind("file.saveas", () => _ = SongFiles.SaveAs());
            Bind("file.close", window.Close);
            Bind("edit.undo", DoUndo, CanUndo);
            Bind("edit.redo", DoRedo, CanRedo);

            void BindEdit(string id, Func<IStudioEditTarget, bool> run) =>
                Bind(id, () => { if (!TypingInAnyBox() && editTarget?.Invoke() is { } t) run(t); }, () => !TypingInAnyBox() && editTarget?.Invoke() != null);

            BindEdit("edit.cut", t => t.Cut());
            BindEdit("edit.copy", t => t.Copy());
            BindEdit("edit.paste", t => t.Paste());
            BindEdit("edit.delete", t => t.Delete());
            BindEdit("edit.duplicate", t => t.Duplicate());
            BindEdit("edit.selectall", t => t.SelectAll());
            BindEdit("edit.deselect", t => t.DeselectAll());

            if (OperatingSystem.IsMacOS())
            {
                var file = new List<MenuEntry>
                {
                    new MenuEntry { Header = StudioKeymap.Get("file.save").Title, Gesture = StudioKeymap.Get("file.save").Gesture(true), Run = () => _ = SongFiles.Save() },
                    new MenuEntry { Header = "_Close Window", Gesture = StudioKeymap.Get("file.close").Gesture(true), Run = window.Close },
                };
                var edit = new List<MenuEntry>
                {
                    new MenuEntry { Header = StudioKeymap.Get("edit.undo").Title, Gesture = StudioKeymap.Get("edit.undo").Gesture(true), Run = DoUndo, CanRun = CanUndo },
                    new MenuEntry { Header = StudioKeymap.Get("edit.redo").Title, Gesture = StudioKeymap.Get("edit.redo").Gesture(true), Run = DoRedo, CanRun = CanRedo },
                    MenuEntry.Separator,
                    new MenuEntry { Header = StudioKeymap.Get("edit.cut").Title, Gesture = StudioKeymap.Get("edit.cut").Gesture(true), Run = () => { if (!TypingInAnyBox()) editTarget?.Invoke()?.Cut(); } },
                    new MenuEntry { Header = StudioKeymap.Get("edit.copy").Title, Gesture = StudioKeymap.Get("edit.copy").Gesture(true), Run = () => { if (!TypingInAnyBox()) editTarget?.Invoke()?.Copy(); } },
                    new MenuEntry { Header = StudioKeymap.Get("edit.paste").Title, Gesture = StudioKeymap.Get("edit.paste").Gesture(true), Run = () => { if (!TypingInAnyBox()) editTarget?.Invoke()?.Paste(); } },
                    new MenuEntry { Header = StudioKeymap.Get("edit.delete").Title, Gesture = StudioKeymap.Get("edit.delete").Gesture(true), Run = () => { if (!TypingInAnyBox()) editTarget?.Invoke()?.Delete(); } },
                    new MenuEntry { Header = StudioKeymap.Get("edit.selectall").Title, Gesture = StudioKeymap.Get("edit.selectall").Gesture(true), Run = () => { if (!TypingInAnyBox()) editTarget?.Invoke()?.SelectAll(); } },
                };
                NativeMenu.SetMenu(window, AppMenu.ToNativeMenu(new[]
                {
                    new MenuEntry { Header = "_File", Items = () => file },
                    new MenuEntry { Header = "_Edit", Items = () => edit },
                }));
            }
        }
    }

    internal abstract class ToolWindow : Window
    {
        readonly DispatcherTimer timer;
        readonly string placement;

        protected ToolWindow(StudioHost host, string title, string placement, double width, double height, int refreshMs = 0)
        {
            Host = host;
            this.placement = placement;
            Title = title;
            Width = width;
            Height = height;
            MinWidth = 280;
            MinHeight = 160;
            ShowInTaskbar = false;
            Background = StudioTokens.SurfaceBaseBrush;
            StudioWindowShortcuts.Attach(this, () => Core, () => EditTarget);
            if (refreshMs > 0) timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(refreshMs) };
            if (host?.Registry != null) WindowBounds.Restore(this, host.Registry, placement);
            Opened += (s, e) =>
            {
                Attach();
                if (timer != null)
                {
                    timer.Tick += OnTick;
                    timer.Start();
                }
                Tick();
            };
            Closed += (s, e) =>
            {
                if (timer != null)
                {
                    timer.Stop();
                    timer.Tick -= OnTick;
                }
                Detach();
            };
        }

        void OnTick(object sender, EventArgs e) => Tick();

        protected StudioHost Host { get; }
        protected ReBuzzCore Core => Host?.Core;
        protected virtual IStudioEditTarget EditTarget => Content as IStudioEditTarget;

        /// <summary>The engine subscriptions, made when the window opens.</summary>
        protected virtual void Attach() { }

        /// <summary>…and let go when it closes.</summary>
        protected virtual void Detach() { }

        /// <summary>One refresh, on the UI thread (the timer's, or a test's).</summary>
        internal virtual void Tick() { }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel && Host?.Registry != null) WindowBounds.Save(this, Host.Registry, placement);
        }

        // ---- the pieces every tool window is made of

        protected static TextBlock Label(string text, bool secondary = false, double size = 0) => new TextBlock
        {
            Text = text,
            Foreground = secondary ? StudioTokens.TextSecondaryBrush : StudioTokens.TextPrimaryBrush,
            FontSize = size > 0 ? size : StudioTokens.FontBody,
            VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>Shows <paramref name="w"/> over <paramref name="owner"/> (or alone).</summary>
        protected static void ShowOver(ToolWindow w, Window owner)
        {
            if (owner != null) w.Show(owner);
            else w.Show();
        }
    }
}
