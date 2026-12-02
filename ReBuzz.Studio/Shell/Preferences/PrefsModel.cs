// Fork (docs/specs/ux-overhaul.md P3f): what Preferences shows and changes is the agent's settings list (settings_get's entries and
// keys, ReBuzz.Agent's SettingEntry), so there is one source of truth: a change made in the window goes through SettingsService (saved,
// checked as settings_set checks, logged in settings_history with the source Manual), and a change by the agent reaches the window
// through SettingsService.Changed.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ReBuzz.Agent.App;
using ReBuzz.Studio.Shell.Commands;

namespace ReBuzz.Studio.Shell.Preferences
{
    internal sealed class PrefsModel
    {
        readonly IAppServices app;
        IReadOnlyList<SettingEntry> entries;

        public PrefsModel(IAppServices app) => this.app = app;

        public IAppServices App => app;

        /// <summary>Every setting, as settings_get lists them (read once: the entries read and write their live values).</summary>
        public IReadOnlyList<SettingEntry> Entries => entries ??= app.Settings();

        public IEnumerable<SettingEntry> Section(string section) => Entries.Where(e => e.Section == section);

        public SettingEntry Entry(string key) => Entries.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        /// <summary>Sets a setting as the person chose it: checked as the agent's tool checks, saved, logged as Manual. Throws with what it takes.</summary>
        public string Apply(SettingEntry entry, string text) => SettingsService.Apply(app, entry, SettingsService.Normalize(entry, text));

        /// <summary>Sets a setting by key (tests, the pages' own controls).</summary>
        public string Apply(string key, string text) => Apply(Entry(key) ?? throw new ArgumentException("No setting " + key), text);

        /// <summary>Logs a change a page made through its own control (the audio device and its buffer, which settings_set sends to audio_set).</summary>
        public void Record(string key, string from, string to)
        {
            if (Entry(key) is { } e) SettingsService.Record(app, e, from, to);
        }

        public string Get(string key) => Entry(key) is { } e ? SettingsService.Get(e) : "";

        /// <summary>Puts a section back to its defaults (leaving what would end the agent's connection); the keys that changed.</summary>
        public IReadOnlyList<string> Restore(string section) => SettingsService.Reset(app, null, section);

        // ------------------------------------------------------------------ the words a page shows for a setting (UX24)

        /// <summary>Label, help and unit a page shows for one setting in place of what its key and description give.</summary>
        sealed record Words(string Label = null, Func<string> Help = null, string Unit = null);

        // Keyed by the setting's key (settings_get's). Help given here replaces the description; "" shows none. A setting that is not
        // listed shows its name in Title Case and its description (rewritten at its source, BuzzGUI.Common/Settings, in user words).
        static readonly Dictionary<string, Words> Table = new Dictionary<string, Words>(StringComparer.OrdinalIgnoreCase)
        {
            ["audio.AudioThreads"] = new Words("Render Threads"),
            // StudioTheme.cs (outside UX24/UX25's paths) still has a spec reference in this description: the page shows it in user words.
            ["appearance.VerticalTracker"] = new Words(Help: () => "Shows the tracker with time running down the page and the tracks as columns. The Arrange mode stays horizontal. The Vertical button beside the tracker sets the same thing."),
            ["general.PluginRescanStrategy"] = new Words("Rescan Plug-ins"),
            ["general.SongLoadWait"] = new Words("Wait for a Song to Open"),
            ["general.DefaultMachineBaseOctave"] = new Words("Default Base Octave"),
            ["general.ClipLength"] = new Words("Default Clip Length", Unit: "rows"),
            ["general.MachineKeyboard"] = new Words("Keyboard Under Instruments", () =>
                "Show a piano keyboard under the window of every instrument. A window's Keyboard switch (" + KeyText.Of(KeyText.Parse("Cmd+K")) +
                ") shows or hides it for that kind of instrument."),
            ["general.ClipValues"] = new Words("Clip Editor Number Base"),
            ["sync.Link"] = new Words("Tempo Sync over the Network"),
            ["sync.LinkStartStop"] = new Words("Share Start and Stop"),
            ["sync.MidiClockIn"] = new Words("MIDI Clock In"),
            ["midi.ParameterSoftTakeover"] = new Words("Soft Takeover"),
            ["advanced.EqualPowerPanning"] = new Words("Equal-Power Panning"),
            ["advanced.LowLatencyGC"] = new Words("Low-Latency Memory Cleanup"),
            ["advanced.SubTickTiming"] = new Words("Sub-Tick Timing"),
            ["advanced.SubTickResolution"] = new Words("Sub-Tick Resolution"),
            ["advanced.AudioBufferFillThread"] = new Words("Fill Buffer on Its Own Thread"),
            ["advanced.UseCachedWorkOrder"] = new Words("Cached Work Order"),
            ["advanced.HistoryMemoryMB"] = new Words("Undo History Memory", Unit: "MB"),
            ["advanced.SnapshotIntervalMinutes"] = new Words("Snapshot Interval", Unit: "minutes"),
            ["advanced.EmbedHistoryInSong"] = new Words("Store Snapshots in the Song"),
            ["advanced.PriorityProfile"] = new Words("Thread Priority"),
            ["advanced.BurstProtectionAudioOutput"] = new Words("Burst Protection on the Output"),
            ["advanced.BurstProtectionConnections"] = new Words("Burst Protection on Connections"),
        };

        /// <summary>Settings only meant for people who want to try what isn't finished: Advanced hides them behind "Show experimental".</summary>
        public static bool IsExperimental(SettingEntry entry) => entry.Key.Equals("advanced.UseCachedWorkOrder", StringComparison.OrdinalIgnoreCase);

        static readonly HashSet<string> SmallWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "a", "an", "and", "as", "at", "by", "for", "in", "of", "on", "or", "the", "to", "with" };

        /// <summary>A setting's label in Title Case ("LowLatencyGC" is "Low Latency GC" unless the table names it), as terms.md writes labels.</summary>
        public static string Label(SettingEntry entry)
        {
            if (Table.TryGetValue(entry.Key, out var w) && w.Label != null) return w.Label;
            var words = PrefsPage.Pretty(entry.Name).Split(' ');
            return string.Join(" ", words.Select((word, i) =>
                word.Length == 0 || word.Skip(1).Any(char.IsUpper) || word.All(char.IsUpper) || (i > 0 && SmallWords.Contains(word)) ? word : char.ToUpperInvariant(word[0]) + word.Substring(1)));
        }

        /// <summary>What a setting's hint says: its help in user words; none when it only repeats the label.</summary>
        public static string Help(SettingEntry entry)
        {
            string text = Table.TryGetValue(entry.Key, out var w) && w.Help != null ? w.Help() : entry.Description ?? "";
            return Squash(text) == Squash(Label(entry)) || Squash(text) == Squash(PrefsPage.Pretty(entry.Name)) ? "" : text;
        }

        /// <summary>The unit a number setting is written in, shown after its box ("" for none).</summary>
        public static string Unit(SettingEntry entry) => Table.TryGetValue(entry.Key, out var w) && w.Unit != null ? w.Unit : "";

        // Letters and digits only, lower case: "Keep song backups." and "Keep Song Backups" are the same line.
        static string Squash(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
    }
}
