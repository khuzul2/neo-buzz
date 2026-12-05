#!/usr/bin/env bash
# Research #299 driver (branch research/dettato-cpp, a lab notebook: never merged): builds hidude562/dettato.cpp at a pinned commit with CMake (CPU only; Metal tried on the Mac)
# and measures it with m_dettato_cpp.py. Runs on ubuntu, windows (Git Bash) and macos runners. Only JSON and logs leave the runner.
# Usage: dcpp.sh [KEY=VALUE ...]   (DCPP_STEPS=speed,accuracy,variants to pick phases)
set -uo pipefail
for kv in "$@"; do export "$kv"; done
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
export R3M_REPO="$ROOT"; export R3M_OUT="$ROOT/r3m-out"; mkdir -p "$R3M_OUT"
case "$(uname -s)" in
  Linux*)  OS=linux;   WORK=/mnt/r3m/work; sudo mkdir -p /mnt/r3m && sudo chown "$USER" /mnt/r3m ;;
  Darwin*) OS=mac;     WORK="${RUNNER_TEMP:-/tmp}/r3m-work" ;;
  *)       OS=windows; WORK="$(cygpath -m "${RUNNER_TEMP:-/tmp}")/r3m-work" ;;
esac
export R3M_WORK="$WORK"; mkdir -p "$R3M_WORK"
PORT_COMMIT="${DCPP_COMMIT:-a2a1f25a664391a3153b7b209401e415f0fe0e73}"
PYPKG_COMMIT="${DCPP_PYPKG_COMMIT:-097b0bd3061ff367e36d4f9a1b9970aa0a62ae1a}"
STEPS="${DCPP_STEPS:-speed,accuracy,variants}"
NT=$(python -c "import os;print(os.cpu_count())")
if [ "$OS" = mac ]; then TS="1 2 3"; else TS="1 2 4"; fi
MAXT=${TS##* }
echo "== runner: $OS, $NT logical cores"
(lscpu 2>/dev/null | head -20) || sysctl -n machdep.cpu.brand_string 2>/dev/null || true
STEPLOG="$R3M_OUT/steps-$OS.tsv"; : > "$STEPLOG"
step() { local name="$1"; shift; echo "::group::$name"; local t0=$SECONDS; "$@"; local rc=$?; echo "::endgroup::"; echo "== $name: exit $rc, $((SECONDS - t0)) s"; printf '%s\t%s\t%s\n' "$name" "$rc" "$((SECONDS - t0))" >> "$STEPLOG"; return 0; }
has() { [[ ",$STEPS," == *",$1,"* ]]; }

step pip python -m pip install -q numpy scipy soundfile soxr mir_eval remotezip requests mido psutil
cmake --version | head -1 | tee "$R3M_OUT/toolchain-$OS.txt"
# ---- the port, pinned ----
step clone git clone -q https://github.com/hidude562/dettato.cpp "$R3M_WORK/dettato.cpp"
git -C "$R3M_WORK/dettato.cpp" fetch -q origin 2>/dev/null
git -C "$R3M_WORK/dettato.cpp" checkout -q "$PORT_COMMIT"
{ echo "port $(git -C "$R3M_WORK/dettato.cpp" rev-parse HEAD)"; echo "upstream_head $(git ls-remote https://github.com/hidude562/dettato.cpp HEAD | cut -f1)"; } | tee "$R3M_OUT/heads-$OS.txt"
cp "$R3M_WORK/dettato.cpp/LICENSE" "$R3M_OUT/port-LICENSE-$OS.txt"; head -c 4000 "$R3M_WORK/dettato.cpp/NOTICE" > "$R3M_OUT/port-NOTICE-$OS.txt" 2>/dev/null
ls "$R3M_WORK/dettato.cpp/licenses" > "$R3M_OUT/port-third-party-licences-$OS.txt" 2>/dev/null

SRC="$R3M_WORK/dettato.cpp/cpp"
build() { # build <dir> <cmake args...>  -> prints nothing, sets the CLI path in $CLI
  local dir="$R3M_WORK/$1"; shift
  local t0=$SECONDS
  cmake -S "$SRC" -B "$dir" -DCMAKE_BUILD_TYPE=Release -DDETTATO_VULKAN=OFF -DDETTATO_BUILD_TESTS=OFF "$@" > "$R3M_OUT/cmake-config-$(basename "$dir")-$OS.log" 2>&1 || { tail -30 "$R3M_OUT/cmake-config-$(basename "$dir")-$OS.log"; return 1; }
  cmake --build "$dir" --config Release --target dettato_cli dettato_bench --parallel "$NT" > "$R3M_OUT/cmake-build-$(basename "$dir")-$OS.log" 2>&1 || { tail -40 "$R3M_OUT/cmake-build-$(basename "$dir")-$OS.log"; return 1; }
  echo "build $(basename "$dir"): $((SECONDS - t0)) s" | tee -a "$R3M_OUT/build-times-$OS.txt"
  CLI=$(find "$dir" -name 'dettato_cli' -o -name 'dettato_cli.exe' | grep -v '\.dir' | head -1)
  BENCH=$(find "$dir" -name 'dettato_bench' -o -name 'dettato_bench.exe' | grep -v '\.dir' | head -1)
  if [ "$OS" = windows ]; then CLI=$(cygpath -m "$CLI"); BENCH=$(cygpath -m "$BENCH"); fi
  echo "CLI $CLI"
}
CLI=""; build cpu -DDETTATO_METAL=OFF
CPU_CLI="$CLI"; CPU_BENCH="$BENCH"
[ -z "$CPU_CLI" ] && { echo "no CPU build, stopping"; exit 1; }
"$CPU_CLI" --list-devices 2>&1 | tee "$R3M_OUT/devices-cpu-$OS.txt"
cd "$ROOT/tools/r3m"
M=m_dettato_cpp.py
step gguf python $M gguf
step data python $M data

if has speed; then
  for T in $TS; do step speed-t$T python $M run --cli "$CPU_CLI" --threads $T --set speed --tag cpu-; done
fi

if has accuracy && [ "$OS" = linux ]; then
  # the Python reference, then every file through the C++ port (4 threads): C++ against the references and against Python
  step pip-torch python -m pip install -q torch --index-url https://download.pytorch.org/whl/cpu
  step pip-py python -m pip install -q numpy scipy soundfile soxr pretty_midi huggingface_hub safetensors librosa resampy typing_extensions mido
  step clone-py git clone -q https://github.com/kobimusic/dettato "$R3M_WORK/dettato-py"
  git -C "$R3M_WORK/dettato-py" checkout -q "$PYPKG_COMMIT"; echo "python-package $(git -C "$R3M_WORK/dettato-py" rev-parse HEAD)" >> "$R3M_OUT/heads-$OS.txt"
  step pip-dettato python -m pip install -q --no-deps "$R3M_WORK/dettato-py"
  step pyref python $M pyref
  step cpp-all python $M run --cli "$CPU_CLI" --threads $MAXT --set all --tag cpu-
fi

if has f32; then
  # the float32 weights (130 MB) on the same files: is the float16 matmul path the slow part on this CPU?
  export DCPP_GGUF_FILE=dettato-f32.gguf
  step speed-f32-t$MAXT python $M run --cli "$CPU_CLI" --threads $MAXT --set speed --tag f32-
  step speed-f32-t1 python $M run --cli "$CPU_CLI" --threads 1 --set one --tag f32-
  unset DCPP_GGUF_FILE
  step speed-f16-t1-one python $M run --cli "$CPU_CLI" --threads 1 --set one --tag f16-
fi

if has hop; then
  # the port's windows move 4 s (hop-frac 0.5); what the transcriber costs with windows that do not overlap (hop-frac 1.0), on the 60 s speed clip
  step npy python $M npy
  for H in 0.5 1.0; do step bench-hop$H bash -c "\"$CPU_BENCH\" \"$R3M_WORK/dl/kobimusic__dettato-gguf/dettato-f16.gguf\" \"$R3M_WORK/clip16k.npy\" --device cpu --threads $MAXT --hop-frac $H --batch 4 2>&1 | tee \"$R3M_OUT/dcpp-bench-hop$H-$OS-t$MAXT.txt\""; done
fi

if has variants; then
  # where the time goes inside the transcriber: the port's own bench (front end, network, readback per batch of windows) on the 60 s speed clip
  step npy python $M npy
  for T in 1 $MAXT; do step bench-t$T bash -c "\"$CPU_BENCH\" \"$R3M_WORK/dl/kobimusic__dettato-gguf/dettato-f16.gguf\" \"$R3M_WORK/clip16k.npy\" --device cpu --threads $T --hop-frac 0.5 --batch 4 2>&1 | tee \"$R3M_OUT/dcpp-bench-$OS-t$T.txt\""; done
  # why it is as fast as it is: stage times come with every run; here the build flags the port's docs mention, and the drum model switched off
  step speed-nodrums-t$MAXT python $M run --cli "$CPU_CLI" --threads $MAXT --set speed --tag nodrums- --nodrums
  if [ "$OS" != windows ]; then
    CLI=""; build native -DDETTATO_METAL=OFF -DDETTATO_NATIVE=ON -DGGML_LLAMAFILE=ON
    [ -n "$CLI" ] && step speed-native-t$MAXT python $M run --cli "$CLI" --threads $MAXT --set speed --tag native-
  fi
  if [ "$OS" = mac ]; then
    CLI=""; build metal -DDETTATO_METAL=ON
    if [ -n "$CLI" ]; then
      "$CLI" --list-devices 2>&1 | tee "$R3M_OUT/devices-metal-$OS.txt"
      step metal-one python $M run --cli "$CLI" --threads $MAXT --set one --device auto --tag metal-
      step metal-speed python $M run --cli "$CLI" --threads $MAXT --set speed --device auto --tag metal-
    fi
  fi
fi
echo "== steps"; cat "$STEPLOG"
