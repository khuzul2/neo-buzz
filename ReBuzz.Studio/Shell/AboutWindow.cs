// Fork (docs/specs/studio-mvp.md S7): About NeoBuzz Live, after ReBuzz.exe's AboutWindow: the build,
// what it is based on (ReBuzz, its authors and link), and the credits rolling slowly upwards (the WPF window's particles aren't ported).
// UX4 (#246): a dialog: the name and build as its heading, one line of what it is, the link, the copyright, Close.
// UX48 (decision D4): the one place where third-party names appear in the UI: the rolling credits end with "Third-party software", the
// technologies and models NeoBuzz Live itself uses (ThirdParty, one list; the licence files hold the full texts).

using ReBuzz.Studio.Shell.Design;
using System;
using System.Linq;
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
                Text = Rolling(),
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

        static string Copyright() => $"\u00A9 {Year()} WDE, MIT license";

        static string CreditsText() =>
            Heading() + "\n" +
            Tagline + "\n" +
            "\n" +
            $"Based on {Product.Upstream}\nby {Product.UpstreamAuthors}\n{Product.UpstreamUrl.Replace("https://", "")}\n" +
            $"(C) {Year()} WDE, MIT license\n" +
            "\n" +
            Rolling();

        /// <summary>The heading over the third-party list in the credits.</summary>
        internal const string ThirdPartyHeading = "Third-party software";

        /// <summary>One third-party technology or model the app uses: its name, what it does here, who made it and its license.</summary>
        internal sealed record Credit(string Name, string Use, string Maker, string License);

        /// <summary>
        /// The list of third-party technologies and models, the one the credits are made from (a test checks every name is in them).
        /// The weights and licenses are the ones docs/specs/stem-separation.md section 6 and LinkHelper/README.md state.
        /// </summary>
        internal static readonly Credit[] ThirdParty =
        {
            new Credit("Ableton Link", "Tempo sync over the network, in a helper program", "Ableton AG", "GPL-2.0-or-later"), // wording-ok: a credit
            new Credit("Demucs", "Stem separation: the Fast and Balanced models", "Alexandre Défossez and Meta AI Research", "MIT license"),
            new Credit("BS-RoFormer", "Stem separation: the Best model", "Wei-Tsung Lu, Ju-Chiang Wang, Qiuqiang Kong and Yun-Ning Hung; code by ZFTurbo and lucidrains (MIT); weights by jarredou", "no license stated for the weights"),
            new Credit("ONNX Runtime", "Runs the stem models on this computer", "Microsoft", "MIT license"),
            new Credit("VST3", "Plug-in format", "Steinberg Media Technologies", "VST is a trademark of Steinberg Media Technologies GmbH"), // wording-ok: a credit
            new Credit("CLAP", "Plug-in format", "Bitwig and u-he, with contributors", "MIT license"), // wording-ok: a credit
            new Credit("Model Context Protocol", "How AI agents connect to the app", "Anthropic and contributors", "open specification"),
        };

        /// <summary>The third-party list as the credits show it: the heading, then each credit's name, what it does here, its maker and its license.</summary>
        internal static string ThirdPartyText() =>
            ThirdPartyHeading + "\n\n" +
            string.Join("\n\n", ThirdParty.Select(c => $"{c.Name}\n{c.Use}\n{c.Maker}\n{c.License}")) + "\n";

        /// <summary>What rolls: the thanks, then the third-party software.</summary>
        static string Rolling() => Thanks() + "\n\n" + ThirdPartyText();

        static string Thanks() =>
            "Thank you for choosing NeoBuzz Live!\nIt is built on the ReBuzz\nDigital Audio Workstation.\nWe are grateful to all\nReBuzz contributors who have helped\nmake this software\nwhat it is today.\n\n" +
            "We encourage users and developers\nalike to continue using and\nimproving ReBuzz.\n\nLet's make music together!\n\n" +
            "Thanks to\n\nOskari Tammelin\nCreator of the original\nJeskola Buzz DAW\n\n" + // wording-ok: a credit
            "clvn - Buz\u00E8\nFrank Potulski - Polac VST Loaders\nMark Heath - NAudio\nAleksey Vaneev - r8brain-free-src\n" + // wording-ok: a credit
            "Mario Guggenberger - Managed Wrapper for LibSampleRate\nRyan Seghers - Spline code\nOlli Parviainen - SoundTouch\n" +
            "Jean-Marc Valin - rnnoise\nJagger - rnnoise-windows\nMarc Jacobi - VST.net\n\n" +
            "Joachip, unz, IX, retrofox, snowglobe,\nfbev, mantratronic, okp, mute, MarCNeT,\nGrzegorz Ga\u0142\u0119zowski, zeffii, thepedal\u2026\n" +
            "For improvements, testing, support, problem\nsolving and late night brainstorming\n\n" +
            "Special Thanks to\nMicrosoft Bing Chat\u2026\n\n\u2026for AI generated examples,\ngraphics, and generating big chunk of\nthis about text.";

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
