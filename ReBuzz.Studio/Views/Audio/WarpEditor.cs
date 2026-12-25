// Fork (docs/specs/neo-audio.md, NA3 and WM1): the audio clip page's waveform, which is also the warp marker editor (a port of the Session Clip Player's WarpMarkerWindow,
// grown into a clip editor like a modern DAW's). The audio is drawn along the clip's beats as it plays (through the warp map, times the gain, backwards when reversed), with
// the beat and bar grid, the transients AudioAnalysis found, the clip's region (start, loop start and end) and the playing position. A warp marker pins a moment of the audio
// to a beat; the audio between two markers is stretched to fit.
//   Transients: hover one and a ghost marker shows; drag it to make a real marker there and warp, in one gesture.
//   Markers: click selects, Shift- or Ctrl/Cmd-click extends; dragging empty waveform selects a time range (and the markers in it); Ctrl/Cmd+A selects all, Esc clears.
//   Dragging a selected marker moves the whole selection, keeping its spacing; the audio before and after stretches. Shift + drag moves the marker along the audio, keeping its beat; Alt (Option) + drag is off the grid.
//   Double-click: add a marker (on a transient when one is near) or remove the one under it. Del removes the selected ones. The right-click menu and the keys below are the page's
//   other edits: each is one request, which the page hands to SessionLayout.WarpEdit (the call the agent's audio_warp_markers makes), so each is one undo step.
//   Wheel or pinch: zoom around the pointer; Shift+wheel (or a sideways wheel): scroll; middle-button drag: scroll.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Clips;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Audio
{
    internal sealed class WarpEditor : Avalonia.Controls.Control
    {
        const double Grab = 6;
        /// <summary>The strip above the wave: the bar numbers and the marker heads (HeadBand), then the segment tempos beside the selected marker (UX21, A-043): nothing is drawn over the audio itself.</summary>
        const double HeadBand = 18, LabelBand = 15, TopBand = HeadBand + LabelBand;
        const double BottomBand = 16;
        const double MinGap = WarpMath.MinGap;
        const double DragStart = 3;

        static readonly IBrush Back = SessionPalette.Empty;
        static readonly IBrush WaveFill = SessionPalette.Fader;
        static readonly IBrush BarBrush = SessionPalette.DimText;
        static readonly IBrush BeatBrush = SessionPalette.Header;
        static readonly IBrush MarkerBrush = SessionPalette.Selection;
        static readonly IBrush TransientBrush = SessionPalette.DimText;
        static readonly IBrush EndBrush = SessionPalette.Learn;
        static readonly IBrush Shade = StudioTokens.Themed(() => Avalonia.Media.Color.FromArgb(NeoBuzz.Editor.Tokens.IsLight ? (byte)0x55 : (byte)0x88, 0x00, 0x00, 0x00));
        static readonly IBrush RangeFill = StudioTokens.Themed(() => Avalonia.Media.Color.FromArgb(NeoBuzz.Editor.Tokens.IsLight ? (byte)0x30 : (byte)0x40, 0x40, 0x80, 0xff));
        static readonly Pen BarPen = new Pen(BarBrush, 1);
        static readonly Pen BeatPen = new Pen(BeatBrush, 1);
        static readonly Pen TransientPen = new Pen(TransientBrush, 1);
        static readonly Pen EndPen = new Pen(EndBrush, 1, DashStyle.Dash);
        static readonly Pen MarkerPen = new Pen(MarkerBrush, 1.5);
        static readonly Pen SelectedMarkerPen = new Pen(MarkerBrush, 2.5);
        static readonly Pen PlayPen = new Pen(StudioTokens.PlayBrush, 1.5);
        static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI, Arial"));
        static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        static readonly Cursor Arrow = new Cursor(StandardCursorType.Arrow), SizeWE = new Cursor(StandardCursorType.SizeWestEast), Hand = new Cursor(StandardCursorType.Hand);

        /// <summary>The region's handles at the bottom: where the clip starts, and where its loop starts and ends.</summary>
        internal enum Handle { None, Start, LoopStart, LoopEnd }

        enum Gesture { None, Marker, Ghost, Range, Handle, Pan }

        /// <summary>The key that turns the snap to the grid (and to transients) off while dragging: Option on a Mac, Alt elsewhere.</summary>
        internal static string AltName => KeyText.IsMac ? "Option" : "Alt";
        /// <summary>The key that moves a marker along the audio, keeping its beat (AW5: it was Alt).</summary>
        internal static string SlideName => "Shift";

        readonly PlayheadOverlay playheadLayer;
        AudioClipView view;
        AudioSource source;
        IReadOnlyList<double> transients = Array.Empty<double>();
        List<(double Sample, double Beat)> markers = new();
        WarpMap map;
        int markersVersion;
        bool reverse;
        double baseBeat;                       // the mirror of a reversed clip: the audio's end, in beats, when it was loaded
        double gain = 1;
        bool warpOff;
        int ticksPerBeat = 4, beatsPerBar = 4, clipTicks = 16;
        (int Start, int LoopStart, int LoopEnd, bool Loop) region;
        double pxPerBeat = 40, offset;
        bool fitted;
        double playhead = double.NaN;

        readonly record struct WaveCacheKey(object Peaks, object Source, double Width, double Height, double PxPerBeat, double Offset, double Gain, bool Reverse, double BaseBeat, int MarkersVersion);
        readonly record struct TransientCacheKey(object Source, object Transients, int Count, double Width, double Height, double PxPerBeat, double Offset, bool Reverse, double BaseBeat, int MarkersVersion);

        WaveCacheKey waveCacheKey;
        bool hasWaveCache;
        StreamGeometry cachedWaveGeometry;
        TransientCacheKey transientCacheKey;
        bool hasTransientCache;
        StreamGeometry cachedTransientGeometry;

        // The selection: markers by their audio sample (they survive a reload), the one clicked last, and a range of the clip's beats.
        readonly HashSet<double> selection = new();
        double primary = double.NaN;
        (double A, double B)? range;

        // What is under the pointer.
        double ghost = double.NaN;             // the sample of the transient a ghost marker shows on
        double hoverX = double.NaN;
        string hint = "";

        // The gesture in progress.
        Gesture gesture;
        bool moved, collapseOnRelease, toggleOffOnRelease;
        double grabSample;
        double pressX, panFrom, offsetFrom;
        List<(double Sample, double Beat)> startMarkers;
        double grabBeat, rangeFrom;
        double ghostSample;
        Handle dragHandle;
        (int Start, int LoopStart, int LoopEnd) dragRegion;
        double[] mins = Array.Empty<double>(), maxs = Array.Empty<double>();
        ContextMenu menu;
        double menuX = double.NaN;

        public WarpEditor()
        {
            playheadLayer = new PlayheadOverlay(this);
            Focusable = true;
            ClipToBounds = true;
            Cursor = Arrow;
            ContextRequested += (s, e) => e.Handled = true;   // UX42: the waveform opens its own menu (OnPointerPressed); the page's behind it stays shut
            Avalonia.Automation.AutomationProperties.SetName(this, "Waveform");
            ToolTip.SetTip(this,
                "The audio along the clip's beats.\n" +
                "Click a marker to select it (Shift- or " + (KeyText.IsMac ? "⌘" : "Ctrl") + "-click adds); drag empty waveform to select a time range; " + (KeyText.IsMac ? "⌘" : "Ctrl") + "+A selects all, Esc clears\n" +
                "Drag a marker: warp (the selection moves together; snaps to the beat grid; " + AltName + ": free) · Shift+drag: move it along the audio, keeping its beat\n" +
                "Hover a transient and drag: make a marker there and warp · double-click: add or remove a marker · Del: remove the selected ones\n" +
                "Wheel or pinch: zoom · Shift+wheel: scroll · right-click: more");
            PointerTouchPadGestureMagnify += OnPinch;
            SetHint();
        }

        /// <summary>Lightweight transparent overlay control that renders only the moving playhead cursor line.</summary>
        internal Avalonia.Controls.Control PlayheadLayer => playheadLayer;

        internal double PlayheadBeat => playhead;

        /// <summary>How many times the waveform column envelope StreamGeometry was resampled and built (for tests).</summary>
        internal int WaveformGeometryBuilds { get; private set; }

        /// <summary>How many times WarpEditor.Render executed (for tests).</summary>
        internal int RenderCount { get; private set; }

        /// <summary>Raised when zoom, scroll offset, or clip bounds change so synchronized axes can redraw without polling.</summary>
        public event Action ViewChanged;

        /// <summary>A gesture that changed the markers: the new list (fewer than two is straight). Raised once, when the gesture ends.</summary>
        public event Action<IReadOnlyList<(double Sample, double Beat)>> MarkersCommitted;

        /// <summary>A gesture that moved the region's handles (ticks into the clip; null leaves one as it is). Raised when it ends.</summary>
        public event Action<int?, int?, int?> RegionCommitted;

        /// <summary>An edit the page makes through SessionLayout.WarpEdit (and a name for its undo step).</summary>
        public event Action<WarpRequest, string> ActionRequested;

        /// <summary>The selection (markers or range) changed.</summary>
        public event Action SelectionChanged;

        /// <summary>What the pointer is over and what a gesture there does (the page's status line).</summary>
        public event Action<string> HintChanged;

        // ------------------------------------------------------------------ the data

        public bool HasClip => view != null;
        public IReadOnlyList<(double Sample, double Beat)> Markers => markers;
        /// <summary>The marker clicked last, or -1.</summary>
        public int Selected => IndexOfSample(primary);
        /// <summary>The selected markers, as numbers in beat order.</summary>
        public IReadOnlyList<int> SelectedIndices => markers.Select((m, i) => (m, i)).Where(t => selection.Contains(t.m.Sample)).Select(t => t.i).ToList();
        /// <summary>The time range selected, in beats of the clip as shown (null for none).</summary>
        public (double From, double To)? Range => range is { } r ? (r.A, r.B) : null;
        public bool IsDragging => gesture is Gesture.Marker or Gesture.Handle or Gesture.Range or Gesture.Ghost;
        public double PixelsPerBeat => pxPerBeat;
        public double ClipBeats => map == null || source == null ? 0 : Math.Max(map.BeatAt(source.Length), clipTicks / (double)ticksPerBeat);
        /// <summary>Whether the view follows the playing position.</summary>
        public bool Follow { get; set; }
        public string Hint => hint;
        /// <summary>The note that stands while nothing is under the pointer: warp is off, or the clip runs straight; the page shows it on the hint line under the wave (empty when there is none).</summary>
        public string StandingNote => warpOff ? "Warp is off: the audio plays at its own speed, so warp markers don't apply."
            : markers.Count < 2 && selection.Count == 0 ? "Straight at the clip's tempo · double-click, or drag a transient, to add a warp marker" : "";
        /// <summary>The state the hint is about: "Over the audio", "Over an attack", "Over a marker", "Dragging" or "Range selected" (the toolbar's live hint, AW5).</summary>
        public string HintLabel => hintLabel;
        /// <summary>The clip's grid the drag hint names ("1/16").</summary>
        public string GridName { get; set; } = "1/16";
        /// <summary>The Alt key as the hints name it: Option's symbol on a Mac.</summary>
        internal static string AltKey => KeyText.IsMac ? "⌥" : "Alt";
        // ---- Auto-warp (AW5): what the markers are, as the Audio page's legend says
        static readonly IBrush BeatMarkerBrush = StudioTokens.WarningBrush;
        static readonly IBrush AttackBrush = StudioTokens.AccentBrush;
        static readonly IBrush LeftAloneBrush = StudioTokens.TextSecondaryBrush;
        double[] attacks = Array.Empty<double>();
        double gridBeats = 0.25, reachShare = 0.4;

        /// <summary>The attacks auto-warp to grid looks at (audio samples, sorted), the clip's grid in beats and its reach (a share of a step): they colour the markers and show the attacks left alone.</summary>
        public void SetAttacks(IReadOnlyList<double> found, double grid, double reach)
        {
            attacks = (found ?? Array.Empty<double>()).OrderBy(t => t).ToArray();
            gridBeats = grid > 0 ? grid : 0.25;
            reachShare = reach;
            InvalidateVisual();
        }

        const double AttackNearMs = 8;

        bool NearAttack(double sample)
        {
            if (attacks.Length == 0 || source == null) return false;
            int i = Array.BinarySearch(attacks, sample);
            if (i < 0) i = ~i;
            double within = AttackNearMs / 1000 * source.SampleRate;
            return (i < attacks.Length && Math.Abs(attacks[i] - sample) <= within) || (i > 0 && Math.Abs(attacks[i - 1] - sample) <= within);
        }

        /// <summary>What a marker is: "beat" (amber: on a whole beat, put there by following the beat), "attack" (blue: on an attack of the audio) or "plain".</summary>
        public string MarkerKind(int index)
        {
            if (index < 0 || index >= markers.Count) return "plain";
            if (NearAttack(markers[index].Sample)) return "attack";
            return Math.Abs(markers[index].Beat - Math.Round(markers[index].Beat)) < 1e-6 ? "beat" : "plain";
        }

        /// <summary>The attacks that have no marker and lie further from every grid line than the reach: auto-warp to grid left them alone (the hollow circles).</summary>
        public IReadOnlyList<double> LeftAlone()
        {
            var list = new List<double>();
            if (markers.Count < 2 || map == null) return list;
            foreach (double t in attacks)
            {
                if (markers.Any(m => Math.Abs(m.Sample - t) <= AttackNearMs / 1000 * source.SampleRate)) continue;
                double beat = map.BeatAt(t), d = Math.Abs(beat - Math.Round(beat / gridBeats) * gridBeats);
                if (d > reachShare * gridBeats + 1e-9) list.Add(t);
            }
            return list;
        }

        /// <summary>The page's Auto-warp submenu for this waveform's right-click menu ("Auto-warp selection" when a range is selected).</summary>
        public Func<MenuItem> AutoWarpMenu { get; set; }

        /// <summary>The selected range as seconds of the audio (null when none, or the clip is reversed).</summary>
        public (double From, double To)? RangeSeconds
        {
            get
            {
                if (range is not { } r || map == null || source == null || reverse) return null;
                double a = map.SampleAt(Math.Min(r.A, r.B)) / source.SampleRate, b = map.SampleAt(Math.Max(r.A, r.B)) / source.SampleRate;
                return b - a > 0.01 ? (Math.Max(0, a), Math.Min(source.Seconds, b)) : null;
            }
        }

        /// <summary>The sample of the transient a ghost marker shows on now, or NaN.</summary>
        public double Ghost => ghost;
        /// <summary>The context menu (built when it is opened).</summary>
        internal ContextMenu LastMenu => menu;

        /// <summary>The selected marker latest in the clip (what the segment tempos are shown for when the one clicked last is gone), or NaN.</summary>
        double LastSelected() => markers.Where(m => selection.Contains(m.Sample)).Select(m => m.Sample).DefaultIfEmpty(double.NaN).Last();

        int IndexOfSample(double sample) => double.IsNaN(sample) ? -1 : markers.FindIndex(m => Math.Abs(m.Sample - sample) < 0.5);

        void InvalidateAllLayers()
        {
            InvalidateVisual();
            if (playheadLayer.Parent != null) playheadLayer.InvalidateVisual();
        }

        void NotifyViewChanged()
        {
            ViewChanged?.Invoke();
            if (playheadLayer.Parent != null) playheadLayer.InvalidateVisual();
        }

        public void Load(AudioClipView clip, IReadOnlyList<double> found, int tpb, int bar, int length, (int Start, int LoopStart, int LoopEnd, bool Loop) clipRegion)
        {
            if (IsDragging) return;                  // a gesture in progress isn't disturbed
            view = clip;
            ticksPerBeat = Math.Max(1, tpb);
            beatsPerBar = Math.Max(1, bar);
            clipTicks = Math.Max(1, length);
            region = clipRegion;
            markersVersion++;
            hasWaveCache = false;
            hasTransientCache = false;
            if (clip == null)
            {
                source = null;
                map = null;
                markers = new();
                selection.Clear();
                primary = double.NaN;
                range = null;
                cachedWaveGeometry = null;
                cachedTransientGeometry = null;
                NotifyViewChanged();
                InvalidateAllLayers();
                return;
            }
            source = clip.Source;
            transients = found ?? Array.Empty<double>();
            reverse = clip.Reverse;
            gain = clip.Audio.Gain;
            warpOff = clip.Audio.Warp == "Off";
            markers = (clip.Audio.Markers ?? new()).Count >= 2 ? clip.Audio.Markers.OrderBy(m => m.Beat).ToList() : new();
            map = MapNow();
            baseBeat = map.BeatAt(source.Length);
            selection.RemoveWhere(s => IndexOfSample(s) < 0);
            if (IndexOfSample(primary) < 0) primary = LastSelected();
            if (!fitted && Bounds.Width > 0) Fit();
            NotifyViewChanged();
            InvalidateAllLayers();
        }

        WarpMap MapNow() => markers.Count >= 2
            ? new WarpMap(markers.Select(m => new WarpMarker(m.Sample, m.Beat)))
            : WarpMap.Straight(source.Length, source.Seconds * Math.Max(1, view.Audio.Bpm) / 60);

        /// <summary>The markers as the clip plays them: its own, or the two ends of its straight map.</summary>
        List<(double Sample, double Beat)> Effective() =>
            markers.Count >= 2 ? markers.ToList() : WarpMath.Effective(null, source.Length, source.SampleRate, view.Audio.Bpm);

        public void Fit()
        {
            if (source == null || Bounds.Width <= 0) return;
            fitted = true;
            pxPerBeat = Math.Clamp((Bounds.Width - 24) / Math.Max(1, ClipBeats), 2, 4000);
            offset = -12;
            NotifyViewChanged();
            InvalidateVisual();
        }

        /// <summary>The beat of the clip playing now (NaN when it isn't). With Follow on, the view scrolls to keep it in sight.</summary>
        public void ShowPlayhead(double beat)
        {
            if (beat.Equals(playhead) || (double.IsNaN(beat) && double.IsNaN(playhead))) return;
            playhead = beat;
            bool scrolled = false;
            if (Follow && !double.IsNaN(beat) && Bounds.Width > 0 && gesture == Gesture.None)
            {
                double x = X(beat);
                if (x < 20 || x > Bounds.Width - 40)
                {
                    offset = beat * pxPerBeat - Bounds.Width * 0.2;
                    scrolled = true;
                }
            }
            if (scrolled)
            {
                NotifyViewChanged();
                InvalidateVisual();
            }
            if (playheadLayer.Parent != null)
                playheadLayer.InvalidateVisual();
            else if (!scrolled)
                InvalidateVisual();
        }

        // ------------------------------------------------------------------ selection

        void Changed()
        {
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }

        public void SelectIndices(IEnumerable<int> indices)
        {
            selection.Clear();
            foreach (int i in indices) if (i >= 0 && i < markers.Count) selection.Add(markers[i].Sample);
            primary = LastSelected();
            Changed();
        }

        public void SelectAll()
        {
            selection.Clear();
            foreach (var m in markers) selection.Add(m.Sample);
            if (markers.Count > 0) primary = markers[^1].Sample;
            range = null;
            Changed();
        }

        public void ClearSelection()
        {
            if (selection.Count == 0 && range == null) return;
            selection.Clear();
            primary = double.NaN;
            range = null;
            Changed();
        }

        /// <summary>Selects a time range (beats of the clip as shown) and the markers inside it.</summary>
        public void SelectRange(double from, double to, bool extend = false)
        {
            if (map == null) return;
            range = (Math.Min(from, to), Math.Max(from, to));
            if (!extend) selection.Clear();
            foreach (var m in markers)
            {
                double b = Display(m.Beat);
                if (b >= range.Value.A - 1e-9 && b <= range.Value.B + 1e-9) selection.Add(m.Sample);
            }
            primary = LastSelected();
            Changed();
        }

        // ------------------------------------------------------------------ geometry

        // The display's beat (the clip's time; backwards audio runs the other way) and the audio's own beat (what the markers hold).
        double Display(double audioBeat) => reverse ? baseBeat - audioBeat : audioBeat;
        double AudioBeat(double displayBeat) => reverse ? baseBeat - displayBeat : displayBeat;

        /// <summary>The audio sample heard at a beat of the clip.</summary>
        double SampleAt(double displayBeat) => map.SampleAt(AudioBeat(displayBeat));

        public double X(double beat) => beat * pxPerBeat - offset;
        public double BeatAt(double x) => (x + offset) / pxPerBeat;

        /// <summary>Where a warp marker is drawn (its beat, mirrored when the clip is reversed).</summary>
        public double MarkerX(int index) => X(Display(markers[index].Beat));

        /// <summary>Where a transient is drawn.</summary>
        public double TransientX(double sample) => X(Display(map.BeatAt(sample)));

        double HandleBeat(Handle h)
        {
            var r = dragHandle != Handle.None ? (dragRegion.Start, dragRegion.LoopStart, dragRegion.LoopEnd) : (region.Start, region.LoopStart, region.LoopEnd);
            int end = r.LoopEnd > 0 && r.LoopEnd < clipTicks ? r.LoopEnd : clipTicks;
            return h switch { Handle.Start => r.Start, Handle.LoopStart => r.LoopStart, _ => end } / (double)ticksPerBeat;
        }

        /// <summary>Where a region handle is drawn.</summary>
        public double HandleX(Handle h) => X(HandleBeat(h));

        /// <summary>The beat grid's step a drag snaps to at this zoom (the least that is at least 12 pixels wide, down to a sixteenth).</summary>
        public double SnapStep => pxPerBeat >= 192 ? 1.0 / 16 : pxPerBeat >= 48 ? 0.25 : pxPerBeat >= 24 ? 0.5 : 1;

        /// <summary>The snap step as a note value (a beat is a quarter): what the hint of a drag in progress names.</summary>
        public string SnapName => SnapStep >= 1 ? "1/4" : SnapStep >= 0.5 ? "1/8" : SnapStep >= 0.25 ? "1/16" : "1/64";

        double Snap(double beat, bool free) => free ? beat : Math.Round(beat / SnapStep) * SnapStep;

        bool InBottomBand(double y) => y >= Bounds.Height - BottomBand;

        Handle HandleAtPoint(Point p)
        {
            if (!InBottomBand(p.Y) || source == null) return Handle.None;
            var best = Handle.None;
            double distance = Grab;
            foreach (var h in new[] { Handle.Start, Handle.LoopStart, Handle.LoopEnd })
            {
                if (h == Handle.LoopStart && !region.Loop && region.LoopStart == 0) continue;
                double d = Math.Abs(HandleX(h) - p.X);
                if (d < distance || (best == Handle.None && d <= distance)) { distance = d; best = h; }
            }
            return best;
        }

        int MarkerAtX(double x)
        {
            int best = -1;
            double distance = Grab;
            for (int i = 0; i < markers.Count; i++)
            {
                double d = Math.Abs(MarkerX(i) - x);
                if (d <= distance) { distance = d; best = i; }
            }
            return best;
        }

        /// <summary>The transient within a grab's width of an x, when no marker is there: the one a ghost marker shows on. NaN for none.</summary>
        double TransientNear(double x)
        {
            if (source == null || warpOff || map == null || MarkerAtX(x) >= 0) return double.NaN;
            double best = double.NaN, bestD = Grab + 1e-9;
            foreach (double t in transients)
            {
                double d = Math.Abs(TransientX(t) - x);
                if (d <= bestD && t > 0 && t < source.Length - 1) { best = t; bestD = d; }
            }
            return best;
        }

        // ------------------------------------------------------------------ drawing

        public override void Render(DrawingContext ctx)
        {
            RenderCount++;
            double w = Bounds.Width, h = Bounds.Height;
            drawnText.Clear();
            ctx.FillRectangle(Back, new Rect(0, 0, w, h));
            if (source == null || map == null || w <= 0 || h <= TopBand + BottomBand + 4)
            {
                if (source == null) DrawText(ctx, "Select an audio clip", 12, 12, 12, SessionPalette.DimText);
                return;
            }
            double waveTop = TopBand, waveBottom = h - BottomBand;

            // Beats and bars, bar numbers along the top.
            int step = pxPerBeat >= 6 ? 1 : pxPerBeat * beatsPerBar >= 6 ? beatsPerBar : beatsPerBar * 4;
            for (long b = (long)Math.Floor(BeatAt(0) / step) * step; b <= BeatAt(w); b += step)
            {
                double x = Math.Round(X(b)) + 0.5;
                bool isBar = b % beatsPerBar == 0;
                ctx.DrawLine(isBar ? BarPen : BeatPen, new Point(x, isBar ? 0 : TopBand), new Point(x, waveBottom));
                if (isBar && pxPerBeat * beatsPerBar >= 24)
                    DrawText(ctx, (b / beatsPerBar + 1).ToString(Culture), x + 3, 1, 10, SessionPalette.DimText);
            }

            // The selected time range, under the audio.
            if (range is { } rg)
            {
                double x0 = Math.Max(0, X(rg.A)), x1 = Math.Min(w, X(rg.B));
                if (x1 > x0) ctx.FillRectangle(RangeFill, new Rect(x0, TopBand, x1 - x0, waveBottom - TopBand));
            }

            // The audio as it plays: cached across playhead/selection/hover repaints until peaks, size, zoom, scroll, gain or warp markers change.
            double mid = waveTop + (waveBottom - waveTop) / 2, half = (waveBottom - waveTop) / 2 * 0.92;
            var peaks = view.Asset.PeaksOrBuild(() => Dispatcher.UIThread.Post(InvalidateVisual));
            if (peaks == null)
            {
                ctx.FillRectangle(WaveFill, new Rect(0, mid, w, 1));
            }
            else
            {
                var key = new WaveCacheKey(peaks, source, w, h, pxPerBeat, offset, gain, reverse, baseBeat, markersVersion);
                if (!hasWaveCache || key != waveCacheKey)
                {
                    waveCacheKey = key;
                    hasWaveCache = true;
                    cachedWaveGeometry = BuildWaveGeometry(peaks, w, mid, half);
                    WaveformGeometryBuilds++;
                }
                if (cachedWaveGeometry != null)
                    ctx.DrawGeometry(WaveFill, null, cachedWaveGeometry);
            }

            // The region: what lies outside the start and the loop's end is shaded.
            double xs = X(HandleBeat(Handle.Start)), xe = X(HandleBeat(Handle.LoopEnd));
            if (xs > 0) ctx.FillRectangle(Shade, new Rect(0, waveTop, Math.Min(w, xs), waveBottom - waveTop));
            if (xe < w) ctx.FillRectangle(Shade, new Rect(Math.Max(0, xe), waveTop, w - Math.Max(0, xe), waveBottom - waveTop));

            // Transients (where Beats mode cuts), above the bottom band: cached as a single StreamGeometry.
            var tKey = new TransientCacheKey(source, transients, transients.Count, w, h, pxPerBeat, offset, reverse, baseBeat, markersVersion);
            if (!hasTransientCache || tKey != transientCacheKey)
            {
                transientCacheKey = tKey;
                hasTransientCache = true;
                cachedTransientGeometry = BuildTransientsGeometry(w, waveBottom);
            }
            if (cachedTransientGeometry != null)
                ctx.DrawGeometry(null, TransientPen, cachedTransientGeometry);

            // The audio's end: the clip's.
            double endX = X(Display(map.BeatAt(source.Length)));
            ctx.DrawLine(EndPen, new Point(endX, waveTop), new Point(endX, waveBottom));

            // A ghost marker on the transient under the pointer: where a drag would make one.
            if (!double.IsNaN(ghost))
            {
                double x = TransientX(ghost);
                var ghostPen = new Pen(MarkerBrush, 1.5, DashStyle.Dash);
                ctx.DrawLine(ghostPen, new Point(x, HeadBand), new Point(x, waveBottom));
                var gg = new StreamGeometry();
                using (var c = gg.Open())
                {
                    c.BeginFigure(new Point(x - 5, 2), true);
                    c.LineTo(new Point(x + 5, 2));
                    c.LineTo(new Point(x, HeadBand - 1));
                    c.EndFigure(true);
                }
                ctx.DrawGeometry(null, MarkerPen, gg);
            }

            // Warp markers: a line and a handle in the top band.
            for (int i = 0; i < markers.Count; i++)
            {
                double x = MarkerX(i);
                if (x < -Grab || x > w + Grab) continue;
                bool on = selection.Contains(markers[i].Sample);
                if (on) ctx.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.35), 8), new Point(x, HeadBand), new Point(x, waveBottom));   // a halo: the selection shows at a glance
                ctx.DrawLine(on ? SelectedMarkerPen : MarkerPen, new Point(x, HeadBand), new Point(x, waveBottom));
                string kind = attacks.Length > 0 ? MarkerKind(i) : "plain";
                var outline = on ? new Pen(StudioTokens.TextPrimaryBrush, 1) : null;
                if (kind == "attack") ctx.DrawEllipse(AttackBrush, outline, new Point(x, HeadBand / 2 + 1), 5.5, 5.5);
                else if (kind == "beat")
                {
                    var d = new StreamGeometry();
                    using (var c = d.Open())
                    {
                        c.BeginFigure(new Point(x, 0), true);
                        c.LineTo(new Point(x + 6, HeadBand / 2 + 1));
                        c.LineTo(new Point(x, HeadBand + 1));
                        c.LineTo(new Point(x - 6, HeadBand / 2 + 1));
                        c.EndFigure(true);
                    }
                    ctx.DrawGeometry(BeatMarkerBrush, outline, d);
                }
                else
                {
                    var handle = new StreamGeometry();
                    using (var c = handle.Open())
                    {
                        c.BeginFigure(new Point(x - 5, 2), true);
                        c.LineTo(new Point(x + 5, 2));
                        c.LineTo(new Point(x, HeadBand - 1));
                        c.EndFigure(true);
                    }
                    ctx.DrawGeometry(MarkerBrush, outline, handle);
                }
            }
            // The attacks auto-warp to grid left alone (beyond its reach): hollow circles; and the long notes between attacks, with no marker.
            if (attacks.Length > 0 && markers.Count >= 2)
            {
                foreach (double t in LeftAlone())
                {
                    double x = TransientX(t);
                    if (x < -Grab || x > w + Grab) continue;
                    ctx.DrawEllipse(null, new Pen(LeftAloneBrush, 2), new Point(x, HeadBand / 2 + 1), 4, 4);
                }
                for (int k = 0; k + 1 < attacks.Length; k++)
                {
                    double b0 = map.BeatAt(attacks[k]), b1 = map.BeatAt(attacks[k + 1]);
                    if (b1 - b0 < 2.0 || markers.Any(m => m.Sample > attacks[k] + 1 && m.Sample < attacks[k + 1] - 1 && Math.Abs(m.Beat - Math.Round(m.Beat)) > 1e-6)) continue;
                    double x0 = X(Display(b0)) + 6, x1 = X(Display(b1)) - 6;
                    if (reverse) (x0, x1) = (x1, x0);
                    if (x1 < 0 || x0 > w || x1 - x0 < 90) continue;
                    ctx.DrawLine(new Pen(LeftAloneBrush, 1, DashStyle.Dash), new Point(x0, TopBand + 6), new Point(x1, TopBand + 6));
                    DrawText(ctx, "Long note: no markers", (x0 + x1) / 2 - 56, HeadBand + 1, 11, LeftAloneBrush);
                }
            }

            // The tempo of the segments either side of the marker clicked last.
            int p = Selected;
            if (p >= 0 && markers.Count >= 2)
            {
                double x = MarkerX(p);
                double rate = source.SampleRate;
                double after = WarpMath.SegmentTempo(markers, p, rate), before = WarpMath.SegmentTempo(markers, p - 1, rate);
                // A reversed clip shows its segments the other way round.
                double left = reverse ? after : before, right = reverse ? before : after;
                if (!double.IsNaN(left)) DrawTempo(ctx, left.ToString("0.##", Culture) + " BPM ◂", x - 6, HeadBand, true);
                if (!double.IsNaN(right)) DrawTempo(ctx, "▸ " + right.ToString("0.##", Culture) + " BPM", x + 6, HeadBand, false);
            }

            // The region's handles: the start, and the loop's brackets.
            DrawHandle(ctx, Handle.Start, h);
            if (region.Loop || region.LoopStart > 0 || dragHandle == Handle.LoopStart) DrawHandle(ctx, Handle.LoopStart, h);
            DrawHandle(ctx, Handle.LoopEnd, h);

            if (playheadLayer.Parent == null && !double.IsNaN(playhead))
            {
                double x = X(playhead);
                ctx.DrawLine(PlayPen, new Point(x, 0), new Point(x, waveBottom));
            }
            // UX11 (A-010): the standing note (Warp is off, straight at the tempo) is the hint line's under the wave (StandingNote), never drawn over the audio.
            if (reverse) DrawText(ctx, "reversed", Math.Max(8, w - 62), HeadBand + 1, 11, SessionPalette.DimText);
        }

        StreamGeometry BuildWaveGeometry(PeakCache peaks, double w, double mid, double half)
        {
            int columns = Math.Max(0, (int)Math.Ceiling(w));
            if (mins.Length < columns) { mins = new double[columns]; maxs = new double[columns]; }
            int first = -1, last = -1;
            for (int x = 0; x < columns; x++)
            {
                double s0 = SampleAt(BeatAt(x)), s1 = SampleAt(BeatAt(x + 1));
                if (Math.Max(s0, s1) < 0 || Math.Min(s0, s1) >= source.Length) { maxs[x] = double.NaN; continue; }
                peaks.Range(s0, s1, out float lo, out float hi);
                mins[x] = Math.Clamp(lo * gain, -1, 1);
                maxs[x] = Math.Clamp(hi * gain, -1, 1);
                if (first < 0) first = x;
                last = x;
            }
            if (first < 0) return null;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                // Runs of columns that hold audio, each a closed shape.
                int x = first;
                while (x <= last)
                {
                    if (double.IsNaN(maxs[x])) { x++; continue; }
                    int end = x;
                    while (end + 1 <= last && !double.IsNaN(maxs[end + 1])) end++;
                    c.BeginFigure(new Point(x, mid - maxs[x] * half), true);
                    for (int i = x + 1; i <= end; i++) c.LineTo(new Point(i, mid - maxs[i] * half));
                    for (int i = end; i >= x; i--) c.LineTo(new Point(i + 1, mid - Math.Min(mins[i], maxs[i] - 0.01) * half));
                    c.EndFigure(true);
                    x = end + 1;
                }
            }
            return g;
        }

        StreamGeometry BuildTransientsGeometry(double w, double waveBottom)
        {
            if (transients.Count == 0) return null;
            StreamGeometry g = null;
            StreamGeometryContext c = null;
            try
            {
                foreach (double t in transients)
                {
                    double x = TransientX(t);
                    if (x < -1 || x > w + 1) continue;
                    if (g == null) { g = new StreamGeometry(); c = g.Open(); }
                    c.BeginFigure(new Point(x, waveBottom - 8), false);
                    c.LineTo(new Point(x, waveBottom));
                    c.EndFigure(false);
                }
            }
            finally
            {
                c?.Dispose();
            }
            return g;
        }

        /// <summary>The rectangles of the text the last Render drew (tests: none may fall inside the wave, which is below <see cref="WaveTopY"/>).</summary>
        internal IReadOnlyList<Rect> DrawnText => drawnText;
        internal static double WaveTopY => TopBand;
        readonly List<Rect> drawnText = new List<Rect>();

        /// <summary>Text in the marker strip ends at the wave's top even where the font's line is taller than the strip (Windows falls back to a taller face for the ◂ ▸ arrows).</summary>
        static double InStrip(double y, double height) => Math.Min(y, TopBand - height);

        void DrawTempo(DrawingContext ctx, string text, double x, double y, bool rightAligned)
        {
            var f = new FormattedText(text, Culture, FlowDirection.LeftToRight, Face, 11, StudioTokens.TextPrimaryBrush);
            y = InStrip(y, f.Height);
            double left = rightAligned ? x - f.Width : x;
            drawnText.Add(new Rect(left, y, f.Width, f.Height));
            ctx.FillRectangle(StudioTokens.SurfacePanelBrush, new Rect(left - 3, y - 1, f.Width + 6, f.Height + 2), 3);
            ctx.DrawText(f, new Point(left, y));
        }

        void DrawHandle(DrawingContext ctx, Handle which, double h)
        {
            double x = Math.Round(HandleX(which)) + 0.5;
            if (x < -Grab || x > Bounds.Width + Grab) return;
            double top = h - BottomBand;
            var pen = new Pen(StudioTokens.AccentBrush, 1.5);
            ctx.DrawLine(pen, new Point(x, top), new Point(x, h));
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                switch (which)
                {
                    case Handle.Start:           // a flag to the right: where it starts playing
                        c.BeginFigure(new Point(x, top), true);
                        c.LineTo(new Point(x + 8, top + 4));
                        c.LineTo(new Point(x, top + 8));
                        break;
                    case Handle.LoopStart:       // [
                        c.BeginFigure(new Point(x, top + 1), true);
                        c.LineTo(new Point(x + 6, top + 1));
                        c.LineTo(new Point(x + 6, top + 4));
                        c.LineTo(new Point(x + 3, top + 4));
                        c.LineTo(new Point(x + 3, h - 5));
                        c.LineTo(new Point(x + 6, h - 5));
                        c.LineTo(new Point(x + 6, h - 2));
                        c.LineTo(new Point(x, h - 2));
                        break;
                    default:                     // ]
                        c.BeginFigure(new Point(x, top + 1), true);
                        c.LineTo(new Point(x - 6, top + 1));
                        c.LineTo(new Point(x - 6, top + 4));
                        c.LineTo(new Point(x - 3, top + 4));
                        c.LineTo(new Point(x - 3, h - 5));
                        c.LineTo(new Point(x - 6, h - 5));
                        c.LineTo(new Point(x - 6, h - 2));
                        c.LineTo(new Point(x, h - 2));
                        break;
                }
                c.EndFigure(true);
            }
            ctx.DrawGeometry(StudioTokens.AccentBrush, null, g);
        }

        void DrawText(DrawingContext ctx, string text, double x, double y, double size, IBrush brush)
        {
            var f = new FormattedText(text, Culture, FlowDirection.LeftToRight, Face, size, brush);
            if (y >= HeadBand && y < TopBand) y = InStrip(y, f.Height);
            drawnText.Add(new Rect(x, y, f.Width, f.Height));
            ctx.DrawText(f, new Point(x, y));
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (!fitted) Fit();
            else NotifyViewChanged();
        }

        // ------------------------------------------------------------------ requests

        void Ask(WarpRequest request) => ActionRequested?.Invoke(request, request.Label);

        /// <summary>The sample the pointer is at (on a transient when one is within a grab's width), for "here".</summary>
        double HereSample(out bool ok)
        {
            ok = true;
            double x = !double.IsNaN(menuX) ? menuX : hoverX;
            if (double.IsNaN(x))
            {
                int p = Selected;
                if (p >= 0) return markers[p].Sample;
                ok = false;
                return 0;
            }
            int hit = MarkerAtX(x);
            if (hit >= 0) return markers[hit].Sample;
            double near = double.NaN, bestD = Grab;
            foreach (double t in transients)
            {
                double d = Math.Abs(TransientX(t) - x);
                if (d <= bestD) { near = t; bestD = d; }
            }
            return !double.IsNaN(near) ? near : Math.Clamp(SampleAt(BeatAt(x)), 0, source.Length);
        }

        /// <summary>Adds a marker at the pointer's x, on the nearest transient when one is close, where the audio is.</summary>
        public bool AddMarkerAt(double x)
        {
            if (source == null || warpOff) return false;
            double near = TransientNear(x);
            double sample = !double.IsNaN(near) ? near : Math.Clamp(SampleAt(BeatAt(x)), 0, source.Length);
            Ask(new WarpRequest { Action = WarpRequest.Add, Sample = sample });
            return true;
        }

        public bool RemoveMarker(int index)
        {
            if (index < 0 || index >= markers.Count) return false;
            Ask(new WarpRequest { Action = WarpRequest.Delete, Markers = new[] { index } });
            return true;
        }

        /// <summary>Deletes the selected markers (the page's Delete).</summary>
        public void DeleteSelected()
        {
            var sel = SelectedIndices;
            if (sel.Count > 0) Ask(new WarpRequest { Action = WarpRequest.Delete, Markers = sel.ToArray() });
        }

        public void SetBarOneHere()
        {
            double s = HereSample(out bool ok);
            if (!ok) { SetHint("Point at the moment first, then set bar 1 there."); return; }
            Ask(new WarpRequest { Action = WarpRequest.SetBarOne, Sample = s });
        }

        public void WarpStraightHere()
        {
            double s = HereSample(out bool ok);
            if (!ok) { SetHint("Point at the moment first, then warp from there."); return; }
            Ask(new WarpRequest { Action = WarpRequest.WarpStraight, Sample = s });
        }

        /// <summary>Warp from here, following the tempo changes: auto-warp of the audio from this moment on (the markers before it stay).</summary>
        public void WarpFollowHere()
        {
            double s = HereSample(out bool ok);
            if (!ok) { SetHint("Point at the moment first, then warp from there."); return; }
            Ask(new WarpRequest { Action = WarpRequest.WarpFollow, Sample = s });
        }

        /// <summary>The range the next edit is about: the selected time range, else the span of the selected markers (two or more), else none (the clip's own region, or the whole clip).</summary>
        void FillRange(WarpRequest r)
        {
            if (range is { } rg) { r.FromBeat = rg.A; r.ToBeat = rg.B; return; }
            var sel = SelectedIndices;
            if (sel.Count >= 2) { r.FromSample = markers[sel[0]].Sample; r.ToSample = markers[sel[^1]].Sample; }
        }

        public void WarpAsLoop()
        {
            var r = new WarpRequest { Action = WarpRequest.WarpLoop };
            FillRange(r);
            Ask(r);
        }

        /// <summary>The number of bars Warp as a loop would make of the selection or region now, for the menu's words.</summary>
        int LoopBarsNow()
        {
            double a, b;
            if (range is { } rg) { a = rg.A; b = rg.B; }
            else
            {
                var sel = SelectedIndices;
                if (sel.Count >= 2) { a = Display(markers[sel[0]].Beat); b = Display(markers[sel[^1]].Beat); if (a > b) (a, b) = (b, a); }
                else
                {
                    int end = region.LoopEnd > 0 && region.LoopEnd < clipTicks ? region.LoopEnd : clipTicks;
                    a = region.Start / (double)ticksPerBeat; b = end / (double)ticksPerBeat;
                }
            }
            return WarpMath.NearestLoopBars((b - a) / beatsPerBar);
        }

        public void InsertAtTransients()
        {
            var r = new WarpRequest { Action = WarpRequest.InsertAtTransients };
            FillRange(r);
            Ask(r);
        }

        public void InsertEveryBar()
        {
            var r = new WarpRequest { Action = WarpRequest.InsertEveryBar };
            FillRange(r);
            Ask(r);
        }

        public void RemoveAll() => Ask(new WarpRequest { Action = WarpRequest.RemoveAll });

        /// <summary>Quantize: the selected markers, and the markers (or transients) in the selected range, toward the nearest line of the grid shown (the page's strength).</summary>
        public void Quantize()
        {
            var r = new WarpRequest { Action = WarpRequest.Quantize, Markers = SelectedIndices.ToArray(), GridBeats = SnapStep };
            if (range is { } rg) { r.FromBeat = rg.A; r.ToBeat = rg.B; }
            Ask(r);
        }

        // ------------------------------------------------------------------ the context menu

        ContextMenu BuildMenu()
        {
            var m = new ContextMenu();
            bool any = source != null && !warpOff;
            var sel = SelectedIndices;
            bool deletable = sel.Any(i => i > 0 && i < markers.Count - 1);
            bool hasRange = range != null || sel.Count > 0;
            // UX55: Title Case headers (terms.md section 2); the Tag keeps the item's name as it was, so lookups by name still find it.
            MenuItem Item(string header, string keys, Action run, bool enabled = true, string tag = null)
            {
                // The shortcut is written beside the item in the platform's notation, by the formatter the app menus use (not the control's "Cmd+B").
                object content = header;
                if (keys != null)
                {
                    var row = new DockPanel { LastChildFill = true };
                    var hint = new TextBlock { Text = KeyText.Of(keys), Foreground = StudioTokens.TextPlaceholderBrush, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(hint, Dock.Right);
                    row.Children.Add(hint);
                    row.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center });
                    content = row;
                }
                var item = new MenuItem { Header = content, Tag = tag ?? header, IsEnabled = enabled };
                item.Click += (s, e) => run();
                return item;
            }
            m.Items.Add(Item("Set Bar 1 Here", "Cmd+B", SetBarOneHere, any && !reverse, "Set bar 1 here"));
            m.Items.Add(Item("Warp From Here", null, WarpFollowHere, any && !reverse, "Warp from here"));
            m.Items.Add(Item("Warp From Here, Straight", null, WarpStraightHere, any && !reverse, "Warp from here, straight"));
            m.Items.Add(Item($"Warp as a Loop of {(any ? LoopBarsNow() : 1)} Bar{(any && LoopBarsNow() == 1 ? "" : "s")}", "Cmd+L", WarpAsLoop, any, $"Warp as a loop of {(any ? LoopBarsNow() : 1)} bar{(any && LoopBarsNow() == 1 ? "" : "s")}"));
            if (AutoWarpMenu?.Invoke() is { } autoWarp) { autoWarp.IsEnabled = any && !reverse; m.Items.Add(autoWarp); }
            // UX42 (A-041): the same "Convert to MIDI ▸" as every other clip menu, not the page's three bare entries behind this menu.
            if (ReBuzz.Studio.Shell.ConvertFlow.MenuFor(this) is { } convert) { convert.IsEnabled = source != null; m.Items.Add(convert); }
            m.Items.Add(new Separator());
            m.Items.Add(Item(hasRange ? "Insert Markers at the Transients in the Selection" : "Insert Markers at the Transients", "Cmd+T", InsertAtTransients, any, hasRange ? "Insert markers at the transients in the selection" : "Insert markers at the transients"));
            m.Items.Add(Item("Insert a Marker on Every Bar", "Shift+Cmd+B", InsertEveryBar, any, "Insert a marker on every bar"));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Delete the Selected Markers", "Delete", DeleteSelected, deletable, "Delete the selected markers"));
            m.Items.Add(Item("Remove All Markers (Straight)", null, RemoveAll, any && markers.Count >= 2, "Remove all markers (straight)"));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Quantize to the Grid", "Cmd+U", Quantize, any && hasRange, "Quantize to the grid"));
            return m;
        }

        void OpenMenu(double x)
        {
            menu?.Close();      // one menu at a time (its Closed clears menuX, so before it is set)
            menuX = x;
            menu = BuildMenu();
            menu.Closed += (s, e) => menuX = double.NaN;
            menu.Open(this);
        }

        // ------------------------------------------------------------------ the hint

        string hintLabel = "Over the audio";

        void SetHint(string text = null, string label = null)
        {
            text ??= "Double-click to add a marker · drag to select a range";
            label ??= "Over the audio";
            if (text == hint && label == hintLabel) return;
            hint = text;
            hintLabel = label;
            HintChanged?.Invoke(hint);
        }

        void SetHintFor(Point p, KeyModifiers mods)
        {
            var (label, text) = HintFor(p, mods);
            SetHint(text, label);
        }

        (string Label, string Text) HintFor(Point p, KeyModifiers mods)
        {
            if (source == null) return ("Over the audio", "");
            if (HandleAtPoint(p) != Handle.None) return ("Over a handle", "Drag: where the clip starts, or its loop starts and ends");
            int hit = MarkerAtX(p.X);
            string cmd = KeyText.IsMac ? "⌘" : "Ctrl", del = KeyText.IsMac ? "⌫" : "Delete";
            if (hit >= 0)
                return ("Over a marker", $"Drag to move it · {AltKey}: no snap · Shift: slide the audio · {del} removes it");
            if (!double.IsNaN(TransientNear(p.X))) return ("Over an attack", $"Drag to place a marker here (snaps to the grid) · hold {AltKey} to drag freely");
            if (range != null) return ("Range selected", $"Right-click: Auto-warp selection · {cmd}+U: quantize the range");
            return ("Over the audio", "Double-click to add a marker · drag to select a range");
        }

        /// <summary>What a drag in progress says: the grid it snaps to, or that it is free, or that it slides the audio.</summary>
        void SetDragHint(bool free, bool along)
        {
            SetHint(along ? "Sliding the audio under the marker, keeping its beat" : free ? "Moving freely (no snap)" : $"Snapping to {SnapName} · hold {AltKey} to move freely", "Dragging");
        }

        // ------------------------------------------------------------------ the mouse and keys

        static bool Extends(KeyModifiers m) => m.HasFlag(KeyModifiers.Shift) || m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            if (source == null) return;
            var pt = e.GetCurrentPoint(this);
            var p = pt.Position;
            hoverX = p.X;
            if (pt.Properties.IsMiddleButtonPressed)
            {
                gesture = Gesture.Pan;
                panFrom = p.X;
                offsetFrom = offset;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
            if (pt.Properties.IsRightButtonPressed)
            {
                int hitRight = MarkerAtX(p.X);
                // A marker clicked with the right button is selected (unless it already is part of the selection), then the menu opens.
                if (hitRight >= 0 && !selection.Contains(markers[hitRight].Sample))
                {
                    selection.Clear();
                    selection.Add(markers[hitRight].Sample);
                    primary = markers[hitRight].Sample;
                    Changed();
                }
                OpenMenu(p.X);
                e.Handled = true;
                return;
            }
            if (!pt.Properties.IsLeftButtonPressed) return;
            var handle = HandleAtPoint(p);
            int hit = handle == Handle.None ? MarkerAtX(p.X) : -1;
            if (e.ClickCount == 2 && handle == Handle.None)
            {
                // Double-click: remove the marker it is on, else add one.
                if (hit >= 0) RemoveMarker(hit);
                else AddMarkerAt(p.X);
                e.Handled = true;
                return;
            }
            moved = false;
            pressX = p.X;
            collapseOnRelease = false;
            toggleOffOnRelease = false;
            bool extend = Extends(e.KeyModifiers);
            if (handle != Handle.None)
            {
                gesture = Gesture.Handle;
                dragHandle = handle;
                dragRegion = (region.Start, region.LoopStart, region.LoopEnd);
            }
            else if (hit >= 0)
            {
                double s = markers[hit].Sample;
                bool wasIn = selection.Contains(s);
                grabSample = s;
                if (extend)
                {
                    // Shift- or Ctrl/Cmd-click adds a marker, and takes a selected one out, but only when it is a click: a drag (Alt: no snap) moves the selection.
                    if (wasIn) toggleOffOnRelease = true;
                    else { selection.Add(s); primary = s; }
                }
                else
                {
                    if (!wasIn) { selection.Clear(); selection.Add(s); }
                    else collapseOnRelease = selection.Count > 1;        // a click on a selected marker of several: select it alone, unless it is dragged
                    primary = s;
                    range = null;
                }
                Changed();
                gesture = Gesture.Marker;
                startMarkers = markers.ToList();
                grabBeat = markers[hit].Beat;
            }
            else
            {
                double near = TransientNear(p.X);
                if (!extend) { selection.Clear(); primary = double.NaN; range = null; }
                if (!double.IsNaN(near))
                {
                    gesture = Gesture.Ghost;
                    ghostSample = near;
                }
                else
                {
                    gesture = Gesture.Range;
                    rangeFrom = Snap(BeatAt(p.X), e.KeyModifiers.HasFlag(KeyModifiers.Alt));
                }
                Changed();
            }
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            hoverX = p.X;
            bool free = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            bool along = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            switch (gesture)
            {
                case Gesture.Ghost:
                    if (Math.Abs(p.X - pressX) < DragStart) return;
                    // The drag begins: the marker is made on the transient (where the audio already is), then it warps with the pointer.
                    {
                        var eff = Effective();
                        var made = WarpMath.Add(eff, ghostSample);
                        if (!made.Ok) { gesture = Gesture.None; e.Pointer.Capture(null); SetHint(made.Error); return; }
                        startMarkers = made.Markers;
                        markers = made.Markers.ToList();
                        int at = markers.FindIndex(m => Math.Abs(m.Sample - ghostSample) < 0.5);
                        selection.Clear();
                        selection.Add(markers[at].Sample);
                        primary = markers[at].Sample;
                        grabBeat = markers[at].Beat;
                        ghost = double.NaN;
                        gesture = Gesture.Marker;
                        map = MapNow();
                        markersVersion++;
                        Changed();
                    }
                    goto case Gesture.Marker;
                case Gesture.Marker:
                    if (Math.Abs(p.X - pressX) >= DragStart || moved)
                    {
                        moved = true;
                        collapseOnRelease = false;
                        DragMarkers(p.X, free, along);
                    }
                    break;
                case Gesture.Handle:
                {
                    moved = true;
                    int tick = (int)Math.Round(Snap(BeatAt(p.X), free) * ticksPerBeat);
                    MoveHandle(dragHandle, tick);
                    InvalidateVisual();
                    break;
                }
                case Gesture.Range:
                    if (Math.Abs(p.X - pressX) >= DragStart || moved)
                    {
                        moved = true;
                        SetDragHint(free, false);
                        SelectRange(rangeFrom, Snap(BeatAt(p.X), free), extend: Extends(e.KeyModifiers));
                    }
                    break;
                case Gesture.Pan:
                    offset = offsetFrom - (p.X - panFrom);
                    NotifyViewChanged();
                    InvalidateVisual();
                    break;
                default:
                {
                    double was = ghost;
                    ghost = HandleAtPoint(p) != Handle.None ? double.NaN : TransientNear(p.X);
                    bool over = HandleAtPoint(p) != Handle.None || MarkerAtX(p.X) >= 0 || !double.IsNaN(ghost);
                    Cursor = over ? (along && MarkerAtX(p.X) >= 0 ? Hand : SizeWE) : Arrow;
                    if (!ghost.Equals(was)) InvalidateVisual();
                    SetHintFor(p, e.KeyModifiers);
                    break;
                }
            }
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            if (gesture != Gesture.None) return;
            hoverX = double.NaN;
            if (!double.IsNaN(ghost)) { ghost = double.NaN; InvalidateVisual(); }
            SetHint();
        }

        /// <summary>A marker drag in progress: from the markers as they were when it began, so it never accumulates (the same arithmetic as the model's).</summary>
        void DragMarkers(double x, bool free, bool along)
        {
            int p = startMarkers.FindIndex(m => Math.Abs(m.Sample - primary) < 0.5);
            if (p < 0) return;
            WarpResult r;
            if (along)
            {
                // The marker takes the audio under the pointer (a nearby transient when not Alt) and keeps its beat.
                var startMap = new WarpMap(startMarkers.Select(m => new WarpMarker(m.Sample, m.Beat)));
                double sample = startMap.SampleAt(AudioBeat(BeatAt(x)));
                if (!free)
                {
                    double best = double.NaN, bestD = Grab / Math.Max(1e-9, pxPerBeat) * startMap.SamplesPerBeat(startMarkers[p].Beat);
                    foreach (double t in transients)
                    {
                        double d = Math.Abs(t - sample);
                        if (d <= bestD) { best = t; bestD = d; }
                    }
                    if (!double.IsNaN(best)) sample = best;
                }
                r = WarpMath.MoveAlong(startMarkers, p, sample);
            }
            else
            {
                double target = AudioBeat(Snap(BeatAt(x), free));
                var sel = startMarkers.Select((m, i) => (m, i)).Where(t => selection.Contains(t.m.Sample)).Select(t => t.i).ToList();
                r = WarpMath.Move(startMarkers, sel, target - startMarkers[p].Beat);
            }
            if (r.Ok)
            {
                markers = r.Markers;
                map = MapNow();
                markersVersion++;
                SetDragHint(free, along);
            }
            else SetHint(r.Error);
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }

        /// <summary>A region handle's drag to a tick of the clip, kept in order and inside the clip.</summary>
        void MoveHandle(Handle which, int tick)
        {
            var r = dragRegion;
            int end = r.LoopEnd > 0 && r.LoopEnd < clipTicks ? r.LoopEnd : clipTicks;
            switch (which)
            {
                case Handle.Start:
                    r.Start = Math.Clamp(tick, 0, end - 1);
                    break;
                case Handle.LoopStart:
                    r.LoopStart = Math.Clamp(tick, 0, end - 1);
                    break;
                default:
                    end = Math.Clamp(tick, Math.Max(r.Start, r.LoopStart) + 1, clipTicks);
                    r.LoopEnd = end >= clipTicks ? 0 : end;
                    break;
            }
            dragRegion = r;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left && e.InitialPressMouseButton != MouseButton.Middle) return;
            e.Pointer.Capture(null);
            Finish();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            Finish();
        }

        void Finish()
        {
            var was = gesture;
            bool didMove = moved, collapse = collapseOnRelease, toggle = toggleOffOnRelease;
            var which = dragHandle;
            var r = dragRegion;
            gesture = Gesture.None;
            dragHandle = Handle.None;
            moved = false;
            collapseOnRelease = false;
            toggleOffOnRelease = false;
            if (was == Gesture.None || was == Gesture.Pan) return;
            if (was == Gesture.Marker)
            {
                if (didMove) MarkersCommitted?.Invoke(markers.ToList());
                else if (toggle) { selection.Remove(grabSample); primary = LastSelected(); Changed(); }
                else if (collapse) { selection.Clear(); selection.Add(grabSample); primary = grabSample; Changed(); }
            }
            else if (was == Gesture.Range)
            {
                if (!didMove) { range = null; selection.Clear(); primary = double.NaN; Changed(); }
            }
            else if (was == Gesture.Handle && didMove)
            {
                region = (r.Start, r.LoopStart, r.LoopEnd, region.Loop);
                RegionCommitted?.Invoke(which == Handle.Start ? r.Start : null, which == Handle.LoopStart ? r.LoopStart : null, which == Handle.LoopEnd ? r.LoopEnd : null);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (source == null) return;
            bool sideways = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || sideways)
            {
                double d = sideways ? e.Delta.X : e.Delta.Y;
                offset -= d * 60;
                NotifyViewChanged();
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            ZoomAround(e.GetPosition(this).X, e.Delta.Y > 0 ? 1.25 : 0.8);
            e.Handled = true;
        }

        /// <summary>A trackpad pinch zooms around the pointer (a Mac's).</summary>
        void OnPinch(object sender, PointerDeltaEventArgs e)
        {
            if (source == null) return;
            ZoomAround(e.GetPosition(this).X, Math.Max(0.2, 1 + e.Delta.X));
            e.Handled = true;
        }

        void ZoomAround(double x, double factor)
        {
            double beat = BeatAt(x);
            pxPerBeat = Math.Clamp(pxPerBeat * factor, 2, 4000);
            offset = beat * pxPerBeat - x;
            NotifyViewChanged();
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (source == null) return;
            bool cmd = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if ((e.Key == Key.Delete || e.Key == Key.Back) && !cmd)
            {
                DeleteSelected();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !cmd)
            {
                ClearSelection();
                e.Handled = true;
            }
            else if (cmd && e.Key == Key.A && !shift) { SelectAll(); e.Handled = true; }
            else if (cmd && e.Key == Key.U && !shift) { Quantize(); e.Handled = true; }
            else if (cmd && e.Key == Key.B && !shift) { SetBarOneHere(); e.Handled = true; }
            else if (cmd && e.Key == Key.B && shift) { InsertEveryBar(); e.Handled = true; }
            else if (cmd && e.Key == Key.T && !shift) { InsertAtTransients(); e.Handled = true; }
            else if (cmd && e.Key == Key.L && !shift) { WarpAsLoop(); e.Handled = true; }
        }

        /// <summary>Zooms to a pixels-per-beat (tests, and the page's zoom buttons); the view keeps the clip's start where it was.</summary>
        public void SetZoom(double pixelsPerBeat)
        {
            pxPerBeat = Math.Clamp(pixelsPerBeat, 2, 4000);
            NotifyViewChanged();
            InvalidateVisual();
        }

        /// <summary>Scrolls the view to a beat at its left edge (tests, and the page).</summary>
        public void ScrollTo(double beat)
        {
            offset = beat * pxPerBeat;
            NotifyViewChanged();
            InvalidateVisual();
        }

        /// <summary>The first beat in view.</summary>
        public double LeftBeat => BeatAt(0);

        /// <summary>Zooms around a point of the view (tests drive the wheel and the pinch through the same call).</summary>
        public void Zoom(double x, double factor) => ZoomAround(x, factor);

        /// <summary>Scrolls by pixels (the Shift+wheel's own).</summary>
        public void Scroll(double pixels)
        {
            offset += pixels;
            NotifyViewChanged();
            InvalidateVisual();
        }

        /// <summary>Makes a marker move by the same route a drag takes, for tests that have no mouse (a gesture's end commits once).</summary>
        internal void CommitDragFor(IEnumerable<(double Sample, double Beat)> list) => MarkersCommitted?.Invoke(list.ToList());

        /// <summary>Transparent overlay that renders only the 1.5 pt moving playback cursor line over <see cref="WarpEditor"/>.</summary>
        sealed class PlayheadOverlay : Avalonia.Controls.Control
        {
            readonly WarpEditor owner;

            public PlayheadOverlay(WarpEditor owner)
            {
                this.owner = owner;
                IsHitTestVisible = false;
                Focusable = false;
                ClipToBounds = true;
            }

            public override void Render(DrawingContext ctx)
            {
                if (owner.source == null || owner.map == null || double.IsNaN(owner.playhead)) return;
                double w = Bounds.Width, h = Bounds.Height;
                if (w <= 0 || h <= TopBand + BottomBand + 4) return;
                double x = owner.X(owner.playhead);
                ctx.DrawLine(PlayPen, new Point(x, 0), new Point(x, h - BottomBand));
            }
        }
    }
}
