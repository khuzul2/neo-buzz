"""Shared helpers of the R3-M measurements (research branch research/models-r3, a lab notebook: never merged).
Nothing here is shipped. Downloads are pinned, checked and logged; only numbers (JSON) leave the runner."""
import hashlib, json, os, platform, subprocess, sys, time, urllib.request, urllib.error
try:
    import resource  # not on Windows (research 299 runs there)
except ImportError:
    resource = None

OUT = os.environ.get("R3M_OUT", "r3m-out")
WORK = os.environ.get("R3M_WORK", os.path.join(os.environ.get("RUNNER_TEMP", "/tmp"), "r3m-work"))
os.makedirs(OUT, exist_ok=True)
os.makedirs(WORK, exist_ok=True)


def sh(cmd, check=True, timeout=None, **kw):
    r = subprocess.run(cmd, shell=isinstance(cmd, str), capture_output=True, text=True, timeout=timeout, **kw)
    if check and r.returncode:
        raise RuntimeError(f"{cmd}: exit {r.returncode}\n{r.stdout[-2000:]}\n{r.stderr[-2000:]}")
    return r


def cpu_info():
    d = {"machine": platform.machine(), "system": platform.system(), "python": platform.python_version(), "cores": os.cpu_count()}
    try:
        if platform.system() == "Darwin":
            d["cpu"] = sh("sysctl -n machdep.cpu.brand_string").stdout.strip()
            d["ram_gb"] = round(int(sh("sysctl -n hw.memsize").stdout) / 2**30, 1)
            d["physical_cores"] = int(sh("sysctl -n hw.physicalcpu").stdout)
            d["macos"] = sh("sw_vers -productVersion").stdout.strip()
        else:
            out = sh("lscpu").stdout
            for line in out.splitlines():
                if line.startswith("Model name"):
                    d["cpu"] = line.split(":", 1)[1].strip()
            d["lscpu"] = {l.split(":", 1)[0].strip(): l.split(":", 1)[1].strip() for l in out.splitlines() if ":" in l and l.split(":", 1)[0].strip() in ("Architecture", "CPU(s)", "Thread(s) per core", "Core(s) per socket", "Socket(s)", "CPU max MHz", "L2 cache", "L3 cache", "Flags")}
            if "Flags" in d["lscpu"]:
                f = d["lscpu"].pop("Flags").split()
                d["simd"] = [x for x in f if x in ("avx", "avx2", "avx512f", "avx512_vnni", "fma", "sse4_2", "amx_tile")]
            d["ram_gb"] = round(int(open("/proc/meminfo").readline().split()[1]) / 2**20, 1)
            d["os"] = platform.platform()
    except Exception as e:  # noqa: BLE001
        d["cpu_error"] = str(e)
    d["runner_os"] = os.environ.get("RUNNER_OS", "")
    d["runner_name"] = os.environ.get("RUNNER_NAME", "")
    d["image"] = os.environ.get("ImageVersion", "")
    return d


def peak_rss_mb():
    if resource is None:
        return None
    r = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss
    return round(r / (2**20 if platform.system() == "Darwin" else 2**10), 1)


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


DOWNLOADS = []


def fetch(url, dest, expect_sha256=None, tries=6, note=""):
    """Download url to dest (resumable), check SHA-256 when known, log name/size/sha256/url."""
    os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
    if not (os.path.exists(dest) and os.path.getsize(dest) > 0 and (expect_sha256 is None or sha256_file(dest) == expect_sha256)):
        r = subprocess.run(["curl", "-sSL", "--retry", str(tries), "--retry-delay", "5", "--retry-all-errors", "-C", "-", "-o", dest, url], capture_output=True, text=True)
        if r.returncode:
            raise RuntimeError(f"download {url}: {r.stderr[-500:]}")
    got = sha256_file(dest)
    if expect_sha256 and got != expect_sha256:
        raise RuntimeError(f"SHA-256 of {dest} is {got}, expected {expect_sha256}")
    rec = {"file": os.path.basename(dest), "bytes": os.path.getsize(dest), "sha256": got, "url": url, "sha256_checked_against_host": bool(expect_sha256), "note": note}
    DOWNLOADS.append(rec)
    print("downloaded", json.dumps(rec), flush=True)
    return rec


_lfs_cache = {}


def hf_files(repo, rev):
    """{path: (size, lfs sha256 or None)} of a Hugging Face repo at a revision."""
    k = (repo, rev)
    if k not in _lfs_cache:
        d = json.load(urllib.request.urlopen(f"https://huggingface.co/api/models/{repo}/tree/{rev}?recursive=true", timeout=60))
        _lfs_cache[k] = {x["path"]: (x.get("size"), (x.get("lfs") or {}).get("oid")) for x in d if x["type"] == "file"}
    return _lfs_cache[k]


def hf_get(repo, rev, path, dest_dir):
    """Download one file of a Hugging Face repo pinned to a revision; SHA-256 checked against the LFS oid when the hub states one."""
    files = hf_files(repo, rev)
    size, oid = files[path]
    dest = os.path.join(dest_dir, repo.replace("/", "__"), path)
    rec = fetch(f"https://huggingface.co/{repo}/resolve/{rev}/{path}", dest, oid, note=f"{repo}@{rev[:10]}")
    rec["repo"], rec["rev"], rec["path"] = repo, rev, path
    return dest, rec


def pct(a, p):
    a = sorted(a)
    return a[min(len(a) - 1, int(len(a) * p))]


def median(a):
    a = sorted(a)
    n = len(a)
    return a[n // 2] if n % 2 else 0.5 * (a[n // 2 - 1] + a[n // 2])


def save(name, data):
    data = dict(data)
    data.setdefault("cpu", cpu_info())
    data["downloads"] = DOWNLOADS
    p = os.path.join(OUT, name)
    with open(p, "w") as f:
        json.dump(data, f, indent=1, default=str)
    print("wrote", p, flush=True)
    return p


def threads_arg(argv):
    t = os.cpu_count() or 1
    for i, a in enumerate(argv):
        if a == "--threads":
            t = int(argv[i + 1])
    return t


class Timer:
    def __init__(self):
        self.t = None

    def __enter__(self):
        self.t = time.perf_counter()
        return self

    def __exit__(self, *a):
        self.s = time.perf_counter() - self.t


def bench(fn, repeats=3, warmup=1):
    for _ in range(warmup):
        fn()
    ts = []
    for _ in range(repeats):
        t = time.perf_counter()
        fn()
        ts.append(time.perf_counter() - t)
    return ts
