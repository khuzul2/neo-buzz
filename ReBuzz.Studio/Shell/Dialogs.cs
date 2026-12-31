// Fork (docs/specs/studio-mvp.md): the studio's message boxes, built on Avalonia windows (it has
// none of its own). Async for the studio's own flows; Modal() runs one to its answer for the
// engine's synchronous questions (IUserMessages.Ask), in a nested dispatcher frame. Dangerous questions
// name their buttons and default to the safe answer (DialogChoices; UX review).

using ReBuzz.Studio.Shell.Design;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Styling;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ReBuzz.Core;

namespace ReBuzz.Studio.Shell
{
    using Control = Avalonia.Controls.Control;

    internal static class Dialogs
    {
        /// <summary>
        /// Tests answer here instead of a window: (message, caption, buttons) → the answer, or
        /// null to show the window after all.
        /// </summary>
        public static Func<string, string, UserButtons, UserAnswer?> Responder { get; set; }

        /// <summary>The window dialogs belong to: the active one, else the main window.</summary>
        public static Window Owner =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive)
            ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        public static Task<UserAnswer> Ask(string message, string caption, UserButtons buttons) => Ask(message, caption, buttons, null);

        /// <summary>
        /// A question with its own buttons (<see cref="DialogChoices"/>: verbs, the answer Return gives, the safe one Escape
        /// and closing give). Without them: Yes, OK first and the default; Escape and closing give Cancel, else No.
        /// </summary>
        public static async Task<UserAnswer> Ask(string message, string caption, UserButtons buttons, DialogChoices choices)
        {
            if (Responder?.Invoke(message, caption, buttons) is UserAnswer answered) return answered;
            var closed = new TaskCompletionSource<UserAnswer>();
            var window = Build(message, caption, buttons, choices, OperatingSystem.IsMacOS(), a => closed.TrySetResult(a));
            _ = StudioDialog.Run(window);
            return await closed.Task;
        }

        /// <summary>The answers a kind of question offers, in the order given.</summary>
        internal static UserAnswer[] Answers(UserButtons buttons) => buttons switch
        {
            UserButtons.OkCancel => new[] { UserAnswer.Ok, UserAnswer.Cancel },
            UserButtons.YesNoCancel => new[] { UserAnswer.Yes, UserAnswer.No, UserAnswer.Cancel },
            UserButtons.YesNo => new[] { UserAnswer.Yes, UserAnswer.No },
            _ => new[] { UserAnswer.Ok },
        };

        /// <summary>
        /// The buttons' order, left to right: on a Mac the default rightmost and the safe one beside it, the others (Don't
        /// Save) to the left, as macOS's alerts have them; elsewhere the default first and the safe one last.
        /// </summary>
        internal static UserAnswer[] Order(UserAnswer[] answers, UserAnswer @default, UserAnswer safe, bool mac)
        {
            var others = answers.Where(a => a != @default && a != safe).ToList();
            var order = new System.Collections.Generic.List<UserAnswer>();
            if (mac)
            {
                order.AddRange(others);
                if (safe != @default) order.Add(safe);
                order.Add(@default);
            }
            else
            {
                order.Add(@default);
                order.AddRange(others);
                if (safe != @default) order.Add(safe);
            }
            return order.ToArray();
        }

        /// <summary>The question's window; <paramref name="answered"/> gets the answer as it closes (the safe one if closed otherwise).</summary>
        internal static Window Build(string message, string caption, UserButtons buttons, DialogChoices choices, bool mac, Action<UserAnswer> answered)
        {
            var answers = Answers(buttons);
            var safe = choices?.Safe is UserAnswer s0 && answers.Contains(s0) ? s0
                : answers.Contains(UserAnswer.Cancel) ? UserAnswer.Cancel : answers.Contains(UserAnswer.No) ? UserAnswer.No : answers.Last();
            var @default = choices?.Default is UserAnswer d0 && answers.Contains(d0) ? d0 : answers[0];
            var window = StudioDialog.Create(caption);
            var answer = safe;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = StudioDialog.ButtonSpacing };
            foreach (var choice in Order(answers, @default, safe, mac))
            {
                string label = choices?.Labels != null && choices.Labels.TryGetValue(choice, out var l) ? l : choice == UserAnswer.Ok ? "OK" : choice.ToString();
                var b = choice == @default ? StudioDialog.Primary(label) : StudioDialog.Secondary(label, cancel: choice == safe);
                b.IsCancel = choice == safe;
                b.Tag = choice;
                // Fork (ux-overhaul.md P1, mac-321): the default answer accented (Return gives it; both buttons were the same grey,
                // 1.66:1), an answer that can't be taken back in the record red.
                if (choices?.Destructive == choice) b.Foreground = Design.StudioTokens.RecordBrush;
                b.Click += (s, e) => { answer = choice; window.Close(); };
                row.Children.Add(b);
            }
            // The title in the body names what is asked (DialogChoices.Title), else the window's caption; the message is under it.
            var body = StudioDialog.Compose(choices?.Title ?? caption, new Control[] { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } }, row);
            body.MaxWidth = 520;
            window.Content = body;
            window.Closed += (s, e) => answered(answer);
            return window;
        }

        public static Task Info(string message, string caption) => Ask(message, caption, UserButtons.Ok);

        /// <summary>
        /// An error: what happened in words, and what went wrong technically under Details (closed
        /// at first; its text can be selected and copied). Tests answer it with <see cref="Responder"/> (OK).
        /// </summary>
        public static async Task Error(string message, string caption, string details)
        {
            if (Responder?.Invoke(message, caption, UserButtons.Ok) is UserAnswer) return;
            await StudioDialog.Run(BuildError(message, caption, details));
        }

        /// <summary>
        /// What an error's heading says (UX48): the caption names the action ("Open Song") where the caller knew it; the engine often passes the app's
        /// own name (or nothing) as the caption, which says nothing about the error, so the heading reads "Something went wrong".
        /// </summary>
        internal static string ErrorHeading(string caption) =>
            string.IsNullOrWhiteSpace(caption) || string.Equals(caption.Trim(), Product.Name, StringComparison.OrdinalIgnoreCase)
                ? "Something went wrong"
                : caption;

        /// <summary>The error's window: its title, the message, Details as a disclosure (closed), OK (Return and Escape).</summary>
        internal static Window BuildError(string message, string caption, string details)
        {
            var window = StudioDialog.Create(ErrorHeading(caption));
            var ok = StudioDialog.Primary("OK");
            ok.IsCancel = true;
            ok.Click += (s, e) => window.Close();
            var box = new TextBox
            {
                Text = details ?? "",
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace"),
                FontSize = 11,
                MaxHeight = 220,
                MinWidth = 440,
                Tag = "details",
            };
            var expander = new Expander { Header = "Details", Content = box, IsExpanded = false, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = !string.IsNullOrWhiteSpace(details) };
            Disclosure(expander);
            var body = StudioDialog.Compose(ErrorHeading(caption), new Control[]
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Tag = "message" },
                expander,
            }, ok);
            body.Width = 480 + 2 * StudioDialog.Margin;
            window.Content = body;
            return window;
        }

        /// <summary>An expander drawn as a disclosure: its header a flat line in the secondary text colour, not a full-width box.</summary>
        static void Disclosure(Expander expander)
        {
            expander.Background = Brushes.Transparent;
            expander.BorderThickness = new Thickness(0);
            expander.Padding = new Thickness(0);
            expander.Foreground = StudioTokens.TextSecondaryBrush;
            expander.Styles.Add(new Style(x => x.OfType<Expander>().Template().OfType<Avalonia.Controls.Primitives.ToggleButton>().Name("ExpanderHeader"))
            {
                Setters =
                {
                    new Setter(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, Brushes.Transparent),
                    new Setter(Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                },
            });
            expander.Styles.Add(new Style(x => x.OfType<Expander>().Template().OfType<Border>().Name("ExpanderContent"))
            {
                Setters =
                {
                    new Setter(Border.BackgroundProperty, Brushes.Transparent),
                    new Setter(Border.BorderThicknessProperty, new Thickness(0)),
                    new Setter(Border.PaddingProperty, new Thickness(0, 4, 0, 0)),
                },
            });
        }

        /// <summary>Tests answer text questions here: (title, current) → the text, or null for cancel.</summary>
        public static Func<string, string, string> TextResponder { get; set; }

        /// <summary>A line of text (a machine's new name…); null when cancelled.</summary>
        public static async Task<string> AskText(string title, string current)
        {
            if (TextResponder != null) return TextResponder(title, current);
            var window = BuildText(title, current, null, "Name", null, out var result);
            await StudioDialog.Run(window);
            return result.Value;
        }

        /// <summary>The text prompt's window: the action as its title, a labelled field, OK (Return) and Cancel (Escape).</summary>
        internal static Window BuildText(string title, string current, string prompt, string label, Func<string, string> validate, out StrongBox<string> result)
        {
            var answer = new StrongBox<string>();
            result = answer;
            var box = new TextBox { Text = current ?? "", MinWidth = 260 };
            AutomationProperties.SetName(box, label);
            var error = new TextBlock { Foreground = StudioTokens.ErrorTextBrush, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, IsVisible = false, Tag = "error" };
            var window = StudioDialog.Create(title);
            var ok = StudioDialog.Primary();
            var cancel = StudioDialog.Secondary();
            void Check()
            {
                string problem = validate?.Invoke(box.Text);
                error.Text = problem ?? "";
                error.IsVisible = problem != null;
                ok.IsEnabled = problem == null;
            }
            if (validate != null) box.TextChanged += (s, e) => Check();
            ok.Click += (s, e) =>
            {
                Check();
                if (!ok.IsEnabled) return;
                answer.Value = box.Text;
                window.Close();
            };
            cancel.Click += (s, e) => window.Close();
            var content = new List<Control>();
            if (!string.IsNullOrEmpty(prompt)) content.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, Foreground = StudioTokens.TextSecondaryBrush });
            content.Add(new StackPanel
            {
                Spacing = 4,
                Children = { new TextBlock { Text = label, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush }, box },
            });
            content.Add(error);
            window.Content = StudioDialog.Compose(title, content, ok, cancel);
            Check();
            window.Opened += (s, e) => { box.Focus(); box.SelectAll(); };
            return window;
        }

        /// <summary>
        /// A line of text checked as it is typed: <paramref name="validate"/> gives what's wrong with
        /// it (null: nothing), shown under the box, and OK waits until it is right, so an answer is
        /// never dropped without a word (Set Time Signature ignored "4/4", gallery mac-336). Null when
        /// cancelled. With <see cref="TextResponder"/> (tests), an answer that isn't right is null.
        /// </summary>
        public static async Task<string> AskText(string title, string current, string prompt, Func<string, string> validate)
        {
            if (TextResponder != null)
            {
                string answer = TextResponder(title, current);
                return answer != null && validate(answer) == null ? answer : null;
            }
            // The field's label: the title without its verb ("Set Time Signature": "Time Signature").
            string label = title != null && title.StartsWith("Set ", StringComparison.Ordinal) ? title.Substring(4) : "Value";
            var window = BuildText(title, current, prompt, label, validate, out var result);
            await StudioDialog.Run(window);
            return result.Value;
        }

        static bool inModal;

        /// <summary>True while a synchronous modal frame is open on the UI thread.</summary>
        internal static bool IsModalOpen => inModal;

        static T SafeModalDefault<T>() =>
            typeof(T) == typeof(UserAnswer) ? (T)(object)UserAnswer.Cancel : default;

        /// <summary>
        /// Runs a dialog to its end on the UI thread, for callers that can't await.
        /// Guards against re-entrant nested <see cref="DispatcherFrame"/> stacks: while a modal dialog is already open,
        /// a second synchronous modal call returns the safe default instead of stacking overlapping frames.
        /// </summary>
        public static T Modal<T>(Func<Task<T>> dialog)
        {
            if (dialog == null) return SafeModalDefault<T>();
            if (!Dispatcher.UIThread.CheckAccess())
                return Dispatcher.UIThread.Invoke(() => Modal(dialog));
            if (inModal) return SafeModalDefault<T>();
            inModal = true;
            try
            {
                var task = dialog();
                if (task.IsCompleted) return task.GetAwaiter().GetResult();
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.UIThread.PushFrame(frame);
                return task.GetAwaiter().GetResult();
            }
            finally
            {
                inModal = false;
            }
        }
    }
    /// <summary>
    /// Fork (UX review, mac-321): a question's own buttons. Every question made its first choice the default, so Return
    /// turned the safety limiter off; a dangerous question names its actions (Turn Off / Keep On), Return gives the safe
    /// one, and Escape (or closing the window) always gives the safe one.
    /// </summary>
    internal sealed class DialogChoices
    {
        /// <summary>A label for an answer ("Turn Off" for Yes).</summary>
        public System.Collections.Generic.Dictionary<UserAnswer, string> Labels { get; init; }

        /// <summary>The title in the dialog's body when the caption (the app's name) says too little: what is being asked.</summary>
        public string Title { get; init; }

        /// <summary>The answer Return gives (the default button).</summary>
        public UserAnswer? Default { get; init; }

        /// <summary>The answer Escape and closing the window give.</summary>
        public UserAnswer? Safe { get; init; }

        /// <summary>An answer that can't be taken back (Turn Off, Delete), drawn in the record red.</summary>
        public UserAnswer? Destructive { get; init; }

        /// <summary>Turning a safety off: Turn Off (Yes) or Keep On (No), Keep On on Return and Escape.</summary>
        public static DialogChoices TurnOff => new DialogChoices
        {
            Title = "Turn this safety off?",
            Labels = new() { [UserAnswer.Yes] = "Turn Off", [UserAnswer.No] = "Keep On" },
            Default = UserAnswer.No,
            Safe = UserAnswer.No,
            Destructive = UserAnswer.Yes,
        };

        /// <summary>Unsaved changes: Save (Yes, on Return), Don't Save (No), Cancel (on Escape).</summary>
        public static DialogChoices SaveChanges => new DialogChoices
        {
            Title = "Save Changes?",
            Labels = new() { [UserAnswer.Yes] = "Save", [UserAnswer.No] = "Don't Save", [UserAnswer.Cancel] = "Cancel" },
            Default = UserAnswer.Yes,
            Safe = UserAnswer.Cancel,
        };

        /// <summary>An autosave left over: Restore (Yes, on Return), Discard… (No, asked again), Decide Later (Cancel, on Escape).</summary>
        public static DialogChoices Recover => new DialogChoices
        {
            Title = "Recover Unsaved Work?",
            Labels = new() { [UserAnswer.Yes] = "Restore", [UserAnswer.No] = "Discard…", [UserAnswer.Cancel] = "Decide Later" },
            Default = UserAnswer.Yes,
            Safe = UserAnswer.Cancel,
        };

        /// <summary>Revert to Saved: Revert (Yes) or Cancel (No), Cancel on Return and Escape.</summary>
        public static DialogChoices Revert => new DialogChoices
        {
            Title = "Revert to the Saved Song?",
            Labels = new() { [UserAnswer.Yes] = "Revert", [UserAnswer.No] = "Cancel" },
            Default = UserAnswer.No,
            Safe = UserAnswer.No,
            Destructive = UserAnswer.Yes,
        };

        /// <summary>Restore Defaults: Restore (Yes) or Cancel (No), Cancel on Return and Escape.</summary>
        public static DialogChoices Restore => new DialogChoices
        {
            Title = "Restore Defaults?",
            Labels = new() { [UserAnswer.Yes] = "Restore", [UserAnswer.No] = "Cancel" },
            Default = UserAnswer.No,
            Safe = UserAnswer.No,
            Destructive = UserAnswer.Yes,
        };

        /// <summary>Deleting: Delete (Yes) or Cancel (No), Cancel on Return and Escape.</summary>
        public static DialogChoices Delete => new DialogChoices
        {
            Title = "Delete?",
            Labels = new() { [UserAnswer.Yes] = "Delete", [UserAnswer.No] = "Cancel" },
            Default = UserAnswer.No,
            Safe = UserAnswer.No,
            Destructive = UserAnswer.Yes,
        };
    }
}
