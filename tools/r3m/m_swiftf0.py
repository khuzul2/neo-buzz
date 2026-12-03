#!/usr/bin/env python3
"""R3-M 1: SwiftF0 (MIT, github.com/lars76/swift-f0, PyPI swift-f0 0.3.0, ONNX Runtime inside).
  speed   --threads N : 60 s clip, load time, real-time factor, peak RSS, stream chunk cost
  quality             : MDB-stem-synth (CC BY-NC 4.0, evaluation only, as the project's evaluate job): RPA, RCA, VR, VFA, OA, Oct
                        with the definitions and frame matching of tools/PitchEval/Mdb.cs (reference frames; the tracker's estimate nearest in time within 20 ms)."""
import csv, json, os, sys, time
import numpy as np
from common import *
import data


def speed(threads):
    import onnxruntime as ort
    from swift_f0 import SwiftF0, SAMPLE_RATE
    t0 = time.perf_counter()
    f0 = SwiftF0(threads=threads)
    load = time.perf_counter() - t0
    x16 = data.speed_clip(16000)
    x44 = data.speed_clip(44100)
    res = {"model": "SwiftF0", "runtime": f"ONNX Runtime {ort.__version__} (CPU), model bundled in the pip package swift-f0", "threads": threads, "load_s": round(load, 3), "audio_s": 60}
    ts = bench(lambda: f0.detect(x16, 16000), repeats=5)
    res["detect_16k_s"] = [round(t, 4) for t in ts]
    res["rtf_16k_input"] = round(median(ts) / 60, 5)
    ts = bench(lambda: f0.detect(x44, 44100), repeats=5)
    res["detect_44k_s"] = [round(t, 4) for t in ts]
    res["rtf_44k_input"] = round(median(ts) / 60, 5)
    # streaming: 250 ms chunks as the README shows
    f1 = SwiftF0(threads=threads, spin=False)
    st = f1.stream()
    chunk = int(0.25 * 16000)
    cost = []
    for i in range(0, 16000 * 20, chunk):
        t = time.perf_counter()
        st.push(x16[i:i + chunk], 16000)
        cost.append(time.perf_counter() - t)
    res["stream_chunk_250ms_cost_ms"] = {"median": round(median(cost) * 1000, 2), "p95": round(pct(cost, 0.95) * 1000, 2), "max": round(max(cost) * 1000, 2), "chunks": len(cost)}
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"swiftf0-speed-t{threads}.json", res)


def score(ref_t, ref_f, est_t, est_f, est_conf):
    j = np.searchsorted(est_t, ref_t)
    j0 = np.clip(j - 1, 0, len(est_t) - 1)
    j1 = np.clip(j, 0, len(est_t) - 1)
    pick = np.where(np.abs(est_t[j0] - ref_t) <= np.abs(est_t[j1] - ref_t), j0, j1)
    have = np.abs(est_t[pick] - ref_t) < 0.02
    voiced = have & (est_conf[pick] >= 0.5)
    raw = np.where(have, est_f[pick], 0.0)
    rv = ref_f > 0
    a = dict(RefVoiced=int(rv.sum()), RefUnvoiced=int((~rv).sum()))
    with np.errstate(divide="ignore", invalid="ignore"):
        cents = 1200 * np.log2(raw / np.where(rv, ref_f, 1.0))
    ok = rv & (raw > 0)
    cents = np.where(ok, cents, 1e9)
    folded = cents - 1200 * np.round(cents / 1200)
    exact = ok & (np.abs(cents) < 50)
    a["Rpa"] = int(exact.sum())
    a["Rca"] = int((ok & (np.abs(folded) < 50)).sum())
    a["Octave"] = int((ok & ~exact & (np.abs(folded) < 50)).sum())
    a["VoicedHit"] = int((rv & voiced).sum())
    a["FalseAlarm"] = int((~rv & voiced).sum())
    a["Oa"] = int((exact & voiced).sum() + (~rv & ~voiced).sum())
    return a


def rates(a):
    f = lambda n, d: (n / d) if d else float("nan")
    return {"RPA": f(a["Rpa"], a["RefVoiced"]), "RCA": f(a["Rca"], a["RefVoiced"]), "VR": f(a["VoicedHit"], a["RefVoiced"]), "VFA": f(a["FalseAlarm"], a["RefUnvoiced"]),
            "OA": f(a["Oa"], a["RefVoiced"] + a["RefUnvoiced"]), "Oct": f(a["Octave"], a["RefVoiced"])}


def quality(limit, which="mdb"):
    from swift_f0 import SwiftF0, FMIN, FMAX
    root, lic = {"mdb": lambda: data.mdb(os.path.join(WORK, "mdb")), "bach10": lambda: data.bach10(os.path.join(WORK, "bach10")), "vocadito": lambda: data.vocadito(os.path.join(WORK, "vocadito"))}[which]()
    # the folder is handed to tools/PitchEval --mdb in the same job: keep the path
    open(os.path.join(OUT, f"set-{which}.txt"), "w").write(root + "\n")
    audio = os.path.join(root, "audio_stems"); ann = os.path.join(root, "annotation_stems")
    files = sorted(f for f in os.listdir(audio) if f.endswith(".wav") and not f.startswith("._"))
    if limit and len(files) > limit:
        files = [files[i * len(files) // limit] for i in range(limit)]
    f0 = SwiftF0(threads=os.cpu_count())
    tot = {}; inr = {}; per = []
    secs = 0.0; wall = 0.0
    for fn in files:
        x, sr = data.read_mono(os.path.join(audio, fn))
        rt, rf = [], []
        for line in open(os.path.join(ann, fn.replace(".wav", ".csv"))):
            p = line.strip().split(",")
            if len(p) >= 2:
                rt.append(float(p[0])); rf.append(float(p[1]))
        rt = np.array(rt); rf = np.array(rf)
        t = time.perf_counter()
        r = f0.detect(x, sr)
        wall += time.perf_counter() - t; secs += len(x) / sr
        a = score(rt, rf, np.asarray(r.timestamps, float), np.asarray(r.pitch_hz, float), np.asarray(r.confidence, float))
        med = float(np.median(rf[rf > 0])) if (rf > 0).any() else 0.0
        per.append({"stem": fn.replace(".RESYN.wav", ""), "median_hz": med, **rates(a)})
        for k, v in a.items():
            tot[k] = tot.get(k, 0) + v
            if med >= FMIN * 1.05 and med <= FMAX * 0.95:
                inr[k] = inr.get(k, 0) + v
    res = {"model": "SwiftF0", "dataset": which, "dataset_licence": str(lic), "stems": len(files), "audio_minutes": round(secs / 60, 1),
           "detect_wall_s": round(wall, 1), "all_stems": rates(tot), "in_range_stems": rates(inr), "in_range_n": sum(1 for p in per if FMIN * 1.05 <= p["median_hz"] <= FMAX * 0.95),
           "range_hz": [FMIN, FMAX], "matching": "reference frame (2.9 ms grid) vs nearest SwiftF0 frame (16 ms) within 20 ms; voiced = confidence >= 0.5; raw pitch = pitch_hz of that frame; 50 cents; mir_eval.melody definitions as tools/PitchEval/Mdb.cs", "per_stem": per}
    save(f"swiftf0-quality-{which}.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "speed":
        speed(threads_arg(sys.argv))
    else:
        quality(int(os.environ.get("R3M_MDB_LIMIT", "0")), sys.argv[sys.argv.index("--set") + 1] if "--set" in sys.argv else "mdb")
