#!/usr/bin/env bash
# career_suite.sh <map-name> <suffix>: fairness, police-reach, police-bailout on main then branch, each hidden and muted.
Q="L:/Borough Drive QA/Parked cars"; map="$1"; sfx="$2"
for scene in fairness police-reach police-bailout; do
  for v in main branch; do
    "$Q/harness/career.sh" rel-$v "$v-$scene-$sfx" "$scene" "$map" 2>&1
  done
done
