#!/usr/bin/env python3
"""Research #299 (branch research/dettato-cpp, a lab notebook: never merged): the C++ port of dettato (hidude562/dettato.cpp, Apache-2.0, ggml) against the
Python package, on the files round 3 used (m_dettato.py quality: GuitarSet mic takes, CC BY 4.0, and MAESTRO excerpts, CC BY-NC-SA 4.0, evaluation only).
Only numbers (JSON) leave the runner; weights, audio and the C++ output stay in the work folder.

  gguf                       fetch the official GGUF at the pinned revision (SHA-256 checked against the hub's LFS oid), print licences
  data                       fetch the GuitarSet takes and the MAESTRO excerpts (same selection as m_dettato.py)
  pyref                      Python dettato notes on every file: the round 3 path (transcriber only) and the full pipeline (repairer + grouper)
  run --cli EXE --threads N [--set speed|all] [--device cpu|auto] [--tag T] [--nodrums]
                             one dettato_cli process over the file set: load time, per-file wall time and RTF, peak RSS, per-stage times (DETTATO_TIMING=1),
                             then onset F and onset+offset F of its notes (all pitched tracks) against the references, and against the Python notes if pyref ran
"""
import glob, json, os, platform, subprocess, sys, time
import numpy as np
from common import *
import data
from notescore import Acc

PORT_REPO = "https://github.com/hidude562/dettato.cpp"
GGUF_REPO, GGUF_REV, GGUF_FILE = "kobimusic/dettato-gguf", os.environ.get("GGUF_REV", "44af4cb592043d2ab71fdff422df70d8750b4fd9"), os.environ.get("DCPP_GGUF_FILE", "dettato-f16.gguf")
REVS = {"kobimusic/dettato": "a0d1e354d282c4ed458b83b287065587979b053e",          # the revision m_dettato.py uses (round 3)
        "kobimusic/dettato-evidence": "5633f28ee330a48bc31bdd3f9f98bb1a71206141",   # the revisions the GGUF card says it was converted from
        "kobimusic/dettato-grouper": "5a94cea2329f53228d7bcf1fd6a9f8d9778cc75b",
        "kobimusic/dettato-drums": "97801f2328e32e4c87b12586aa81121f62cacacb"}
DL = os.path.join(WORK, "dl")
GS_TAKES = int(os.environ.get("R3M_GS_TAKES", "24"))
MS_N = int(os.environ.get("R3M_MAESTRO_N", "6"))     # round 3's dettq run used 6 excerpts
SPEED_GS = [int(i) for i in os.environ.get("DCPP_SPEED_GS", "0,10,20").split(",") if i]
SPEED_MS = [int(i) for i in os.environ.get("DCPP_SPEED_MS", "0,2,4").split(",") if i]


def gguf():
    p, rec = hf_get(GGUF_REPO, GGUF_REV, GGUF_FILE, DL)
    rec["card_licence"] = "apache-2.0 (model card front matter)"
    return p, rec


def files():
    """(guitarset takes, maestro excerpts) in a fixed order; the same selection as m_dettato.py's quality run."""
    takes, lic = data.guitarset(GS_TAKES, os.path.join(WORK, "gs"))
    root = os.environ["R3M_REPO"]
    ms = os.path.join(WORK, "maestro")
    if not glob.glob(os.path.join(ms, "*.wav")):
        sh([sys.executable, "-I", os.path.join(root, "tools/convert/fetch_data.py"), "--maestro", ms, "--maestro-count", str(MS_N)], timeout=3000)
    mfiles = sorted(glob.glob(os.path.join(ms, "*.wav")))
    return takes, mfiles, lic


def ref_notes(p):
    if p.endswith("_mic.wav"):
        return data.guitarset_notes(p.replace("_mic.wav", ".jams"))
    return np.array(json.load(open(p[:-4] + ".json")), float).reshape(-1, 3)


def speed_files(takes, mfiles):
    clip = os.path.join(WORK, "speed_16000_60.wav")
    out = [takes[i] for i in SPEED_GS if i < len(takes)] + [mfiles[i] for i in SPEED_MS if i < len(mfiles)]
    # the 60 s speed clip of round 3 (four GuitarSet comp takes, 16 kHz), written at 44.1 kHz so the drum model runs as for the other files
    x44 = data.speed_clip(44100)
    import soundfile as sf
    p = os.path.join(WORK, "speedclip_44100_60.wav")
    sf.write(p, x44, 44100, subtype="PCM_16")
    return [p] + out


# ---- Python reference ----
def weights_dir():
    w = os.path.join(WORK, "dettato-weights")
    for repo, rev in REVS.items():
        for f in ("config.json", "model.safetensors"):
            p, rec = hf_get(repo, rev, f, DL)
            d = os.path.join(w, repo.split("/")[1]); os.makedirs(d, exist_ok=True)
            if not os.path.exists(os.path.join(d, f)):
                os.symlink(p, os.path.join(d, f))
    os.environ["DETTATO_WEIGHTS"] = w
    return w


def pyref():
    import torch
    torch.set_num_threads(os.cpu_count())
    weights_dir()
    import dettato
    from dettato.pipeline import Dettato
    from dettato.audio import load
    m = Dettato.from_pretrained("cpu")
    t = m.transcriber
    takes, mfiles, _ = files()
    out = {}
    t0 = time.perf_counter()
    for p in takes + mfiles:
        a = load(p)
        x = a.at(16000)
        if os.environ.get("DCPP_PY_TR", "1") != "0":
            maps, _ = t.run(x)
            n = t.notes(maps)                                  # round 3's path: the transcriber alone
            tr = np.stack([n["onset"], n["offset"], n["pitch"].astype(float)], 1) if len(n["onset"]) else np.zeros((0, 3))
        else:
            tr = np.zeros((0, 3))
        rep, res, rinfo, groups, ginfo = m.pitched(x)       # the package's pitched pipeline: tuning, one pass, repairer, grouper
        full = np.stack([rep["onset"], rep["offset"], rep["pitch"].astype(float)], 1) if len(rep["onset"]) else np.zeros((0, 3))
        grouped = np.concatenate([np.asarray(g["notes"], float).reshape(-1, 4)[:, :3] for g in groups]) if groups else np.zeros((0, 3))   # what Dettato.transcribe() returns as pitched tracks
        out[os.path.basename(p)] = {"tr": tr.tolist(), "full": full.tolist(), "grouped": grouped.tolist()}
        print("pyref", os.path.basename(p), len(tr), len(full), len(grouped), flush=True)
    json.dump(out, open(os.path.join(WORK, "pyref.json"), "w"))
    save("dcpp-pyref-info.json", {"files": len(out), "wall_s": round(time.perf_counter() - t0, 1), "torch": torch.__version__,
                                  "dettato_pkg": getattr(dettato, "__version__", None), "revisions": REVS, "pitched_note_counts_tr_full_grouped": {k: [len(v["tr"]), len(v["full"]), len(v["grouped"])] for k, v in out.items()}})


# ---- the CLI run ----
def run_measured(cmd, env, errfile):
    """Runs cmd, stderr to errfile; returns (exit code, wall seconds, peak resident MB of the process)."""
    t0 = time.perf_counter()
    with open(errfile, "w") as ef:
        p = subprocess.Popen(cmd, stdout=ef, stderr=subprocess.STDOUT, env=env)
        if platform.system() == "Windows":
            import psutil
            pr = psutil.Process(p.pid); peak = 0
            while p.poll() is None:
                try:
                    mi = pr.memory_info(); peak = max(peak, getattr(mi, "peak_wset", mi.rss))
                except psutil.Error:
                    pass
                time.sleep(0.05)
            rc = p.returncode; mb = peak / 2**20
        else:
            _, status, ru = os.wait4(p.pid, 0)
            rc = os.waitstatus_to_exitcode(status); p.returncode = rc
            mb = ru.ru_maxrss / (2**20 if platform.system() == "Darwin" else 2**10)
    return rc, time.perf_counter() - t0, round(mb, 1)


def parse_log(txt):
    """(load seconds, [per file: [(stage, seconds)]]) from dettato_cli's stderr with DETTATO_TIMING=1."""
    load_s = None; cur = []; per = []
    for line in txt.splitlines():
        if line.startswith("loaded "):
            load_s = float(line.rsplit(" in ", 1)[1].split()[0])
        elif "[dettato]" in line and "[dettato] (" not in line:
            body = line.split("[dettato]", 1)[1].split()
            cur.append((" ".join(body[:-2]), float(body[-2])))
        elif " s audio in " in line:
            per.append(cur); cur = []
    return load_s, per


def midi_notes(path):
    """Pitched notes (every non-drum channel) of a dettato_cli MIDI: [[onset, offset, pitch]] in seconds."""
    import mido
    mid = mido.MidiFile(path)
    tempo = 500000
    out = []
    for tr in mid.tracks:
        t = 0; on = {}
        for m in tr:
            t += m.time
            if m.type == "set_tempo":
                tempo = m.tempo
            if m.type not in ("note_on", "note_off") or m.channel == 9:
                continue
            key = (m.channel, m.note)
            if m.type == "note_on" and m.velocity > 0:
                on.setdefault(key, []).append(t)
            elif on.get(key):
                s = on[key].pop(0)
                out.append([s * tempo / 1e6 / mid.ticks_per_beat, t * tempo / 1e6 / mid.ticks_per_beat, float(m.note)])
    out.sort()
    return np.array(out, float).reshape(-1, 3)


def score(sets, est_of, ref_of):
    """sets {name: [paths]}; returns {set: {onset: summary, onset_offset: summary}} for est_of(path) against ref_of(path).
    Times are clipped at 0 (the package maps the notes of a retuned recording back, which can leave a note a hair before 0 s)."""
    def clean(x):
        if x is None:
            return None
        x = np.array(x, float).reshape(-1, 3)
        x[:, :2] = np.maximum(x[:, :2], 0.0)
        return x
    res = {}
    for name, ps in sets.items():
        a, b = Acc(), Acc()
        for p in ps:
            e, r = clean(est_of(p)), clean(ref_of(p))
            if e is None or r is None:
                continue
            a.add(r, e); b.add(r, e, offset_ratio=0.2)
        res[name] = {"onset": a.summary(), "onset_offset": b.summary()}
    return res


def run(args):
    cli = args["cli"]; threads = int(args["threads"]); which = args.get("set", "speed"); dev = args.get("device", "cpu"); tag = args.get("tag", "")
    _, rec = gguf()
    takes, mfiles, lic = files()
    paths = speed_files(takes, mfiles) if which == "speed" else takes[:1] if which == "one" else takes + mfiles
    outdir = os.path.join(WORK, f"cppout-{which}-{tag}t{threads}")
    os.makedirs(outdir, exist_ok=True)
    env = dict(os.environ, DETTATO_TIMING="1", GGML_NO_BACKTRACE="1")
    cmd = [cli, rec_path(rec), *paths, "-o", outdir, "--device", dev, "--threads", str(threads)]
    if args.get("nodrums"):
        cmd.append("--no-drums")
    errf = os.path.join(OUT, f"dcpp-cli-{which}-{tag}t{threads}.log")
    rc, wall, peak = run_measured(cmd, env, errf)
    log = open(errf, errors="replace").read()
    load_s, laps = parse_log(log)
    rows = []
    for i, p in enumerate(paths):
        j = os.path.join(outdir, os.path.splitext(os.path.basename(p))[0] + ".json")
        if not os.path.exists(j):
            rows.append({"file": os.path.basename(p), "error": True}); continue
        d = json.load(open(j))
        rows.append({"file": os.path.basename(p), "audio_s": round(d["seconds"], 2), "run_s": round(d["run_seconds"], 2), "rtf": round(d["run_seconds"] / d["seconds"], 3),
                     "tuning_cents": d.get("tuning_cents"), "repairer": d.get("notes"), "tracks": [(t["name"], t["notes"]) for t in d.get("tracks", [])],
                     "stages": {n: s for n, s in (laps[i] if i < len(laps) else [])}})
    ok = [r for r in rows if not r.get("error")]
    rtfs = [r["rtf"] for r in ok]
    res = {"what": "dettato.cpp dettato_cli (CPU)" if dev == "cpu" else f"dettato.cpp dettato_cli, device {dev}", "threads": threads, "set": which, "tag": tag, "exit": rc, "files": len(paths), "failed": len(rows) - len(ok),
           "load_s": load_s, "process_wall_s": round(wall, 1), "peak_rss_mb": peak,
           "rtf_median": round(median(rtfs), 3) if rtfs else None, "rtf_worst": max(rtfs) if rtfs else None, "rtf_best": min(rtfs) if rtfs else None,
           "rtf_total": round(sum(r["run_s"] for r in ok) / sum(r["audio_s"] for r in ok), 3) if ok else None,
           "per_file": rows, "log_tail": log[-600:], "gguf": rec, "backend_line": next((l for l in log.splitlines() if l.startswith("loaded ")), None)}
    stages = {}
    for r in ok:
        for n, s in r["stages"].items():
            stages[n] = stages.get(n, 0.0) + s
    tot = sum(stages.values())
    res["stage_share"] = {n: {"s": round(s, 2), "share": round(s / tot, 3)} for n, s in stages.items()} if tot else {}
    # accuracy of the notes this run wrote
    sets = {"guitarset": [p for p in paths if p.endswith("_mic.wav")], "maestro": [p for p in paths if p in mfiles]}
    cache = {}
    def est(p):
        f = os.path.join(outdir, os.path.splitext(os.path.basename(p))[0] + ".mid")
        if p not in cache:
            cache[p] = midi_notes(f) if os.path.exists(f) else None
        return cache[p]
    if which in ("all", "speed", "one"):
        live = {k: v for k, v in sets.items() if v}
        try:
            res["accuracy_vs_reference"] = score(live, est, ref_of=ref_notes)
        except Exception as e:  # noqa: BLE001  (the speed numbers are kept whatever happens to the scoring)
            res["accuracy_vs_reference"] = {"error": repr(e)}
        pj = os.path.join(WORK, "pyref.json")
        if os.path.exists(pj):
            py = json.load(open(pj))
            for kind in (("tr", "full", "grouped") if os.environ.get("DCPP_PY_TR", "1") != "0" else ("full", "grouped")):
                def pyn(p, kind=kind):
                    v = py.get(os.path.basename(p))
                    return None if v is None else np.array(v[kind], float).reshape(-1, 3)
                for key, fn in ((f"agreement_cpp_vs_python_{kind}", lambda: score(live, est, pyn)), (f"python_{kind}_vs_reference", lambda: score(live, pyn, ref_notes))):
                    try:
                        res[key] = fn()
                    except Exception as e:  # noqa: BLE001
                        res[key] = {"error": repr(e)}
    save(f"dcpp-{which}-{tag}t{threads}.json", res)
    print(json.dumps({k: res[k] for k in ("threads", "set", "tag", "load_s", "rtf_median", "rtf_worst", "peak_rss_mb", "stage_share")}, indent=1))


def rec_path(rec):
    return os.path.join(DL, GGUF_REPO.replace("/", "__"), GGUF_FILE)


if __name__ == "__main__":
    cmd = sys.argv[1]
    rest = sys.argv[2:]
    kv = {a[2:]: (rest[i + 1] if i + 1 < len(rest) and not rest[i + 1].startswith("--") else True) for i, a in enumerate(rest) if a.startswith("--")}
    if cmd == "gguf":
        p, rec = gguf(); save("dcpp-gguf.json", {"gguf": rec, "revision": GGUF_REV, "path_bytes": os.path.getsize(p)})
    elif cmd == "data":
        t, m, lic = files(); print(len(t), len(m)); save("dcpp-data.json", {"guitarset_takes": len(t), "maestro_excerpts": len(m), "guitarset_licence": str(lic)})
    elif cmd == "npy":      # the 60 s speed clip at 16 kHz for dettato_bench (stays in the work folder)
        np.save(os.path.join(WORK, "clip16k.npy"), data.speed_clip(16000).astype(np.float32))
    elif cmd == "pyref":
        pyref()
    elif cmd == "run":
        run(kv)
