#!/usr/bin/env bash
# run.sh <variant before|after> <tag> <mode> <areas-dir> [map] [extra args...]
# Muted, windowless player; per-variant Assembly-CSharp.dll swapped into the shared QA player.
Q="L:/Borough Drive QA/Parked cars"
variant="$1"; tag="$2"; mode="$3"; areas="$4"; map="${5:-downtown-frederick}"; shift 5
P="$Q/player"
cp "$Q/compile/$variant/Assembly-CSharp.dll" "$P/Borough Drive_Data/Managed/Assembly-CSharp.dll"
out="$Q/runs/$variant-$tag"; mkdir -p "$out"
timeout ${RUN_TIMEOUT:-900} "$P/Borough Drive.exe" -batchmode -noaudio -force-d3d11 -screen-fullscreen 0 \
  -parkedProbe "$out" -probeTag "$tag" -probeMode "$mode" -probeAreas "$areas" -probeMap "$map" \
  -logFile "$out/player.log" "$@" > /dev/null
echo "exit $?"; cat "$out/$tag.txt" 2>/dev/null; echo "$out"
