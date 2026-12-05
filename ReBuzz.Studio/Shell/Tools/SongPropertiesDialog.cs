// Fork (docs/specs/ux-overhaul.md P6b, §9): Edit ▸ Song Properties..., the song's timing in one place: tempo (BPM), ticks per beat (TPB)
// and the playback speed that ReBuzz.exe's toolbar has. The top bar's tempo field stays the quick way to the tempo. BPM and TPB are
// one undo step (AgentActions.SetTransport, as the tools do it); the ranges are the engine's (BPM 16-500, TPB 1-32). The playback speed is
// the engine's setting (a slow-down: 0 is normal, 20 is half speed, the sign is ignored) written as the percent of normal speed it gives,
// so normal reads 100% (UX48): percent = 100 / (|speed| / 20 + 1), and speed = 20 * (100 / percent - 1). UX48 also composes it as a
// StudioDialog (title in the body, a default and a Cancel).

using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell.Tools
{
    internal sealed class SongPropertiesDialog : Window
    {
        public const int MinBpm = 16, MaxBpm = 500, MinTpb = 1, MaxTpb = 32, MaxSpeed = 1000;

        /// <summary>The slowest playback the dialog writes: the percent of normal speed that the engine's largest slow-down (1000) gives, rounded up.</summary>
        public const int MinPercent = 2;

        /// <summary>The percent of normal speed that the engine's <paramref name="speed"/> setting plays at.</summary>
        internal static double PercentOf(int speed) => 100.0 / (Math.Abs(speed) / 20.0 + 1.0);

        /// <summary>The engine's setting for <paramref name="percent"/> of normal speed.</summary>
        internal static int SpeedOf(double percent) => (int)Math.Round(20.0 * (100.0 / percent - 1.0));

        static string PercentText(int speed) => PercentOf(speed).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        readonly ReBuzzCore core;
        internal readonly TextBox Bpm = Field("Tempo in beats per minute");
        internal readonly TextBox Tpb = Field("Ticks per beat");
        internal readonly TextBox Speed = Field("Playback speed");
        internal readonly TextBlock Problem = new TextBlock { Foreground = StudioTokens.ErrorTextBrush, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 360 };
        internal readonly Button Ok = StudioDialog.Primary();
        internal readonly Button CancelButton = StudioDialog.Secondary();

        static TextBox Field(string name)
        {
            var t = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(t, name);
            return t;
        }

        public SongPropertiesDialog(ReBuzzCore core)
        {
            this.core = core;
            Title = "Song Properties";
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            ShowInTaskbar = false;
            Background = StudioTokens.SurfaceBaseBrush;
            Bpm.Text = core.BPM.ToString(CultureInfo.InvariantCulture);
            Tpb.Text = core.TPB.ToString(CultureInfo.InvariantCulture);
            Speed.Text = PercentText(core.Speed);
            var grid = new Grid { RowSpacing = 8, ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            AddRow(grid, 0, "Tempo", Bpm, $"BPM, {MinBpm} to {MaxBpm}");
            AddRow(grid, 1, "Ticks per beat", Tpb, $"{MinTpb} to {MaxTpb}; a bar of 4/4 is four times this");
            AddRow(grid, 2, "Playback speed", Speed, $"{MinPercent}% to 100%; 100% is normal speed");
            Content = StudioDialog.Compose("Song Properties", new Avalonia.Controls.Control[] { grid, Problem }, Ok, CancelButton);
            foreach (var t in new[] { Bpm, Tpb, Speed }) t.PropertyChanged += (s, e) => { if (e.Property == TextBox.TextProperty) Validate(); };
            Ok.Click += (s, e) => { if (Apply()) Close(true); };
            CancelButton.Click += (s, e) => Close(false);
            Validate();
        }

        static void AddRow(Grid grid, int row, string label, TextBox box, string hint)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, Foreground = StudioTokens.TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center };
            var h = new TextBlock { Text = hint, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, FontSize = StudioTokens.FontBody - 1 };
            Grid.SetRow(l, row); Grid.SetRow(box, row); Grid.SetRow(h, row);
            Grid.SetColumn(box, 1); Grid.SetColumn(h, 2);
            grid.Children.Add(l); grid.Children.Add(box); grid.Children.Add(h);
        }

        /// <summary>The percent typed in the speed box ("50", "50%" or "62.5"), or null when it is not one in range.</summary>
        double? ParsePercent() =>
            double.TryParse((Speed.Text ?? "").Trim().TrimEnd('%').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= MinPercent && v <= 100 ? v : null;

        /// <summary>True while the box still shows the song's own setting (an out-of-range or rounded one is then left as it is).</summary>
        bool SpeedUntouched() => (Speed.Text ?? "").Trim() == PercentText(core.Speed);

        static int? Parse(TextBox t, int min, int max) =>
            int.TryParse(t.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= min && v <= max ? v : null;

        /// <summary>What is wrong with the numbers typed, or null.</summary>
        internal string Why()
        {
            if (Parse(Bpm, MinBpm, MaxBpm) == null) return $"Tempo is a whole number from {MinBpm} to {MaxBpm}.";
            if (Parse(Tpb, MinTpb, MaxTpb) == null) return $"Ticks per beat is a whole number from {MinTpb} to {MaxTpb}.";
            if (ParsePercent() == null && !SpeedUntouched()) return $"Playback speed is a percentage from {MinPercent}% to 100%.";
            return null;
        }

        void Validate()
        {
            Problem.Text = Why() ?? "";
            Ok.IsEnabled = Why() == null;
        }

        /// <summary>Writes the numbers to the song (the OK button): tempo and ticks per beat as one undo step.</summary>
        internal bool Apply()
        {
            if (Why() != null) return false;
            int bpm = Parse(Bpm, MinBpm, MaxBpm).Value, tpb = Parse(Tpb, MinTpb, MaxTpb).Value;
            if (bpm != core.BPM || tpb != core.TPB) AgentActions.SetTransport(core, bpm, tpb, core.Looping);
            // An untouched box leaves the engine's setting as it is (a negative one means the same slow-down; the rounding of the percent is not applied).
            if (!SpeedUntouched())
            {
                int speed = Math.Clamp(SpeedOf(ParsePercent().Value), 0, MaxSpeed);
                if (speed != core.Speed) core.Speed = speed;
            }
            return true;
        }

        public static Task Ask(ReBuzzCore core) => StudioDialog.Run(new SongPropertiesDialog(core));
    }
}
