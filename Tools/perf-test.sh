#!/usr/bin/env bash
# Automated performance test on this PC: builds a Linux player, then lets the taxi drive itself up its road for
# 40 game seconds with the frame rate uncapped and writes frame times and triangle counts to a text file.
# Unity must not have the project open while building.
#
# Usage: Tools/perf-test.sh [options]
#   --build          build the player first (needed the first time and after any code change)
#   --shots          take the model screenshots instead of the measured drive
#   --label NAME     prefix of the result files (default: run)
#   --out DIR        where results go (default: Builds/Perf/results)
#   --player DIR     where the player is built and run from (default: Builds/Perf/player)
#   --seconds N      length of the measured drive in game seconds (default: 40)
#   --workspace WS   on i3, move the game window to this workspace as soon as it opens
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

BUILD=0; MODE="-perftest"; LABEL="run"; OUT="$ROOT/Builds/Perf/results"; PLAYER="$ROOT/Builds/Perf/player"
SECONDS_ARG=40; WORKSPACE=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --build) BUILD=1 ;;
        --shots) MODE="-modelshots" ;;
        --label) LABEL="$2"; shift ;;
        --out) OUT="$(realpath -m "$2")"; shift ;;
        --player) PLAYER="$(realpath -m "$2")"; shift ;;
        --seconds) SECONDS_ARG="$2"; shift ;;
        --workspace) WORKSPACE="$2"; shift ;;
        *) echo "Unknown option $1" >&2; exit 2 ;;
    esac
    shift
done
EXE="$PLAYER/MyCity.x86_64"
mkdir -p "$OUT" Logs

if [[ $BUILD == 1 ]]; then
    VERSION="$(sed -n 's/^m_EditorVersion: //p' ProjectSettings/ProjectVersion.txt)"
    UNITY="${UNITY_EDITOR_DIR:-$HOME/Unity/Hub/Editor/$VERSION/Editor}/Unity"
    [[ -x "$UNITY" ]] || { echo "Unity $VERSION not found at $UNITY" >&2; exit 2; }
    LOG="Logs/perf-build.log"
    echo "Building $EXE (log: $LOG)..."
    # Low priority: the build takes every core it can get.
    if ! nice -n 15 "$UNITY" -batchmode -buildTarget StandaloneLinux64 -projectPath "$ROOT" \
            -executeMethod PerfBuild.CommandLine -perfBuildOut "$EXE" -logFile "$LOG"; then
        echo "Build failed. From $LOG:" >&2
        grep -E 'error|Error|Exception|another Unity instance' "$LOG" | grep -v 'ErrorCheck\|errorCode\|0 errors' | sort -u | head -30 >&2 || true
        exit 1
    fi
    grep 'My City: built' "$LOG" || true
fi
[[ -x "$EXE" ]] || { echo "No player at $EXE. Run with --build first." >&2; exit 2; }

# A fresh settings folder each run, so saved settings and the save game are neither used nor changed.
CONFIG="$(mktemp -d "$OUT/config.XXXXXX")"
XDG_CONFIG_HOME="$CONFIG" "$EXE" $MODE -perfOut "$OUT" -perfLabel "$LABEL" -perfSeconds "$SECONDS_ARG" \
    -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile "$OUT/$LABEL-player.log" &
PID=$!

if [[ -n "$WORKSPACE" ]] && command -v i3-msg >/dev/null && command -v xdotool >/dev/null; then
    for _ in $(seq 1 300); do
        WID="$(xdotool search --pid "$PID" 2>/dev/null | tail -1 || true)"
        [[ -n "$WID" ]] || WID="$(xdotool search --name '^My City$' 2>/dev/null | tail -1 || true)"
        if [[ -n "$WID" ]] && i3-msg "[id=$WID] move container to workspace $WORKSPACE" 2>/dev/null | grep -q '"success":true'; then
            break
        fi
        kill -0 "$PID" 2>/dev/null || break
        sleep 0.1
    done
fi

wait "$PID" || { echo "The player exited with an error. See $OUT/$LABEL-player.log" >&2; exit 1; }
if [[ "$MODE" == "-perftest" ]]; then
    cat "$OUT/$LABEL.txt"
else
    ls "$OUT"/"$LABEL"-*.png
fi
