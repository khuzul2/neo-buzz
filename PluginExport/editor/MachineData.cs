// What a machine keeps besides its parameters, between the editor's copy of the machine (its own MachineState, which the editor's buttons change) and the
// plug-in (PluginData). Get writes the machine's data as named blocks, Set puts them back; one pair per machine that has any (descriptor: "data").
using System;
using System.Globalization;
using NeoBuzz.Machine;

namespace NeoExport
{
    internal static class MachineData
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// Something that changes when the user has changed the machine's data: compared with Equals four times a second, so it is cheap (a string the machine keeps, an object
        /// its state replaces on every edit, a count).
        /// </summary>
        public static object Stamp(object machine) => machine switch
        {
            NeoBuzz.Patch.NeoPatchMachine m => PatchStamp(m.MachineState),
            NeoBuzz.Wave.NeoWaveMachine m => m.MachineState,
            NeoBuzz.Fm6.NeoFm6Machine m => m.MachineState,
            NeoBuzz.Mutate.NeoMutateMachine m => MutateText(m.MachineState),
            NeoBuzz.Groove.NeoGrooveMachine m => m.MachineState is { } s ? s.Slot + "|" + s.Fingerprint + "|" + s.Template : "",
            NeoBuzz.AudioToMidi.NeoAudioToMidiMachine m => m.Engine.Learning >= 0 ? null : m.MachineState.Training,
            NeoBuzz.VoiceToMidi.NeoVoiceToMidiMachine m => m.Engine.Learning >= 0 ? null : m.MachineState.Training + "|" + m.MachineState.Names,
            _ => "",
        };

        static string PatchStamp(NeoBuzz.Patch.NeoPatchState s) => s.Patch + "\n" + s.View + "\n" + s.SampleName + (s.SampleData?.Length ?? 0).ToString(Inv);
        static string MutateText(NeoBuzz.Mutate.NeoMutateState s) => s == null ? "" : string.Join(' ', s.Seed.ToString(Inv), s.Register.ToString(Inv), s.Rng);

        /// <summary>The name of a Neo FM6 envelope's block (the same as Fm6Adapter's in the DSP library).</summary>
        static string Fm6Block(int envelope) => envelope == NeoBuzz.Fm6.FmEngine.PitchEnvelope ? "envelope.pitch" : "envelope." + (envelope + 1).ToString(Inv);

        public static void Get(object machine, PluginData d)
        {
            switch (machine)
            {
                case NeoBuzz.Patch.NeoPatchMachine m:
                {
                    var s = m.MachineState;
                    d.SetText("patch", s.Patch); d.SetText("view", s.View);
                    PluginWave w = null;
                    if (!string.IsNullOrEmpty(s.SampleData) && s.SampleRate > 0)
                    {
                        var (l, r) = NeoBuzz.DyeEssence.SampleSources.Decode(s.SampleData, s.SampleStereo);
                        w = new PluginWave { Name = s.SampleName, Rate = s.SampleRate, Left = l, Right = s.SampleStereo ? r : null };
                    }
                    d["sample"] = w?.ToBytes();
                    break;
                }
                case NeoBuzz.Wave.NeoWaveMachine m:
                {
                    var s = m.MachineState;
                    bool any = !string.IsNullOrEmpty(s.UserTableData);
                    d.SetText("table.name", any ? s.UserTableName : null); d.SetText("table.frame", any ? s.UserFrameSize.ToString(Inv) : null);
                    d["table.pcm"] = any ? Convert.FromBase64String(s.UserTableData) : null;
                    break;
                }
                case NeoBuzz.Fm6.NeoFm6Machine m:
                {
                    var s = m.MachineState;
                    for (int i = 0; i < NeoBuzz.Fm6.FmEngine.Envelopes; i++) d.SetText(Fm6Block(i), string.IsNullOrEmpty(s.Envelope(i)) ? null : s.Envelope(i));
                    bool any = !string.IsNullOrEmpty(s.BankData);
                    d.SetText("bank.name", any ? s.BankName : null);
                    d["bank.syx"] = any ? Convert.FromBase64String(s.BankData) : null;
                    break;
                }
                case NeoBuzz.Mutate.NeoMutateMachine m: d.SetText("mutate", MutateText(m.MachineState)); break;
                case NeoBuzz.Groove.NeoGrooveMachine m:
                {
                    var s = m.MachineState;
                    bool any = !string.IsNullOrEmpty(s?.Template);
                    d["groove.template"] = any ? Convert.FromBase64String(s.Template) : null;
                    d.SetText("groove.origin", any ? string.Join('\n', s.Slot.ToString(Inv), s.GridFrom.ToString(Inv), s.Fingerprint ?? "", s.WaveName ?? "") : null);
                    break;
                }
                case NeoBuzz.AudioToMidi.NeoAudioToMidiMachine m: d.SetText("training", m.MachineState.Training); break;
                case NeoBuzz.VoiceToMidi.NeoVoiceToMidiMachine m: d.SetText("training", m.MachineState.Training); d.SetText("names", m.MachineState.Names); break;
            }
        }

        public static void Set(object machine, PluginData d)
        {
            switch (machine)
            {
                case NeoBuzz.Patch.NeoPatchMachine m:
                {
                    string patch = d.Text("patch");
                    if (patch.Length == 0) break;                     // a new plug-in: the machine's first patch stands
                    var s = new NeoBuzz.Patch.NeoPatchState { Patch = patch, View = d.Text("view") };
                    if (PluginWave.FromBytes(d["sample"]) is { } w)
                    {
                        s.SampleName = w.Name; s.SampleRate = w.Rate; s.SampleStereo = w.Right != null;
                        s.SampleData = NeoBuzz.DyeEssence.SampleSources.Encode(w.Left, w.Right);
                    }
                    m.MachineState = s;
                    break;
                }
                case NeoBuzz.Wave.NeoWaveMachine m:
                {
                    int.TryParse(d.Text("table.frame"), NumberStyles.Integer, Inv, out int frame);
                    m.MachineState = d["table.pcm"] is { } pcm ? new NeoBuzz.Wave.NeoWaveState { UserTableName = d.Text("table.name"), UserFrameSize = frame, UserTableData = Convert.ToBase64String(pcm) } : new NeoBuzz.Wave.NeoWaveState();
                    break;
                }
                case NeoBuzz.Fm6.NeoFm6Machine m:
                {
                    var s = new NeoBuzz.Fm6.NeoFm6State();
                    for (int i = 0; i < NeoBuzz.Fm6.FmEngine.Envelopes; i++) s = s.WithEnvelope(i, d.Text(Fm6Block(i)));
                    if (d["bank.syx"] is { } bank) s = s.WithBank(d.Text("bank.name"), Convert.ToBase64String(bank));
                    m.MachineState = s;
                    break;
                }
                case NeoBuzz.Mutate.NeoMutateMachine m:
                {
                    var p = d.Text("mutate").Split(' ');
                    if (p.Length == 3 && int.TryParse(p[0], NumberStyles.Integer, Inv, out int seed) && int.TryParse(p[1], NumberStyles.Integer, Inv, out int reg))
                        m.MachineState = new NeoBuzz.Mutate.NeoMutateState { Seed = seed, Register = reg, Rng = p[2] };
                    break;
                }
                case NeoBuzz.Groove.NeoGrooveMachine m:
                {
                    var s = new NeoBuzz.Groove.GrooveState();
                    var o = d.Text("groove.origin").Split('\n');
                    if (d["groove.template"] is { } t && o.Length == 4)
                    {
                        int.TryParse(o[0], NumberStyles.Integer, Inv, out int slot); int.TryParse(o[1], NumberStyles.Integer, Inv, out int from);
                        s = new NeoBuzz.Groove.GrooveState { Slot = slot, GridFrom = from, Fingerprint = o[2], WaveName = o[3], Template = Convert.ToBase64String(t) };
                    }
                    m.MachineState = s;
                    break;
                }
                case NeoBuzz.AudioToMidi.NeoAudioToMidiMachine m: m.MachineState = new NeoBuzz.AudioToMidi.NeoAudioToMidiState { Training = d.Text("training") }; break;
                case NeoBuzz.VoiceToMidi.NeoVoiceToMidiMachine m: m.MachineState = new NeoBuzz.VoiceToMidi.NeoVoiceToMidiState { Training = d.Text("training"), Names = d.Text("names") }; break;
                case NeoBuzz.Looper.NeoLooperMachine m:
                {
                    var s = new NeoBuzz.Looper.LooperSaved();
                    var t = d.Text("loop").Split('\n');
                    if (t.Length == 5 && d["loop.audio"] is { } audio)
                        s = new NeoBuzz.Looper.LooperSaved { Version = int.Parse(t[0], Inv), Rate = int.Parse(t[1], Inv), Frames = int.Parse(t[2], Inv), LoopBeats = double.Parse(t[3], Inv), Hash = t[4], Data = Convert.ToBase64String(audio) };
                    m.MachineState = s;
                    break;
                }
            }
        }
    }
}
