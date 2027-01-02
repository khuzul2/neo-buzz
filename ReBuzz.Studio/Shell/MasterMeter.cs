// Fork (docs/specs/machine-safety.md §3.3): the transport's master meter. Two peak bars of what goes
// to the audio device, measured before the safety limiter (SafeMaster); the clip indicator, red with
// the highest over ("+3.2 dB") once the signal went above the clip threshold, latched until clicked;
// and a "limiting" lamp, lit while the safety limiter turns the
// output down. Fork (ux-overhaul.md P3g, decision 81): the bars have a scale, -60 to 0 dB with its numbers under them, and the meter
// refreshes itself thirty times a second while shown (the peaks fall at 60 dB a second whatever the rate).

using ReBuzz.Studio.Shell.Design;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReBuzz.Core;

namespace ReBuzz.Studio.Shell
{
    using Control = Avalonia.Controls.Control;

    internal sealed class MasterMeter : StackPanel
    {
        public static readonly IBrush ClipBrush = StudioTokens.RecordBrush;
        static readonly IBrush LimitBrush = StudioTokens.WarningBrush;
        static readonly IBrush Off = StudioTokens.SurfaceBorderBrush;
        static readonly IBrush OffText = StudioTokens.TextSecondaryBrush;

        readonly Func<ReBuzzCore> core;
        readonly Bars bars = new Bars { Width = WideBars, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        readonly Button clip = new Button { MinWidth = 58, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<Visual> watchedAncestors = new();
        bool attached;
        bool hasPolled;
        double lastSeconds;
        bool lampsInitialized;
        string shownOver;
        bool shownLimiting, shownLimiterOn;
        readonly Border limit = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Stretch };
        // #368: the safety limiter is a line under the clip light: green while it is on, amber while it is turning the output down, grey when off. Its
        // tooltip, which the hint line shows, says it in words.
        const double WideBars = 120, NarrowBars = 90, TightBars = 60;

        public MasterMeter(Func<ReBuzzCore> core)
        {
            this.core = core;
            Orientation = Orientation.Horizontal;
            Spacing = 4;
            ToolTip.SetTip(bars, "The master, before the safety limiter on the audio output");
            ToolTip.SetTip(clip, "Clip indicator: the highest peak above the clip threshold, before the safety limiter. Click to clear it.");
            Avalonia.Automation.AutomationProperties.SetName(clip, "Clip indicator");
            clip.Click += (s, e) => Clear();
            timer.Tick += (s, e) => RefreshFromTimer();
            Children.Add(bars);
            Children.Add(new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { clip, limit } });
            Show("", false);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            attached = true;
            lastSeconds = clock.Elapsed.TotalSeconds;
            WatchAncestors();
            UpdateTimer();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            UnwatchAncestors();
            timer.Stop();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty) UpdateTimer();
        }

        void OnAncestorPropertyChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) UpdateTimer();
        }

        void WatchAncestors()
        {
            UnwatchAncestors();
            for (var v = this.GetVisualParent(); v != null; v = v.GetVisualParent())
            {
                v.PropertyChanged += OnAncestorPropertyChanged;
                watchedAncestors.Add(v);
            }
        }

        void UnwatchAncestors()
        {
            foreach (var v in watchedAncestors) v.PropertyChanged -= OnAncestorPropertyChanged;
            watchedAncestors.Clear();
        }

        void UpdateTimer()
        {
            if (attached && IsEffectivelyVisible)
            {
                if (!timer.IsEnabled)
                {
                    lastSeconds = clock.Elapsed.TotalSeconds;
                    timer.Start();
                }
            }
            else if (timer.IsEnabled)
            {
                timer.Stop();
            }
        }

        void RefreshFromTimer()
        {
            if (!IsEffectivelyVisible) { timer.Stop(); return; }
            double now = clock.Elapsed.TotalSeconds;
            if (hasPolled && now - lastSeconds < 0.016) return;
            RefreshAt(now);
        }

        /// <summary>The bars' levels now, in dB (tests): left, right.</summary>
        public (double Left, double Right) Levels => bars.Levels;

        internal int BarsInvalidations => bars.InvalidationCount;
        internal int BarsRenders => bars.RenderCount;
        internal int FormattedTextAllocations => bars.FormattedTextAllocations;

        /// <summary>The scale's lowest and highest dB.</summary>
        public const double FloorDb = -60, TopDb = 0;

        /// <summary>UX23: a narrow window gives the bars less width (they stay).</summary>
        public bool Compact
        {
            get => compact;
            set { compact = value; SizeBars(); }
        }

        bool compact, tight;

        /// <summary>#368: the narrowest windows.</summary>
        public bool Tight { set { tight = value; SizeBars(); } }

        void SizeBars()
        {
            double w = tight ? TightBars : compact ? NarrowBars : WideBars;
            if (bars.Width != w) bars.Width = w;
        }

        /// <summary>The clip indicator's text now: the latched over ("+3.2 dB"), empty when none (tests).</summary>
        public string OverText { get; private set; } = "";

        /// <summary>Whether the limiting lamp is lit (tests).</summary>
        public bool Limiting { get; private set; }

        public Button ClipButton => clip;

        /// <summary>A click on the clip indicator.</summary>
        public void Clear()
        {
            core()?.ClearMasterOver();
            Refresh();
        }

        public void Refresh() => RefreshAt(clock.Elapsed.TotalSeconds);

        internal void RefreshAt(double now)
        {
            var c = core();
            if (c == null) return;
            c.RefreshMasterLamps();
            var (l, r) = c.SafeMaster.TakePeaks();
            if (!hasPolled)
            {
                hasPolled = true;
                lastSeconds = now;
                bars.Set(l, r, 0);
            }
            else if (l > 0f || r > 0f || now - lastSeconds >= 0.016)
            {
                double dt = Math.Clamp(now - lastSeconds, 0.0, 0.25);
                lastSeconds = now;
                bars.Set(l, r, dt);
            }
            Show(c.MasterOverText ?? "", c.MasterLimiting, c.SafeMaster.LimiterOn);
        }

        /// <summary>Whether the safety limiter is switched on, as the chip shows it (tests).</summary>
        public bool LimiterOn { get; private set; } = true;

        void Show(string over, bool limiting, bool limiterOn = true)
        {
            over ??= "";
            OverText = over;
            Limiting = limiting;
            LimiterOn = limiterOn;
            if (lampsInitialized && over == shownOver && limiting == shownLimiting && limiterOn == shownLimiterOn)
                return;
            lampsInitialized = true;
            shownOver = over;
            shownLimiting = limiting;
            shownLimiterOn = limiterOn;
            bool on = over.Length > 0;
            clip.Content = on ? over : "clip";
            clip.Background = on ? ClipBrush : Off;
            clip.Foreground = on ? StudioTokens.White : OffText;
            limit.Background = limiting ? LimitBrush : limiterOn ? StudioTokens.PlayBrush : StudioTokens.ControlTrackBrush;
            string state = "Safety limiter: " + (limiting ? "turning the output down" : limiterOn ? "on" : "off");
            Avalonia.Automation.AutomationProperties.SetName(limit, state);
            ToolTip.SetTip(limit, state + "\nAmber while it turns the output down, green when it is on and idle, gray when it is off (Preferences ▸ Audio)");
        }

        /// <summary>The limiter's state in words, as its tooltip says it (tests).</summary>
        internal string LimiterText => Avalonia.Automation.AutomationProperties.GetName(limit);

        /// <summary>Two peak bars on a -60 to 0 dBFS scale, with the numbers under them; green, yellow above -6 dB; they fall back at 60 dB a second.</summary>
        sealed class Bars : Control
        {
            const double Floor = FloorDb, Top = TopDb, FallPerSecond = 60, BarHeight = 9;
            static readonly double[] Marks = { -60, -40, -20, -10, 0 };
            static readonly string[] MarkStrings = { "−60", "−40", "−20", "−10", "0" };
            static readonly IBrush Back = StudioTokens.SurfaceViewBrush;
            static readonly IBrush Green = StudioTokens.MeterNormalBrush;
            static readonly IBrush Yellow = StudioTokens.MeterHotBrush;
            static readonly IPen ZeroPen = new Pen(StudioTokens.ControlTrackBrush, 1);
            static readonly Typeface Face = new Typeface(new FontFamily("monospace"));
            double left = Floor, right = Floor;
            FormattedText[] scaleLabels;
            Color cachedTextColor;
            double cachedFontSize;

            public (double Left, double Right) Levels => (left, right);
            public int InvalidationCount { get; private set; }
            public int RenderCount { get; private set; }
            public int FormattedTextAllocations { get; private set; }

            public void Set(float peakLeft, float peakRight, double seconds)
            {
                double fall = FallPerSecond * seconds;
                double nextLeft = Math.Max(Db(peakLeft), Math.Max(Floor, left - fall));
                double nextRight = Math.Max(Db(peakRight), Math.Max(Floor, right - fall));
                if (nextLeft == left && nextRight == right) return;
                left = nextLeft;
                right = nextRight;
                InvalidationCount++;
                InvalidateVisual();
            }

            static double Db(float peak) => peak > 0 ? Math.Clamp(20 * Math.Log10(peak), Floor, Top) : Floor;

            double X(double db) => (db - Floor) / (Top - Floor) * (Bounds.Width - 1);

            FormattedText[] EnsureScaleLabels()
            {
                Color nowColor = StudioTokens.TextSecondary;
                double nowSize = StudioTokens.FontCaption;
                if (scaleLabels == null || cachedTextColor != nowColor || cachedFontSize != nowSize)
                {
                    cachedTextColor = nowColor;
                    cachedFontSize = nowSize;
                    var brush = new SolidColorBrush(nowColor);
                    scaleLabels = new FormattedText[Marks.Length];
                    for (int i = 0; i < Marks.Length; i++)
                    {
                        scaleLabels[i] = new FormattedText(MarkStrings[i], CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight, Face, nowSize, brush);
                    }
                    FormattedTextAllocations += Marks.Length;
                }
                return scaleLabels;
            }

            public override void Render(DrawingContext ctx)
            {
                RenderCount++;
                var size = Bounds.Size;
                ctx.FillRectangle(Back, new Rect(0, 0, size.Width, 2 * BarHeight + 3));
                Bar(ctx, left, 1);
                Bar(ctx, right, 2 + BarHeight);
                // The scale: a tick and its number under each mark, the last one right-aligned.
                var labels = EnsureScaleLabels();
                for (int i = 0; i < Marks.Length; i++)
                {
                    double mark = Marks[i];
                    if (mark == -10 && size.Width < 150 || mark is -40 or -20 && size.Width < 80) continue;      // no room for its number between −20 and 0
                    double x = X(mark);
                    ctx.DrawLine(ZeroPen, new Point(x, 0), new Point(x, 2 * BarHeight + 5));
                    var ft = labels[i];
                    double at = mark == Floor ? 0 : mark == Top ? size.Width - ft.Width : x - ft.Width / 2;
                    ctx.DrawText(ft, new Point(at, 2 * BarHeight + 4));
                }
            }

            void Bar(DrawingContext ctx, double db, double y)
            {
                if (db <= Floor) return;
                double x = X(db), six = X(-6);
                ctx.FillRectangle(Green, new Rect(0, y, Math.Min(x, six), BarHeight));
                if (x > six) ctx.FillRectangle(Yellow, new Rect(six, y, x - six, BarHeight));
            }
        }
    }
}
