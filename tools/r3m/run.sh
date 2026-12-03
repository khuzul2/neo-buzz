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
  *) echo "unknown model $M" ;;
  esac
done
echo "== steps"; cat "$STEPS"
