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
# The shard's classes are split over this many test processes, each with its own copy of the test output and temp folder.
processes=${E2E_PROCESSES:-1}
test_list=$(mktemp)
class_estimates=$(mktemp)
assignments=$(mktemp)
process_plan=$(mktemp)
trap 'rm -f "$test_list" "$class_estimates" "$assignments" "$process_plan"' 0 1 2 3 15

"$dotnet_cmd" test "$test_dll" \
    --list-tests \
    --verbosity quiet 2>&1 \
    | awk '/^    E2E\.Tests\./ { sub(/^    /, ""); sub(/\r$/, ""); print }' > "$test_list"

if [ ! -s "$test_list" ]; then
    echo "test discovery returned no E2E tests" >&2
    exit 1
fi

# Estimates each discovered class as its case count times its table average, longest first.
awk -F "$(printf '\t')" -v default_seconds="$default_seconds" '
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
    | sort -t "$(printf '\t')" -k1,1nr -k4,4 > "$class_estimates"

# Greedy longest-first: each class goes to the shard with the least estimated time so far.
awk -F "$(printf '\t')" -v shard_count="$shard_count" '
    BEGIN {
        for (i = 0; i < shard_count; i++) {
            loads[i] = 0
            cases[i] = 0
        }
    }
    {
        target = 0
        for (i = 1; i < shard_count; i++) {
            if (loads[i] < loads[target])
                target = i
        }
        # The trailing dot keeps one class filter from also matching a class whose name it prefixes.
        if (filters[target] != "")
            filters[target] = filters[target] "|"
        filters[target] = filters[target] "FullyQualifiedName~" $4 "."
        loads[target] += $1
        cases[target] += $2
    }
    END {
        for (i = 0; i < shard_count; i++)
            printf "%d\t%.0f\t%d\t%s\n", i, loads[i], cases[i], filters[i]
    }' "$class_estimates" > "$assignments"

# Every discovered case must match exactly one class filter across all shards.
awk -F "$(printf '\t')" '
    FNR == NR {
        filter = $4
        gsub(/FullyQualifiedName~/, "", filter)
        class_count = split(filter, parts, "|")
        for (i = 1; i <= class_count; i++)
            if (parts[i] != "") keys[parts[i]] = 1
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
    END { if (invalid) exit 1 }' "$assignments" "$test_list"

timed_classes=$(awk -F "$(printf '\t')" '$3 == "timed"' "$class_estimates" | wc -l | tr -d ' ')
default_classes=$(awk -F "$(printf '\t')" '$3 == "default"' "$class_estimates" | wc -l | tr -d ' ')
echo "estimated E2E shard plan ($timed_classes timed classes, $default_classes at the ${default_seconds}s default):"
awk -F "$(printf '\t')" '{ printf "  shard %d: ~%ss, %d test cases\n", $1, $2, $3 }' "$assignments"
if [ "$default_classes" -gt 0 ]; then
    echo "classes missing from $(basename "$durations"):"
    awk -F "$(printf '\t')" '$3 == "default" { print "  " $4 }' "$class_estimates"
fi

assignment=$(awk -F "$(printf '\t')" -v shard_index="$shard_index" \
    '$1 == shard_index { print; found = 1 } END { if (!found) exit 1 }' "$assignments")
shard_filter=$(printf '%s\n' "$assignment" | cut -f4-)
if [ -z "$shard_filter" ]; then
    echo "shard $shard_index has no assigned E2E tests" >&2
    exit 1
fi

# Runner hardware varies, so a shard far off its estimate may just be on a slower CPU.
if [ -r /proc/cpuinfo ]; then
    echo "runner cpu: $(awk -F ': ' '/^model name/ { print $2; exit }' /proc/cpuinfo), $(grep -c '^processor' /proc/cpuinfo) cores"
fi

estimated_seconds=$(printf '%s\n' "$assignment" | cut -f2)
assigned_case_count=$(printf '%s\n' "$assignment" | cut -f3)
echo "running E2E shard $shard_index/$shard_count with $assigned_case_count discovered test cases (~${estimated_seconds}s estimated)"

# Greedy longest-first again, now over the shard's own classes.
awk -F "$(printf '\t')" -v filter="$shard_filter" -v processes="$processes" '
    BEGIN {
        gsub(/FullyQualifiedName~/, "", filter)
        class_count = split(filter, parts, "|")
        for (i = 1; i <= class_count; i++) wanted[parts[i]] = 1
        for (i = 0; i < processes; i++) {
            loads[i] = 0
            cases[i] = 0
        }
    }
    ($4 ".") in wanted {
        target = 0
        for (i = 1; i < processes; i++)
            if (loads[i] < loads[target]) target = i
        if (filters[target] != "") filters[target] = filters[target] "|"
        filters[target] = filters[target] "FullyQualifiedName~" $4 "."
        loads[target] += $1
        cases[target] += $2
    }
    END {
        for (i = 0; i < processes; i++)
            printf "%d\t%.0f\t%d\t%s\n", i, loads[i], cases[i], filters[i]
    }' "$class_estimates" > "$process_plan"

planned_case_count=$(awk -F "$(printf '\t')" '{ total += $3 } END { print total + 0 }' "$process_plan")
if [ "$planned_case_count" -ne "$assigned_case_count" ]; then
    echo "the processes cover $planned_case_count of $assigned_case_count test cases" >&2
    exit 1
fi

work_dir=$(mktemp -d)
output_dir=$(dirname "$test_dll")
cpu_before=$(head -n 1 /proc/stat)
tests_started=$(date +%s)
process_ids=
process_index=0
while [ "$process_index" -lt "$processes" ]; do
    # As deep as the original, because some tests walk up from their folder to the repository root.
    copy_root="$repo_root/source/E2E.Tests/bin-p$process_index/Release"
    process_dir="$work_dir/p$process_index"
    mkdir -p "$copy_root" "$process_dir/tmp"
    cp -R "$output_dir" "$copy_root/"
    process_dll="$copy_root/$(basename "$output_dir")/$(basename "$test_dll")"
    process_filter=$(awk -F "$(printf '\t')" -v i="$process_index" '$1 == i { print $4 }' "$process_plan")
    (
        status=0
        # Per-test result lines (not ErrorsOnly): flake triage needs to reconstruct which tests ran,
        # in what order, before a failure — an errors-only log makes that unrecoverable afterwards.
        TMPDIR="$process_dir/tmp" E2E_SETUP_TIMINGS="$process_dir/timings.tsv" \
            "$dotnet_cmd" test "$process_dll" \
            --settings "$run_settings" \
            --filter "$process_filter" \
            --logger "console;verbosity=normal" \
            -- RunConfiguration.TreatNoTestsAsError=true > "$process_dir/log" 2>&1 || status=$?
        echo "$(( $(date +%s) - tests_started ))" > "$process_dir/seconds"
        echo "$status" > "$process_dir/status"
    ) &
    process_ids="$process_ids $!"
    process_index=$((process_index + 1))
done
echo "started $processes test processes $(( $(date +%s) - start_seconds ))s after the shard"

# Samples the runner's free memory and every .NET process's peak until the tests are done.
(
    while [ ! -e "$work_dir/done" ]; do
        awk '/^MemTotal:/ { total = $2 } /^MemAvailable:/ { print total, $2 }' /proc/meminfo >> "$work_dir/memory"
        cat /proc/[0-9]*/status 2>/dev/null \
            | awk '/^Name:/ { name = $2 } /^Pid:/ { pid = $2 } /^VmHWM:/ && name ~ /dotnet|testhost/ { print pid, name, $2 }' \
            >> "$work_dir/peaks" || true
        sleep 2
    done
) &
sampler_id=$!

for process_id in $process_ids; do
    wait "$process_id" || true
done
cpu_after=$(head -n 1 /proc/stat)
touch "$work_dir/done"
wait "$sampler_id" || true

failed=0
process_index=0
while [ "$process_index" -lt "$processes" ]; do
    process_dir="$work_dir/p$process_index"
    status=$(cat "$process_dir/status" 2>/dev/null || echo missing)
    [ "$status" = 0 ] || failed=1
    echo "::group::E2E process $process_index, exit code $status"
    cat "$process_dir/log"
    echo "::endgroup::"
    process_index=$((process_index + 1))
done

process_index=0
while [ "$process_index" -lt "$processes" ]; do
    process_dir="$work_dir/p$process_index"
    awk -F "$(printf '\t')" -v i="$process_index" -v seconds="$(cat "$process_dir/seconds" 2>/dev/null || echo missing)" \
        -v status="$(cat "$process_dir/status" 2>/dev/null || echo missing)" \
        '$1 == i { printf "trial process %d: %d cases, estimated %ds, took %ss, exit code %s\n", i, $3, $2, seconds, status }' "$process_plan"
    process_index=$((process_index + 1))
done
awk 'NR == 1 { least = $2 } { total = $1; if ($2 < least) least = $2 }
    END { printf "trial memory: %.1f of %.1f GiB used at the peak, everything on the runner included\n", (total - least) / 1048576, total / 1048576 }' "$work_dir/memory"
awk '{ name[$1] = $2; if ($3 > peak[$1]) peak[$1] = $3 }
    END { for (pid in peak) if (peak[pid] > 204800) printf "trial memory: %s (pid %s) peaked at %.2f GiB\n", name[pid], pid, peak[pid] / 1048576 }' "$work_dir/peaks"
printf '%s\n%s\n' "$cpu_before" "$cpu_after" | awk '
    { idle[NR] = $5 + $6; steal[NR] = $9; total[NR] = 0; for (i = 2; i <= 9; i++) total[NR] += $i }
    END {
        span = total[2] - total[1]
        printf "trial cpu: %.0f%% busy, %.0f%% stolen, %.0f core seconds\n", 100 * (span - idle[2] + idle[1]) / span, 100 * (steal[2] - steal[1]) / span, (span - idle[2] + idle[1]) / 100
    }'
# The first call in a process also pays for patching and compiling, so it is kept apart from the rest.
cat "$work_dir"/p*/timings.tsv 2>/dev/null | awk -F "$(printf '\t')" '
    { calls[$1]++; total[$1] += $3 }
    $2 == 1 { first[$1] += $3; firsts[$1]++ }
    END {
        for (step in calls) {
            later = calls[step] - firsts[step]
            printf "trial timer: %s, %d calls, %.1fs in total, first call %.0f ms, later calls %.1f ms\n", step, calls[step], total[step] / 1000, first[step] / firsts[step], (later > 0 ? (total[step] - first[step]) / later : 0)
        }
    }' | sort

elapsed_seconds=$(( $(date +%s) - start_seconds ))
echo "E2E shard $shard_index completed in ${elapsed_seconds}s"
exit "$failed"
