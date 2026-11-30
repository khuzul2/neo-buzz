// Fork (docs/specs/studio-mvp.md S7): About NeoBuzz Live, after ReBuzz.exe's AboutWindow: the build,
// what it is based on (ReBuzz, its authors and link), and the credits rolling slowly upwards (the WPF window's particles aren't ported).
// UX4 (#246): a dialog: the name and build as its heading, one line of what it is, the link, the copyright, Close.

using ReBuzz.Studio.Shell.Design;
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ReBuzz.Core;

namespace ReBuzz.Studio.Shell
{
    using Control = Avalonia.Controls.Control;

    internal sealed class AboutWindow : Window
    {
        readonly ScrollViewer scroll;
        readonly DispatcherTimer roll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        double hold = 3;     // seconds before the credits start to roll

        /// <summary>The one line that says what the app is.</summary>
        internal const string Tagline = "A music studio for making and playing songs live.";

        public AboutWindow()
        {
            Title = "About " + Product.Name;
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            ShowInTaskbar = false;
            Background = StudioTokens.SurfaceBaseBrush;
            Text = CreditsText();
            var credits = new TextBlock
            {
                Text = Thanks(),
                Foreground = StudioTokens.TextSecondaryBrush,
                FontSize = StudioTokens.FontBody,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 12, 0, 120),
            };
            scroll = new ScrollViewer
            {
                Content = credits,
                Height = 150,
                Width = 420,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var link = new Button { Content = Product.UpstreamUrl.Replace("https://", ""), HorizontalAlignment = HorizontalAlignment.Left, Foreground = StudioTokens.Themed(() => StudioTokens.Link) };
            link.Classes.Add("ghost");
            Avalonia.Automation.AutomationProperties.SetName(link, "Open the ReBuzz project page");
            ToolTip.SetTip(link, Product.UpstreamUrl);
            link.Click += (s, e) => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(Product.UpstreamUrl));
            var close = StudioDialog.Primary("Close");
            close.IsCancel = true;
            close.Click += (s, e) => Close();
            Content = StudioDialog.Compose(Heading(), new Control[]
            {
                new TextBlock { Text = Tagline, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                new TextBlock { Text = $"Based on {Product.Upstream} by {Product.UpstreamAuthors}", Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                link,
                new TextBlock { Text = Copyright(), Foreground = StudioTokens.TextSecondaryBrush, FontSize = StudioTokens.FontCaption },
                new Border { BorderBrush = StudioTokens.SurfaceBorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = scroll },
            }, close);
            roll.Tick += (s, e) =>
            {
                if ((hold -= roll.Interval.TotalSeconds) > 0) return;
                double end = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
                scroll.Offset = scroll.Offset.Y >= end ? new Vector(0, 0) : new Vector(0, scroll.Offset.Y + 1);
                if (scroll.Offset.Y == 0) hold = 3;
            };
            Opened += (s, e) => roll.Start();
            Closed += (s, e) => roll.Stop();
            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Escape), Command = new Command(Close) });
        }

        /// <summary>The credits (tests read them).</summary>
        public string Text { get; }

        /// <summary>The heading: the name and the build.</summary>
        static string Heading()
        {
            string number = BuildInfo.Number?.Trim();
            return Product.Name + (string.IsNullOrEmpty(number) ? "" : $" (build {number})");
        }

        static string Year()
        {
            string date = BuildInfo.Date?.Trim() ?? "";
            return date.Length >= 4 ? date.Substring(0, 4) : DateTime.Now.Year.ToString();
        }

        static string Copyright() => $"\u00A9 {Year()} WDE, MIT licence";

        static string CreditsText() =>
            Heading() + "\n" +
            Tagline + "\n" +
            "\n" +
            $"Based on {Product.Upstream}\nby {Product.UpstreamAuthors}\n{Product.UpstreamUrl.Replace("https://", "")}\n" +
            $"(C) {Year()} WDE, MIT licence\n" +
            "\n" +
            Thanks();

        static string Thanks() =>
            "Thank you for choosing NeoBuzz Live!\nIt is built on the ReBuzz\nDigital Audio Workstation.\nWe are grateful to all\nReBuzz contributors who have helped\nmake this software\nwhat it is today.\n\n" +
            "We encourage users and developers\nalike to continue using and\nimproving ReBuzz.\n\nLet's make music together!\n\n" +
            "Thanks to\n\nOskari Tammelin\nCreator of the original\nJeskola Buzz DAW\n\n" +
            "clvn - Buz\u00E8\nFrank Potulski - Polac VST Loaders\nMark Heath - NAudio\nAleksey Vaneev - r8brain-free-src\n" +
            "Mario Guggenberger - Managed Wrapper for LibSampleRate\nRyan Seghers - Spline code\nOlli Parviainen - SoundTouch\n" +
            "Jean-Marc Valin - rnnoise\nJagger - rnnoise-windows\nMarc Jacobi - VST.net\n\n" +
            "Joachip, unz, IX, retrofox, snowglobe,\nfbev, mantratronic, okp, mute, MarCNeT,\nGrzegorz Ga\u0142\u0119zowski, zeffii, thepedal...\n" +
            "For improvements, testing, support, problem\nsolving and late night brainstorming\n\n" +
            "Special Thanks to\nMicrosoft Bing Chat...\n\n...for AI generated examples,\ngraphics, and generating big chunk of\nthis about text.";

        static AboutWindow open;

        /// <summary>Shows About (one at a time).</summary>
        public static AboutWindow Open()
        {
            if (open != null)
            {
                open.Activate();
                return open;
            }
            open = new AboutWindow { WindowStartupLocation = WindowStartupLocation.CenterOwner };
            open.Closed += (s, e) => open = null;
            var owner = Dialogs.Owner;
            if (owner != null && owner.IsVisible) open.Show(owner);
            else
            {
                open.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                open.Show();
            }
            return open;
        }
    }
}
