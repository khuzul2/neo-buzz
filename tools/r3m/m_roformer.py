#!/usr/bin/env python3
"""R3-M 5: Mini BS-RoFormer 18M (MIT per the card; HiDolen/Mini-BS-RoFormer-18M at a pinned revision; PyTorch CPU, transformers remote code).
  speed --threads N : 60 s stereo 44.1 kHz, RTF; N threads also a full-length song (>= 150 s): time and peak RSS
  quality           : global SDR of bass, drums, other against AAM stems (CC BY 4.0, rendered multitracks; no vocals in the source) on up to 3 songs
The mix is the sum of the stems of an AAM track; the reference stems are the sums of its drums, bass and all other stems."""
import os, sys, time
import numpy as np
from common import *
import data

REPO = "HiDolen/Mini-BS-RoFormer-18M"
REV = os.environ.get("ROFO_REV", "d3ff400db0c72c236775ecc82e038f3117e52bf8")


def load_model():
    import torch
    from transformers import AutoModel
    for f in ("model.safetensors", "config.json", "modeling_bs_roformer.py", "configuration_bs_roformer.py"):
        hf_get(REPO, REV, f, os.path.join(WORK, "dl"))
    t0 = time.perf_counter()
    m = AutoModel.from_pretrained(REPO, revision=REV, trust_remote_code=True).eval()
    return m, time.perf_counter() - t0


def separate(m, wav):
    import torch
    with torch.inference_mode():
        return m.separate(torch.tensor(wav).float(), chunk_size=44100 * 6, overlap_size=44100 * 3, gap_size=0, batch_size=2, verbose=False)


def song(i=0, min_s=150):
    songs, lic = data.aam_songs(5, os.path.join(WORK, "aam"))
    for tid, stems in songs:
        parts, mix = data.aam_mix(stems)
        if mix.shape[1] / 44100 >= min_s:
            return tid, parts, mix, lic
    tid, stems = songs[0]
    parts, mix = data.aam_mix(stems)
    return tid, parts, mix, lic


def speed(threads):
    import torch, transformers
    torch.set_num_threads(threads)
    res = {"model": "Mini BS-RoFormer 18M", "runtime": f"PyTorch {torch.__version__} CPU, transformers {transformers.__version__} (trust_remote_code from the model repo at {REV[:10]})", "threads": threads}
    m, load = load_model(); res["load_s"] = round(load, 2); res["parameters_million"] = round(sum(p.numel() for p in m.parameters()) / 1e6, 2)
    tid, parts, mix, lic = song()
    res["source"] = f"AAM track {tid} (Zenodo 5794629, {lic}), stems summed"; res["song_s"] = round(mix.shape[1] / 44100, 1)
    x60 = mix[:, :60 * 44100]
    ts = bench(lambda: separate(m, x60), repeats=2 if threads > 1 else 1, warmup=0)
    res["60s_wall_s"] = [round(v, 2) for v in ts]; res["rtf_60s"] = round(median(ts) / 60, 3)
    res["peak_rss_mb_after_60s"] = peak_rss_mb()
    if threads > 1:
        t0 = time.perf_counter(); out = separate(m, mix); w = time.perf_counter() - t0
        res["song_wall_s"] = round(w, 1); res["song_rtf"] = round(w / (mix.shape[1] / 44100), 3); res["out_shape"] = list(out.shape)
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"roformer-speed-t{threads}.json", res)


def sdr(ref, est):
    n = min(ref.shape[-1], est.shape[-1]); ref = ref[..., :n].astype(np.float64); est = est[..., :n].astype(np.float64)
    return float(10 * np.log10((ref ** 2).sum() / (((ref - est) ** 2).sum() + 1e-12) + 1e-12))


def quality():
    import torch
    torch.set_num_threads(os.cpu_count())
    m, _ = load_model()
    songs, lic = data.aam_songs(5, os.path.join(WORK, "aam"))
    rows = []; done = 0
    for tid, stems in songs:
        parts, mix = data.aam_mix(stems)
        if mix.shape[1] / 44100 < 90 or parts["bass"].std() < 1e-5 or parts["drums"].std() < 1e-5:
            continue
        out = separate(m, mix)
        out = out.cpu().numpy() if hasattr(out, "cpu") else np.asarray(out)
        names = ["bass", "drums", "other", "vocals"]
        row = {"track": tid, "seconds": round(mix.shape[1] / 44100, 1)}
        for i, k in enumerate(["bass", "drums", "other"]):
            row[f"sdr_{k}"] = round(sdr(parts[k], out[i]), 2)
        cross = {f"{a}->{names[j]}": round(sdr(parts[a], out[j]), 2) for a in ("bass", "drums", "other") for j in range(3)}
        row["cross_check_assumed_order_bass_drums_other"] = cross
        row["vocal_output_level_db_vs_mix"] = round(float(10 * np.log10((out[3] ** 2).sum() / ((mix ** 2).sum() + 1e-12) + 1e-12)), 1)
        rows.append(row); done += 1
        if done >= 3:
            break
    keys = ("sdr_bass", "sdr_drums", "sdr_other")
    res = {"model": "Mini BS-RoFormer 18M", "dataset": f"AAM (Zenodo 5794629), {lic}; mixes are sums of the stems", "metric": "global SDR in dB (10 log10 ||s||^2 / ||s - s_hat||^2, no scaling), per stem, per song",
           "tracks": rows, "mean": {k: round(float(np.mean([r[k] for r in rows])), 2) for k in keys}, "card_claim": "MUSDB18-HQ validation: bass 8.31, drums 9.55, other 8.14, vocal 10.03 (mean 9.0); the card does not say which SDR"}
    save("roformer-quality.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "speed":
        speed(threads_arg(sys.argv))
    else:
        quality()
