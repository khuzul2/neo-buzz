// Fork: the Session View's body under its top bar (gallery win-703, mac-043/044): the grid with
// the scene column on its right, the mixer under them with the master strip under the scenes.
// The scene column and the master strip follow the last track while the tracks fit, and stay at
// the right edge (frozen, as Live's master track) when they don't: the tracks scroll under them,
// so scenes can always be launched. The mixer row is as tall as its taller half; the grid gets
// the rest, and fills it with spare empty rows (SessionView.FitRows). The clip panel sits beside
// all of it, full height (SessionView docks it first).

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class SessionView
    {
        internal sealed class SessionBody : Panel
        {
            readonly Control tracks, scenes, mixer, master;
            readonly Action<double, bool> fitRows;
            readonly Action<double> fitColumns;

            /// <param name="fitRows">Called with the grid's height before it is measured (and whether the tracks scroll sideways).</param>
            /// <param name="fitColumns">Called with the width the tracks have, before they are measured: the columns share it (UX16).</param>
            public SessionBody(Control tracks, Control scenes, Control mixer, Control master, Action<double, bool> fitRows, Action<double> fitColumns)
            {
                this.fitColumns = fitColumns;
                this.tracks = tracks;
                this.scenes = scenes;
                this.mixer = mixer;
                this.master = master;
                this.fitRows = fitRows;
                Children.Add(tracks);
                Children.Add(scenes);
                Children.Add(mixer);
                Children.Add(master);
            }

            /// <summary>The scene column stays at the right edge because the tracks don't fit.</summary>
            public bool ScenesFrozen { get; private set; }

            double leftWidth, rightWidth, mixerHeight;

            protected override Size MeasureOverride(Size available)
            {
                var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
                scenes.Measure(infinite);
                bool mixerShown = mixer.IsVisible;
                master.Measure(infinite);
                rightWidth = Math.Max(scenes.DesiredSize.Width, mixerShown ? master.DesiredSize.Width : 0);
                // The columns share the width left of the scene column (their own sum, when the view has no width to give).
                if (!double.IsInfinity(available.Width)) fitColumns(available.Width - rightWidth);
                tracks.Measure(infinite);
                mixer.Measure(infinite);
                double leftWanted = Math.Max(tracks.DesiredSize.Width, mixerShown ? mixer.DesiredSize.Width : 0);
                double width = double.IsInfinity(available.Width) ? leftWanted + rightWidth : available.Width;
                leftWidth = Math.Max(0, Math.Min(leftWanted, width - rightWidth));
                ScenesFrozen = leftWanted > leftWidth + 0.5;
                mixerHeight = mixerShown ? Math.Max(mixer.DesiredSize.Height, master.DesiredSize.Height) : 0;
                double height = double.IsInfinity(available.Height) ? tracks.DesiredSize.Height + mixerHeight : available.Height;
                double gridHeight = Math.Max(0, height - mixerHeight);

                fitRows(gridHeight, ScenesFrozen);
                tracks.Measure(new Size(leftWidth, gridHeight));
                scenes.Measure(new Size(rightWidth, gridHeight));
                mixer.Measure(new Size(leftWidth, mixerHeight));
                master.Measure(new Size(rightWidth, mixerHeight));
                return new Size(width, height);
            }

            protected override Size ArrangeOverride(Size final)
            {
                double gridHeight = Math.Max(0, final.Height - mixerHeight);
                tracks.Arrange(new Rect(0, 0, leftWidth, gridHeight));
                scenes.Arrange(new Rect(leftWidth, 0, rightWidth, gridHeight));
                mixer.Arrange(new Rect(0, gridHeight, leftWidth, mixerHeight));
                master.Arrange(new Rect(leftWidth, gridHeight, rightWidth, mixerHeight));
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
                    if (row >= 0 && row < Rows)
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
