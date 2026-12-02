namespace BuzzGUI.Common.Settings
{
    // The [Description] of an enum value is what a window shows for the choice; the value's name is what is stored.
    public enum PriorityProfileType
    {
        [System.ComponentModel.Description("Default")] NormalAppPriority,
        [System.ComponentModel.Description("Audio First")] AllFocusOnAudio,
        [System.ComponentModel.Description("All Normal")] AllDefaults,
    };
    public enum SubTickResolution
    {
        [System.ComponentModel.Description("Normal")] Normal = 1,
        [System.ComponentModel.Description("Half")] Lower,
        [System.ComponentModel.Description("Third")] Low,
    };
    public enum BurstProtectionType
    {
        [System.ComponentModel.Description("Off")] Off,
        [System.ComponentModel.Description("Limit to 0 dB")] LimitTo0dB,
        [System.ComponentModel.Description("Limit to 3 dB")] LimitTo3dB,
        [System.ComponentModel.Description("Limit to 6 dB")] LimitTo6dB,
        [System.ComponentModel.Description("Limit to 9 dB")] LimitTo9dB,
        [System.ComponentModel.Description("Limit to 12 dB")] LimitTo12dB,
    };
    public class EngineSettings : Settings
    {
        [BuzzSetting(true, Description = "Keeps the tempo exact at any BPM by alternating between two tick lengths.")]
        public bool AccurateBPM { get; set; }

        [BuzzSetting(true, Description = "Keeps the loudness steady as a sound moves from side to side. Older songs may sound slightly different.")]
        public bool EqualPowerPanning { get; set; }

        [BuzzSetting(true, Description = "Reduces audio hiccups from memory cleanup while the engine runs. It only affects .NET machines.")]
        public bool LowLatencyGC { get; set; }

        // Fork (docs/specs/mastering-tools.md §4.1): on by default. Settings keep only what a user changed, so a stored choice stays.
        [BuzzSetting(true, Description = "Delays the other machines, so everything stays in time when a machine adds latency.")]
        public bool MachineDelayCompensation { get; set; }

        [BuzzSetting(true, Description = "Renders audio on several processor threads. Turn it off only if a machine misbehaves with it.")]
        public bool Multithreading { get; set; }

        [BuzzSetting(true, Description = "Keeps muted machines running, so un-muting is smooth. Uses more CPU.")]
        public bool ProcessMutedMachines { get; set; }

        [BuzzSetting(true, Description = "Precise timing inside a tick. Many newer machines need it.")]
        public bool SubTickTiming { get; set; }

        [BuzzSetting(SubTickResolution.Normal, Description = "How finely time is divided inside a tick. Half or a third as many steps uses less CPU.")]
        public SubTickResolution SubTickResolution { get; set; }

        [BuzzSetting(false, Description = "Fills the audio buffer on a thread of its own. Restart required.")]
        public bool AudioBufferFillThread { get; set; }

        [BuzzSetting(false, Description = "Works out the order the machines are rendered in once, not for every buffer. Experimental.")]
        public bool UseCachedWorkOrder { get; set; }

        // Fork (docs/specs/history-snapshots.md HS1): what a song's undo history may hold; the oldest steps drop first.
        [BuzzSetting(256, Description = "How much memory each song's undo history may use. The oldest steps drop first.")]
        public int HistoryMemoryMB { get; set; }

        // Fork (docs/specs/history-snapshots.md HS2): full-song snapshots in a history folder beside the song.
        [BuzzSetting(5, Description = "How often a snapshot of the song is taken while you edit (0 turns it off). Snapshots are also taken on save and before big operations.")]
        public int SnapshotIntervalMinutes { get; set; }

        [BuzzSetting(false, Description = "When you save, also store the song's snapshots inside the song file.")]
        public bool EmbedHistoryInSong { get; set; }

        [BuzzSetting(PriorityProfileType.NormalAppPriority, Description = "How the app and its audio threads are prioritized by the system. Restart required.")]
        public PriorityProfileType PriorityProfile { get; set; }

        [BuzzSetting(BurstProtectionType.Off, Description = "Catches sudden loud bursts before they reach the speakers: removes DC offset, limits sudden jumps and soft-clips above the level chosen.")]
        public BurstProtectionType BurstProtectionAudioOutput { get; set; }

        [BuzzSetting(BurstProtectionType.Off, Description = "The same protection on the connections between machines, so one machine's burst doesn't reach the next.")]
        public BurstProtectionType BurstProtectionConnections { get; set; }
    }
}
