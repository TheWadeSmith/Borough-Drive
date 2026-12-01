#!/usr/bin/env bash
# career.sh <rel-main|rel-branch> <label> <scenario> <map> : one muted career scenario on a private, never-shown desktop.
Q="L:/Borough Drive QA/Parked cars"; player="$Q/$1/Borough Drive.exe"; label="$2"; scene="$3"; map="$4"
out="$Q/career/$label"; rm -rf "$out"; mkdir -p "$out"
export QA_ARGS="-batchmode -noaudio -force-d3d11 -screen-fullscreen 0 -careerCheck \"$out\" -careerScene $scene -careerMap \"$map\" -careerSave \"$out/save\" -careerProfile qa-$label -logFile \"$out/solo.log\""
powershell -NoProfile -ExecutionPolicy Bypass -File "$Q/harness/hidden_run.ps1" -Exe "$player" -TimeoutSeconds ${CAREER_TIMEOUT:-900}
echo "== $label: $(cat "$out/solo-result.txt" 2>/dev/null)"
tail -3 "$out/solo-events.txt" 2>/dev/null | cut -c1-300
grep -a -m3 "Exception" "$out/solo.log" | cut -c1-200
