namespace BuzzGUI.Common.Settings
{
    // The [Description] of an enum value is what a window shows for the choice (Preferences, settings_get's option labels); the value's
    // name is what is stored, so a saved setting reads back the same.
    public enum SequenceEditorType { [System.ComponentModel.Description("Vertical")] ModernVertical, [System.ComponentModel.Description("Horizontal")] ModernHorizontal };
    public enum SongLoadWaitTime
    {
        [System.ComponentModel.Description("10 seconds")] Seconds_10 = 10,
        [System.ComponentModel.Description("30 seconds")] Seconds_30 = 30,
        [System.ComponentModel.Description("1 minute")] Minutes_1 = 60,
        [System.ComponentModel.Description("5 minutes")] Minutes_5 = 5*60,
    };
    public enum DpiScalingType
    {
        [System.ComponentModel.Description("System")] System = -1,
        [System.ComponentModel.Description("100%")] Scale_100 = 100, [System.ComponentModel.Description("125%")] Scale_125 = 125,
        [System.ComponentModel.Description("150%")] Scale_150 = 150, [System.ComponentModel.Description("175%")] Scale_175 = 175,
        [System.ComponentModel.Description("200%")] Scale_200 = 200, [System.ComponentModel.Description("225%")] Scale_225 = 225,
        [System.ComponentModel.Description("250%")] Scale_250 = 250, [System.ComponentModel.Description("275%")] Scale_275 = 275,
        [System.ComponentModel.Description("300%")] Scale_300 = 300, [System.ComponentModel.Description("325%")] Scale_325 = 325,
        [System.ComponentModel.Description("350%")] Scale_350 = 350, [System.ComponentModel.Description("375%")] Scale_375 = 375,
        [System.ComponentModel.Description("400%")] Scale_400 = 400,
    };
    public enum WorkingModeType { [System.ComponentModel.Description("Normal")] Normal, [System.ComponentModel.Description("Play Only")] Play };

    public enum PluginRescanStrategyType
    {
        [System.ComponentModel.Description("When Changed")] WhenChanged,
        [System.ComponentModel.Description("Always")] Always,
        [System.ComponentModel.Description("Never")] Never,
    };
    public class GeneralSettings : Settings
    {
        [BuzzSetting(true, Description = "When you save, the previous version stays beside the song as a .backup file.")]
        public bool AutomaticBackups { get; set; }

        [BuzzSetting(false, Description = "Keep the .backup file after a song is saved or closed on purpose, instead of deleting it.")]
        public bool KeepBackups { get; internal set; }

        // Fork (NeoBuzz Live): not a setting any more, and always false. Upstream's update check offered upstream ReBuzz's
        // installer, which would replace NeoBuzz Live (BuzzGUI.BuzzUpdate is off). With no [BuzzSetting] the Settings
        // window doesn't list it and a saved True isn't read back; the property stays for code that reads or sets it.
        [System.Obsolete("NeoBuzz Live doesn't check for updates: always false.")]
        public bool CheckForUpdates { get => false; set { } }

        [BuzzSetting(true, Description = "Draw text with ideal spacing. It usually looks better when Windows text scaling is above 100%. Restart required.")]
        public bool WPFIdealFontMetrics { get; set; }

        [BuzzSetting(false, Description = "Draw the interface without the graphics card. Use it only if the interface shows glitches. Restart required.")]
        public bool WPFSoftwareRendering { get; set; }

        [BuzzSetting(PluginRescanStrategyType.WhenChanged, Description = "When the plug-in folders are scanned again at startup: when the files in them change, every time, or never.")]
        public PluginRescanStrategyType PluginRescanStrategy { get; set; }

        [BuzzSetting(SequenceEditorType.ModernVertical, Description = "Whether the arrangement runs down the page or across it.")]
        public SequenceEditorType SequenceView { get; set; }

        [BuzzSetting(SongLoadWaitTime.Seconds_30, Description = "How long to wait for a song to open before asking what to do next.")]
        public SongLoadWaitTime SongLoadWait { get; set; }

        //[BuzzSetting(true, Description = "Use multiple threads to initialize machines when loading a song.")]
        //public bool MultithreadSongLoading { get; set; }

        [BuzzSetting(4, Minimum = 2, Maximum = 6, Description = "The octave a new instrument's keyboard starts at.")]
        public int DefaultMachineBaseOctave { get; set; }

        [BuzzSetting(16, Minimum = 1, Maximum = 512, Description = "In rows. New clips start this long.", StoredName = "PatternLength")]
        public int ClipLength { get; internal set; }

        [BuzzSetting(false, Description = "Keep the piano keyboard window above other windows.")]
        public bool PianoKeyboardTopmost { get; internal set; }

        // Fork (machine keyboard): the keyboard under the windows of machines that play notes.
        [BuzzSetting(true, Description = "Show a piano keyboard under the window of every instrument. A window's Keyboard switch shows or hides it for that kind of instrument.")]
        public bool MachineKeyboard { get; set; }

        // Fork (docs/specs/ux-overhaul.md §3.5): how notes are named on screen. NoteNames holds it, for the displays that
        // can't read settings (and the tests that link them); a new key, display only.
        [BuzzSetting(BuzzGUI.Common.NoteNames.Default, Description = "What middle C (MIDI note 60) is called wherever notes are shown: the clip editor, the piano roll, the keyboards and the MIDI Map. Songs don't change.")]
        public NoteNaming NoteNames { get => BuzzGUI.Common.NoteNames.Naming; set => BuzzGUI.Common.NoteNames.Naming = value; }

        // Fork (docs/specs/ux-overhaul.md P3c): the base the clip editor writes parameter values in; ValueDisplay holds it.
        [BuzzSetting(BuzzGUI.Common.ValueDisplay.Default, Description = "Whether the clip editor shows number values as decimal (064) or hex (40), and reads typed digits the same way. Notes and songs don't change.", StoredName = "PatternValues")]
        public ValueBase ClipValues { get => BuzzGUI.Common.ValueDisplay.Base; set => BuzzGUI.Common.ValueDisplay.Base = value; }

        [BuzzSetting(DpiScalingType.System, Description = "How large the interface is drawn on a high-resolution screen.")]
        public DpiScalingType DpiScaling { get; internal set; }

        [BuzzSetting(WorkingModeType.Normal, Description = "Play Only turns recording off, so nothing can be recorded by accident.")]
        public WorkingModeType WorkingMode { get; internal set; }
    }
}
