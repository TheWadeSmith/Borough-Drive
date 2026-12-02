#!/usr/bin/env bash
# run_hidden.sh <variant before|after> <tag> <mode> <areas-dir> [map]: the probe in the Development player, muted, on a private never-shown desktop.
Q="L:/Borough Drive QA/Parked cars"; variant="$1"; tag="$2"; mode="$3"; areas="$4"; map="${5:-downtown-frederick}"
P="$Q/player"; cp "$Q/compile/$variant/Assembly-CSharp.dll" "$P/Borough Drive_Data/Managed/Assembly-CSharp.dll"
out="$Q/runs/$variant-$tag"; rm -rf "$out"; mkdir -p "$out"
export QA_ARGS="-batchmode -noaudio -force-d3d11 -screen-fullscreen 0 -parkedProbe \"$out\" -probeTag $tag -probeMode $mode -probeAreas \"$areas\" -probeMap $map -logFile \"$out/player.log\""
powershell -NoProfile -ExecutionPolicy Bypass -File "$Q/harness/hidden_run.ps1" -Exe "$P/Borough Drive.exe" -TimeoutSeconds ${RUN_TIMEOUT:-600}
cat "$out/$tag.txt" 2>/dev/null; echo "$out"
