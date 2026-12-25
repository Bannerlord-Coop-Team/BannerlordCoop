#!/usr/bin/env sh

# Diagnosis only, not for merging: runs SiegeAssaultLeaveTests again and again, each time in a new test process.
# With three processes the other two keep running real test classes, like a shard of the three-process trial.
set -eu

processes=${1:?missing process count}
iterations=${2:?missing iteration count}
script_dir=$(cd "$(dirname "$0")" && pwd)
repo_root=$(cd "$script_dir/../.." && pwd)
output_dir="$repo_root/source/E2E.Tests/bin/Release/net6.0"
run_settings="$repo_root/source/E2E.Tests/e2e.runsettings"
work_dir=$(mktemp -d)

export DOTNET_GCConserveMemory=9
export COOP_DISABLE_SEQ=1
export E2E_MENU_DIAGNOSIS="$work_dir/diagnosis"
: > "$E2E_MENU_DIAGNOSIS"

# Every process gets its own copy of the test output, as deep as the original, and its own temp folder.
prepare() {
    mkdir -p "$repo_root/source/E2E.Tests/bin-$1/Release" "$work_dir/$1"
    cp -R "$output_dir" "$repo_root/source/E2E.Tests/bin-$1/Release/"
}

run_tests() {
    TMPDIR="$work_dir/$1" dotnet test "$repo_root/source/E2E.Tests/bin-$1/Release/net6.0/E2E.Tests.dll" \
        --settings "$run_settings" \
        --filter "$2" \
        --logger "console;verbosity=normal" \
        -- RunConfiguration.TreatNoTestsAsError=true > "$3" 2>&1
}

keep_busy() {
    round=0
    while [ ! -e "$work_dir/done" ]; do
        round=$((round + 1))
        status=0
        run_tests "$1" "$2" "$work_dir/$1.log" || status=$?
        # A run the end of the job cut off says nothing.
        [ ! -e "$work_dir/done" ] || break
        echo "load $1, round $round: exit code $status, $(grep -E 'Total tests:' "$work_dir/$1.log" || true)" >> "$work_dir/load"
        [ "$status" = 0 ] || grep -E '^  Failed |\[FAIL\]' "$work_dir/$1.log" >> "$work_dir/load" || true
    done
}

echo "runner cpu: $(awk -F ': ' '/^model name/ { print $2; exit }' /proc/cpuinfo), $(grep -c '^processor' /proc/cpuinfo) cores"
prepare siege
: > "$work_dir/load"
if [ "$processes" -gt 1 ]; then
    prepare village
    prepare mixed
    keep_busy village "FullyQualifiedName~E2E.Tests.Services.Villages.VillageHostileActionTests." > /dev/null 2>&1 &
    keep_busy mixed "FullyQualifiedName~.ActiveIssueDismisserTests.|FullyQualifiedName~.EncounterSurrenderOptionTests.|FullyQualifiedName~.BattleReinforcementCasualtyQuotaTests.|FullyQualifiedName~.ReinforcementFielderMigrationReserveTests.|FullyQualifiedName~.CoopBattleResultCommitTests.|FullyQualifiedName~.LiteNetP2PClientTests.|FullyQualifiedName~.SiegeAftermathEndRouteTests." > /dev/null 2>&1 &
fi

failed=0
iteration=1
while [ "$iteration" -le "$iterations" ]; do
    started=$(date +%s)
    status=0
    run_tests siege "FullyQualifiedName~E2E.Tests.Services.SiegeEvents.SiegeAssaultLeaveTests." "$work_dir/siege.log" || status=$?
    echo "iteration $iteration, processes $processes: exit code $status, $(( $(date +%s) - started ))s, $(grep -E 'Total tests:' "$work_dir/siege.log" || true), load $(cut -d ' ' -f 1 /proc/loadavg)"
    if [ "$status" != 0 ]; then
        failed=$((failed + 1))
        grep -v 'already patched with' "$work_dir/siege.log"
    fi
    iteration=$((iteration + 1))
done
touch "$work_dir/done"

echo "=== $failed of $iterations iterations failed, processes $processes"
echo "=== menu reports, counted"
sort "$E2E_MENU_DIAGNOSIS" | uniq -c
echo "=== load"
cat "$work_dir/load"
[ "$failed" = 0 ]
