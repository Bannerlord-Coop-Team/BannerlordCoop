#!/usr/bin/env bash
# Decompiles Bannerlord game types from the DLLs in the BANNERLORD_DIR game install.
#   decompile.sh <Full.Type.Name> [out.cs]   decompile a type to a scratch file
#   decompile.sh -l <pattern>                find a type name and its owning DLL
# Every process start is slow under Git Bash, so loops here only use bash builtins.
set -euo pipefail

die() { echo "error: $*" >&2; exit 1; }

list_mode=0
if [ "${1:-}" = "-l" ]; then
    list_mode=1
    shift
fi
[ $# -ge 1 ] || die "usage: decompile.sh [-l <pattern> | <Full.Type.Name> [out.cs]]"

[ -n "${BANNERLORD_DIR:-}" ] || die "BANNERLORD_DIR is not set; run runmefirst.cmd (Windows) or linux-only-runmefirst.sh, then restart the shell"
# Git Bash opens C:/... paths as they are, only WSL needs them converted.
ROOT="${BANNERLORD_DIR//\\//}"
if command -v wslpath >/dev/null 2>&1; then
    [ -d "$ROOT" ] || ROOT=$(wslpath -u "$BANNERLORD_DIR")
    NATIVE_ROOT=$(wslpath -w "${ROOT%/}")
else
    NATIVE_ROOT="${ROOT%/}"
fi
ROOT="${ROOT%/}"
SUB="bin/Win64_Shipping_Client"
[ -d "$ROOT/$SUB" ] || die "BANNERLORD_DIR=$BANNERLORD_DIR has no $SUB; point it at the Bannerlord install root"

# Core/campaign assemblies are in the top-level bin, module assemblies (SandBox, GauntletUI, DLCs) under Modules.
shopt -s nullglob
dlls=("$ROOT/$SUB"/TaleWorlds.*.dll "$ROOT/$SUB"/SandBox*.dll)
# Without module references, enums and casts can decompile incorrectly.
ref_args=(-r "$NATIVE_ROOT/$SUB")
# Mods can ship stale copies of game DLLs. ModuleType can span lines (NavalDLC).
official='<moduletype[[:space:]]+value[[:space:]]*=[[:space:]]*"official(optional)?"'
for manifest in "$ROOT"/Modules/*/SubModule.xml; do
    IFS= read -r -d '' xml < "$manifest" || true
    [[ ${xml,,} =~ $official ]] || continue
    dir="${manifest%/*}/$SUB"
    [ -d "$dir" ] || continue
    dlls+=("$dir"/*.dll)
    ref_args+=(-r "$NATIVE_ROOT${dir#"$ROOT"}")
done
[ ${#dlls[@]} -gt 0 ] || die "no DLLs found in $ROOT/$SUB"
mapfile -t mtimes < <(stat -c %Y "${dlls[@]}")

CACHE_DIR="$HOME/.cache/bannerlord-decompile"
ILSPY=""
tmp=""
trap '[ -z "$tmp" ] || rm -f "$tmp"' EXIT

# Sets ILSPY from PATH or the default dotnet global tools folder.
find_ilspy() {
    local c
    for c in ilspycmd ilspycmd.exe "$HOME/.dotnet/tools/ilspycmd" "$HOME/.dotnet/tools/ilspycmd.exe"; do
        if command -v "$c" >/dev/null 2>&1; then ILSPY="$c"; return 0; fi
    done
    # Git Bash can run a .cmd launcher by pathname even when command -v skips it.
    # Dotnet installs global tools under the Windows profile, which can differ from Git Bash's HOME.
    ILSPY="${USERPROFILE:-$HOME}/.dotnet/tools/ilspycmd.cmd"
    ILSPY="${ILSPY//\\//}"
    [ -f "$ILSPY" ] || die "ilspycmd not found; install it with: dotnet tool install -g ilspycmd"
}

# run_ilspy <cache file> <dll> <args...>: saves the output, or nothing when ilspycmd fails or prints nothing.
# Still succeeds when a parallel run already filled the cache file.
run_ilspy() {
    local file="$1" dll="$2"
    shift 2
    tmp="$file.$$.tmp"
    if "$ILSPY" "$NATIVE_ROOT${dll#"$ROOT"}" "$@" "${ref_args[@]}" > "$tmp" &&
        [ -s "$tmp" ] && mv -f "$tmp" "$file"; then
        tmp=""
        return 0
    fi
    rm -f "$tmp"
    tmp=""
    [ -s "$file" ]
}

# Sets entry to the cache folder of dlls[$1], one per full path and date, and fills its type list when missing.
load_types() {
    entry="$CACHE_DIR/${dlls[$1]//[^A-Za-z0-9._-]/_}/${mtimes[$1]}"
    [ -s "$entry/types" ] && return 0
    [ -n "$ILSPY" ] || find_ilspy
    [ -d "$entry" ] || mkdir -p "$entry" || die "cannot create cache folder $entry"
    run_ilspy "$entry/types" "${dlls[$1]}" -l cise 2>/dev/null
}

if [ "$list_mode" = 1 ]; then
    lists=()
    declare -A dll_of
    for i in "${!dlls[@]}"; do
        if load_types "$i"; then
            lists+=("$entry/types")
            dll_of["$entry/types"]="${dlls[i]}"
        fi
    done
    [ ${#lists[@]} -gt 0 ] || die "ilspycmd could not list any DLL in $ROOT"
    mapfile -t hits < <(grep -il -- "$1" "${lists[@]}")
    [ ${#hits[@]} -gt 0 ] || die "no type matching '$1'"
    for hit in "${hits[@]}"; do
        grep -i -- "$1" "$hit"
        echo "    <- ${dll_of[$hit]#"$ROOT/"}"
    done
    exit 0
fi

# -l prints "<Kind> <Full.Name>" (possibly CRLF), with Outer.Inner in 10.1 and Outer+Inner in 11.3.
# Dots always mean namespaces, so nested types need / or +: fqn is the Outer+Inner form -t takes, listed the dotted
# form 10.1 prints.
fqn="${1//\//+}"
listed="${fqn//+/.}"

# DLLs named after the type's namespace first, longest name first, then the rest in order.
order=()
declare -A seen
prefix="$fqn"
while [[ "$prefix" == *[.+]* ]]; do
    prefix="${prefix%[.+]*}"
    for i in "${!dlls[@]}"; do
        if [ "${dlls[i]##*/}" = "$prefix.dll" ]; then
            order+=("$i")
            seen[$i]=1
        fi
    done
done
for i in "${!dlls[@]}"; do
    [[ ${seen[$i]:-} ]] || order+=("$i")
done

owner=""
any_listed=0
for i in "${order[@]}"; do
    load_types "$i" || continue
    any_listed=1
    IFS= read -r -d '' types < "$entry/types" || true
    if [[ "$types" == *" $fqn"[$'\r\n']* || "$types" == *" $listed"[$'\r\n']* ]]; then
        owner="${dlls[i]}"
        owner_entry="$entry"
        break
    fi
done
[ "$any_listed" = 1 ] || die "ilspycmd could not list any DLL in $ROOT"
[ -n "$owner" ] || die "exact type '$1' not found; try: decompile.sh -l ${1##*[./+]}"

short="${1##*.}"
short="${short//[\/+]/_}"
out="${2:-/tmp/$short.cs}"
saved="$owner_entry/$fqn.cs"
if [ ! -s "$saved" ]; then
    [ -n "$ILSPY" ] || find_ilspy
    run_ilspy "$saved" "$owner" -t "$fqn" || die "ilspycmd failed for $1 in ${owner#"$ROOT/"}"
fi
cp "$saved" "$out"
mapfile -t lines < "$out"
echo "$out (${#lines[@]} lines, from ${owner#"$ROOT/"})"
