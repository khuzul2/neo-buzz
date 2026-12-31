// Fork (docs/specs/ux-overhaul.md P5b, the Samples view): a wave drawn as its outline (the loudest and quietest sample of each column),
// the loop shaded between its points, and a line where the preview is. Read-only: the loop points are the numbers beside it.

using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Samples
{
    using Control = Avalonia.Controls.Control;

    internal sealed class WaveformView : Control
    {
        const int Bins = 1024;
        float[] lo = Array.Empty<float>(), hi = Array.Empty<float>();
        int count, loopStart, loopEnd;
        bool loop;
        double playhead = -1;

        public WaveformView()
        {
            Height = 140;
            MinWidth = 200;
            ClipToBounds = true;
            Focusable = false;
            Avalonia.Automation.AutomationProperties.SetName(this, "Waveform");
        }

        /// <summary>The columns drawn as (lowest, highest) per bin, for tests.</summary>
        internal int Peaks => lo.Length;

        /// <summary>Whether the wave has any sound in it (a column away from zero).</summary>
        internal bool HasSignal
        {
            get
            {
                for (int i = 0; i < lo.Length; i++) if (hi[i] > 0.001f || lo[i] < -0.001f) return true;
                return false;
            }
        }

        CancellationTokenSource cancel;
        Task computing = Task.CompletedTask;
        StreamGeometry cachedWaveGeometry;
        Size cachedWaveSize;
        float[] cachedLo, cachedHi;
        Color cachedLoopAccent;
        IBrush cachedLoopFill, cachedLoopEdge;

        /// <summary>The peaks of the last <see cref="Show"/> are drawn once this has finished (tests wait on it).</summary>
        internal Task Computing => computing;

        /// <summary>The active cancellation source of the current peak read, if any (for tests).</summary>
        internal CancellationTokenSource CurrentCancelSource => cancel;

        /// <summary>How many times the waveform StreamGeometry was constructed (for tests).</summary>
        internal int GeometryBuilds { get; private set; }

        /// <summary>
        /// Shows a layer: the loop and length at once, the peaks when a worker has read the samples (a long wave is millions of them, so
        /// never on the UI thread). A newer Show cancels and disposes the older CancellationTokenSource.
        /// </summary>
        public void Show(IWaveLayer layer, bool loopOn)
        {
            var old = cancel;
            cancel = null;
            if (old != null)
            {
                old.Cancel();
                old.Dispose();
            }
            lo = hi = Array.Empty<float>();
            cachedWaveGeometry = null;
            if (layer == null || layer.SampleCount <= 0)
            {
                count = 0;
                computing = Task.CompletedTask;
            }
            else
            {
                count = layer.SampleCount;
                loopStart = layer.LoopStart;
                loopEnd = layer.LoopEnd;
                var source = cancel = new CancellationTokenSource();
                var token = source.Token;
                int length = count;
                computing = Task.Run(() =>
                {
                    var peaks = ReadPeaks(layer, length, token);
                    if (peaks.lo == null || token.IsCancellationRequested) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        lo = peaks.lo;
                        hi = peaks.hi;
                        InvalidateVisual();
                    });
                });
            }
            loop = loopOn && loopEnd > loopStart;
            InvalidateVisual();
        }

        // A read is in chunks of at most this many samples (about a millisecond of reading), so a release of the layer (a clear, a replace, an undo) waits for one chunk at
        // most, and the worker stops between chunks when the layer is gone (CR24b).
        internal const int ChunkSamples = 65536;

        internal static (float[] lo, float[] hi) ReadPeaks(IWaveLayer layer, int count, CancellationToken token)
        {
            int bins = Math.Min(Bins, count);
            var lo = new float[bins];
            var hi = new float[bins];
            var buffer = new float[Math.Max(1, Math.Min(ChunkSamples, (int)Math.Ceiling(count / (double)bins)))];
            int channels = Math.Max(1, layer.ChannelCount);
            var core = layer as ReBuzz.Core.WaveLayerCore;
            for (int b = 0; b < bins; b++)
            {
                if (token.IsCancellationRequested || (core != null && core.IsReleased)) return (null, null);
                int from = (int)((long)b * count / bins), to = (int)((long)(b + 1) * count / bins);
                int n = Math.Max(1, to - from);
                float min = 0, max = 0;
                try
                {
                    for (int ch = 0; ch < channels; ch++)
                    {
                        for (int done = 0; done < n; done += buffer.Length)
                        {
                            if (token.IsCancellationRequested || (core != null && core.IsReleased)) return (null, null);
                            int m = Math.Min(buffer.Length, n - done);
                            layer.GetDataAsFloat(buffer, 0, 1, ch, from + done, m);
                            for (int i = 0; i < m; i++) { if (buffer[i] < min) min = buffer[i]; if (buffer[i] > max) max = buffer[i]; }
                        }
                    }
                }
                catch (Exception) { }
                lo[b] = min;
                hi[b] = max;
            }
            if (core != null && core.IsReleased) return (null, null);
            return (lo, hi);
        }

        /// <summary>Moves the loop shading (the points in samples).</summary>
        public void SetLoop(bool on, int start, int end)
        {
            loop = on && end > start;
            loopStart = start;
            loopEnd = end;
            InvalidateVisual();
        }

        /// <summary>Where the preview is, 0 to 1 of the wave; negative: not playing.</summary>
        public double Playhead
        {
            get => playhead;
            set { playhead = value; InvalidateVisual(); }
        }

        /// <summary>The wave's color (UX55, A-102): the one the Audio page's wave draws in (<c>SessionPalette.Fader</c>, the theme's accent), not the text color: it was pure white on the dark theme.</summary>
        internal static IBrush WaveBrush => StudioTokens.AccentBrush;

        static StreamGeometry BuildWaveGeometry(float[] loBins, float[] hiBins, int width, double mid)
        {
            double half = mid - 2;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                int bins = loBins.Length;
                double top0 = mid - Math.Clamp(hiBins[0], 0, 1) * half;
                c.BeginFigure(new Point(0, top0), true);
                for (int x = 0; x < width; x++)
                {
                    int bin = Math.Min(bins - 1, (int)((long)x * bins / Math.Max(1, width)));
                    double top = mid - Math.Clamp(hiBins[bin], 0, 1) * half;
                    c.LineTo(new Point(x, top));
                    c.LineTo(new Point(x + 1, top));
                }
                for (int x = width - 1; x >= 0; x--)
                {
                    int bin = Math.Min(bins - 1, (int)((long)x * bins / Math.Max(1, width)));
                    double top = mid - Math.Clamp(hiBins[bin], 0, 1) * half;
                    double bottom = Math.Max(top + 1.0, mid - Math.Clamp(loBins[bin], -1, 0) * half);
                    c.LineTo(new Point(x + 1, bottom));
                    c.LineTo(new Point(x, bottom));
                }
                c.EndFigure(true);
            }
            return g;
        }

        public override void Render(DrawingContext context)
        {
            var b = new Rect(Bounds.Size);
            context.FillRectangle(StudioTokens.SurfaceBaseBrush, b);
            double mid = b.Height / 2;
            context.FillRectangle(StudioTokens.SurfaceBorderBrush, new Rect(0, mid, b.Width, 1));
            if (count <= 0)
            {
                var t = new FormattedText("Empty", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, StudioTokens.FontBody, StudioTokens.TextSecondaryBrush);
                context.DrawText(t, new Point((b.Width - t.Width) / 2, mid - t.Height / 2));
                return;
            }
            if (loop)
            {
                double x0 = loopStart / (double)count * b.Width, x1 = loopEnd / (double)count * b.Width;
                var accent = StudioTokens.Accent;
                if (cachedLoopFill == null || cachedLoopAccent != accent)
                {
                    cachedLoopAccent = accent;
                    cachedLoopFill = new SolidColorBrush(accent, 0.18);
                    cachedLoopEdge = new SolidColorBrush(accent);
                }
                context.FillRectangle(cachedLoopFill, new Rect(x0, 0, Math.Max(1, x1 - x0), b.Height));
                context.FillRectangle(cachedLoopEdge, new Rect(x0, 0, 1.5, b.Height));
                context.FillRectangle(cachedLoopEdge, new Rect(Math.Max(0, x1 - 1.5), 0, 1.5, b.Height));
            }
            int width = (int)b.Width;
            if (lo.Length > 0 && width > 0 && b.Height > 4)
            {
                if (cachedWaveGeometry == null || cachedWaveSize != b.Size || !ReferenceEquals(cachedLo, lo) || !ReferenceEquals(cachedHi, hi))
                {
                    cachedWaveSize = b.Size;
                    cachedLo = lo;
                    cachedHi = hi;
                    cachedWaveGeometry = BuildWaveGeometry(lo, hi, width, mid);
                    GeometryBuilds++;
                }
                context.DrawGeometry(WaveBrush, null, cachedWaveGeometry);
            }
            if (playhead >= 0) context.FillRectangle(StudioTokens.PlayBrush, new Rect(Math.Clamp(playhead, 0, 1) * b.Width, 0, 1.5, b.Height));
        }
    }
}
