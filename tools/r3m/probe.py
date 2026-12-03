#!/usr/bin/env python3
"""R3-M probe: facts of the upstream repositories at their current HEAD (commit, licence file lines, release assets), written as JSON. Reading only."""
import json, os, re, subprocess, sys, urllib.request
from common import *

REPOS = ["lars76/swift-f0", "kobimusic/dettato", "CPJKU/beat_this", "Rikorose/DeepFilterNet", "lucidrains/BS-RoFormer", "LAION-AI/clap2", "k2-fsa/sherpa-onnx",
         "SkyTNT/midi-model", "jthickstun/anticipation", "magenta/magenta-realtime", "0xShug0/audio.cpp", "qiuqiangkong/piano_transcription_inference", "bytedance/piano_transcription", "spotify/basic-pitch"]


def gh(path):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    return json.loads(r.stdout) if r.returncode == 0 and r.stdout.strip() else {"error": r.stderr[-300:]}


out = {}
for repo in REPOS:
    info = gh(f"repos/{repo}")
    d = {"default_branch": info.get("default_branch"), "license_spdx": (info.get("license") or {}).get("spdx_id"), "pushed_at": info.get("pushed_at"), "archived": info.get("archived"), "error": info.get("error")}
    if info.get("default_branch"):
        c = gh(f"repos/{repo}/commits/{info['default_branch']}")
        d["head"] = c.get("sha")
        d["head_date"] = ((c.get("commit") or {}).get("committer") or {}).get("date")
        tree = gh(f"repos/{repo}/git/trees/{info['default_branch']}?recursive=1")
        names = [t["path"] for t in tree.get("tree", [])]
        d["license_files"] = [n for n in names if re.match(r"(^|.*/)(LICENSE|LICENCE|COPYING|NOTICE)[^/]*$", n, re.I)][:12]
        d["n_files"] = len(names)
    rel = gh(f"repos/{repo}/releases?per_page=4")
    if isinstance(rel, list):
        d["releases"] = [{"tag": r["tag_name"], "date": r["published_at"], "assets": [(a["name"], a["size"]) for a in r["assets"]][:60]} for r in rel]
    out[repo] = d
# sherpa-onnx audio tagging models release
rel = gh("repos/k2-fsa/sherpa-onnx/releases/tags/audio-tagging-models")
out["sherpa-audio-tagging-models"] = [(a["name"], a["size"]) for a in rel.get("assets", [])] if isinstance(rel, dict) else rel
save("probe.json", out)
print(json.dumps(out, indent=1)[:12000])
