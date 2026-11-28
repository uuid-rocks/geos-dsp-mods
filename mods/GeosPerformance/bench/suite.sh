#!/usr/bin/env bash
# Runs each camera path in each mode, alternating so the day/night cycle affects every mode equally, and prints a
# table. FREEZE=true stops the simulation (and the sun) for repeatable rendering comparisons.
# ON and OFF are the commands that switch features on and off; they default to every GeosPerformance feature.
# MODES replaces them with any number of NAME:COMMANDS entries separated by |, e.g. 'low:res 1920 1200|high:res 2560 1600'.
# Usage: suite.sh OUT_DIR [GeosPerformance.dll]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
out=$1
dll=${2:-$here/../bin/Release/net472/GeosPerformance.dll}
seconds=${SECONDS_PER_RUN:-15}
rounds=${ROUNDS:-2}
all='CargoCulling BeltCulling EntityCulling Picking ShadowCounts AnimUploads'
on=${ON:-$(for f in $all; do echo -n "static GeosPerformance.$f Enabled true;"; done)}
off=${OFF:-$(for f in $all; do echo -n "static GeosPerformance.$f Enabled false;"; done)}
modes=${MODES:-on:${on%;}|off:${off%;}}
IFS='|' read -ra mode_list <<<"$modes"
paths=${PATHS:-rts-high:rts 0.6 1,rts-low:rts 0.1 1,rts-close:rts 0.5 0.3,flick:flick 0.6 1,planet:planet 0 0,planetnear:planetnear 0 0,fly:fly 0.6 1}
commands="freeze ${FREEZE:-false}"
runs=""
IFS=, read -ra path_list <<<"$paths"
for path in "${path_list[@]}"; do
	name=${path%%:*}
	read -r kind pitch dist <<<"${path#*:}"
	for round in $(seq "$rounds"); do
		for mode in "${mode_list[@]}"; do
			commands+=";${mode#*:};bench $kind-${mode%%:*}-$name-$round $seconds $pitch $dist"
			runs+="$kind-${mode%%:*}-$name-$round	$name	${mode%%:*}"$'\n'
		done
	done
done
UNCAPPED=${UNCAPPED:-false} TIMEOUT=${TIMEOUT:-1800} "$here/run.sh" "$out" "$commands;quit" "$dll" >/dev/null
cd "$out"
RUNS=$runs UNCAPPED=${UNCAPPED:-false} python3 - <<'PY'
import os, re, collections, sys
capped = os.environ["UNCAPPED"] != "true"
rows = collections.defaultdict(list)
runs = [line.split("\t") for line in os.environ["RUNS"].splitlines()]
missing = [run for run, _, _ in runs if not os.path.exists(f"{run}-summary.txt")]
if missing:
    sys.exit(f"{len(missing)} of {len(runs)} runs have no summary, first {missing[0]}; see LogOutput.log")
for run, path, mode in runs:
    f = f"{run}-summary.txt"
    text = open(f).read()
    stats = dict(p.split("=") for p in text.splitlines()[1].split())
    timing = dict(p.split("=") for p in re.search(r"^frame_timing (.*)$", text, re.M).group(1).split())
    v = [float(x) for x in open(f.replace("-summary.txt", "-frames.csv")).read().split()[1:]]
    rows[(path, mode)].append((len(v) * 1000 / sum(v), float(stats["p99"]), max(v), sum(1 for x in v if x > 25), round(sum(v) / (1000 / 60)) - len(v), float(timing["gpu_ms"]), float(timing["main_ms"])))
print(f"{'path':12} {'mode':6} {'fps':>6} {'gpu_ms':>7} {'main_ms':>7} {'p99_ms':>7} {'max_ms':>7} {'>25ms':>6} {'dropped':>8}")
for (path, mode) in sorted(rows):
    r = rows[(path, mode)]
    n = len(r)
    dropped = sum(x[4] for x in r) if capped else "-"
    print(f"{path:12} {mode:6} {sum(x[0] for x in r)/n:6.1f} {sum(x[5] for x in r)/n:7.2f} {sum(x[6] for x in r)/n:7.2f} {sum(x[1] for x in r)/n:7.2f} {max(x[2] for x in r):7.2f} {sum(x[3] for x in r):6} {dropped:>8}")
PY
