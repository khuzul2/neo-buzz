"""Test data of the R3-M measurements, fetched on the runner, never committed, never uploaded. Licence of each source is recorded in the result."""
import hashlib, io, json, os, subprocess, sys, tarfile, time, urllib.request, zipfile
import numpy as np
import soundfile as sf
from common import WORK, fetch, sh, DOWNLOADS

ZEN = "https://zenodo.org/api/records/"


def zenodo_meta(rec):
    for t in range(8):
        try:
            return json.load(urllib.request.urlopen(ZEN + str(rec), timeout=60))
        except Exception as e:  # noqa: BLE001
            print("zenodo retry", rec, e, flush=True)
            time.sleep(10 * (t + 1))
    raise SystemExit("zenodo unavailable")


def zenodo_file(rec, name, dest):
    meta = zenodo_meta(rec)
    f = [x for x in meta["files"] if x["key"] == name][0]
    md5 = f["checksum"].split(":")[1]
    lic = meta["metadata"].get("license", {}).get("id") if isinstance(meta["metadata"].get("license"), dict) else meta["metadata"].get("license")
    subprocess.run(["curl", "-sSL", "--retry", "8", "--retry-delay", "5", "--retry-all-errors", "-C", "-", "-o", dest, f"{ZEN}{rec}/files/{name}/content"], check=True)
    h = hashlib.md5()
    with open(dest, "rb") as fh:
        for b in iter(lambda: fh.read(1 << 20), b""):
            h.update(b)
    assert h.hexdigest() == md5, f"md5 of {name}"
    DOWNLOADS.append({"file": name, "bytes": os.path.getsize(dest), "md5": md5, "url": f"zenodo.org/records/{rec}", "licence": lic})
    return lic


def read_mono(path, sr=None):
    x, r = sf.read(path, dtype="float32", always_2d=True)
    x = x.mean(1)
    if sr and r != sr:
        import soxr
        x = soxr.resample(x, r, sr).astype(np.float32)
        r = sr
    return x, r


def resample(x, a, b):
    import soxr
    return x if a == b else soxr.resample(x, a, b).astype(np.float32)


# ---- GuitarSet (Zenodo 3371780, CC BY 4.0): mono mic recordings and JAMS note annotations, by range requests ----
def guitarset(n_takes, dest, kinds=("comp", "solo"), players=("03", "04", "05")):
    from remotezip import RemoteZip
    os.makedirs(dest, exist_ok=True)
    meta = zenodo_meta(3371780)
    lic = meta["metadata"]["license"]
    files = {f["key"]: f for f in meta["files"]}
    ann = os.path.join(dest, "annotation.zip")
    if not os.path.exists(ann):
        zenodo_file(3371780, "annotation.zip", ann)
    z = RemoteZip(files["audio_mono-mic.zip"]["links"]["self"])
    names = sorted(n for n in z.namelist() if n.endswith("_mic.wav") and not os.path.basename(n).startswith("._"))
    names = [n for n in names if os.path.basename(n)[:2] in players and any(k in n for k in kinds)]
    pick = [names[i * len(names) // n_takes] for i in range(n_takes)]
    out = []
    for n in pick:
        dst = os.path.join(dest, os.path.basename(n))
        if not os.path.exists(dst):
            for t in range(5):
                try:
                    open(dst, "wb").write(z.read(n)); break
                except Exception as e:  # noqa: BLE001
                    print("retry", n, e, flush=True); time.sleep(5 * (t + 1)); z = RemoteZip(files["audio_mono-mic.zip"]["links"]["self"])
        out.append(dst)
    with zipfile.ZipFile(ann) as az:
        for n in az.namelist():
            if n.endswith(".jams"):
                b = os.path.basename(n)
                p = os.path.join(dest, b)
                if not os.path.exists(p):
                    open(p, "wb").write(az.read(n))
    DOWNLOADS.append({"file": "GuitarSet mono-mic takes", "n": len(out), "url": "zenodo.org/records/3371780", "licence": lic})
    return out, lic


def guitarset_notes(jams_path):
    """Reference notes of a take: [[onset, offset, midi pitch (float)]] from the six note_midi annotations (one per string)."""
    j = json.load(open(jams_path))
    notes = []
    for a in j["annotations"]:
        if a["namespace"] == "note_midi":
            for o in a["data"]:
                notes.append([o["time"], o["time"] + o["duration"], float(o["value"])])
    notes.sort()
    return np.array(notes, float).reshape(-1, 3)


def speed_clip(sr, seconds=60, cache=None):
    """60 s of music (GuitarSet comp takes, CC BY 4.0, mono mic) at sample rate sr."""
    p = os.path.join(WORK, f"speed_{sr}_{seconds}.wav")
    if os.path.exists(p):
        return sf.read(p, dtype="float32")[0]
    takes, _ = guitarset(4, os.path.join(WORK, "gs-speed"), kinds=("comp",))
    xs = []
    for t in takes:
        x, r = read_mono(t)
        xs.append(resample(x, r, sr))
    x = np.concatenate(xs)
    n = int(seconds * sr)
    while len(x) < n:
        x = np.concatenate([x, x])
    x = x[:n].astype(np.float32)
    sf.write(p, x, sr, subtype="FLOAT")
    return x


# ---- MDB-stem-synth (Zenodo 1481172, CC BY-NC 4.0: evaluation only, as in the project's evaluate job) ----
def mdb(dest):
    os.makedirs(dest, exist_ok=True)
    tgz = os.path.join(dest, "mdb.tar.gz")
    lic = zenodo_file(1481172, "MDB-stem-synth.tar.gz", tgz)
    sh(["tar", "-xzf", tgz, "-C", dest, "--exclude=*/._*"])
    os.remove(tgz)
    for r, d, f in os.walk(dest):
        if "audio_stems" in d:
            return r, lic
    raise SystemExit("MDB layout")


# ---- Voicebank-DEMAND test set (Edinburgh DataShare 10283/2791, CC BY 4.0), 48 kHz: noisy and clean pairs ----
def vb_demand(dest):
    os.makedirs(dest, exist_ok=True)
    for kind in ("clean", "noisy"):
        z = os.path.join(dest, f"{kind}_testset_wav.zip")
        fetch(f"https://datashare.ed.ac.uk/bitstream/handle/10283/2791/{kind}_testset_wav.zip", z, note="Voicebank-DEMAND test set, CC BY 4.0")
        sh(["unzip", "-q", "-n", z, "-d", dest, "-x", "__MACOSX/*"])
    return os.path.join(dest, "clean_testset_wav"), os.path.join(dest, "noisy_testset_wav")


# ---- AAM, Artificial Audio Multitracks (Zenodo 5794629, CC BY 4.0): per-instrument stems of a rendered track, 44.1 kHz ----
def aam_songs(n, dest, min_seconds=150):
    """n tracks of AAM (range requests into the multitrack zip), each with a drums stem and a bass stem. Returns [(name, {stem: (path)})]."""
    from remotezip import RemoteZip
    os.makedirs(dest, exist_ok=True)
    meta = zenodo_meta(5794629)
    lic = meta["metadata"]["license"]
    url = [f for f in meta["files"] if f["key"] == "0001-1000-audio-multitracks.zip"][0]["links"]["self"]
    z = RemoteZip(url)
    by = {}
    for i in z.infolist():
        tid, _, rest = i.filename.partition("_")
        by.setdefault(tid, []).append(i)
    songs = []
    for tid in sorted(by):
        names = [i.filename.lower() for i in by[tid]]
        has_d = any("drums" in x for x in names)
        has_b = any("bass" in x for x in names)
        if not (has_d and has_b) or len(by[tid]) < 5:
            continue
        if int(tid) % 7 != 3:
            continue
        songs.append(tid)
        if len(songs) >= n:
            break
    out = []
    for tid in songs:
        stems = {}
        for i in by[tid]:
            p = os.path.join(dest, i.filename)
            if not os.path.exists(p):
                for t in range(5):
                    try:
                        open(p, "wb").write(z.read(i)); break
                    except Exception as e:  # noqa: BLE001
                        print("retry", i.filename, e, flush=True); time.sleep(5 * (t + 1)); z = RemoteZip(url)
            stems[i.filename] = p
        out.append((tid, stems))
    DOWNLOADS.append({"file": "AAM multitrack stems", "tracks": songs, "url": "zenodo.org/records/5794629", "licence": lic})
    return out, lic


def aam_mix(stems, sr=44100):
    """drums, bass, other stems and their sum (stereo float32, shape (2, n)) of one AAM track."""
    parts = {"drums": None, "bass": None, "other": None}
    n = 0
    for name, p in stems.items():
        x, r = sf.read(p, dtype="float32", always_2d=True)
        assert r == sr, (name, r)
        if x.shape[1] == 1:
            x = np.repeat(x, 2, 1)
        k = "drums" if "drums" in name.lower() else "bass" if "bass" in name.lower() else "other"
        parts[k] = x if parts[k] is None else _add(parts[k], x)
        n = max(n, x.shape[0])
    for k in parts:
        if parts[k] is None:
            parts[k] = np.zeros((n, 2), np.float32)
        elif parts[k].shape[0] < n:
            parts[k] = np.pad(parts[k], ((0, n - parts[k].shape[0]), (0, 0)))
    mix = parts["drums"] + parts["bass"] + parts["other"]
    return {k: v.T.copy() for k, v in parts.items()}, mix.T.copy()


def _add(a, b):
    n = max(len(a), len(b))
    a = np.pad(a, ((0, n - len(a)), (0, 0)))
    b = np.pad(b, ((0, n - len(b)), (0, 0)))
    return a + b


# ---- NSynth test (magenta.tensorflow.org, CC BY 4.0): 4 s one-shot notes, 16 kHz ----
def nsynth(n, dest):
    os.makedirs(dest, exist_ok=True)
    url = "http://download.magenta.tensorflow.org/datasets/nsynth/nsynth-test.jsonwav.tar.gz"
    done = [f for f in os.listdir(dest) if f.endswith(".wav")]
    if len(done) >= n:
        return sorted(os.path.join(dest, f) for f in done)[:n]
    out = []
    r = subprocess.Popen(["curl", "-sSL", "--retry", "5", url], stdout=subprocess.PIPE)
    with tarfile.open(fileobj=r.stdout, mode="r|gz") as tf:
        for m in tf:
            if m.isfile() and m.name.endswith(".wav"):
                p = os.path.join(dest, os.path.basename(m.name))
                open(p, "wb").write(tf.extractfile(m).read())
                out.append(p)
                if len(out) >= n:
                    break
    r.kill()
    DOWNLOADS.append({"file": "NSynth test one-shots", "n": len(out), "url": url, "licence": "CC BY 4.0 (the dataset's published licence)"})
    return out


# ---- Bach10-mf0-synth (Zenodo 1481156, CC BY-NC 4.0, evaluation only): the same layout as MDB-stem-synth; SwiftF0 holds it out of training ----
def bach10(dest):
    os.makedirs(dest, exist_ok=True)
    tgz = os.path.join(dest, "b10.tar.gz")
    lic = zenodo_file(1481156, "Bach10-mf0-syth.tar.gz", tgz)
    sh(["tar", "-xzf", tgz, "-C", dest, "--exclude=*/._*"])
    os.remove(tgz)
    for r, d, f in os.walk(dest):
        if "audio_stems" in d:
            return r, lic
    raise SystemExit("Bach10 layout")


# ---- Vocadito (Zenodo 5578807, CC BY 4.0): 40 solo vocal recordings with f0 annotations (annotator A1 in Annotations/F0), laid out like MDB-stem-synth ----
def vocadito(dest):
    os.makedirs(dest, exist_ok=True)
    z = os.path.join(dest, "vocadito.zip")
    lic = zenodo_file(5578807, "vocadito.zip", z)
    root = os.path.join(dest, "vocadito-mdb")
    os.makedirs(os.path.join(root, "audio_stems"), exist_ok=True); os.makedirs(os.path.join(root, "annotation_stems"), exist_ok=True)
    with zipfile.ZipFile(z) as zf:
        for n in zf.namelist():
            if n.startswith("__MACOSX") or n.endswith("/"):
                continue
            b = os.path.basename(n)
            if n.startswith("Audio/") and b.endswith(".wav"):
                open(os.path.join(root, "audio_stems", b), "wb").write(zf.read(n))
            elif "/F0/" in n and b.endswith("_f0.csv"):
                rows = []
                for line in zf.read(n).decode().splitlines():
                    p = line.strip().split(",")
                    if len(p) >= 2:
                        rows.append(f"{p[0]},{max(float(p[1]), 0.0)}")
                open(os.path.join(root, "annotation_stems", b.replace("_f0.csv", ".csv")), "w").write("\n".join(rows) + "\n")
    return root, lic
