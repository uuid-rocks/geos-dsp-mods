#!/usr/bin/env bash
# Runs each camera path with GeosPerformance features on and off, alternating so the day/night cycle affects both
# equally, and prints a table. FREEZE=true stops the simulation (and the sun) for repeatable rendering comparisons.
# ON and OFF are the commands that switch features on and off; they default to every GeosPerformance feature.
# Usage: suite.sh OUT_DIR [GeosPerformance.dll]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
out=$1
dll=${2:-$here/../bin/Release/net472/GeosPerformance.dll}
seconds=${SECONDS_PER_RUN:-15}
all='CargoCulling BeltCulling EntityCulling Picking ShadowCounts AnimUploads'
on=${ON:-$(for f in $all; do echo -n "static GeosPerformance.$f Enabled true;"; done)}
off=${OFF:-$(for f in $all; do echo -n "static GeosPerformance.$f Enabled false;"; done)}
paths=${PATHS:-rts-high:rts 0.6 1,rts-low:rts 0.1 1,rts-close:rts 0.5 0.3,flick:flick 0.6 1,planet:planet 0 0,planetnear:planetnear 0 0,fly:fly 0.6 1}
commands="freeze ${FREEZE:-false}"
IFS=, read -ra path_list <<<"$paths"
for path in "${path_list[@]}"; do
	name=${path%%:*}
	read -r kind pitch dist <<<"${path#*:}"
	for round in 1 2; do
		commands+=";${on%;};bench $kind-on-$name-$round $seconds $pitch $dist;${off%;};bench $kind-off-$name-$round $seconds $pitch $dist"
	done
done
UNCAPPED=${UNCAPPED:-false} TIMEOUT=${TIMEOUT:-1800} "$here/run.sh" "$out" "$commands;quit" "$dll" >/dev/null
cd "$out"
RUNS=$((${#path_list[@]} * 4)) UNCAPPED=${UNCAPPED:-false} python3 - <<'PY'
import glob, os, re, collections, sys
capped = os.environ["UNCAPPED"] != "true"
rows = collections.defaultdict(list)
summaries = glob.glob("*-summary.txt")
expected = int(os.environ["RUNS"])
if len(summaries) != expected:
    sys.exit(f"expected {expected} runs, found {len(summaries)}; see LogOutput.log")
for f in summaries:
    m = re.match(r"\w+-(on|off)-(.+)-\d-summary\.txt", f)
    stats = dict(p.split("=") for p in open(f).read().splitlines()[1].split())
    v = [float(x) for x in open(f.replace("-summary.txt", "-frames.csv")).read().split()[1:]]
    rows[(m.group(2), m.group(1))].append((len(v) * 1000 / sum(v), float(stats["p99"]), max(v), sum(1 for x in v if x > 25), round(sum(v) / (1000 / 60)) - len(v)))
print(f"{'path':12} {'mode':4} {'fps':>6} {'p99_ms':>7} {'max_ms':>7} {'>25ms':>6} {'dropped':>8}")
for (path, mode) in sorted(rows):
    r = rows[(path, mode)]
    n = len(r)
    dropped = sum(x[4] for x in r) if capped else "-"
    print(f"{path:12} {mode:4} {sum(x[0] for x in r)/n:6.1f} {sum(x[1] for x in r)/n:7.2f} {max(x[2] for x in r):7.2f} {sum(x[3] for x in r):6} {dropped:>8}")
PY
