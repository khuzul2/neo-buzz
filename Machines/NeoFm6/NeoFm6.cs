#nullable disable
// Neo FM6 (docs/specs/machines.md §5): the six-operator FM machine. 16 tracks of Note and
// Velocity, plus MIDI. A six-operator FM bank loaded in the editor is kept in the machine state (so the song
// carries it); its voices load onto the parameters, which keep the classic six-operator FM values. DSP in
// Engine/, parameters generated from Params.def, editor in NeoFm6Editor.cs.

using System;
using System.Collections.Generic;
using System.IO;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Fm6
{
    /// <summary>
    /// Saved with the song: the six-operator FM bank loaded in the editor (155 bytes a voice, base64) and the envelopes drawn in it (DrawnEnvelope's text; empty: none
    /// was drawn). Songs from before a field load it empty. An edit makes a new one, so a history step can keep the old one.
    /// </summary>
    public class NeoFm6State
    {
        public string BankName { get; set; } = "";
        public string BankData { get; set; } = "";
        public string Op1Envelope { get; set; } = "";
        public string Op2Envelope { get; set; } = "";
        public string Op3Envelope { get; set; } = "";
        public string Op4Envelope { get; set; } = "";
        public string Op5Envelope { get; set; } = "";
        public string Op6Envelope { get; set; } = "";
        public string PitchEnvelope { get; set; } = "";

        /// <summary>The text of an operator's envelope (0 … 5) or the pitch's (6).</summary>
        internal string Envelope(int i) => i switch
        {
            0 => Op1Envelope, 1 => Op2Envelope, 2 => Op3Envelope, 3 => Op4Envelope, 4 => Op5Envelope, 5 => Op6Envelope, _ => PitchEnvelope,
        };

        internal NeoFm6State WithEnvelope(int i, string text)
        {
            var s = (NeoFm6State)MemberwiseClone();
            switch (i)
            {
                case 0: s.Op1Envelope = text; break;
                case 1: s.Op2Envelope = text; break;
                case 2: s.Op3Envelope = text; break;
                case 3: s.Op4Envelope = text; break;
                case 4: s.Op5Envelope = text; break;
                case 5: s.Op6Envelope = text; break;
                default: s.PitchEnvelope = text; break;
            }
            return s;
        }

        internal NeoFm6State WithBank(string name, string data)
        {
            var s = (NeoFm6State)MemberwiseClone();
            s.BankName = name;
            s.BankData = data;
            return s;
        }
    }

    [MachineDecl(Name = "Neo FM6", ShortName = "FM6", Author = "neo-buzz", MaxTracks = 16, InputCount = 0, OutputCount = 1)]
    public partial class NeoFm6Machine : NeoSynthBase, IBuzzMachine
    {
        // State version 1 (SYN1c, tempo sync): see Fm6Migrations.
        internal override StateMigrations Migrations => Fm6Migrations.Chain;

        readonly float[] left = new float[FmEngine.MaxBlock], right = new float[FmEngine.MaxBlock];
        int rate;
        NeoFm6State state = new NeoFm6State();
        List<Sysex.Voice> bank = new List<Sysex.Voice>();

        public NeoFm6Machine(IBuzzMachineHost host) : base(host, Params.Table, Params.Tracks)
        {
            Engine = new FmEngine(Values);
        }

        internal FmEngine Engine { get; private set; }

        internal override void Restart()
        {
            Engine = new FmEngine(Values);
            rate = 0;
            DrawEnvelopes();
        }

        /// <summary>The loaded bank's voices (empty when none is loaded).</summary>
        internal IReadOnlyList<Sysex.Voice> Bank => bank;
        internal string BankName => state.BankName;

        public NeoFm6State MachineState
        {
            get => state;
            set
            {
                state = value ?? new NeoFm6State();
                DrawEnvelopes();
                bank = new List<Sysex.Voice>();
                try
                {
                    var data = string.IsNullOrEmpty(state.BankData) ? Array.Empty<byte>() : Convert.FromBase64String(state.BankData);
                    for (int at = 0; at + Sysex.VoiceSize <= data.Length; at += Sysex.VoiceSize)
                    {
                        var v = new byte[Sysex.VoiceSize];
                        Array.Copy(data, at, v, 0, Sysex.VoiceSize);
                        bank.AddRange(Sysex.Read(v));
                    }
                }
                catch (Exception)
                {
                    // A damaged state loads as "no bank" rather than failing the song.
                    bank = new List<Sysex.Voice>();
                }
            }
        }

        /// <summary>Loads a .syx file (a 32-voice bank or one voice) as the bank. UI thread; throws with a readable message.</summary>
        internal void LoadBank(string path)
        {
            var voices = Sysex.Read(File.ReadAllBytes(path));
            var data = new byte[voices.Count * Sysex.VoiceSize];
            for (int i = 0; i < voices.Count; i++) Array.Copy(voices[i].Data, 0, data, i * Sysex.VoiceSize, Sysex.VoiceSize);
            bank = voices;
            state = state.WithBank(Path.GetFileNameWithoutExtension(path), Convert.ToBase64String(data));
        }

        /// <summary>Gives the engine the envelopes the state holds.</summary>
        void DrawEnvelopes()
        {
            for (int i = 0; i < FmEngine.Envelopes; i++) Engine.SetDrawn(i, string.IsNullOrWhiteSpace(state.Envelope(i)) ? null : DrawnEnvelope.Parse(state.Envelope(i), i == FmEngine.PitchEnvelope));
        }

        /// <summary>The drawn envelope of an operator (0 … 5) or of the pitch (6), whether it is on or not; null while none was drawn.</summary>
        internal DrawnEnvelope Drawn(int envelope) => Engine.Drawn(envelope);

        /// <summary>Draws an envelope (UI thread): the engine plays it from its next control step on, and the song keeps it.</summary>
        internal void SetDrawn(int envelope, DrawnEnvelope shape)
        {
            state = state.WithEnvelope(envelope, shape?.ToString() ?? "");
            Engine.SetDrawn(envelope, shape);
        }

        /// <summary>A note's output level and rate scaling at middle C and velocity 100, where an operator's envelope is drawn.</summary>
        internal static (int OutLevel, int RateScaling) AtMiddleC(Func<int, int> value, int op)
        {
            int At(int op1) => value(FmEngine.OpParam(op, op1 - P.O1On));
            return (SixOp.OutLevel(At(P.O1Level), 60, 100, At(P.O1Break), At(P.O1LDepth), At(P.O1RDepth), At(P.O1LCurve), At(P.O1RCurve), At(P.O1VelSens)), SixOp.ScaleRate(60, At(P.O1RateSc)));
        }

        static (int[] Rates, int[] Levels) Classic(Func<int, int> value, int envelope)
        {
            bool pitch = envelope == FmEngine.PitchEnvelope;
            int r = pitch ? P.PegR1 : FmEngine.OpParam(envelope, P.O1R1 - P.O1On), l = pitch ? P.PegL1 : FmEngine.OpParam(envelope, P.O1L1 - P.O1On);
            return (new[] { value(r), value(r + 1), value(r + 2), value(r + 3) }, new[] { value(l), value(l + 1), value(l + 2), value(l + 3) });
        }

        /// <summary>The classic envelope the parameters hold, drawn: where drawing starts.</summary>
        internal static DrawnEnvelope ClassicDrawn(Func<int, int> value, int envelope)
        {
            var (rates, levels) = Classic(value, envelope);
            if (envelope == FmEngine.PitchEnvelope) return EnvelopeConversion.FromClassicPitch(rates, levels);
            var (outLevel, scaling) = AtMiddleC(value, envelope);
            return EnvelopeConversion.FromClassic(rates, levels, outLevel, scaling);
        }

        /// <summary>The envelopes that are drawn now (a SysEx voice can only hold them simplified).</summary>
        internal int DrawnCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < FmEngine.Envelopes; i++) if (Values[FmEngine.EnvelopeParam(i)] == 1 && Drawn(i) != null) n++;
                return n;
            }
        }

        /// <summary>The parameters as a SysEx voice can hold them: a drawn envelope as the nearest four rates and levels.</summary>
        internal Dictionary<int, int> Simplified()
        {
            var values = new Dictionary<int, int>();
            for (int i = 0; i < FmEngine.Envelopes; i++)
            {
                int at = FmEngine.EnvelopeParam(i);
                if (Values[at] != 1 || Drawn(i) == null) continue;
                bool pitch = i == FmEngine.PitchEnvelope;
                var (outLevel, scaling) = pitch ? (0, 0) : AtMiddleC(p => Values[p], i);
                var (rates, levels) = EnvelopeConversion.ToClassic(Drawn(i), pitch, 100 / Values.Value(at + 1), Values.Value(at + 2) / 100, outLevel, scaling);
                int r = pitch ? P.PegR1 : FmEngine.OpParam(i, P.O1R1 - P.O1On), l = pitch ? P.PegL1 : FmEngine.OpParam(i, P.O1L1 - P.O1On);
                for (int k = 0; k < 4; k++) { values[r + k] = rates[k]; values[l + k] = levels[k]; }
            }
            return values;
        }

        /// <summary>The data kinds the manifest lists (Params.def import lines).</summary>
        public const string BankKind = "fm6_sysex_bank", EnvelopeKind = "fm6_envelope";

        /// <summary>
        /// Agent server (mcp-server.md A3, machine_data_import): "fm6_sysex_bank" loads a .syx bank and
        /// plays voice <paramref name="item"/> (1–32, 0 = 1) by setting its parameters through
        /// <paramref name="setParameter"/> (index, raw value), so the host can make them undoable.
        /// </summary>
        public string ImportData(string kind, string path, int item, Action<int, int> setParameter)
        {
            if (kind == EnvelopeKind)
            {
                if (item < 1 || item > FmEngine.Envelopes) throw new ArgumentException($"item {item} isn't an envelope: 1 to 6 are the operators, 7 is the pitch");
                bool pitch = item - 1 == FmEngine.PitchEnvelope;
                if (!DrawnEnvelope.TryParse(File.ReadAllText(path), pitch, out var shape, out string error)) throw new InvalidDataException(error);
                SetDrawn(item - 1, shape);
                setParameter?.Invoke(FmEngine.EnvelopeParam(item - 1), 1);
                return $"Drew {(pitch ? "the pitch envelope" : "operator " + item + "'s envelope")} ({shape.Count} points: {shape}) and set it to Drawn.";
            }
            if (kind != BankKind) throw new ArgumentException($"Neo FM6 doesn't import \"{kind}\"; it takes {BankKind} and {EnvelopeKind}.");
            LoadBank(path);
            if (bank.Count == 0) return $"Loaded {Path.GetFileName(path)}, which holds no voices.";
            int voice = item <= 0 ? 1 : item;
            if (voice > bank.Count) throw new ArgumentException($"the bank has {bank.Count} voice(s); item {voice} doesn't exist");
            foreach (var (p, value) in Sysex.ToParams(bank[voice - 1].Data)) setParameter(p, value);
            return $"Loaded the bank {state.BankName} ({bank.Count} voices) and set voice {voice}, \"{bank[voice - 1].Name.Trim()}\".";
        }

        /// <summary>Writes the current parameters as a six-operator single-voice .syx file, drawn envelopes simplified to four stages.</summary>
        internal void ExportVoice(string path, string name)
        {
            var simplified = Simplified();
            File.WriteAllBytes(path, Sysex.WriteVoice(Sysex.FromParams(p => simplified.TryGetValue(p, out int v) ? v : Values[p], name)));
        }

        internal override bool Render(float[] left, float[] right, int n) => Engine.Process(left, right, n);

        public bool Work(Sample[] output, int n, WorkModes mode)
        {
            if (SampleRate != rate)
            {
                rate = SampleRate;
                Engine.SetSampleRate(rate);
            }
            Engine.Tempo = BeatsPerMinute;
            BeginBlock(Engine, true);
            n = Math.Min(n, FmEngine.MaxBlock);
            if (!ProcessBlock(Engine, left, right, n)) return false;
            return Join(left, right, output, n);
        }

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo FM6...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo FM6 — six-operator FM synth: the 32 six-operator algorithms, rate and level envelopes or drawn ones, keyboard and " +
                        "velocity scaling, pitch envelope and LFO with the classic six-operator values; loads " +
                        "32-voice SysEx banks (.syx). Beyond the classic design: four operator waveforms, unison, glide, a tone " +
                        "control and a clean 2× oversampled engine (or Raw, with the original's aliasing).\n\n" +
                        "Part of neo-buzz (docs/specs/machines.md).", "Neo FM6"),
                },
            },
        };
    }

#if AVALONIA   // fork: the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoFm6Editor();
    }
#endif
}
