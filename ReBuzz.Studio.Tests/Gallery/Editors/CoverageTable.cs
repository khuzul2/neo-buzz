// Fork (docs/specs/ui-gallery.md section 6, UX14): which gallery shot shows each Neo machine's editor, and the tests that keep the table, the
// machine manifests and the gallery together. Neo Amp (its rework is #231) and Neo Audio (no editor of its own) are left out.

using System.IO;
using System.Linq;
using Avalonia.Headless.NUnit;

namespace ReBuzz.Studio.Tests
{
    /// <summary>The shot (its id without the platform's prefix) that shows each machine's editor: one per machine, the first the machine has.</summary>
    internal static class GalleryCoverage
    {
        public static readonly string[] Excluded = { "Neo Amp", "Neo Audio" };

        public static readonly System.Collections.Generic.SortedDictionary<string, string> Shots = new(System.StringComparer.Ordinal)
        {
            ["Dye Essence"] = "800-dye-lfo-sync",
            ["Neo Analyzer"] = "899-neo-analyzer-editor",
            ["Neo Arp"] = "807-neo-arp-editor",
            ["Neo Audio to MIDI"] = "574-audio-to-midi-melody",
            ["Neo Chip"] = "808-neo-chip-editor",
            ["Neo Chop"] = "811-neo-chop-editor",
            ["Neo Chord"] = "817-neo-chord-editor",
            ["Neo Clipper"] = "885-neo-clipper-editor",
            ["Neo Comp"] = "818-editor-neo-comp-amount-mix",
            ["Neo De-esser"] = "886-neo-de-esser-editor",
            ["Neo Delay"] = "822-neo-delay-main",
            ["Neo Dither"] = "887-neo-dither-editor",
            ["Neo Drive"] = "823-editor-neo-drive-ten-modes",
            ["Neo Drums"] = "824-editor-neo-drums-snare",
            ["Neo EQ"] = "826-editor-neo-eq-amount-mix",
            ["Neo Ensemble"] = "896-neo-ensemble-editor",
            ["Neo Envelope"] = "825-neo-envelope-editor",
            ["Neo Exciter"] = "888-neo-exciter-editor",
            ["Neo FM6"] = "830-editor-neo-fm6-operator-4",
            ["Neo Filter"] = "828-editor-neo-filter-vowel",
            ["Neo Follow"] = "832-neo-follow-editor",
            ["Neo Gate"] = "889-neo-gate-editor",
            ["Neo Grain"] = "833-neo-grain-editor",
            ["Neo Groove"] = "835-neo-groove-editor",
            ["Neo Harmony"] = "836-neo-harmony-editor",
            ["Neo Imager"] = "890-neo-imager-editor",
            ["Neo Keys"] = "838-neo-keys-editor",
            ["Neo LFO"] = "975-neo-lfo-editor",
            ["Neo Learn Additive"] = "982-neo-learn-additive-editor",
            ["Neo Learn FM"] = "980-neo-learn-fm-editor",
            ["Neo Learn Formant"] = "986-neo-learn-formant-editor",
            ["Neo Learn Granular"] = "983-neo-learn-granular-editor",
            ["Neo Learn Phase Distortion"] = "988-neo-learn-phase-distortion-editor",
            ["Neo Learn Physical"] = "984-neo-learn-physical-editor",
            ["Neo Learn Sampler"] = "990-neo-learn-sampler-editor",
            ["Neo Learn Spectral"] = "991-neo-learn-spectral-editor",
            ["Neo Learn String"] = "985-neo-learn-string-editor",
            ["Neo Learn Subtractive"] = "979-neo-learn-subtractive-editor",
            ["Neo Learn Vector"] = "989-neo-learn-vector-editor",
            ["Neo Learn Wavefolder"] = "987-neo-learn-wavefolder-editor",
            ["Neo Learn Wavetable"] = "981-neo-learn-wavetable-editor",
            ["Neo Limiter"] = "892-neo-limiter-editor",
            ["Neo Lo-Fi"] = "839-neo-lofi-editor",
            ["Neo Looper"] = "841-neo-looper-editor",
            ["Neo Low End"] = "891-neo-low-end-editor",
            ["Neo Macro"] = "976-neo-macro-editor",
            ["Neo Mallet"] = "843-neo-mallet-editor",
            ["Neo Multiband"] = "897-neo-multiband-editor",
            ["Neo Mutate"] = "845-neo-mutate-editor",
            ["Neo Notes"] = "846-neo-notes-editor",
            ["Neo Organ"] = "847-neo-organ-editor",
            ["Neo Patch"] = "848-neo-patch-empty",
            ["Neo Plug"] = "977-neo-plug-editor",
            ["Neo Plug FX"] = "978-neo-plug-fx-editor",
            ["Neo Poly"] = "855-editor-neo-poly-modulation",
            ["Neo Prism"] = "858-neo-prism-editor",
            ["Neo Pulse"] = "863-neo-pulse-editor",
            ["Neo Random"] = "864-neo-random-editor",
            ["Neo Sampler"] = "973-neo-sampler-editor",
            ["Neo Scope"] = "972-neo-scope-editor",
            ["Neo Shift"] = "865-neo-shift-pitch",
            ["Neo Space"] = "869-neo-space-editor",
            ["Neo Spectral"] = "893-neo-spectral-editor",
            ["Neo Split"] = "872-neo-split-bands",
            ["Neo Step"] = "875-neo-step-sync",
            ["Neo Strip"] = "898-neo-strip-editor",
            ["Neo Tape"] = "894-neo-tape-editor",
            ["Neo Transient"] = "895-neo-transient-editor",
            ["Neo Tune"] = "877-neo-tune-live",
            ["Neo Utility"] = "879-editor-neo-utility-amount-mix",
            ["Neo Verb"] = "881-editor-neo-verb-amount-mix",
            ["Neo Vocoder"] = "882-neo-vocoder-editor",
            ["Neo Voice to MIDI"] = "570-voice-to-midi-editor",
            ["Neo Wave"] = "974-neo-wave-editor"
        };

        /// <summary>The machines that have a manifest: "Machines/*/&lt;name&gt;.machine.json" (the Neo Plug machines' is "&lt;name&gt;.manifest.json").</summary>
        public static string[] Manifests(string repo) =>
            Directory.GetDirectories(Path.Combine(repo, "Machines"))
                .SelectMany(d => Directory.GetFiles(d, "*.machine.json").Concat(Directory.GetFiles(d, "*.manifest.json")))
                .Select(f => Path.GetFileName(f)).Select(f => f.EndsWith(".machine.json") ? f[..^".machine.json".Length] : f[..^".manifest.json".Length])
                .Distinct().OrderBy(x => x, System.StringComparer.Ordinal).ToArray();

        public static string Repo()
        {
            string repo = System.AppContext.BaseDirectory;
            while (repo != null && !File.Exists(Path.Combine(repo, "ReBuzz.sln"))) repo = Path.GetDirectoryName(repo);
            return repo;
        }
    }

    [TestFixture]
    public class GalleryCoverageTests
    {
        [Test]
        public void EveryNeoManifestButAmpAndAudioHasAShotInTheTable()
        {
            string repo = GalleryCoverage.Repo();
            Assert.That(repo, Is.Not.Null, "the repository is above the tests' folder");
            var wanted = GalleryCoverage.Manifests(repo).Where(n => !GalleryCoverage.Excluded.Contains(n)).ToArray();
            Assert.That(wanted.Length, Is.GreaterThan(60), "the manifests were found");
            Assert.That(wanted.Except(GalleryCoverage.Shots.Keys), Is.Empty, "a manifest with no shot in GalleryCoverage.Shots");
            Assert.That(GalleryCoverage.Shots.Keys.Except(wanted), Is.Empty, "a table entry that is no manifest (or one of the excluded machines)");
        }

        [Test]
        public void EveryShotInTheTableIsTakenByTheGalleryCode()
        {
            string repo = GalleryCoverage.Repo();
            string tests = Path.Combine(repo, "ReBuzz.Studio.Tests");
            var files = Directory.GetFiles(Path.Combine(tests, "Gallery"), "*.cs", SearchOption.AllDirectories).Concat(new[] { Path.Combine(tests, "GalleryTests.cs") })
                .Where(f => Path.GetFileName(f) != "CoverageTable.cs");
            string source = string.Concat(files.Select(File.ReadAllText));
            var missing = GalleryCoverage.Shots.Values.Where(id => !source.Contains("\"" + id + "\"")).ToList();
            Assert.That(missing, Is.Empty, "a shot of the table that no gallery code takes");
        }
    }

    public partial class GalleryTests
    {
        /// <summary>
        /// Last in a whole gallery run: the index holds a shot for every machine of the table (the manifests are checked against the table by
        /// GalleryCoverageTests). Left out when a few shots were asked for (GALLERY_ONLY).
        /// </summary>
        [AvaloniaTest, Order(99)]
        public void EveryNeoMachineHasAShot()
        {
            if (System.Environment.GetEnvironmentVariable("GALLERY_ONLY") is { Length: > 0 }) Assert.Ignore("a few shots were asked for");
            var missing = GalleryCoverage.Shots.Where(kv => !rows.Any(r => r.File == $"{Prefix}-{kv.Value}.png")).Select(kv => $"{kv.Key}: {Prefix}-{kv.Value}").ToList();
            Assert.That(missing, Is.Empty, "machines whose shot is not in the gallery's index");
        }
    }
}
