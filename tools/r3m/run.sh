#!/usr/bin/env bash
# R3-M driver (research branch research/models-r3). Usage: run.sh "model1,model2" "KEY=VALUE KEY=VALUE"
# Each model has its own virtualenv; a phase that fails is recorded and the next one still runs. Only JSON/Markdown/text leave the runner.
set -uo pipefail
MODELS="${1:-probe}"; EXTRA="${2:-}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
export R3M_REPO="$ROOT"
export R3M_OUT="$ROOT/r3m-out"; mkdir -p "$R3M_OUT"
if [ "$(uname)" = "Darwin" ]; then OS=mac; export R3M_WORK="${RUNNER_TEMP:-/tmp}/r3m-work"; else OS=linux; sudo mkdir -p /mnt/r3m && sudo chown "$USER" /mnt/r3m; export R3M_WORK=/mnt/r3m/work; fi
mkdir -p "$R3M_WORK"
for kv in $EXTRA; do export "$kv"; done
NT=$(python3 -c "import os;print(os.cpu_count())")
echo "== runner: $OS, $NT logical cores"; (lscpu 2>/dev/null | head -20) || sysctl -n machdep.cpu.brand_string
df -h "$R3M_WORK" | cat
STEPS="$R3M_OUT/steps-$OS.tsv"; : > "$STEPS"

step() { # step <name> <command...>
  local name="$1"; shift
  echo "::group::$name"; local t0=$SECONDS
  "$@"; local rc=$?
  echo "::endgroup::"; echo "== $name: exit $rc, $((SECONDS - t0)) s"
  printf '%s\t%s\t%s\n' "$name" "$rc" "$((SECONDS - t0))" >> "$STEPS"
  return 0
}
venv() { # venv <name> : creates $R3M_WORK/venv-<name>, prints its python
  local d="$R3M_WORK/venv-$1"; [ -x "$d/bin/python" ] || python3 -m venv "$d"; "$d/bin/python" -m pip install -q --upgrade pip wheel >/dev/null 2>&1; echo "$d/bin/python"
}
heads() { printf '%s %s\n' "$1" "$(git -C "$2" rev-parse HEAD)" | tee -a "$R3M_OUT/heads-$OS.txt"; }
TORCH_CPU="--index-url https://download.pytorch.org/whl/cpu"
[ "$OS" = mac ] && TORCH_CPU=""
cd "$ROOT/tools/r3m"

for M in ${MODELS//,/ }; do
  echo "######## $M"
  case "$M" in
  probe)
    step probe python3 probe.py ;;
  swiftf0)
    PY=$(venv swiftf0); step pip "$PY" -m pip install -q swift-f0==0.3.0 soundfile soxr mir_eval scipy numpy remotezip requests
    step pip-versions "$PY" -m pip freeze
    step clone git clone -q https://github.com/lars76/swift-f0 "$R3M_WORK/swift-f0"
    git -C "$R3M_WORK/swift-f0" rev-parse HEAD | tee "$R3M_OUT/swiftf0-head-$OS.txt"
    step speed-1 "$PY" m_swiftf0.py speed --threads 1
    step speed-n "$PY" m_swiftf0.py speed --threads "$NT"
    [ "$OS" = linux ] && step quality "$PY" m_swiftf0.py quality ;;
  pitchclean)
    PY=$(venv swiftf0)
    step pip "$PY" -m pip install -q swift-f0==0.3.0 soundfile soxr mir_eval scipy numpy remotezip requests
    step build dotnet build "$ROOT/tools/PitchEval" -c Release -nologo
    for SET in bach10 vocadito; do
      step swiftf0-$SET "$PY" m_swiftf0.py quality --set $SET
      D=$(cat "$R3M_OUT/set-$SET.txt")
      step ours-$SET dotnet run -c Release --no-build --project "$ROOT/tools/PitchEval" -- --mdb "$D" --out "$R3M_OUT/pitcheval-$SET.md" --csv "$R3M_OUT/pitcheval-$SET.csv"
    done ;;
  dettato|dettq)
    PY=$(venv dettato)
    step pip-torch "$PY" -m pip install -q torch $TORCH_CPU
    step pip "$PY" -m pip install -q numpy scipy soundfile soxr pretty_midi huggingface_hub safetensors onnxruntime mir_eval remotezip requests librosa resampy typing_extensions mido
    step clone git clone -q https://github.com/kobimusic/dettato "$R3M_WORK/dettato"; heads dettato "$R3M_WORK/dettato"
    step pip-dettato "$PY" -m pip install -q --no-deps "$R3M_WORK/dettato"
    step clone-bp git clone -q https://github.com/spotify/basic-pitch "$R3M_WORK/basic-pitch"; heads basic-pitch "$R3M_WORK/basic-pitch"
    export R3M_BASICPITCH="$R3M_WORK/basic-pitch"; cmp "$R3M_BASICPITCH/basic_pitch/saved_models/icassp_2022/nmp.onnx" "$ROOT/3rdParty/basic-pitch/nmp.onnx" && echo "nmp.onnx identical to the app's"
    step pip-versions "$PY" -m pip freeze
    if [ "$M" = dettq ]; then
      step quality "$PY" m_dettato.py quality --part "${R3M_PART:-maestro,drums}"
    else
      for T in 1 $NT; do step speed-onnx-$T "$PY" m_dettato.py speed --engine onnx --threads $T; done
      for T in 1 $NT; do step speed-torch-$T "$PY" m_dettato.py speed --engine torch --threads $T; done
    fi ;;
  beat)
    PY=$(venv beat)
    step pip-torch "$PY" -m pip install -q torch==2.11.0 torchaudio==2.11.0 $TORCH_CPU
    step pip "$PY" -m pip install -q -r beat_this_requirements.txt requests remotezip
    step pip-versions "$PY" -m pip freeze
    for T in 1 $NT; do step speed-$T "$PY" m_beat.py speed --threads $T; done ;;
  dfn)
    PY=$(venv dfn)
    step pip "$PY" -m pip install -q numpy soundfile
    step speed-1 "$PY" m_dfn.py speed --threads 1
    step speed-n "$PY" m_dfn.py speed --threads $NT
    [ "$OS" = linux ] && step quality "$PY" m_dfn.py quality ;;
  roformer)
    PY=$(venv roformer)
    step pip-torch "$PY" -m pip install -q torch $TORCH_CPU
    step pip "$PY" -m pip install -q transformers==4.55.4 einops librosa soundfile numpy remotezip requests safetensors huggingface_hub
    step pip-versions "$PY" -m pip freeze
    for T in 1 $NT; do step speed-$T "$PY" m_roformer.py speed --threads $T; done
    step quality "$PY" m_roformer.py quality ;;
  clap)
    PY=$(venv clap)
    step pip-torch "$PY" -m pip install -q torch torchvision $TORCH_CPU
    step pip "$PY" -m pip install -q "open_clip_torch>=4.2.1" soundfile numpy requests huggingface_hub soxr
    step pip-versions "$PY" -m pip freeze
    for SZ in small xxs; do for T in 1 $NT; do step clap-$SZ-$T "$PY" m_clap.py clap --size $SZ --threads $T; done; done ;;
  tag)
    PY=$(venv tag)
    step pip "$PY" -m pip install -q sherpa-onnx soundfile numpy requests soxr
    for TM in sherpa-onnx-ced-mini-audio-tagging-2024-04-19.tar.bz2 sherpa-onnx-zipformer-small-audio-tagging-2024-04-15.tar.bz2; do
      for T in 1 $NT; do TAG_MODEL=$TM step tag-$T "$PY" m_clap.py tag --threads $T; done
    done ;;
  midigen)
    PY=$(venv midigen)
    step pip-torch "$PY" -m pip install -q torch $TORCH_CPU
    step pip "$PY" -m pip install -q numpy onnxruntime tqdm mido transformers huggingface_hub safetensors requests pillow
    step clone-amt git clone -q https://github.com/jthickstun/anticipation "$R3M_WORK/anticipation"; heads anticipation "$R3M_WORK/anticipation"
    step pip-amt "$PY" -m pip install -q "$R3M_WORK/anticipation"
    step pip-versions "$PY" -m pip freeze
    for T in 1 $NT; do step skytnt-$T "$PY" m_midigen.py skytnt --threads $T; done
    for T in 1 $NT; do step amt-$T "$PY" m_midigen.py amt --threads $T; done ;;
  mrt2)
    PY=$(venv mrt2)
    step pip "$PY" -m pip install -q numpy soundfile requests
    step clone git clone -q --depth 1 --recurse-submodules https://github.com/0xShug0/audio.cpp "$R3M_WORK/audio.cpp"; heads audio.cpp "$R3M_WORK/audio.cpp"
    export AUDIOCPP_HEAD=$(git -C "$R3M_WORK/audio.cpp" rev-parse HEAD)
    cd "$R3M_WORK/audio.cpp"
    if [ "$OS" = linux ]; then
      step build scripts/build_linux.sh --deployment-build --backend cpu --model-set custom --models magenta_realtime_2 --target audiocpp_cli
      export AUDIOCPP_CLI=$(find build -name audiocpp_cli -type f | head -1)
    else
      step build bash -c 'cmake -S . -B build/macos-cpu-release -DAUDIOCPP_DEPLOYMENT_BUILD=ON -DCMAKE_BUILD_TYPE=Release -DENGINE_ENABLE_CUDA=OFF -DENGINE_ENABLE_VULKAN=OFF -DENGINE_ENABLE_METAL=OFF -DENGINE_ENABLE_OPENMP=OFF -DGGML_OPENMP=OFF -DAUDIOCPP_MODEL_SET=custom -DAUDIOCPP_MODELS=magenta_realtime_2 && cmake --build build/macos-cpu-release --parallel "$(sysctl -n hw.logicalcpu)" --target audiocpp_cli'
      export AUDIOCPP_CLI=$(find build -name audiocpp_cli -type f | head -1)
    fi
    export AUDIOCPP_CLI="$PWD/$AUDIOCPP_CLI"; echo "CLI: $AUDIOCPP_CLI"
    "$AUDIOCPP_CLI" --list-devices 2>&1 | head -20 | tee "$R3M_OUT/mrt2-devices-$OS.txt"
    "$AUDIOCPP_CLI" --help 2>&1 | head -80 > "$R3M_OUT/mrt2-help-$OS.txt"
    cd "$ROOT/tools/r3m"
    for V in small-f16 small-q8_0; do for T in 1 $NT; do step mrt2-$V-stream-$T "$PY" m_mrt2.py run --variant $V --threads $T --mode streaming --dur ${MRT2_DUR:-20}; done; done
    step mrt2-small-f16-offline "$PY" m_mrt2.py run --variant small-f16 --threads $NT --mode offline --dur ${MRT2_DUR:-20} ;;
  kong)
    PY=$(venv kong)
    step pip-torch "$PY" -m pip install -q torch $TORCH_CPU
    step pip "$PY" -m pip install -q numpy scipy soundfile soxr librosa resampy mido mir_eval remotezip requests audioread matplotlib h5py torchlibrosa piano_transcription_inference
    step pip-versions "$PY" -m pip freeze
    for T in 1 $NT; do step speed-$T "$PY" m_kong.py speed --threads $T; done
    [ "$OS" = linux ] && step quality "$PY" m_kong.py quality ;;
  *) echo "unknown model $M" ;;
  esac
done
echo "== steps"; cat "$STEPS"
