// Fork (docs/specs/ux-overhaul.md P6b, §9): "Signal Analysis..." on a machine's menu (and the Master's), after BuzzGUI.MachineView's
// SignalAnalysisWindow: the spectrum (2048-point FFT, a choice of windows, a peak line that falls slowly) and the scope of what the
// machine sends out. For a machine with several outputs, the output to look at is chosen; for the Master, its tap. The tap
// copies into a ring made up front (SignalTap: no allocation, no lock on the engine's thread); the window draws at 30 frames a second
// and subscribes only while it is open.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;


namespace ReBuzz.Studio.Shell.Tools
{
    internal sealed class SignalAnalysisWindow : ToolWindow
    {
        public const string PlacementName = "SignalAnalysis";
        const int FftSize = 2048;

        // The traces' colours are the graph series of the tokens (sky, then its partner amber), which follow the theme; the peak line is
        // the secondary text colour. Play green and the accent stay what they mean.
        internal static readonly IBrush LeftBrush = StudioTokens.Themed(() => StudioTokens.Of(Tokens.Series[0]));
        internal static readonly IBrush RightBrush = StudioTokens.Themed(() => StudioTokens.Of(Tokens.Series[1]));
        internal static readonly IBrush PeakBrush = StudioTokens.TextSecondaryBrush;

        readonly IMachine machine;
        readonly bool master;
        readonly SignalTap tap = new SignalTap();
        readonly Spectrum spectrum = new Spectrum(FftSize);
        readonly double[] left = new double[FftSize], right = new double[FftSize];
        readonly double[] dbL = new double[FftSize / 2], dbR = new double[FftSize / 2], peak = new double[FftSize / 2];
        readonly ComboBox windows = new ComboBox { ItemsSource = Spectrum.Windows, SelectedIndex = 0, MinWidth = 140 };
        readonly ComboBox outputs = new ComboBox { MinWidth = 180 };
        readonly Plot plot = new Plot();
        readonly TextBlock info = Label("No signal", secondary: true);
        IMachineConnection selected;
        ISong subscribedSong;
        bool listening;
        DateTime lastTick = DateTime.UtcNow;
        long lastWritten = -1;
        int lastCopied;
        int lastWindowIndex;
        int lastRate = -1;
        bool dbAtFloor = true;
        int dataVersion;
        int peakVersion;

        SignalAnalysisWindow(StudioHost host, IMachine machine) : base(host, "Signal Analysis: " + machine.Name, PlacementName, 720, 460, refreshMs: 33)
        {
            this.machine = machine;
            master = machine.DLL.Info.Type == MachineType.Master;
            AutomationProperties.SetName(this, Title);
            AutomationProperties.SetName(windows, "FFT window");
            AutomationProperties.SetName(outputs, "Output to analyze");
            AutomationProperties.SetName(plot, "Spectrum and scope");
            Array.Fill(peak, -120);
            Array.Fill(dbL, -120);
            Array.Fill(dbR, -120);
            windows.SelectionChanged += (s, e) =>
            {
                spectrum.SetWindow(Spectrum.Windows[Math.Max(0, windows.SelectedIndex)]);
                Tick();
            };
            outputs.SelectionChanged += (s, e) =>
            {
                if (outputs.SelectedIndex >= 0 && outputs.SelectedIndex < machine.Outputs.Count) Select(machine.Outputs[outputs.SelectedIndex]);
            };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(12, 8) };
            bar.Children.Add(Label("Window"));
            bar.Children.Add(windows);
            if (!master)
            {
                bar.Children.Add(Label("Output"));
                bar.Children.Add(outputs);
            }
            var reset = new Button { Content = "Reset Peaks" };
            reset.Click += (s, e) =>
            {
                Array.Fill(peak, -120);
                peakVersion++;
                plot.Update(this, Math.Max(1, Core?.SelectedAudioDriverSampleRate ?? 44100), left, right, dataVersion, peakVersion, force: true);
            };
            AutomationProperties.SetName(reset, "Reset Peaks");
            bar.Children.Add(reset);
            var dock = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            info.Margin = new Thickness(12, 4, 12, 8);
            var legend = Legend();
            DockPanel.SetDock(legend, Dock.Right);
            var foot = new DockPanel { LastChildFill = true, Children = { legend, info } };
            DockPanel.SetDock(foot, Dock.Bottom);
            dock.Children.Add(bar);
            dock.Children.Add(foot);
            dock.Children.Add(plot);
            Content = ToolWindowHeader.Wrap(this, Title, dock);
            RefreshOutputs();
            Closed += (s, e) => { if (current == this) current = null; };
        }

        /// <summary>What each trace is: a swatch of its colour and its name, under the plot.</summary>
        static StackPanel Legend()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(12, 4, 12, 8), Tag = "legend" };
            foreach (var (name, brush, tip) in new[]
            {
                ("L", LeftBrush, "The left channel"), ("R", RightBrush, "The right channel"), ("Peak", PeakBrush, "The highest level each frequency has reached (it falls slowly)"),
            })
            {
                var swatch = new Border { Width = 14, Height = 3, CornerRadius = new CornerRadius(1.5), Background = brush, VerticalAlignment = VerticalAlignment.Center };
                var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { swatch, Label(name, secondary: true) } };
                ToolTip.SetTip(item, tip);
                row.Children.Add(item);
            }
            return row;
        }

        static SignalAnalysisWindow current;
        internal static SignalAnalysisWindow Current => current;

        /// <summary>Opens the analysis of <paramref name="machine"/> (its own window; a second ask brings it to the front).</summary>
        public static SignalAnalysisWindow Open(StudioHost host, IMachine machine, Window owner = null)
        {
            if (current != null && current.machine == machine)
            {
                current.Activate();
                return current;
            }
            current?.Close();
            current = new SignalAnalysisWindow(host, machine);
            ShowOver(current, owner);
            return current;
        }

        internal SignalTap Tap => tap;
        internal Spectrum Analyser => spectrum;
        internal double[] SpectrumLeft => dbL;
        internal double[] SpectrumRight => dbR;
        internal string InfoText => info.Text;
        internal ComboBox WindowChoice => windows;
        internal ComboBox OutputChoice => outputs;
        internal bool Listening => listening;
        internal int FftRuns { get; private set; }
        internal int GeometryBuilds => plot.GeometryBuilds;

        void RefreshOutputs()
        {
            if (master) return;
            var names = machine.Outputs.Select(c => "to " + c.Destination.Name).ToList();
            if (outputs.ItemCount == names.Count && outputs.Items.Cast<string>().SequenceEqual(names) && selected != null && machine.Outputs.Contains(selected)) return;
            outputs.ItemsSource = names;
            var keep = selected != null && machine.Outputs.Contains(selected) ? selected : machine.Outputs.FirstOrDefault();
            Select(keep);
            outputs.SelectedIndex = keep == null ? -1 : machine.Outputs.ToList().IndexOf(keep);
        }

        void Select(IMachineConnection c)
        {
            if (c == selected) return;
            if (selected != null && listening) selected.Tap -= OnTap;
            selected = c;
            if (selected != null && listening) selected.Tap += OnTap;
        }

        void OnTap(float[] samples, bool stereo, SongTime time) => tap.Add(samples, stereo);

        void OnMachineRemoved(IMachine removed)
        {
            if (!ReferenceEquals(removed, machine)) return;
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Close();
            else Avalonia.Threading.Dispatcher.UIThread.Post(Close);
        }

        protected override void Attach()
        {
            listening = true;
            if (Core?.Song != null)
            {
                subscribedSong = Core.Song;
                subscribedSong.MachineRemoved += OnMachineRemoved;
                if (!subscribedSong.Machines.Contains(machine))
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(Close);
                    return;
                }
            }
            if (master) Core.MasterTap += OnTap;
            else if (selected != null) selected.Tap += OnTap;
        }

        protected override void Detach()
        {
            listening = false;
            if (subscribedSong != null)
            {
                subscribedSong.MachineRemoved -= OnMachineRemoved;
                subscribedSong = null;
            }
            if (master) { if (Core != null) Core.MasterTap -= OnTap; }
            else if (selected != null) selected.Tap -= OnTap;
        }

        static bool IsSilent(double[] a, double[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i]) > 1e-6 || Math.Abs(b[i]) > 1e-6) return false;
            return true;
        }

        internal static string FormatInfoText(int copiedFrames, double hz, double levelDb)
        {
            if (copiedFrames == 0 || levelDb <= -119) return "No signal";
            string hzText = hz.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "\u00A0Hz";
            double roundedDb = Math.Round(levelDb, 1);
            string rawDb = Math.Abs(roundedDb) < 0.05
                ? "0.0"
                : roundedDb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace('-', '\u2212');
            return $"Peak {hzText} at {rawDb}\u00A0dB";
        }

        internal override void Tick()
        {
            RefreshOutputs();
            int rate = Math.Max(1, Core?.SelectedAudioDriverSampleRate ?? 44100);
            var now = DateTime.UtcNow;
            double fall = 20 * Math.Min(0.5, Math.Max(0, (now - lastTick).TotalSeconds));     // the peak line falls 20 dB a second
            lastTick = now;

            long written = tap.Written;
            int winIdx = Math.Max(0, windows.SelectedIndex);
            bool newTap = written != lastWritten;
            bool windowChanged = winIdx != lastWindowIndex;
            lastWindowIndex = winIdx;

            bool dataChanged = false;
            if (newTap || (windowChanged && lastCopied > 0))
            {
                if (newTap)
                {
                    lastCopied = tap.CopyLatest(left, right);
                    lastWritten = written;
                }
                if (lastCopied == 0 || IsSilent(left, right))
                {
                    if (!dbAtFloor)
                    {
                        Array.Fill(dbL, -120);
                        Array.Fill(dbR, -120);
                        dbAtFloor = true;
                        dataChanged = true;
                    }
                }
                else
                {
                    spectrum.Magnitudes(left, dbL);
                    spectrum.Magnitudes(right, dbR);
                    FftRuns += 2;
                    dbAtFloor = false;
                    dataChanged = true;
                }
            }

            bool peakChanged = false;
            for (int i = 0; i < peak.Length; i++)
            {
                double next = Math.Max(-120.0, Math.Max(Math.Max(dbL[i], dbR[i]), peak[i] - fall));
                if (Math.Abs(next - peak[i]) > 1e-6)
                {
                    if (peak[i] > -90.0 || next > -90.0) peakChanged = true;
                    peak[i] = next;
                }
            }

            if (dataChanged) dataVersion++;
            if (peakChanged) peakVersion++;

            if (dataChanged || lastRate != rate)
            {
                int top = 0;
                if (!dbAtFloor)
                    for (int i = 1; i < peak.Length; i++) if (dbL[i] > dbL[top] || dbR[i] > dbR[top]) top = i;
                double hz = (double)top * rate / FftSize;
                double level = dbAtFloor ? -120 : Math.Max(dbL[top], dbR[top]);
                string nextInfo = FormatInfoText(lastCopied, hz, level);
                if (info.Text != nextInfo) info.Text = nextInfo;
            }

            bool firstShow = lastRate < 0;
            bool rateChanged = lastRate != rate;
            lastRate = rate;
            plot.Update(this, rate, left, right, dataVersion, peakVersion, force: firstShow || rateChanged);
        }

        /// <summary>The drawing: the spectrum on a log frequency axis (20 Hz to the Nyquist) and -90 to 0 dB, the scope under it.</summary>
        sealed class Plot : Avalonia.Controls.Control
        {
            static readonly Pen GridPen = new Pen(StudioTokens.GridLineBrush, 1);
            static readonly Pen PeakPen = new Pen(PeakBrush, 1);
            static readonly Pen LeftSpecPen = new Pen(LeftBrush, 1.5);
            static readonly Pen RightSpecPen = new Pen(RightBrush, 1.5);
            static readonly Pen LeftScopePen = new Pen(LeftBrush, 1);
            static readonly Pen RightScopePen = new Pen(RightBrush, 1);
            static readonly int[] DbMarks = { 0, -15, -30, -45, -60, -75, -90 };
            static readonly double[] FreqMarks = { 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };

            SignalAnalysisWindow owner;
            int rate = 44100;
            double[] l, r;
            int dataVersion = -1, peakVersion = -1;

            int builtDataVersion = -1, builtPeakVersion = -1, builtRate = -1;
            Rect builtSpec, builtScope;
            StreamGeometry peakGeom, dbLGeom, dbRGeom, scopeLGeom, scopeRGeom;
            FormattedText[] dbLabels, freqLabels;
            Avalonia.Media.Color cachedLabelColor;

            public int GeometryBuilds { get; private set; }

            public void Update(SignalAnalysisWindow o, int sampleRate, double[] left, double[] right, int nextDataVersion, int nextPeakVersion, bool force)
            {
                bool changed = force || owner != o || rate != sampleRate || dataVersion != nextDataVersion || peakVersion != nextPeakVersion;
                owner = o;
                rate = sampleRate;
                l = left;
                r = right;
                dataVersion = nextDataVersion;
                peakVersion = nextPeakVersion;
                if (changed) InvalidateVisual();
            }

            void EnsureAxisLabels()
            {
                var color = StudioTokens.TextSecondary;
                if (dbLabels != null && cachedLabelColor == color) return;
                cachedLabelColor = color;
                var brush = new SolidColorBrush(color);
                dbLabels = new FormattedText[DbMarks.Length];
                for (int i = 0; i < DbMarks.Length; i++)
                {
                    int db = DbMarks[i];
                    string s = db == 0 ? "0" : "\u2212" + (-db).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    dbLabels[i] = new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, brush);
                }
                freqLabels = new FormattedText[FreqMarks.Length];
                for (int i = 0; i < FreqMarks.Length; i++)
                {
                    double f = FreqMarks[i];
                    string s = f >= 1000 ? (f / 1000).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "\u00A0kHz" : f.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "\u00A0Hz";
                    freqLabels[i] = new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, brush);
                }
            }

            public override void Render(DrawingContext ctx)
            {
                var b = new Rect(Bounds.Size);
                ctx.FillRectangle(StudioTokens.SurfaceViewBrush, b);
                if (owner == null || b.Width < 40 || b.Height < 60) return;
                double scopeH = Math.Min(110, b.Height * 0.3);
                var spec = new Rect(40, 8, b.Width - 52, b.Height - scopeH - 40);
                var sc = new Rect(40, b.Height - scopeH - 8 + 22, b.Width - 52, scopeH - 22);

                EnsureAxisLabels();
                for (int i = 0; i < DbMarks.Length; i++)
                {
                    int db = DbMarks[i];
                    double y = spec.Y + spec.Height * (-db / 90.0);
                    ctx.DrawLine(GridPen, new Point(spec.X, y), new Point(spec.Right, y));
                    ctx.DrawText(dbLabels[i], new Point(4, y - 7));
                }
                double nyq = rate / 2.0, lo = Math.Log10(20), hi = Math.Log10(nyq);
                for (int i = 0; i < FreqMarks.Length; i++)
                {
                    double f = FreqMarks[i];
                    if (f >= nyq) continue;
                    double x = spec.X + spec.Width * (Math.Log10(f) - lo) / (hi - lo);
                    ctx.DrawLine(GridPen, new Point(x, spec.Y), new Point(x, spec.Bottom));
                    ctx.DrawText(freqLabels[i], new Point(x - freqLabels[i].Width / 2, spec.Bottom + 2));
                }

                bool layoutChanged = spec != builtSpec || sc != builtScope || rate != builtRate;
                if (layoutChanged || peakVersion != builtPeakVersion || peakGeom == null)
                {
                    peakGeom = BuildCurve(owner.peak, spec, nyq, lo, hi);
                    builtPeakVersion = peakVersion;
                    GeometryBuilds++;
                }
                if (layoutChanged || dataVersion != builtDataVersion || dbLGeom == null)
                {
                    dbLGeom = BuildCurve(owner.dbL, spec, nyq, lo, hi);
                    dbRGeom = BuildCurve(owner.dbR, spec, nyq, lo, hi);
                    scopeLGeom = BuildScope(l, sc);
                    scopeRGeom = BuildScope(r, sc);
                    builtDataVersion = dataVersion;
                    GeometryBuilds += 4;
                }
                builtSpec = spec;
                builtScope = sc;
                builtRate = rate;

                if (peakGeom != null) ctx.DrawGeometry(null, PeakPen, peakGeom);
                if (dbLGeom != null) ctx.DrawGeometry(null, LeftSpecPen, dbLGeom);
                if (dbRGeom != null) ctx.DrawGeometry(null, RightSpecPen, dbRGeom);
                ctx.DrawRectangle(null, GridPen, sc);
                if (scopeLGeom != null) ctx.DrawGeometry(null, LeftScopePen, scopeLGeom);
                if (scopeRGeom != null) ctx.DrawGeometry(null, RightScopePen, scopeRGeom);
            }

            static StreamGeometry BuildCurve(double[] db, Rect area, double nyq, double lo, double hi)
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    bool first = true;
                    for (int k = 1; k < db.Length; k++)
                    {
                        double f = k * nyq / db.Length;
                        if (f < 20) continue;
                        double x = area.X + area.Width * (Math.Log10(f) - lo) / (hi - lo);
                        double y = area.Y + area.Height * Math.Clamp(-db[k] / 90.0, 0, 1);
                        if (first) { c.BeginFigure(new Point(x, y), false); first = false; }
                        else c.LineTo(new Point(x, y));
                    }
                    if (!first) c.EndFigure(false);
                }
                return g;
            }

            static StreamGeometry BuildScope(double[] x, Rect area)
            {
                if (x == null) return null;
                const int frames = 512;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    for (int i = 0; i < frames; i++)
                    {
                        double v = Math.Clamp(x[x.Length - frames + i], -1, 1);
                        var p = new Point(area.X + area.Width * i / (frames - 1), area.Y + area.Height * (0.5 - v / 2));
                        if (i == 0) c.BeginFigure(p, false); else c.LineTo(p);
                    }
                    c.EndFigure(false);
                }
                return g;
            }
        }
    }
}
