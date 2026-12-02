#!/usr/bin/env bash
# pair.sh <tag> <areas-dir> [map]: host and guest players on loopback, muted and windowless.
Q="L:/Borough Drive QA/Parked cars"; tag="$1"; areas="$2"; map="${3:-downtown-frederick}"
P="$Q/player"; cp "$Q/compile/after/Assembly-CSharp.dll" "$P/Borough Drive_Data/Managed/Assembly-CSharp.dll"
out="$Q/runs/after-$tag"; mkdir -p "$out/sync"
for role in host guest; do
  timeout ${RUN_TIMEOUT:-900} "$P/Borough Drive.exe" -batchmode -noaudio -force-d3d11 -screen-fullscreen 0 \
    -parkedProbe "$out" -probeTag "$tag-$role" -probeMode pair -probeRole $role -probeSync "$out/sync" -probeAreas "$areas" -probeMap "$map" \
    -logFile "$out/$role.log" > /dev/null &
  pids[${#pids[@]}]=$!
done
for p in "${pids[@]}"; do wait $p; echo "player exit $?"; done
for role in host guest; do echo "=== $role"; cat "$out/$tag-$role.txt"; done
echo "$out"
