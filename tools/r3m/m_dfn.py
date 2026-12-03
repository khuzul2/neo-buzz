#!/usr/bin/env python3
"""R3-M 4: DeepFilterNet3 (MIT or Apache-2.0, Rikorose/DeepFilterNet), the Rust `deep-filter` release binary (tract, DeepFilterNet3 model inside).
  speed --threads N : 60 s of 48 kHz speech+noise (Voicebank-DEMAND test, CC BY 4.0) through the binary: RTF, per-10-ms-hop mean cost, peak RSS (1 thread: taskset on Linux; the binary is single threaded)
  quality           : SI-SDR of the noisy input and of the output against the clean reference on N test files, and the gain
Algorithmic delay from the model's config.ini."""
import glob, json, os, re, resource, shutil, subprocess, sys, tarfile, time
import numpy as np
import soundfile as sf
from common import *
import data


def get_binary():
    plat = "aarch64-apple-darwin" if sys.platform == "darwin" else "x86_64-unknown-linux-musl"
    rel = json.loads(sh(["gh", "api", "repos/Rikorose/DeepFilterNet/releases/latest"]).stdout)
    a = [x for x in rel["assets"] if plat in x["name"] and x["name"].startswith("deep-filter") and not x["name"].endswith((".tar.gz", ".zip", ".sha256"))]
    if not a:
        raise SystemExit("no binary for " + plat + ": " + ", ".join(x["name"] for x in rel["assets"]))
    a = a[0]
    dest = os.path.join(WORK, "dfn", a["name"])
    sha = (a.get("digest") or "").replace("sha256:", "") or None
    rec = fetch(a["browser_download_url"], dest, sha, note=f"DeepFilterNet release {rel['tag_name']}")
    os.chmod(dest, 0o755)
    return dest, rel["tag_name"], rec


def si_sdr(ref, est):
    n = min(len(ref), len(est)); ref = ref[:n].astype(np.float64); est = est[:n].astype(np.float64)
    ref = ref - ref.mean(); est = est - est.mean()
    a = (est @ ref) / (ref @ ref + 1e-12)
    t = a * ref; e = est - t
    return 10 * np.log10((t @ t + 1e-12) / (e @ e + 1e-12))


def run_cli(binary, files, outdir, cpu_pin=None):
    os.makedirs(outdir, exist_ok=True)
    cmd = [binary, "-o", outdir] + files
    if cpu_pin and shutil.which("taskset"):
        cmd = ["taskset", "-c", cpu_pin] + cmd
    t0 = time.perf_counter()
    r = subprocess.run(cmd, capture_output=True, text=True)
    return time.perf_counter() - t0, r


def speed(threads):
    binary, tag, rec = get_binary()
    clean, noisy = data.vb_demand(os.path.join(WORK, "vbd"))
    files = sorted(glob.glob(os.path.join(noisy, "*.wav")))
    # 60 s of 48 kHz speech with noise: test files joined (a file is 2 to 8 s)
    xs = []; tot = 0
    for f in files[::5]:
        x, sr = sf.read(f, dtype="float32")
        assert sr == 48000
        xs.append(x); tot += len(x)
        if tot >= 60 * 48000:
            break
    x60 = np.concatenate(xs)[:60 * 48000]
    p60 = os.path.join(WORK, "dfn60.wav"); sf.write(p60, x60, 48000, subtype="PCM_16")
    res = {"model": "DeepFilterNet3", "runtime": f"deep-filter release binary {tag} (Rust, tract), model DeepFilterNet3 embedded in the binary", "threads": threads, "audio_s": 60, "sample_rate": 48000, "hop_ms": 10}
    help_ = subprocess.run([binary, "--help"], capture_output=True, text=True)
    res["help"] = (help_.stdout + help_.stderr)[:3000]
    pin = None
    if threads == 1 and sys.platform != "darwin":
        pin = "0"
    ts = []
    for k in range(3):
        wall, r = run_cli(binary, [p60], os.path.join(WORK, f"dfn-out-{k}"), pin)
        ts.append(wall)
        if k == 0:
            res["cli_log_tail"] = (r.stdout + r.stderr)[-1500:]
            res["exit"] = r.returncode
    res["wall_s"] = [round(t, 3) for t in ts]
    res["rtf"] = round(median(ts) / 60, 4)
    res["mean_ms_per_10ms_hop"] = round(median(ts) / 6000 * 1000, 3)
    res["cpu_pinned_to"] = pin
    # peak RSS of the child
    ru = resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss
    res["peak_rss_mb_child"] = round(ru / (2**20 if sys.platform == "darwin" else 2**10), 1)
    # delay from the model's own config
    repo = os.path.join(WORK, "DeepFilterNet")
    if not os.path.exists(repo):
        sh(["git", "clone", "-q", "--depth", "1", "https://github.com/Rikorose/DeepFilterNet", repo])
    res["repo_head"] = sh(["git", "-C", repo, "rev-parse", "HEAD"]).stdout.strip()
    for tgz in sorted(glob.glob(os.path.join(repo, "models", "*.tar.gz"))):
        with tarfile.open(tgz) as t:
            for m in t.getmembers():
                if m.name.endswith("config.ini"):
                    txt = t.extractfile(m).read().decode()
                    keep = [l for l in txt.splitlines() if re.match(r"\s*(sr|fft_size|hop_size|nb_erb|nb_df|df_order|df_lookahead|conv_lookahead|lsnr_|norm_tau|min_nb_erb_freqs)", l)]
                    res.setdefault("model_configs", {})[os.path.basename(tgz)] = keep
        res.setdefault("model_files", {})[os.path.basename(tgz)] = {"bytes": os.path.getsize(tgz), "sha256": sha256_file(tgz)}
    save(f"dfn-speed-t{threads}.json", res)


def quality(n):
    binary, tag, rec = get_binary()
    clean, noisy = data.vb_demand(os.path.join(WORK, "vbd"))
    files = sorted(glob.glob(os.path.join(noisy, "*.wav")))
    files = [files[i * len(files) // n] for i in range(n)]
    out = os.path.join(WORK, "dfn-q")
    wall, r = run_cli(binary, files, out)
    secs = 0.0; rows = []
    for f in files:
        name = os.path.basename(f)
        c, sr = sf.read(os.path.join(clean, name), dtype="float32"); y, _ = sf.read(f, dtype="float32"); e, _ = sf.read(os.path.join(out, name), dtype="float32")
        secs += len(c) / sr
        # the enhanced file is delayed by the STFT and the model's lookahead (the binary only compensates with -D): find the lag by cross-correlation with the noisy input, 0 to 100 ms
        n = min(len(y), len(e))
        L = 4800
        a = np.fft.rfft(y[:n].astype(np.float64), 2 * n); b = np.fft.rfft(e[:n].astype(np.float64), 2 * n)
        cc = np.fft.irfft(b * np.conj(a), 2 * n)[:L + 1]
        lag = int(np.argmax(cc))
        ee = e[lag:]
        s_in = si_sdr(c, y); s_out = si_sdr(c, ee)
        best = (s_out, lag)
        rows.append({"file": name, "si_sdr_in": round(float(s_in), 2), "si_sdr_out": round(float(s_out), 2), "gain": round(float(s_out - s_in), 2), "lag_samples": best[1]})
    g = [x["gain"] for x in rows]
    res = {"model": "DeepFilterNet3", "dataset": "Voicebank-DEMAND test set (Edinburgh DataShare 10283/2791), CC BY 4.0, 48 kHz", "files": len(files), "audio_s": round(secs, 1), "wall_s": round(wall, 1), "rtf_all_files": round(wall / secs, 4),
           "si_sdr_in_mean": round(float(np.mean([x["si_sdr_in"] for x in rows])), 2), "si_sdr_out_mean": round(float(np.mean([x["si_sdr_out"] for x in rows])), 2), "si_sdr_gain_mean": round(float(np.mean(g)), 2),
           "si_sdr_gain_median": round(float(np.median(g)), 2), "si_sdr_gain_p10": round(float(np.percentile(g, 10)), 2), "si_sdr_gain_p90": round(float(np.percentile(g, 90)), 2),
           "note": "SI-SDR on the full band at 48 kHz after removing the output delay found by cross-correlation of the output with the noisy input (0 to 100 ms); the binary run without -D", "delay_samples_median": int(np.median([x["lag_samples"] for x in rows])), "delay_ms_median": round(float(np.median([x["lag_samples"] for x in rows])) / 48, 1), "per_file": rows}
    save("dfn-quality.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "speed":
        speed(threads_arg(sys.argv))
    else:
        quality(int(os.environ.get("R3M_DFN_FILES", "100")))
