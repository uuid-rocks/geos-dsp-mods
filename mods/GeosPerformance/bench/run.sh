#!/usr/bin/env bash
# Runs one GeosPerfBench session on LEGION (Steam + Proton) and prints the run summaries.
# Usage: run.sh OUT_DIR 'bench rts 30;bench planet 30;quit' [GeosPerformance.dll]
# SAVE=NAME copies that save from the game's save folder to the bench save first.
set -euo pipefail

# The game stops drawing frames, and the run stalls, once the display turns off for being idle.
if command -v kde-inhibit >/dev/null; then
	kde-inhibit --power --screenSaver tail --pid=$$ -f /dev/null >/dev/null 2>&1 &
fi

out=$1
commands=$2
perf_dll=${3:-}

here=$(cd "$(dirname "$0")" && pwd)
profiles="$HOME/.config/r2modmanPlus-local/DysonSphereProgram/profiles"
profile="$profiles/GeosPerfBench"
game_saves="$HOME/.local/share/Steam/steamapps/compatdata/1366540/pfx/drive_c/users/steamuser/Documents/Dyson Sphere Program/Save"
saves="$HOME/.cache/tmp/geosperf/saves"
results="$profile/BepInEx/GeosPerfBench"

if pgrep -x DSPGAME.exe >/dev/null; then
	echo "DSP is already running" >&2
	exit 1
fi

if [[ ! -d $profile ]]; then
	cp -a "$profiles/DSP2026" "$profile"
	# GeosMetricsExporter streams the session to a live dashboard.
	rm -rf "$profile/BepInEx/plugins/"*-GeosMetricsExporter "$profile"/mods.yml.backup-*
fi
mkdir -p "$saves"
if [[ -n ${SAVE:-} ]]; then
	cp "$game_saves/$SAVE.dsv" "$saves/bench.dsv"
	cp "$game_saves/$SAVE.moddsv" "$saves/bench.moddsv" 2>/dev/null || rm -f "$saves/bench.moddsv"
fi
[[ -f $saves/bench.dsv ]] || {
	echo "no bench save; set SAVE to a save name from $game_saves" >&2
	exit 1
}

dotnet build -c Release "$here/GeosPerfBench.csproj" -v q -nologo >/dev/null
mkdir -p "$profile/BepInEx/plugins/GeosPerfBench"
cp "$here/bin/Release/net472/GeosPerfBench.dll" "$profile/BepInEx/plugins/GeosPerfBench/"

rm -rf "$profile/BepInEx/plugins/"*GeosPerformance
if [[ -n $perf_dll ]]; then
	mkdir -p "$profile/BepInEx/plugins/GeosPerformance"
	cp "$perf_dll" "$profile/BepInEx/plugins/GeosPerformance/"
fi
rm -f "$profile/BepInEx/config/com.geostyx.dsp.geosperformance.cfg"

cat >"$profile/BepInEx/config/com.geostyx.dsp.geosperfbench.cfg" <<EOF
[Job]
SaveFolder = Z:${saves//\//\\}\\
Save = bench
AutoRun = $commands
SettleSeconds = 25
Uncapped = ${UNCAPPED:-true}
EOF

rm -rf "$results"
# The settings window's Apply saves the game's options, which every profile shares.
game_options="${game_saves%/Save}/options.xml"
cp "$game_options" "$saves/options.xml"
restore_options() {
	pkill -x DSPGAME.exe || true
	while pgrep -x DSPGAME.exe >/dev/null; do sleep 1; done
	cp "$saves/options.xml" "$game_options"
}
trap restore_options EXIT
trap 'exit 1' INT TERM
mkdir -p "$out"
rm -f "$out"/*-frames.csv "$out"/*.png "$out"/*.txt "$out"/LogOutput.log
"$HOME/.local/share/Steam/steam.sh" -applaunch 1366540 --doorstop-enable true \
	--doorstop-target "Z:${profile}/BepInEx/core/BepInEx.Preloader.dll" --r2profile GeosPerfBench >/dev/null 2>&1 &

for _ in $(seq 120); do
	pgrep -x DSPGAME.exe >/dev/null && break
	sleep 1
done
pgrep -x DSPGAME.exe >/dev/null || {
	echo "DSP did not start" >&2
	exit 1
}
deadline=$((SECONDS + ${TIMEOUT:-900}))
timed_out=0
while pgrep -x DSPGAME.exe >/dev/null; do
	if ((SECONDS > deadline)); then
		echo "timeout; stopping DSP" >&2
		pkill -x DSPGAME.exe || true
		timed_out=1
		break
	fi
	sleep 2
done
sleep 3

cp "$profile/BepInEx/LogOutput.log" "$out/" || true
cp -r "$results/." "$out/" 2>/dev/null || true
((timed_out == 0)) || exit 1
[[ $commands == *bench* ]] || exit 0
cat "$out"/*-summary.txt 2>/dev/null | grep -E '^(run|fps|cpu_ms|culling)=?' || {
	echo "no summaries; see $out/LogOutput.log" >&2
	exit 1
}
