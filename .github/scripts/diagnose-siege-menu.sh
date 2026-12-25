#!/usr/bin/env sh

# Diagnosis only, not for merging: runs SiegeAssaultLeaveTests again and again, each time in a new test process.
# The garbage collector settings take turns on the same runner, so the CPU is the same for all three.
set -eu

rounds=${1:?missing round count}
script_dir=$(cd "$(dirname "$0")" && pwd)
repo_root=$(cd "$script_dir/../.." && pwd)
work_dir=$(mktemp -d)

export DOTNET_GCConserveMemory=9
export COOP_DISABLE_SEQ=1
export E2E_MENU_DIAGNOSIS="$work_dir/diagnosis"
: > "$work_dir/results"

cpu=$(awk -F ': ' '/^model name/ { print $2; exit }' /proc/cpuinfo)
cache=$(awk -F ': ' '/^cache size/ { print $2; exit }' /proc/cpuinfo)
echo "runner cpu: $cpu, cache $cache, $(grep -c '^processor' /proc/cpuinfo) cores"

# Both variables are read as hexadecimal numbers.
run_tests() {
    case "$1" in
        default) ;;
        few) export DOTNET_GCgen0size=8000000 ;;
        many) export DOTNET_GCgen0size=400000 DOTNET_GCgen0MaxBudget=400000 ;;
    esac
    dotnet test "$repo_root/source/E2E.Tests/bin/Release/net6.0/E2E.Tests.dll" \
        --settings "$repo_root/source/E2E.Tests/e2e.runsettings" \
        --filter "FullyQualifiedName~E2E.Tests.Services.SiegeEvents.SiegeAssaultLeaveTests." \
        --logger "console;verbosity=normal" \
        -- RunConfiguration.TreatNoTestsAsError=true
}

round=1
while [ "$round" -le "$rounds" ]; do
    for setting in default few many; do
        started=$(date +%s)
        status=0
        : > "$E2E_MENU_DIAGNOSIS"
        # A subshell, so a setting ends with its run.
        (run_tests "$setting") > "$work_dir/log" 2>&1 || status=$?
        echo "=== round $round, gc $setting: exit code $status, $(( $(date +%s) - started ))s, $(grep -E 'Total tests:' "$work_dir/log" || true)"
        cat "$E2E_MENU_DIAGNOSIS"
        result=$(sed -n 's/^diag result: \([A-Za-z]*\),.*/\1/p' "$E2E_MENU_DIAGNOSIS")
        collections=$(sed -n 's/^diag gc at the end: \(gen0=[0-9]*, gen1=[0-9]*, gen2=[0-9]*, allocated=[0-9]*MB\).*/\1/p' "$E2E_MENU_DIAGNOSIS")
        echo "summary | $setting | menu ${result:-no report} | exit $status | $collections | $cpu | $cache" | tee -a "$work_dir/results"
        # Anything but the menu failing is a surprise, so its log is kept too.
        [ "$status" = 0 ] || grep -v 'already patched with' "$work_dir/log"
    done
    round=$((round + 1))
done

echo "=== all runs"
cat "$work_dir/results"
! grep -qv 'exit 0' "$work_dir/results"
