namespace BuzzGUI.Common.Settings
{
    public class MIDISettings : Settings
    {
        [BuzzSetting(true, Description = "Notes arriving on MIDI channel 1 play the MIDI target, the machine chosen in MIDI to (top bar).")]
        public bool MasterKeyboardMode { get; set; }

        [BuzzSetting(true, Description = "Send MIDI only to the machines it is meant for, not to every machine at once.")]
        public bool MIDIFiltering { get; set; }

        [BuzzSetting(false, Description = "Keep trying to open a MIDI input again, once a second, after it closes.")]
        public bool ReopenMIDIInput { get; set; }

        [BuzzSetting(true, Description = "A knob or fader takes over a parameter only when it reaches the parameter's current value, so the sound doesn't jump.")]
        public bool ParameterSoftTakeover { get; set; }
    }
}
