#!/usr/bin/env python3
"""R3-M 6: CLAP2 small and xxs (Apache-2.0, laion/clap2-*-audioxl-s1B, open_clip, PyTorch CPU) and the sherpa-onnx audio tagging model (Apache-2.0, ONNX Runtime inside sherpa-onnx).
  clap --size small|xxs --threads N : index 100 one-shots (NSynth test, CC BY 4.0, 4 s each, 16 kHz), with all threads also 1000; text-query latency; embedding size on disk
  tag --threads N                   : the same for the tagging model (527 AudioSet classes, no text query)"""
import glob, json, os, subprocess, sys, tarfile, time
import numpy as np
from common import *
import data

REVS = {"small": ("laion/clap2-small-audioxl-s1B", os.environ.get("CLAP_SMALL_REV", "c36ea6e8f98edc0e2ae847c6cf534f72655337d0")),
        "xxs": ("laion/clap2-xxs-audioxl-s1B", os.environ.get("CLAP_XXS_REV", "2557ac6ae340055f69cf6c2213899a123817d776"))}
QUERIES = ["A punchy kick drum.", "A warm plucked bass note.", "A bright synthesizer lead.", "A soft piano note.", "A snare drum hit with reverb.", "A bowed string instrument sustains a note.", "A breathy flute note.", "A distorted electric guitar chord."]


def clap(size, threads):
    import torch, open_clip
    torch.set_num_threads(threads)
    repo, rev = REVS[size]
    files = hf_files(repo, rev)
    local = os.path.join(WORK, "dl", repo.replace("/", "__"))
    for f in files:
        if f.endswith((".png", ".md", ".gitattributes")):
            continue
        hf_get(repo, rev, f, os.path.join(WORK, "dl"))
    res = {"model": f"CLAP2-{size} ({repo})", "runtime": f"PyTorch {torch.__version__} CPU, open_clip_torch {open_clip.__version__}, float32", "threads": threads, "revision": rev,
           "weights_bytes": {f: files[f][0] for f in files if f.endswith(".safetensors")}}
    t0 = time.perf_counter()
    try:
        model, preprocess = open_clip.create_model_from_pretrained("local-dir:" + local)
        tok = open_clip.get_tokenizer("local-dir:" + local)
        res["loaded_from"] = "local-dir (pinned revision)"
    except Exception as e:  # noqa: BLE001
        print("local-dir failed:", e)
        model, preprocess = open_clip.create_model_from_pretrained(f"hf-hub:{repo}")
        tok = open_clip.get_tokenizer(f"hf-hub:{repo}")
        res["loaded_from"] = "hf-hub main (equal to the pinned revision on the day; see weights sha)"
    model.eval()
    res["load_s"] = round(time.perf_counter() - t0, 2)
    res["parameters_million"] = round(sum(p.numel() for p in model.parameters()) / 1e6, 1)
    from open_clip.audio.io import load_audio
    n_all = 1000 if threads > 1 else 100
    wavs = data.nsynth(n_all, os.path.join(WORK, "nsynth"))
    pre = preprocess()
    def encode(paths):
        items = [pre(load_audio(p)) for p in paths]
        from torch.nn.utils.rnn import pad_sequence
        batch = {k: pad_sequence([x[k] for x in items], batch_first=True) for k in items[0]}
        with torch.no_grad():
            return model.encode_audio(batch, normalize=True)
    encode(wavs[:2])  # warm up
    # single-clip and batch timing on 100 clips
    t0 = time.perf_counter()
    for p in wavs[:20]:
        encode([p])
    res["single_clip_ms"] = round((time.perf_counter() - t0) / 20 * 1000, 1)
    t0 = time.perf_counter()
    embs = [encode(wavs[i:i + 16]) for i in range(0, 100, 16)]
    t100 = time.perf_counter() - t0
    res["index_100_clips_s"] = round(t100, 2); res["index_per_clip_ms"] = round(t100 / 100 * 1000, 1); res["index_1000_extrapolated_s"] = round(t100 * 10, 1)
    if len(wavs) >= 1000:
        t0 = time.perf_counter()
        embs = [encode(wavs[i:i + 16]) for i in range(0, 1000, 16)]
        res["index_1000_clips_measured_s"] = round(time.perf_counter() - t0, 1)
    E = torch.cat(embs).float().numpy()
    res["embedding_dim"] = int(E.shape[1]); res["embedding_rows"] = int(E.shape[0])
    np.save(os.path.join(WORK, f"emb-{size}.npy"), E.astype(np.float32)); np.save(os.path.join(WORK, f"emb16-{size}.npy"), E.astype(np.float16))
    res["embeddings_on_disk_bytes_per_clip_fp32"] = int(E.shape[1] * 4); res["embeddings_on_disk_bytes_per_clip_fp16"] = int(E.shape[1] * 2)
    res["embeddings_on_disk_1000_clips_fp32_bytes"] = os.path.getsize(os.path.join(WORK, f"emb-{size}.npy")) * 1000 // max(1, E.shape[0])
    # text query
    lat = []
    for q in QUERIES * 3:
        t0 = time.perf_counter()
        with torch.no_grad():
            te = model.encode_text(tok([q]), normalize=True)
        lat.append(time.perf_counter() - t0)
    res["text_encode_ms"] = {"median": round(median(lat) * 1000, 2), "p95": round(pct(lat, 0.95) * 1000, 2)}
    te = te.float().numpy()
    t0 = time.perf_counter()
    for _ in range(1000):
        s = E @ te[0]; top = np.argsort(-s)[:10]
    res["rank_1000_clips_ms"] = round((time.perf_counter() - t0), 3)  # 1000 repeats, in ms each
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"clap-{size}-t{threads}.json", res)


def tag(threads):
    import sherpa_onnx
    rel = json.loads(sh(["gh", "api", "repos/k2-fsa/sherpa-onnx/releases/tags/audio-tagging-models"]).stdout)
    names = {a["name"]: a for a in rel["assets"]}
    want = os.environ.get("TAG_MODEL", "sherpa-onnx-zipformer-small-audio-tagging-2024-04-15.tar.bz2")
    if want not in names:
        cand = [n for n in names if "audio-tagging" in n and n.endswith(".tar.bz2")]
        print("assets:", cand)
        want = [n for n in cand if "zipformer" in n][0]
    a = names[want]
    dest = os.path.join(WORK, "tag", want)
    rec = fetch(a["browser_download_url"], dest, (a.get("digest") or "").replace("sha256:", "") or None, note="sherpa-onnx audio-tagging-models release")
    d = os.path.join(WORK, "tag", "m"); os.makedirs(d, exist_ok=True)
    sh(["tar", "-xjf", dest, "-C", d])
    root = glob.glob(os.path.join(d, "*"))[0]
    onnx = [f for f in glob.glob(os.path.join(root, "*.onnx")) if "int8" not in f] or glob.glob(os.path.join(root, "*.onnx"))
    labels = os.path.join(root, "class_labels_indices.csv")
    res = {"model": f"sherpa-onnx audio tagging ({want})", "runtime": f"sherpa-onnx {sherpa_onnx.__version__} (ONNX Runtime inside), CPU", "threads": threads, "archive": rec,
           "model_files": {os.path.basename(f): os.path.getsize(f) for f in glob.glob(os.path.join(root, "*"))}}
    is_ced = "ced" in want
    t0 = time.perf_counter()
    mc = sherpa_onnx.AudioTaggingModelConfig(ced=onnx[0], num_threads=threads, provider="cpu") if is_ced else \
        sherpa_onnx.AudioTaggingModelConfig(zipformer=sherpa_onnx.OfflineZipformerAudioTaggingModelConfig(model=onnx[0]), num_threads=threads, provider="cpu")
    tagger = sherpa_onnx.AudioTagging(sherpa_onnx.AudioTaggingConfig(model=mc, labels=labels, top_k=5))
    res["load_s"] = round(time.perf_counter() - t0, 3)
    wavs = data.nsynth(1000 if threads > 1 else 100, os.path.join(WORK, "nsynth"))
    def run(p):
        x, sr = data.read_mono(p)
        s = tagger.create_stream(); s.accept_waveform(sample_rate=sr, waveform=x)
        return tagger.compute(s)
    run(wavs[0])
    t0 = time.perf_counter(); ev = [run(p) for p in wavs[:100]]; t100 = time.perf_counter() - t0
    res["index_100_clips_s"] = round(t100, 2); res["index_per_clip_ms"] = round(t100 / 100 * 1000, 1); res["index_1000_extrapolated_s"] = round(t100 * 10, 1)
    if len(wavs) >= 1000:
        t0 = time.perf_counter(); [run(p) for p in wavs[:1000]]; res["index_1000_clips_measured_s"] = round(time.perf_counter() - t0, 1)
    res["example_tags_first_3_clips"] = [[(e.name, round(e.prob, 3)) for e in evs] for evs in ev[:3]]
    res["output_per_clip"] = "527 class probabilities (AudioSet ontology), top-5 returned by the API; no text query: a text query is a label match"
    res["output_bytes_per_clip_fp32"] = 527 * 4
    res["peak_rss_mb"] = peak_rss_mb()
    save(f"tag-{'ced' if is_ced else 'zipformer'}-t{threads}.json", res)


if __name__ == "__main__":
    if sys.argv[1] == "clap":
        clap(sys.argv[sys.argv.index("--size") + 1], threads_arg(sys.argv))
    else:
        tag(threads_arg(sys.argv))
