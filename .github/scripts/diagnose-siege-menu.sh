#!/usr/bin/env sh

# Diagnosis only, not for merging: runs SiegeAssaultLeaveTests with and without the setter detours, each time in a
# new test process, and compares every result with the expected one.
set -eu

script_dir=$(cd "$(dirname "$0")" && pwd)
repo_root=$(cd "$script_dir/../.." && pwd)
work_dir=$(mktemp -d)

export DOTNET_GCConserveMemory=9
export COOP_DISABLE_SEQ=1
export E2E_MENU_DIAGNOSIS="$work_dir/diagnosis"
: > "$work_dir/results"

cpu=$(awk -F ': ' '/^model name/ { print $2; exit }' /proc/cpuinfo)
echo "runner cpu: $cpu, $(grep -c '^processor' /proc/cpuinfo) cores"

# The collector variables are read as hexadecimal numbers.
run_tests() {
    export COOP_DIAG_SETTERS="$3"
    case "$2" in
        default) ;;
        few) export DOTNET_GCgen0size=8000000 ;;
        few-collect) export DOTNET_GCgen0size=8000000 COOP_DIAG_COLLECT=1 ;;
        many) export DOTNET_GCgen0size=400000 DOTNET_GCgen0MaxBudget=400000 ;;
    esac
    case "$1" in
        siege)
            assembly=E2E.Tests/bin/Release/net6.0/E2E.Tests.dll
            settings=E2E.Tests/e2e.runsettings
            filter=E2E.Tests.Services.SiegeEvents.SiegeAssaultLeaveTests. ;;
        unit)
            assembly=GameInterface.Tests/bin/Release/net6.0/GameInterface.Tests.dll
            settings=E2E.Tests/e2e.runsettings
            filter=GameInterface.Tests.AutoSync.AutoSyncPatcherTests. ;;
    esac
    dotnet test "$repo_root/source/$assembly" \
        --settings "$repo_root/source/$settings" \
        --filter "FullyQualifiedName~$filter" \
        --logger "console;verbosity=normal" \
        -- RunConfiguration.TreatNoTestsAsError=true
}

# Arguments: siege or unit, collector setting, setters to detour, expected result (pass, fail or any).
run() {
    started=$(date +%s)
    status=0
    : > "$E2E_MENU_DIAGNOSIS"
    # A subshell, so a setting ends with its run.
    (run_tests "$1" "$2" "$3") > "$work_dir/log" 2>&1 || status=$?
    echo "=== $1, gc $2, setters $3: exit code $status, $(( $(date +%s) - started ))s, $(grep -E 'Total tests:' "$work_dir/log" || true)"
    cat "$E2E_MENU_DIAGNOSIS"
    menu=$(sed -n 's/^diag result: \([A-Za-z]*\),.*/\1/p' "$E2E_MENU_DIAGNOSIS")
    if [ "$status" = 0 ]; then result=pass; else result=fail; fi
    # Without the siege test's own report, or the unit test's own assertion, the run failed for another reason.
    if [ "$result" = fail ] && [ "$1" = siege ] && [ "$menu" != MISSING ]; then result=other; fi
    if [ "$result" = fail ] && [ "$1" = unit ] && ! grep -q 'Assert.Equal() Failure' "$work_dir/log"; then result=other; fi
    verdict=expected
    if [ "$result" = other ] || { [ "$4" != any ] && [ "$4" != "$result" ]; }; then verdict=UNEXPECTED; fi
    echo "summary | $1 | $2 | setters $3 | $result | $verdict | $cpu" | tee -a "$work_dir/results"
    [ "$status" = 0 ] || grep -v 'already patched with' "$work_dir/log"
}

run unit default all pass
run unit default none fail
run siege few none fail
run siege few position pass
run siege few-collect none any
run siege many none pass
run siege many all pass
run siege default none any
run siege default all pass
for _ in 1 2 3 4; do run siege few all pass; done

echo "=== all runs"
cat "$work_dir/results"
! grep -q UNEXPECTED "$work_dir/results"
