#!/usr/bin/env sh

set -eu

shard_index=${1:?missing shard index}
shard_count=${2:?missing shard count}
dotnet_cmd=${DOTNET:-dotnet}
script_dir=$(cd "$(dirname "$0")" && pwd)
repo_root=$(cd "$script_dir/../.." && pwd)

# Runs the built DLL directly, so the shard needs no restore or project evaluation.
test_dll=${E2E_TEST_DLL:-$repo_root/source/E2E.Tests/bin/Release/net6.0/E2E.Tests.dll}
# The project's RunSettingsFilePath only applies to project runs, so DLL runs pass it explicitly.
run_settings=${E2E_RUN_SETTINGS:-$repo_root/source/E2E.Tests/e2e.runsettings}
# Average seconds per test case for each test class, refreshed from a green run's shard logs with
# `gh run view <run-id> --log > e2e.log && sh .github/scripts/refresh-e2e-durations.sh e2e.log > .github/e2e-test-durations.tsv`.
durations=${E2E_DURATIONS:-$repo_root/.github/e2e-test-durations.tsv}
# Classes missing from the table (new tests) are estimated at this many seconds per test case.
default_seconds=${E2E_DEFAULT_TEST_SECONDS:-1.0}
# The shard's classes are split over this many test processes. They can share the Release output, because only
# Debug builds write into it (AutoSyncConfiguration.ExportFiles).
processes=${E2E_PROCESSES:-1}

# Collect more aggressively without capping the live heap required by the fixtures.
export DOTNET_GCConserveMemory=${DOTNET_GCConserveMemory:-9}
export COOP_DISABLE_SEQ=${COOP_DISABLE_SEQ:-1}

case "$shard_index" in
    ''|*[!0-9]*)
        echo "shard index must be a non-negative integer: $shard_index" >&2
        exit 1
        ;;
esac
case "$shard_count" in
    ''|*[!0-9]*|0)
        echo "shard count must be a positive integer: $shard_count" >&2
        exit 1
        ;;
esac
case "$processes" in
    ''|*[!0-9]*|0)
        echo "E2E_PROCESSES must be a positive integer: $processes" >&2
        exit 1
        ;;
esac
if [ "$shard_index" -ge "$shard_count" ]; then
    echo "shard index must be between 0 and $((shard_count - 1)): $shard_index" >&2
    exit 1
fi
for required in "$test_dll" "$run_settings" "$durations"; do
    if [ ! -f "$required" ]; then
        echo "missing file: $required" >&2
        exit 1
    fi
done

start_seconds=$(date +%s)
tab=$(printf '\t')
work_dir=$(mktemp -d)
trap 'rm -rf "${work_dir:?}"' 0
# Background jobs ignore Ctrl-C, so a signal has to stop the whole process group.
trap 'trap "" 1 2 3 15; kill 0; exit 130' 1 2 3 15
test_list=$work_dir/tests
class_estimates=$work_dir/class-estimates
shard_classes=$work_dir/shard-classes
shard_plan=$work_dir/shard-plan
process_plan=$work_dir/process-plan

# Greedy longest-first: each class goes to the group with the least estimated time so far.
# Reads class estimate rows and prints them with the group's index in front.
assign_classes() {
    awk -F "$tab" -v group_count="$1" '
        BEGIN { for (i = 0; i < group_count; i++) loads[i] = 0 }
        {
            target = 0
            for (i = 1; i < group_count; i++)
                if (loads[i] < loads[target]) target = i
            loads[target] += $1
            printf "%d\t%s\n", target, $0
        }'
}

# Turns assign_classes rows into one row per group: index, estimated seconds, test cases, test filter.
summarize_groups() {
    awk -F "$tab" -v group_count="$1" '
        {
            loads[$1] += $2
            cases[$1] += $3
            # The trailing dot keeps one class filter from also matching a class whose name it prefixes.
            filters[$1] = filters[$1] (filters[$1] == "" ? "" : "|") "FullyQualifiedName~" $5 "."
        }
        END {
            for (i = 0; i < group_count; i++)
                printf "%d\t%.0f\t%d\t%s\n", i, loads[i], cases[i], filters[i]
        }'
}

# Runs one test process with its own temp folder and tags its output: run_process <index> <test filter>.
run_process() {
    process_dir=$work_dir/p$1
    mkdir -p "$process_dir/tmp"
    # The pipeline's status is the tag loop's (sh has no pipefail), so the test exit code goes through a file.
    {
        status=0
        # Per-test result lines (not ErrorsOnly): flake triage needs to reconstruct which tests ran,
        # in what order, before a failure — an errors-only log makes that unrecoverable afterwards.
        TMPDIR="$process_dir/tmp" "$dotnet_cmd" test "$test_dll" \
            --settings "$run_settings" \
            --filter "$2" \
            --logger "console;verbosity=normal" \
            -- RunConfiguration.TreatNoTestsAsError=true 2>&1 || status=$?
        echo "$status" > "$process_dir/status"
    } | while IFS= read -r line || [ -n "$line" ]; do
        # Printed as it arrives: refresh-e2e-durations.sh times the classes by these lines and tells processes apart by tag.
        printf '[p%d] %s\n' "$1" "$line"
    done
}

"$dotnet_cmd" test "$test_dll" \
    --list-tests \
    --verbosity quiet 2>&1 \
    | awk '/^    E2E\.Tests\./ { sub(/^    /, ""); sub(/\r$/, ""); print }' > "$test_list"

if [ ! -s "$test_list" ]; then
    echo "test discovery returned no E2E tests" >&2
    exit 1
fi

# Estimates each discovered class as its case count times its table average, longest first.
# Rows: estimate, cases, timed|default, class.
awk -F "$tab" -v default_seconds="$default_seconds" '
    FNR == NR {
        sub(/\r$/, "")
        if ($0 !~ /^#/ && NF >= 2) seconds_per_test[$1] = $2
        next
    }
    {
        test_name = $0
        sub(/\(.*/, "", test_name)
        class_name = test_name
        if (!sub(/\.[A-Za-z_][A-Za-z0-9_]*$/, "", class_name) || class_name !~ /^E2E\.Tests\./) {
            print "unable to determine test class: " $0 > "/dev/stderr"
            invalid = 1
            next
        }
        counts[class_name]++
    }
    END {
        if (invalid) exit 1
        for (class_name in counts) {
            known = class_name in seconds_per_test
            estimate = counts[class_name] * (known ? seconds_per_test[class_name] : default_seconds)
            printf "%.3f\t%d\t%s\t%s\n", estimate, counts[class_name], (known ? "timed" : "default"), class_name
        }
    }' "$durations" "$test_list" \
    | sort -t "$tab" -k1,1nr -k4,4 > "$class_estimates"

assign_classes "$shard_count" < "$class_estimates" > "$shard_classes"
summarize_groups "$shard_count" < "$shard_classes" > "$shard_plan"

# Every discovered case must match exactly one class filter across all shards.
awk -F "$tab" '
    FNR == NR {
        keys[$5 "."] = 1
        next
    }
    {
        test_name = $0
        sub(/\(.*/, "", test_name)
        matches = 0
        for (key in keys)
            if (index(test_name, key) > 0) matches++
        if (matches != 1) {
            print "test matches " matches " shard filters: " $0 > "/dev/stderr"
            invalid = 1
        }
    }
    END { if (invalid) exit 1 }' "$shard_classes" "$test_list"

timed_classes=$(awk -F "$tab" '$3 == "timed"' "$class_estimates" | wc -l | tr -d ' ')
default_classes=$(awk -F "$tab" '$3 == "default"' "$class_estimates" | wc -l | tr -d ' ')
echo "estimated E2E shard plan ($timed_classes timed classes, $default_classes at the ${default_seconds}s default):"
awk -F "$tab" '{ printf "  shard %d: ~%ss, %d test cases\n", $1, $2, $3 }' "$shard_plan"
if [ "$default_classes" -gt 0 ]; then
    echo "classes missing from $(basename "$durations"):"
    awk -F "$tab" '$3 == "default" { print "  " $4 }' "$class_estimates"
fi

IFS="$tab" read -r _ estimated_seconds assigned_case_count _ <<EOF
$(awk -F "$tab" -v i="$shard_index" '$1 == i' "$shard_plan")
EOF
if [ "$assigned_case_count" -eq 0 ]; then
    echo "shard $shard_index has no assigned E2E tests" >&2
    exit 1
fi

# Runner hardware varies, so a shard far off its estimate may just be on a slower CPU.
if [ -r /proc/cpuinfo ]; then
    echo "runner cpu: $(awk -F ': ' '/^model name/ { print $2; exit }' /proc/cpuinfo), $(grep -c '^processor' /proc/cpuinfo) cores"
fi

echo "running E2E shard $shard_index/$shard_count with $assigned_case_count discovered test cases (~${estimated_seconds}s estimated)"

# Splits this shard's classes over its test processes. cut drops the shard index, which leaves class estimate rows.
awk -F "$tab" -v i="$shard_index" '$1 == i' "$shard_classes" | cut -f2- \
    | assign_classes "$processes" | summarize_groups "$processes" > "$process_plan"

awk -F "$tab" '
    { printf "  process %d: ~%ss, %d test cases\n", $1, $2, $3 }
    $3 == 0 { print "process " $1 " has no assigned E2E tests" > "/dev/stderr"; invalid = 1 }
    END { if (invalid) exit 1 }' "$process_plan"

process_index=0
while [ "$process_index" -lt "$processes" ]; do
    process_filter=$(awk -F "$tab" -v i="$process_index" '$1 == i { print $4 }' "$process_plan")
    run_process "$process_index" "$process_filter" &
    process_index=$((process_index + 1))
done

wait

failed=0
process_index=0
while [ "$process_index" -lt "$processes" ]; do
    status=$(cat "$work_dir/p$process_index/status" 2>/dev/null || echo missing)
    if [ "$status" != 0 ]; then
        echo "E2E process $process_index failed, exit code $status" >&2
        failed=1
    fi
    process_index=$((process_index + 1))
done

elapsed_seconds=$(( $(date +%s) - start_seconds ))
echo "E2E shard $shard_index completed in ${elapsed_seconds}s"
exit "$failed"
