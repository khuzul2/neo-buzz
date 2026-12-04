#!/usr/bin/env python3
"""R3-M 2: dettato (transcriber, 15.3M) and dettato-drums (Apache-2.0; kobimusic/dettato at a pinned revision; ONNX by fpp-ableton/dettato-onnx).
  speed --threads N --engine onnx|torch
  quality: note F (onset; onset+offset) against Basic Pitch (the app's harmony converter) on GuitarSet mic takes (CC BY 4.0) and MAESTRO excerpts (CC BY-NC-SA 4.0, evaluation only,
           as the project's convert job); dettato-drums per-class onset F on the Groove MIDI Dataset test split (CC BY 4.0)."""
import glob, json, os, subprocess, sys, time
import numpy as np
from common import *
import data
from notescore import Acc, DRUM_GROUP, match_times, hz

REV_T = os.environ.get("DETTATO_REV", "a0d1e354d282c4ed458b83b287065587979b053e")
REV_D = os.environ.get("DETTATO_DRUMS_REV", "97801f2328e32e4c87b12586aa81121f62cacacb")
REV_O = os.environ.get("DETTATO_ONNX_REV", "cc88f0bcc584d0a4ca34f6b25bfe6569316d6685")
DL = os.path.join(WORK, "dl")


def weights_dir():
    """DETTATO_WEIGHTS layout (…/dettato/{config.json,model.safetensors}, …/dettato-drums/…) from the pinned revisions."""
    w = os.path.join(WORK, "dettato-weights")
    for repo, rev in (("kobimusic/dettato", REV_T), ("kobimusic/dettato-drums", REV_D)):
        for f in ("config.json", "model.safetensors"):
            p, rec = hf_get(repo, rev, f, DL)
            d = os.path.join(w, repo.split("/")[1]); os.makedirs(d, exist_ok=True)
            if not os.path.exists(os.path.join(d, f)):
                os.symlink(p, os.path.join(d, f))
    os.environ["DETTATO_WEIGHTS"] = w
    return w


def ort_session(path, threads):
    import onnxruntime as ort
    so = ort.SessionOptions()
    so.intra_op_num_threads = threads; so.inter_op_num_threads = 1
    return ort.InferenceSession(path, so, providers=["CPUExecutionProvider"])


def onnx_maps(sess, audio, hop_s):
    """Windows of 8 s every hop_s over the padded audio, Hann-weighted average per 20 ms frame, as dettato/transcriber/core.py describes. Returns the number of windows."""
    W, SR = 128000, 16000
    pad = W // 2
    n = len(audio)
    x = np.concatenate([np.zeros(pad, np.float32), audio.astype(np.float32), np.zeros(pad + W, np.float32)])
    starts = list(range(0, n + pad, int(hop_s * SR)))
    T = int(np.ceil(n / SR / 0.02)); Fw = 400
    w = np.hanning(Fw + 2)[1:-1].astype(np.float32)
    acc = np.zeros((6, T, 88), np.float32); ws = np.zeros(T, np.float32)
    for s0 in starts:
        m = sess.run(None, {"audio": x[None, s0:s0 + W]})[0][0]  # (6, 400, 88)
        g0 = int(round(s0 / SR / 0.02)) - int(round(pad / SR / 0.02))
        a, b = max(0, g0), min(T, g0 + Fw)
        if b <= a:
            continue
        wt = w[a - g0:b - g0]
        acc[:, a:b] += m[:, a - g0:b - g0] * wt[None, :, None]
        ws[a:b] += wt
    return acc / np.maximum(ws, 1e-6)[None, :, None], len(starts)


def speed(threads, engine):
    res = {"model": "dettato + dettato-drums", "engine": engine, "threads": threads, "audio_s": 60}
    if engine == "onnx":
        import onnxruntime as ort
        res["runtime"] = f"ONNX Runtime {ort.__version__} (CPU); ONNX files by fpp-ableton/dettato-onnx@{REV_O[:10]} (a third-party export of the Apache-2.0 weights)"
        tp, r1 = hf_get("fpp-ableton/dettato-onnx", REV_O, "transcriber.onnx", DL)
        dp, r2 = hf_get("fpp-ableton/dettato-onnx", REV_O, "drums.onnx", DL)
        t0 = time.perf_counter(); st = ort_session(tp, threads); res["load_transcriber_s"] = round(time.perf_counter() - t0, 3)
        t0 = time.perf_counter(); sd = ort_session(dp, threads); res["load_drums_s"] = round(time.perf_counter() - t0, 3)
        x16 = data.speed_clip(16000); x44 = data.speed_clip(44100)
        rep = int(os.environ.get("R3M_REPEATS", "2")); wu = 0 if rep == 1 else 1
        for hop in (2.0, 4.0):
            ts = bench(lambda: onnx_maps(st, x16, hop), repeats=rep, warmup=wu)
            res[f"transcriber_hop{int(hop)}s_s"] = [round(t, 2) for t in ts]
            res[f"transcriber_rtf_hop{int(hop)}s"] = round(median(ts) / 60, 3)
        import soxr
        def drums():
            a16 = soxr.resample(x44, 44100, 16000).astype(np.float32)
            N, M = len(x44), len(a16)
            fr = np.array(min(M // 160, (N - 1) // 441 + 1), np.int64)
            return sd.run(None, {"audio44": x44[None], "audio16": a16[None], "frames": fr})
        ts = bench(drums, repeats=rep, warmup=wu)
        res["drums_s"] = [round(t, 2) for t in ts]; res["drums_rtf"] = round(median(ts) / 60, 3)
        res["both_rtf_hop2s"] = round(res["transcriber_rtf_hop2s"] + res["drums_rtf"], 3)
        res["both_rtf_hop4s"] = round(res["transcriber_rtf_hop4s"] + res["drums_rtf"], 3)
        res["onnx_bytes"] = {"transcriber": r1["bytes"], "drums": r2["bytes"]}
    else:
        import torch
        torch.set_num_threads(threads)
        res["runtime"] = f"PyTorch {torch.__version__} CPU; dettato package (kobimusic/dettato) at the pinned weights {REV_T[:10]}"
        weights_dir()
        from dettato.transcriber import Transcriber
        from dettato.drums import DrumTranscriber
        t0 = time.perf_counter(); t = Transcriber.from_pretrained("cpu"); res["load_transcriber_s"] = round(time.perf_counter() - t0, 3)
        t0 = time.perf_counter(); d = DrumTranscriber.from_pretrained("cpu"); res["load_drums_s"] = round(time.perf_counter() - t0, 3)
        x16 = data.speed_clip(16000); x44 = data.speed_clip(44100)
        rep = int(os.environ.get("R3M_REPEATS", "2"))
        ts = bench(lambda: t.run(x16), repeats=rep, warmup=0)
        res["transcriber_s"] = [round(v, 2) for v in ts]; res["transcriber_rtf"] = round(median(ts) / 60, 3)
        ts = bench(lambda: d.transcribe(x44, 44100), repeats=rep, warmup=0)
        res["drums_s"] = [round(v, 2) for v in ts]; res["drums_rtf"] = round(median(ts) / 60, 3)
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"dettato-speed-{engine}-t{threads}.json", res)


def midi_notes_basic_pitch(files, out_json):
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.environ["R3M_REPO"]
    cmd = [sys.executable, "-I", os.path.join(root, "tools/convert/basic_pitch_reference.py"), "--model", os.path.join(root, "3rdParty/basic-pitch/nmp.onnx"),
           "--upstream", os.environ["R3M_BASICPITCH"], "--out", out_json] + files
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode:
        raise RuntimeError(r.stderr[-1500:])
    return json.load(open(out_json))


def quality(parts):
    import torch
    torch.set_num_threads(os.cpu_count())
    weights_dir()
    from dettato.transcriber import Transcriber
    from dettato.drums import DrumTranscriber
    from dettato.audio import load
    t = Transcriber.from_pretrained("cpu"); d = DrumTranscriber.from_pretrained("cpu")
    res = {"model": "dettato + dettato-drums vs Basic Pitch (the app's harmony converter) and CD1 (the app's drum converter)"}

    def dettato_notes(path):
        a = load(path)
        maps, _ = t.run(a.at(16000))
        n = t.notes(maps)
        return np.stack([n["onset"], n["offset"], n["pitch"].astype(float)], 1) if len(n["onset"]) else np.zeros((0, 3))

    # ---- GuitarSet mic takes (CC BY 4.0) ----
    takes, lic = data.guitarset(int(os.environ.get("R3M_GS_TAKES", "24")), os.path.join(WORK, "gs")) if "guitarset" in parts else ([], None)
    bp = midi_notes_basic_pitch(takes, os.path.join(WORK, "bp-gs.json")) if takes else {}
    accs = {k: Acc() for k in ("dettato_onset", "dettato_onset_offset", "basicpitch_onset", "basicpitch_onset_offset")}
    secs = 0.0; tw = 0.0
    for p in takes:
        ref = data.guitarset_notes(p.replace("_mic.wav", ".jams"))
        x, sr = data.read_mono(p); secs += len(x) / sr
        t0 = time.perf_counter(); est = dettato_notes(p); tw += time.perf_counter() - t0
        b = np.array([[s, e, pp] for s, e, pp, a in bp[os.path.basename(p)]], float).reshape(-1, 3)
        accs["dettato_onset"].add(ref, est); accs["dettato_onset_offset"].add(ref, est, offset_ratio=0.2)
        accs["basicpitch_onset"].add(ref, b); accs["basicpitch_onset_offset"].add(ref, b, offset_ratio=0.2)
    if takes:
      res["guitarset"] = {"licence": str(lic), "takes": len(takes), "audio_minutes": round(secs / 60, 1), "dettato_torch_wall_s": round(tw, 1),
                        "metric": "mir_eval note match, onset within 50 ms, pitch within 50 cents; _offset adds offset within max(50 ms, 20% of the note); all six strings' notes (JAMS note_midi) against mono mic audio",
                        **{k: v.summary() for k, v in accs.items()}}
    if takes:
        save("dettato-quality-guitarset.json", res)

    # ---- MAESTRO excerpts and Groove drums via the project's own fetcher ----
    root = os.environ["R3M_REPO"]
    gm = os.path.join(WORK, "gmd"); ms = os.path.join(WORK, "maestro")
    sh([sys.executable, "-I", os.path.join(root, "tools/convert/fetch_data.py"), "--gmd", gm, "--gmd-per-drummer", "2", "--maestro", ms, "--maestro-count", os.environ.get("R3M_MAESTRO_N", "10")], timeout=3000)
    mfiles = sorted(glob.glob(os.path.join(ms, "*.wav"))) if "maestro" in parts else []
    bpm = midi_notes_basic_pitch(mfiles, os.path.join(WORK, "bp-ms.json")) if mfiles else {}
    ma = {k: Acc() for k in ("dettato_onset", "basicpitch_onset")}
    secs = 0.0
    for p in mfiles:
        ref = np.array(json.load(open(p[:-4] + ".json")), float).reshape(-1, 3)
        x, sr = data.read_mono(p); secs += len(x) / sr
        est = dettato_notes(p)
        b = np.array([[s, e, pp] for s, e, pp, a in bpm[os.path.basename(p)]], float).reshape(-1, 3)
        ma["dettato_onset"].add(ref, est, pitch_cents=50.0); ma["basicpitch_onset"].add(ref, b, pitch_cents=50.0)
    if mfiles:
      res["maestro"] = {"licence": "CC BY-NC-SA 4.0 (evaluation only, nothing kept; the project's convert job uses the same excerpts)", "excerpts": len(mfiles), "audio_minutes": round(secs / 60, 1),
                      "metric": "onset within 50 ms, same pitch (50 cents), as docs/specs/pitch.md section 9.6", **{k: v.summary() for k, v in ma.items()}}
    if mfiles:
        save("dettato-quality-maestro.json", res)

    gfiles = sorted(glob.glob(os.path.join(gm, "*.wav"))) if "drums" in parts else []
    classes = ["kick", "snare", "closed hat", "open hat", "tom", "cymbal"]
    cnt = {c: [0, 0, 0] for c in classes}; allc = [0, 0, 0]; ons = [0, 0, 0]
    secs = 0.0; tw = 0.0; routers = []
    for p in gfiles:
        x, sr = data.read_mono(p); secs += len(x) / sr
        gt = [g for g in json.load(open(p[:-4] + ".json")) if g[2] >= 20 and DRUM_GROUP.get(int(g[1]))]
        t0 = time.perf_counter(); hits = d.transcribe(x, sr); tw += time.perf_counter() - t0
        routers.append((d.last_info.get("model"), d.last_info.get("router")))
        for c in classes:
            rt = [g[0] for g in gt if DRUM_GROUP[int(g[1])] == c]
            et = [h["onset"] for h in hits if DRUM_GROUP.get(h["pitch"]) == c]
            tp = match_times(rt, et)
            cnt[c][0] += tp; cnt[c][1] += len(et); cnt[c][2] += len(rt)
            allc[0] += tp; allc[1] += len(et); allc[2] += len(rt)
        tp = match_times([g[0] for g in gt], [h["onset"] for h in hits]); ons[0] += tp; ons[1] += len(hits); ons[2] += len(gt)
    def prf(c):
        tp, ne, nr = c
        p = tp / ne if ne else 0.0; r = tp / nr if nr else 0.0
        return {"precision": round(p, 4), "recall": round(r, 4), "F": round(2 * p * r / (p + r), 4) if p + r else 0.0, "ref": nr, "found": ne}
    if gfiles:
      res["gmd_drums"] = {"licence": "Groove MIDI Dataset v1.0.0, CC BY 4.0", "recordings": len(gfiles), "audio_minutes": round(secs / 60, 1), "dettato_drums_wall_s": round(tw, 1), "routed": routers,
                        "metric": "onset within 50 ms on the same class (kick 36; snare 37/38/40; closed hat 22/42/44; open hat 26/46; toms; cymbals; as tools/ConvertEval), reference hits of velocity 20 and up",
                        "per_class": {c: prf(cnt[c]) for c in classes}, "all_classes": prf(allc), "onsets_only": prf(ons)}
      save("dettato-quality-drums.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "speed":
        eng = sys.argv[sys.argv.index("--engine") + 1] if "--engine" in sys.argv else "onnx"
        speed(threads_arg(sys.argv), eng)
    else:
        quality(sys.argv[sys.argv.index("--part") + 1].split(",") if "--part" in sys.argv else ["guitarset", "maestro", "drums"])
