# Neo Harmony (HAR1, issue #202)

Live vocal harmonies per track: a sung line in, the voice plus one to four harmony voices out, in key (Scale mode) or following the chord held on the note input (Chords mode). Clean room: published pitch-synchronous overlap-add (Moulines and Charpentier 1990; Zolzer, DAFX, ch. 7) and our own DSP, on the shared YIN `PitchTracker` (de Cheveigne and Kawahara 2002). Neo Tune's code is not touched.

## Method
- The input is summed to mono and followed by the shared `PitchTracker` in its Voice range. Range **Low latency** (default) uses a 5 ms window, voices above 100 Hz, latency 10 ms (480 samples at 48 kHz); **Quality** uses 21 ms, voices down to 70 Hz, latency 28 ms (1344). The latency is the same in ms at every sample rate, is reported to the host by `GetLatency()` and as the reading `latency_samples`.
- `Machines/NeoBuzz.Dsp/HarmonyVoices.cs` (`HarmonyBank`): one list of pitch marks, one per period, refined by normalised correlation and shared by all four voices; each voice lays two-period Hann grains at its own target period (overlap-add with a per-voice normaliser). **Formant Keep** reads the grain at speed 1 (the singer's own spectral envelope stays); **Follow** reads it at speed = pitch ratio (the envelope rides the pitch, as a real change of size would).
- `Machines/NeoHarmony/Engine/HarmonyEngine.cs` decides the notes: a voiced run of 2 estimates opens the voices, dropouts up to 12 ms are bridged, the note centre changes only after 3 confirming estimates and 0.20 semitones of hysteresis, so vibrato never moves a note. The Amount and Mix stage is the shared `FxStage`.
- **Expression** (0 to 100 %, default 100) is how much of the singer's own movement from the note centre (vibrato, scoops, glides, clamped to +-1.5 semitones) the voices carry; 0 % sits flat on the note.
- **Glide** (0 to 200 ms, default 40) is the linear-in-pitch ramp a voice takes to a new target.

## Parameters (45, version 0, `Params.def`)
Globals: Mode (Scale, Chords), Key, Scale (the 12 `NoteScale` scales), No chord (Use scale, Hold last), Note channel (Any, 1 to 16), Range, Lowest note, Highest note, Glide, Expression, Dry level (Off, -60 to +6 dB, 0 dB). Per voice (V1 to V4, 8 each): On (V1 on), Interval (-7 to +7; V1 +2, V2 +4, V3 -2, V4 -7), **Octave** (-2 to +2), Level (-60 to +6 dB, -6 dB), Pan, Detune (+-50 cents), Delay (0 to 50 ms), Formant (Keep, Follow). Then Amount (0 to 200 %, 100 %) and Mix (0 to 100 %). Amount scales the voice levels against the dry (0 % = the input, delayed by the latency, bit for bit); Mix is the shared latency-compensated dry/wet.
Interval counts steps of the chosen scale (7 per octave in the seven-note scales, 5 in the pentatonic scales, 12 in Chromatic); Octave adds whole octaves on top.
Readings: `sung_note`, `voice1_note` to `voice4_note`, `voiced`, `held_notes`, `latency_samples`.

## Note input
Chords mode reads the notes held on the note input (`MidiNote`; Note channel filters; CC 64 sustain holds; CC 120 and 123 clear). The held set is a set of pitch classes in every octave. Interval n then means the n-th chord tone above (n > 0) or below (n < 0) the sung note; 0 is the nearest tone (a tie goes to the one nearer the voice's current note, so it moves least). A voice is never given a note outside the held chord. With nothing held, No chord picks: Use scale (the Scale mode result) or Hold last (the last chord stays; Stop clears it). In Scale mode the note input is ignored.

## Unvoiced input
A consonant or breath fades the harmonies out (5 ms) and they come back with the next voiced note (10 ms fade-in, no warble: the pitch keeps its last note while faded). The lead (Dry level) always passes. Notes outside Lowest and Highest count as unvoiced.

## Editor
`NeoHarmonyEditor.cs`, house style: Harmonies (Mode, Key, Scale, No chord, Note channel), Tracker (Range, Lowest, Highest), Output (Glide, Expression, Dry level, Amount, Mix); a four-octave keyboard shows the sung note (S) and each voice's note (1 to 4), the scale shaded and the held chord outlined, live from the readings; four voice sections of knobs.

## Presets (8, `Presets.txt`)
Duet - Third Above; Duet - Thirds and Fifths; Octaves - Octave Double; Choir - Four-Part Choir; Low - Low Drone; Falling - Falling Thirds (A natural minor, the lead 12 dB down); Chords - Chords from the Note Input; Stack - Dorian Stack.

## Gates and their tests (`NeoBuzz.MachineTests/NeoHarmonyTests.cs`, singer in `HarmonySinger.cs`)
The test singer is additive harmonic synthesis (source falling h^-1.5) through Neo Learn Formant's vowel formants, with vibrato, glides and noise-burst consonants. The shared tracker (Voice range) is the pitch judge.
- **In tune:** keys C, F# and A, Major and Natural minor, each voice alone with Expression 0 (the 4 voices include an Octave +1): 510 frames judged per voice, worst 1.7 cents, none over 10.
- **Expression 100 %:** the voice minus its target against the singer minus the written note, judged by the same tracker so its own smoothing cancels: worst 7.6 cents, none over 10.
- **Chords:** 24 random chord changes; each voice reaches its new tone within 30 ms (worst 21.3 ms at 64-sample blocks), 36144 voice-blocks with 0 outside the held chord; with the sung audio judged, 0 of 2425 frames per voice more than 15 cents from a chord tone.
- **Formants (Keep):** a vowel (three vowels) at 150 Hz and at 220 Hz, +7 semitones. The reference is the singer's own spectral envelope, known by construction (the source slope times the vowel's four formants), scaled to the input's measured level; the voice's harmonics are read against it and averaged in four octave bands, 300 to 600, 600 to 1200, 1200 to 2400 and 2400 to 4800 Hz (voice minus envelope, dB). Keep stays within +-0.9 dB per band at 150 Hz (largest single harmonic 1.4 dB) and within -2.6 to +0.7 dB at 220 Hz (largest single harmonic -2.6 dB): the gate is 3 dB. Follow moves the envelope by 7 to 12 dB in the upper bands (the test requires more than 3 dB in at least one band, so it can fail). Method note, a change from the plan: the plan read the envelope of the input and of the voice at six single frequencies (500 Hz to 5 kHz, 1/6 octave). At 220 Hz a 1/6-octave window holds a single harmonic whose level depends on where the harmonics fall, so two harmonic combs of the same envelope differ by more than 3 dB; the test therefore compares each harmonic with the known envelope and reports octave bands, with the bands and numbers above.
- **Clicks:** the click detector (second difference against its local mean) on the output over a line with note changes and voiced-to-unvoiced turns, Glide 0 and 40 ms, Expression 0 and 100 %: 0 clicks in each case.
- **Latency:** reported equals measured at 44.1, 48 and 96 kHz in both ranges (441/1235, 480/1344, 960/2688 samples), Mix 50 % against the delayed input: largest difference 0; a unison voice summed with the lead: every harmonic to 5 kHz within 0.02 dB of the in-phase sum.
- **Amount and Mix:** Amount 0 % and Mix 0 % are the delayed input bit for bit; harmony RMS at Amount 50, 100, 200 %: ratios 2.00, 2.00; the shared `FxMixAmountTests` case.
- **Audio thread:** 2000 blocks with four voices and chords changing: 0 bytes, no denormals; portable maths only (`AudioPaths` test).
- **Registration:** state version 0 with 45 parameters in `state-layouts.txt`, the preset tests (bounds, files, sensible level), the modulation-cost test, the guide tests, the machine catalogue (0 problems).

## Limits
- One sung line: a chord or a mix is not tracked.
- Deep intervals (a fifth or more) at Low latency carry the 100 Hz tracker floor: below it, use Quality.
- A voice's note change trails the singer's note start by the tracker's detection time (about 8 to 14 ms at Low latency); Glide hides it.
- Voice Delay (0 to 50 ms) is a deliberate looseness and is not part of the reported latency.
