// Fork (UI gallery review, then the user's "machine windows are not resizable"; AUD3-05): a machine window (a machine's GUI,
// its manifest editor) is a fixed size: CanResize = false, sized to its content, so a
// resize never leaves the UI unresponsive. It is never larger than the screen's work area, though: Neo FM6's, Neo
// Poly's and Neo Wave's editors are 942-1000 pt tall, and on a laptop their bottoms were out of reach. A GUI of a
// fixed layout (the Neo editors, the manifest editor) sits in a scroll viewer (NeoBuzz.Editor.MachineKeyboardFrame,
// above the machine keyboard where the machine has one), so where the window is clamped to the work area it keeps
// its layout and scrolls inside it. The clamp is checked again when the window opens, moves to another screen,
// the UI scale changes, or the child's desired height changes (toggling the attached piano keyboard or variable-height pages).

using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace ReBuzz.Studio.Platform
{
    // Inside the namespace: the engine's ReBuzz.Control namespace would hide Avalonia's Control.
    using Control = Avalonia.Controls.Control;

    internal static class MachineWindowFit
    {
        /// <summary>The room a window's frame takes around its content (title bar, borders), kept out of the work area.</summary>
        public const double FrameWidth = 16, FrameHeight = 40;

        sealed class FitWatch
        {
            public bool Hooked;
            public bool Applying;
            public bool Posted;
            public Size LastObserved = new Size(-1, -1);
            public NeoBuzz.Editor.MachineKeyboard HookedKeyboard;
        }

        static readonly ConditionalWeakTable<Window, FitWatch> watched = new();

        /// <summary>
        /// The work area a window is kept inside, in device-independent pixels: its screen's, less the dock or task
        /// bar; null when the platform doesn't say (no clamp). Tests set a screen of their own.
        /// </summary>
        public static Func<Window, Size?> WorkArea { get; set; } = ScreenWorkArea;

        static Size? ScreenWorkArea(Window window)
        {
            try
            {
                var screens = window.Screens;
                var screen = screens?.ScreenFromWindow(window) ?? screens?.Primary;
                if (screen == null || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0) return null;
                double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
                return new Size(screen.WorkingArea.Width / scaling, screen.WorkingArea.Height / scaling);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// A machine's window: a fixed size (not resizable, no zoom or maximize), sized to its content and kept inside
        /// the work area, the content scrolling where it is larger.
        /// </summary>
        public static void Fix(Window window)
        {
            window.CanResize = false;
            window.CanMaximize = false;
            window.SizeToContent = SizeToContent.WidthAndHeight;
            Watch(window);
        }

        /// <summary>
        /// Keeps <paramref name="window"/> inside the work area (now, and when it opens, moves to another screen or its
        /// scale changes) and leaves it resizable: smaller, its content scrolls; larger, up to the work area.
        /// </summary>
        public static void Clamp(Window window)
        {
            window.CanResize = true;
            Watch(window);
        }

        static void Watch(Window window)
        {
            var state = watched.GetValue(window, _ => new FitWatch());
            HookKeyboard(window, state);
            ApplyCore(window, state);
            if (state.Hooked) return;
            state.Hooked = true;
            window.Opened += (s, e) => { HookKeyboard(window, state); ApplyCore(window, state); };
            window.PositionChanged += (s, e) => ApplyCore(window, state);
            window.ScalingChanged += (s, e) => ApplyCore(window, state);
            window.LayoutUpdated += (s, e) => OnLayoutUpdated(window, state);
        }

        static void HookKeyboard(Window window, FitWatch state)
        {
            var kb = NeoBuzz.Editor.MachineKeyboardFrame.Of(window?.Content);
            if (kb == null || ReferenceEquals(kb, state.HookedKeyboard)) return;
            state.HookedKeyboard = kb;
            kb.HeightChanged += _ => ScheduleApply(window, state);
        }

        static void OnLayoutUpdated(Window window, FitWatch state)
        {
            if (state.Applying || state.Posted || window?.Content is not Control content) return;
            HookKeyboard(window, state);
            if (window.CanResize)
            {
                if (!double.IsInfinity(window.MaxHeight) && !double.IsNaN(window.Height) && window.Height > window.MaxHeight + 0.5)
                    ScheduleApply(window, state);
                return;
            }
            var observed = ReadObservedDesiredSize(content);
            if (observed.Width <= 0 && observed.Height <= 0) return;
            bool changed = Math.Abs(observed.Width - state.LastObserved.Width) > 0.5 || Math.Abs(observed.Height - state.LastObserved.Height) > 0.5;
            if (!changed) return;
            state.LastObserved = observed;
            bool needRefit = window.SizeToContent == SizeToContent.WidthAndHeight
                ? (!double.IsInfinity(window.MaxWidth) && observed.Width > window.MaxWidth + 0.5) || (!double.IsInfinity(window.MaxHeight) && observed.Height > window.MaxHeight + 0.5)
                : true;
            if (needRefit) ScheduleApply(window, state);
        }

        static void ScheduleApply(Window window, FitWatch state)
        {
            if (state.Posted) return;
            state.Posted = true;
            Dispatcher.UIThread.Post(() =>
            {
                state.Posted = false;
                if (window.IsVisible) ApplyCore(window, state);
            }, DispatcherPriority.Background);
        }

        /// <summary>Reads the already-computed desired size without calling Measure inside LayoutUpdated.</summary>
        static Size ReadObservedDesiredSize(Control content)
        {
            if (NeoBuzz.Editor.MachineKeyboardFrame.TopOf(content) is ScrollViewer sv && sv.Content is Control inner)
            {
                var kb = NeoBuzz.Editor.MachineKeyboardFrame.Of(content) as Control;
                double w = Math.Max(inner.DesiredSize.Width, kb?.DesiredSize.Width ?? 0);
                double h = inner.DesiredSize.Height + (kb?.DesiredSize.Height ?? 0);
                return new Size(w, h);
            }
            double cw = !double.IsNaN(content.Width) ? content.Width : content.DesiredSize.Width;
            double ch = !double.IsNaN(content.Height) ? content.Height : content.DesiredSize.Height;
            return new Size(cw, ch);
        }

        static Size MeasureUnconstrained(Control content)
        {
            if (NeoBuzz.Editor.MachineKeyboardFrame.TopOf(content) is ScrollViewer sv && sv.Content is Control inner)
            {
                inner.Measure(Size.Infinity);
                var kb = NeoBuzz.Editor.MachineKeyboardFrame.Of(content) as Control;
                if (kb != null) kb.Measure(new Size(Math.Max(1, inner.DesiredSize.Width), double.PositiveInfinity));
                return new Size(
                    Math.Max(inner.DesiredSize.Width, kb?.DesiredSize.Width ?? 0),
                    inner.DesiredSize.Height + (kb?.DesiredSize.Height ?? 0));
            }
            content.Measure(Size.Infinity);
            return content.DesiredSize;
        }

        /// <summary>
        /// Sets the window's largest size from the work area. A fixed window is sized to its content again: where the
        /// content fits it sizes to it (so a larger screen or collapsing a section/keyboard gives it back its exact size);
        /// where it doesn't, it takes the work area and the content scrolls inside.
        /// </summary>
        public static void Apply(Window window)
        {
            if (window == null) return;
            var state = watched.GetValue(window, _ => new FitWatch());
            ApplyCore(window, state);
        }

        static void ApplyCore(Window window, FitWatch state)
        {
            if (state.Applying) return;
            var area = WorkArea?.Invoke(window);
            if (area is not Size a) return;
            state.Applying = true;
            try
            {
                double maxW = Math.Max(240, a.Width - FrameWidth);
                double maxH = Math.Max(160, a.Height - FrameHeight);
                if (Math.Abs(window.MaxWidth - maxW) > 0.5) window.MaxWidth = maxW;
                if (Math.Abs(window.MaxHeight - maxH) > 0.5) window.MaxHeight = maxH;
                if (window.CanResize)
                {
                    if (!double.IsNaN(window.Width) && window.Width > maxW + 0.5) window.Width = maxW;
                    if (!double.IsNaN(window.Height) && window.Height > maxH + 0.5) window.Height = maxH;
                    return;
                }
                if (window.Content is not Control content) return;
                var want = MeasureUnconstrained(content);
                state.LastObserved = want;
                if (want.Width <= maxW + 0.5 && want.Height <= maxH + 0.5)
                {
                    if (window.SizeToContent != SizeToContent.WidthAndHeight || !double.IsNaN(window.Width) || !double.IsNaN(window.Height))
                    {
                        window.ClearValue(Layoutable.WidthProperty);
                        window.ClearValue(Layoutable.HeightProperty);
                        window.SizeToContent = SizeToContent.WidthAndHeight;
                    }
                    return;
                }
                double targetW = Math.Min(want.Width, maxW);
                double targetH = Math.Min(want.Height, maxH);
                if (window.SizeToContent != SizeToContent.Manual) window.SizeToContent = SizeToContent.Manual;
                if (double.IsNaN(window.Width) || Math.Abs(window.Width - targetW) > 0.5) window.Width = targetW;
                if (double.IsNaN(window.Height) || Math.Abs(window.Height - targetH) > 0.5) window.Height = targetH;
            }
            finally
            {
                state.Applying = false;
            }
        }
    }
}
