#!/usr/bin/env python3
"""R3-M 9: ByteDance/Kong high-resolution piano transcription (Apache-2.0 code piano_transcription_inference; checkpoint on Zenodo 4034264, CRNN note F1 0.9677 pedal F1 0.9186), PyTorch CPU.
  speed --threads N : 60 s at 16 kHz
  quality           : MAESTRO excerpts (CC BY-NC-SA 4.0, evaluation only; the project's convert job's 10 test excerpts of 60 s): note onset F (50 ms, 50 cents). Pedal is not scored (the excerpts' reference files hold notes only)."""
import glob, json, os, sys, time
import numpy as np
from common import *
import data
from notescore import Acc

CK = "CRNN_note_F1=0.9677_pedal_F1=0.9186.pth"


def load(threads):
    import torch
    torch.set_num_threads(threads)
    d = os.path.join(WORK, "kong"); os.makedirs(d, exist_ok=True)
    meta = data.zenodo_meta(4034264)
    f = [x for x in meta["files"] if x["key"] == CK][0]
    lic = meta["metadata"].get("license")
    p = os.path.join(d, CK)
    data.zenodo_file(4034264, CK, p)
    from piano_transcription_inference import PianoTranscription
    t0 = time.perf_counter()
    tr = PianoTranscription(device="cpu", checkpoint_path=p)
    return tr, time.perf_counter() - t0, lic, os.path.getsize(p), sha256_file(p)


def events_to_notes(r):
    ev = r["est_note_events"]
    return np.array([[e["onset_time"], e["offset_time"], e["midi_note"]] for e in ev], float).reshape(-1, 3)


def speed(threads):
    import torch
    tr, load_s, lic, size, sha = load(threads)
    x = data.speed_clip(16000)
    res = {"model": "Kong piano transcription (CRNN, note + pedal)", "runtime": f"PyTorch {torch.__version__} CPU, piano_transcription_inference", "threads": threads, "load_s": round(load_s, 2), "checkpoint_bytes": size, "checkpoint_sha256": sha,
           "checkpoint_licence_zenodo": str(lic), "audio_s": 60}
    out = os.path.join(WORK, "kong.mid")
    ts = bench(lambda: tr.transcribe(x, out), repeats=2, warmup=0)
    res["wall_s"] = [round(v, 2) for v in ts]; res["rtf"] = round(median(ts) / 60, 3)
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"kong-speed-t{threads}.json", res)


def quality():
    tr, load_s, lic, size, sha = load(os.cpu_count())
    root = os.environ["R3M_REPO"]
    ms = os.path.join(WORK, "maestro")
    if not glob.glob(os.path.join(ms, "*.wav")):
        sh([sys.executable, "-I", os.path.join(root, "tools/convert/fetch_data.py"), "--gmd", os.path.join(WORK, "gmd"), "--gmd-per-drummer", "1", "--maestro", ms, "--maestro-count", "10"], timeout=3000)
    acc = Acc(); secs = 0.0; wall = 0.0
    for p in sorted(glob.glob(os.path.join(ms, "*.wav"))):
        x, sr = data.read_mono(p, 16000); secs += len(x) / 16000
        ref = np.array(json.load(open(p[:-4] + ".json")), float).reshape(-1, 3)
        t0 = time.perf_counter(); r = tr.transcribe(x, os.path.join(WORK, "k.mid")); wall += time.perf_counter() - t0
        acc.add(ref, events_to_notes(r))
    res = {"model": "Kong piano transcription", "dataset": "MAESTRO v3.0.0 test split excerpts (60 s each, from 20 s in), CC BY-NC-SA 4.0, evaluation only", "audio_minutes": round(secs / 60, 1), "wall_s": round(wall, 1),
           "metric": "onset within 50 ms, same pitch (as docs/specs/pitch.md section 9.6)", "result": acc.summary(), "pedal": "not scored"}
    save("kong-quality.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "speed":
        speed(threads_arg(sys.argv))
    else:
        quality()
