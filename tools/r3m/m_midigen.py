#!/usr/bin/env python3
"""R3-M 7: MIDI continuation. skytnt midi-model-tv2o-medium (Apache-2.0, ONNX from the model repo, run with the authors' own generate loop from SkyTNT/midi-model app_onnx.py, loaded at run time, nothing copied into this repo)
and the Anticipatory Music Transformer small (Apache-2.0, stanford-crfm/music-small-800k, PyTorch CPU, the `anticipation` package).
Prompt: an 8-bar clip (4/4, 120 BPM, 16 s: chord pad, bass, melody; written for this test, no third-party music). Task: continue it by 8 bars (16 s). Reports wall time, events and tokens per second, and whether it keeps up with real time (generation time < 16 s)."""
import ast, glob, json, os, subprocess, sys, time
import numpy as np
from common import *

SK_REPO = "skytnt/midi-model-tv2o-medium"
SK_REV = os.environ.get("SKYTNT_REV", "0f8f265d4330f4e46527ac2313200254c5757f5f")
AMT_REPO = "stanford-crfm/music-small-800k"
AMT_REV = os.environ.get("AMT_REV", "fa800530aa1126dd6b58b38f3bdb8fcec9c9d4f5")
TPB = 480


def prompt_score(bars=8):
    """A MIDI score in the layout of MIDI.midi2score: [ticks_per_beat, track, ...], events ['note', start, dur, channel, pitch, velocity]."""
    chords = [(48, [60, 64, 67]), (45, [57, 60, 64]), (41, [57, 60, 65]), (43, [55, 59, 62])]
    mel = [72, 71, 69, 67, 72, 74, 76, 72, 71, 69, 65, 69, 67, 71, 74, 71]
    t0 = [["set_tempo", 0, 500000], ["patch_change", 0, 0, 0], ["patch_change", 0, 1, 33]]
    notes = []
    for b in range(bars):
        root, ch = chords[b % 4]
        s = b * 4 * TPB
        notes.append(["note", s, 4 * TPB, 1, root, 90])
        for p in ch:
            notes.append(["note", s, 4 * TPB - 20, 0, p, 60])
        for k in range(4):
            notes.append(["note", s + k * TPB, TPB - 40, 0, mel[(b * 4 + k) % len(mel)], 85])
    return [TPB, t0 + sorted(notes, key=lambda e: e[1])]


def write_midi(score, path):
    import mido
    mid = mido.MidiFile(ticks_per_beat=TPB); tr = mido.MidiTrack(); mid.tracks.append(tr)
    ev = []
    for e in score[1]:
        if e[0] == "note":
            ev.append((e[1], "on", e[3], e[4], e[5])); ev.append((e[1] + e[2], "off", e[3], e[4], 0))
        elif e[0] == "patch_change":
            ev.append((e[1], "pc", e[2], e[3], 0))
        elif e[0] == "set_tempo":
            ev.append((e[1], "tempo", 0, e[2], 0))
    ev.sort(key=lambda x: (x[0], 0 if x[1] == "off" else 1))
    last = 0
    for t, k, ch, a, b in ev:
        dt = t - last; last = t
        if k == "on": tr.append(mido.Message("note_on", channel=ch, note=a, velocity=b, time=dt))
        elif k == "off": tr.append(mido.Message("note_off", channel=ch, note=a, velocity=0, time=dt))
        elif k == "pc": tr.append(mido.Message("program_change", channel=ch, program=a, time=dt))
        else: tr.append(mido.MetaMessage("set_tempo", tempo=a, time=dt))
    mid.save(path)


def skytnt(threads):
    import onnxruntime as rt, tqdm
    repo = os.path.join(WORK, "midi-model")
    if not os.path.exists(repo):
        sh(["git", "clone", "-q", "--depth", "1", "https://github.com/SkyTNT/midi-model", repo])
    head = sh(["git", "-C", repo, "rev-parse", "HEAD"]).stdout.strip()
    sys.path.insert(0, repo)
    from midi_tokenizer import MIDITokenizer
    cfg_p, _ = hf_get(SK_REPO, SK_REV, "config.json", os.path.join(WORK, "dl"))
    base_p, r1 = hf_get(SK_REPO, SK_REV, "onnx/model_base.onnx", os.path.join(WORK, "dl"))
    tok_p, r2 = hf_get(SK_REPO, SK_REV, "onnx/model_token.onnx", os.path.join(WORK, "dl"))
    cfg = json.load(open(cfg_p))
    tk = MIDITokenizer(cfg["tokenizer"]["version"]); tk.set_optimise_midi(cfg["tokenizer"]["optimise_midi"])
    # the authors' generate loop, taken from their app_onnx.py at run time
    src = open(os.path.join(repo, "app_onnx.py")).read()
    tree = ast.parse(src)
    keep = [n for n in tree.body if isinstance(n, ast.FunctionDef) and n.name in ("softmax", "sample_top_p_k", "apply_io_binding", "generate")]
    ns = {"np": np, "rt": rt, "tqdm": tqdm, "device": "cpu"}
    exec(compile(ast.Module(body=keep, type_ignores=[]), "app_onnx_functions", "exec"), ns)
    gen = ns["generate"]
    so = rt.SessionOptions(); so.intra_op_num_threads = threads; so.inter_op_num_threads = 1
    t0 = time.perf_counter()
    sb = rt.InferenceSession(base_p, so, providers=["CPUExecutionProvider"]); st = rt.InferenceSession(tok_p, so, providers=["CPUExecutionProvider"])
    res = {"model": "skytnt midi-model-tv2o-medium", "runtime": f"ONNX Runtime {rt.__version__} (CPU), ONNX files of the model repo @ {SK_REV[:10]}; generate loop of SkyTNT/midi-model@{head[:10]}", "threads": threads, "load_s": round(time.perf_counter() - t0, 2),
           "onnx_bytes": {"model_base": r1["bytes"], "model_token": r2["bytes"]}, "tokenizer": cfg["tokenizer"]}
    score = prompt_score()
    seq = tk.tokenize(score, cc_eps=4, tempo_eps=4, remap_track_channel=True, add_default_instr=True, remove_empty_channels=False)
    if seq[-1][0] == tk.eos_id:
        seq = seq[:-1]
    prompt = np.asarray([seq], dtype=np.int64)
    n_prompt = prompt.shape[1]
    res["prompt_events"] = int(n_prompt)
    times = []
    for run in range(2):
        g = np.random.RandomState(run)
        t0 = time.perf_counter(); beats = 0.0; n = 0; toks = 0; stamps = []
        for out in gen((sb, st, tk), prompt, batch_size=1, max_len=n_prompt + 4 * n_prompt, generator=g):
            tokens = out[0].tolist()
            ev = tk.tokens2event(tokens)
            n += 1; toks += int(sum(1 for t in tokens if t != tk.pad_id))
            if ev and len(ev) > 2 and isinstance(ev[1], int):
                beats += (ev[1] * 16 + ev[2]) / 16.0
            stamps.append(time.perf_counter() - t0)
            if beats >= 32:   # 8 bars of 4/4
                break
        w = time.perf_counter() - t0
        times.append({"wall_s": round(w, 2), "events": n, "tokens": toks, "music_s_at_120bpm": round(beats * 0.5, 1), "events_per_s": round(n / w, 1), "tokens_per_s": round(toks / w, 1),
                      "first_event_s": round(stamps[0], 2), "wall_per_16s_of_music": round(w * 16 / max(beats * 0.5, 1e-9), 2)})
    res["runs"] = times
    res["realtime"] = bool(all(t["wall_per_16s_of_music"] < 16 for t in times))
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"midigen-skytnt-t{threads}.json", res)


def amt(threads):
    import torch, transformers
    torch.set_num_threads(threads)
    repo = os.path.join(WORK, "anticipation")
    head = sh(["git", "-C", repo, "rev-parse", "HEAD"]).stdout.strip() if os.path.exists(repo) else "?"
    for f in ("pytorch_model.bin", "config.json"):
        hf_get(AMT_REPO, AMT_REV, f, os.path.join(WORK, "dl"))
    local = os.path.join(WORK, "dl", AMT_REPO.replace("/", "__"))
    from transformers import AutoModelForCausalLM
    from anticipation.sample import generate
    from anticipation.convert import midi_to_events
    from anticipation import ops
    t0 = time.perf_counter()
    model = AutoModelForCausalLM.from_pretrained(local).eval()
    res = {"model": "Anticipatory Music Transformer small (music-small-800k, 128M)", "runtime": f"PyTorch {torch.__version__} CPU, transformers {transformers.__version__}, anticipation@{head[:10]}", "threads": threads,
           "load_s": round(time.perf_counter() - t0, 2), "parameters_million": round(sum(p.numel() for p in model.parameters()) / 1e6, 1)}
    mp = os.path.join(WORK, "prompt8bars.mid"); write_midi(prompt_score(), mp)
    events = midi_to_events(mp)
    hist = ops.clip(events, 0, 16)
    res["prompt_events"] = len(hist) // 3
    runs = []
    for run in range(2):
        torch.manual_seed(run)
        t0 = time.perf_counter()
        out = generate(model, 16, 32, inputs=hist, top_p=0.98)
        w = time.perf_counter() - t0
        new = (len(out) - len(hist)) if hasattr(out, "__len__") else 0
        runs.append({"wall_s": round(w, 2), "new_tokens": int(new), "new_events": int(new // 3), "tokens_per_s": round(new / w, 1), "music_s": 16, "wall_per_16s_of_music": round(w, 2)})
    res["runs"] = runs
    res["realtime"] = bool(all(r["wall_s"] < 16 for r in runs))
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"midigen-amt-t{threads}.json", res)


if __name__ == "__main__":
    which = sys.argv[1]
    (skytnt if which == "skytnt" else amt)(threads_arg(sys.argv))
