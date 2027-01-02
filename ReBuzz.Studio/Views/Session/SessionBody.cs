// Fork: the Session View's body under its top bar (gallery win-703, mac-043/044): the grid with
// the scene column on its right, the Stop row under them, the mixer under that with the master strip
// under the scenes. The scene column and the master strip follow the last track while the tracks fit,
// and stay at the right edge (frozen, as Live's master track) when they don't: the tracks scroll under
// them, so scenes can always be launched. UX16 (A-009): the height has a budget. The Stop row is
// pinned (it never scrolls away and is never cut); the grid keeps room for at least five scene rows;
// the mixer gives way first (SessionView.FitMixer: compact, then hidden); what is left of the height
// the grid fills with spare empty rows (SessionView.FitRows). The clip panel sits beside all of it,
// full height (SessionView docks it first).

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class SessionView
    {
        /// <summary>The Stop row's height: a button, and the room around it.</summary>
        internal const double StopRowHeight = RowHeight + 8;

        /// <summary>The scene rows the grid keeps before the mixer gives way (fewer scenes: all of them).</summary>
        internal const int MinSceneRows = 5;
        internal const int LeastSceneRows = 2;

        internal sealed class SessionBody : Panel
        {
            readonly SessionView view;
            readonly Control tracks, scenes, stops, stopAll, mixer, master, hint;
            readonly Border fadeLeft = Fade(true), fadeRight = Fade(false);
            const double FadeWidth = 28;

            /// <summary>The window colour fading into the tracks at an edge (UX16, A-030): a cue that more of them are scrolled out of view.</summary>
            static Border Fade(bool left) => new Border
            {
                Width = FadeWidth,
                IsHitTestVisible = false,
                IsVisible = false,
                ZIndex = 5,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = SessionPalette.Window,       // follows the theme; the mask below only sets how much of it shows
                OpacityMask = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(left ? 0 : 1, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(left ? 1 : 0, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Colors.Black, 0), new GradientStop(Colors.Transparent, 1) }
                }
            };

            /// <summary>Shows the fades at the tracks' edges where tracks are out of view.</summary>
            public void SetFades(bool left, bool right)
            {
                fadeLeft.IsVisible = left;
                fadeRight.IsVisible = right;
            }

            internal bool FadeLeftShown => fadeLeft.IsVisible;
            internal bool FadeRightShown => fadeRight.IsVisible;

            readonly Border scenesDivider = new Border
            {
                Width = 1,
                Background = Shell.Design.StudioTokens.SurfaceBorderBrush,
                IsHitTestVisible = false,
                ZIndex = 4,
            };

            /// <param name="hint">The empty state, laid over the grid area: under its header, left of the scenes.</param>
            public SessionBody(SessionView view, Control tracks, Control scenes, Control stops, Control stopAll, Control mixer, Control master, Control hint)
            {
                this.hint = hint;
                this.view = view;
                this.tracks = tracks;
                this.scenes = scenes;
                this.stops = stops;
                this.stopAll = stopAll;
                this.mixer = mixer;
                this.master = master;
                Children.Add(tracks);
                Children.Add(scenes);
                Children.Add(stops);
                Children.Add(stopAll);
                Children.Add(mixer);
                Children.Add(master);
                hint.ZIndex = 3;
                Children.Add(hint);
                Children.Add(scenesDivider);
                Children.Add(fadeLeft);
                Children.Add(fadeRight);
            }

            /// <summary>True when the tracks overflow the left viewport and scroll horizontally beside the pinned Scenes column.</summary>
            public bool ScenesFrozen { get; private set; }

            /// <summary>The horizontal X offset where the right-pinned Scenes column begins.</summary>
            internal double ScenesLeft => leftWidth;

            double leftWidth, rightWidth, mixerHeight;

            protected override Size MeasureOverride(Size available)
            {
                var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
                scenes.Measure(infinite);
                stopAll.Measure(infinite);
                bool mixerShown = mixer.IsVisible;
                master.Measure(infinite);
                rightWidth = Math.Max(Math.Max(scenes.DesiredSize.Width, stopAll.DesiredSize.Width), mixerShown ? master.DesiredSize.Width : 0);
                // The columns keep a clean bounded width left of the pinned Scenes column.
                if (!double.IsInfinity(available.Width)) view.FitColumns(available.Width - rightWidth);
                tracks.Measure(infinite);
                stops.Measure(infinite);
                mixer.Measure(infinite);
                double leftWanted = Math.Max(Math.Max(tracks.DesiredSize.Width, stops.DesiredSize.Width), mixerShown ? mixer.DesiredSize.Width : 0);
                double width = double.IsInfinity(available.Width) ? leftWanted + rightWidth : available.Width;
                // Option 8: Scenes, Stop all, and Master stay glued to the right edge at all times; tracks scroll left of them.
                leftWidth = double.IsInfinity(available.Width) ? leftWanted : Math.Max(0, width - rightWidth);
                ScenesFrozen = leftWanted > leftWidth + 0.5;

                double natural = mixerShown ? Math.Max(mixer.DesiredSize.Height, master.DesiredSize.Height) : double.NaN;
                double height = double.IsInfinity(available.Height)
                    ? tracks.DesiredSize.Height + StopRowHeight + (mixerShown ? natural : 0)
                    : available.Height;
                if (!double.IsInfinity(available.Height))
                    view.FitMixer(height - StopRowHeight - view.MinGridHeight, height - StopRowHeight - view.LeastGridHeight, natural);
                // The mixer takes what it needs, but never the Stop row's or the grid's least.
                mixerHeight = mixerShown ? Math.Min(natural, Math.Max(0, height - StopRowHeight)) : 0;
                double gridHeight = Math.Max(0, height - StopRowHeight - mixerHeight);

                view.FitRows(gridHeight, ScenesFrozen);
                tracks.Measure(new Size(leftWidth, gridHeight));
                scenes.Measure(new Size(rightWidth, gridHeight));
                stops.Measure(new Size(leftWidth, StopRowHeight));
                stopAll.Measure(new Size(rightWidth, StopRowHeight));
                mixer.Measure(new Size(leftWidth, mixerHeight));
                master.Measure(new Size(rightWidth, mixerHeight));
                hint.Measure(new Size(Math.Max(0, width - rightWidth), Math.Max(0, gridHeight - view.headerHeight - Gap)));
                scenesDivider.Measure(new Size(1, height));
                fadeLeft.Measure(new Size(FadeWidth, height));
                fadeRight.Measure(new Size(FadeWidth, height));
                return new Size(width, height);
            }

            protected override Size ArrangeOverride(Size final)
            {
                double gridHeight = Math.Max(0, final.Height - StopRowHeight - mixerHeight);
                tracks.Arrange(new Rect(0, 0, leftWidth, gridHeight));
                scenes.Arrange(new Rect(leftWidth, 0, rightWidth, gridHeight));
                stops.Arrange(new Rect(0, gridHeight, leftWidth, StopRowHeight));
                stopAll.Arrange(new Rect(leftWidth, gridHeight, rightWidth, StopRowHeight));
                mixer.Arrange(new Rect(0, gridHeight + StopRowHeight, leftWidth, mixerHeight));
                master.Arrange(new Rect(leftWidth, gridHeight + StopRowHeight, rightWidth, mixerHeight));
                hint.Arrange(new Rect(0, view.headerHeight + Gap, Math.Max(0, final.Width - rightWidth), Math.Max(0, gridHeight - view.headerHeight - Gap)));
                scenesDivider.Arrange(new Rect(leftWidth, 0, 1, final.Height));
                fadeLeft.Arrange(new Rect(0, 0, FadeWidth, final.Height));
                fadeRight.Arrange(new Rect(Math.Max(0, leftWidth - FadeWidth - view.vBarWidth), 0, FadeWidth, final.Height));
                return final;
            }
        }

        /// <summary>
        /// Spare empty slots under a track's last scene, as many as the grid has room for (drawn,
        /// one control per column): double-click one to make a clip there, the scenes down to it
        /// added first.
        /// </summary>
        internal sealed class SpareSlots : Control
        {
            readonly SessionView view;
            readonly bool scenesColumn;

            public int Track { get; }

            public SpareSlots(SessionView view, int track, bool scenesColumn = false)
            {
                this.view = view;
                Track = track;
                this.scenesColumn = scenesColumn;
                ToolTip.SetTip(this, scenesColumn
                    ? "Room for more scenes: double-click to add the scenes down to here (+ Scene adds one)"
                    : "Empty slot below the last scene: double-click creates a clip here, adding the scenes down to it");
                SizeChanged += (s, e) => InvalidateVisual();
                PointerPressed += (s, e) =>
                {
                    if (!IsLeft(e, this) || e.ClickCount != 2) return;
                    int row = (int)(e.GetPosition(this).Y / (RowHeight + Gap));
                    if (scenesColumn) row++;      // #371: "+ Scene" has the first row
                    if (row >= 0 && row < Rows + (scenesColumn ? 1 : 0))
                        view.UseSpareRow(scenesColumn ? -1 : Track, view.sceneCount + row);
                    e.Handled = true;
                };
            }

            /// <summary>The rows drawn.</summary>
            public int Rows => (int)Math.Floor((Bounds.Height + 0.5) / (RowHeight + Gap));

            public override void Render(DrawingContext context)
            {
                context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));      // hit-testable everywhere (double-click)
                var brush = scenesColumn ? SessionPalette.Scene : SessionPalette.Empty;
                double width = Math.Max(0, Bounds.Width - (scenesColumn ? 0 : Gap));
                using (context.PushOpacity(0.55))
                    for (int i = 0; i < Rows; i++)
                        context.FillRectangle(brush, new Rect(0, i * (RowHeight + Gap), width, RowHeight));
            }
        }
    }
}
