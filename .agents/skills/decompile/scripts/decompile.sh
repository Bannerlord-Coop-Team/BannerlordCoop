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
if [ ! -d "$ROOT" ] && command -v wslpath >/dev/null 2>&1; then ROOT=$(wslpath -u "$BANNERLORD_DIR"); fi
ROOT="${ROOT%/}"
SUB="bin/Win64_Shipping_Client"
[ -d "$ROOT/$SUB" ] || die "BANNERLORD_DIR=$BANNERLORD_DIR has no $SUB; point it at the Bannerlord install root"

# Core/campaign assemblies are in the top-level bin, module assemblies (SandBox, GauntletUI, DLCs) under Modules.
# The deployed co-op module is skipped because it ships copies of game DLLs, possibly from another game version.
shopt -s nullglob
dlls=("$ROOT/$SUB"/TaleWorlds.*.dll "$ROOT/$SUB"/SandBox*.dll)
refs=("$ROOT/$SUB")
for dir in "$ROOT"/Modules/*/"$SUB"; do
    case "$dir" in "$ROOT"/Modules/[Cc]oop*) continue ;; esac
    dlls+=("$dir"/*.dll)
    refs+=("$dir")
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
run_ilspy() {
    local file="$1" dll="$2" native="$ROOT" ref args=()
    shift 2
    [ -n "$ILSPY" ] || find_ilspy
    # ilspycmd is a Windows exe under WSL and needs Windows paths there.
    if command -v wslpath >/dev/null 2>&1; then native=$(wslpath -w "$ROOT"); fi
    # Without these folders, module types decompile with unresolved enums and extra casts.
    for ref in "${refs[@]}"; do args+=(-r "$native${ref#"$ROOT"}"); done
    [ -d "${file%/*}" ] || mkdir -p "${file%/*}"
    tmp="$file.$$.tmp"
    if ! "$ILSPY" "$native${dll#"$ROOT"}" "$@" "${args[@]}" 2>/dev/null > "$tmp" || [ ! -s "$tmp" ] || ! mv -f "$tmp" "$file"; then
        rm -f "$tmp"
    fi
    tmp=""
    [ -s "$file" ]
}

# Sets entry to the cache folder of dlls[$1], one per full path and date, and fills its type list when missing.
load_types() {
    entry="$CACHE_DIR/${dlls[$1]//[^A-Za-z0-9._-]/_}/${mtimes[$1]}"
    [ -s "$entry/types" ] || run_ilspy "$entry/types" "${dlls[$1]}" -l cise
}

if [ "$list_mode" = 1 ]; then
    lists=()
    for i in "${!dlls[@]}"; do
        if load_types "$i"; then lists[i]="$entry/types"; fi
    done
    [ ${#lists[@]} -gt 0 ] || die "ilspycmd could not list any DLL in $ROOT"
    # ilspycmd lists one FQN per line; nested types appear as Outer+Inner
    mapfile -t hits < <(grep -il -- "$1" "${lists[@]}")
    [ ${#hits[@]} -gt 0 ] || die "no type matching '$1'"
    for i in "${!lists[@]}"; do
        [[ " ${hits[*]} " == *" ${lists[i]} "* ]] || continue
        grep -i -- "$1" "${lists[i]}"
        echo "    <- ${dlls[i]#"$ROOT/"}"
    done
    exit 0
fi

# ilspycmd separates nested types with '+'
fqn="${1//\//+}"

# DLLs named after the type's namespace first, longest name first, then the rest in order.
order=()
prefix="$fqn"
while [[ "$prefix" == *[.+]* ]]; do
    prefix="${prefix%[.+]*}"
    for i in "${!dlls[@]}"; do
        if [ "${dlls[i]##*/}" = "$prefix.dll" ]; then order+=("$i"); fi
    done
done
for i in "${!dlls[@]}"; do
    [[ " ${order[*]-} " == *" $i "* ]] || order+=("$i")
done

owner=""
for i in "${order[@]}"; do
    load_types "$i" || continue
    IFS= read -r -d '' types < "$entry/types" || true
    if [[ "$types" == *" $fqn"[$'\r\n']* ]]; then
        owner="${dlls[i]}"
        break
    fi
done
if [ -z "$owner" ]; then
    echo "error: exact type '$1' not found; try: decompile.sh -l ${1##*[./+]}" >&2
    exit 1
fi

short="${1##*.}"
out="${2:-/tmp/${short//[\/+]/_}.cs}"
saved="$entry/$fqn.cs"
[ -s "$saved" ] || run_ilspy "$saved" "$owner" -t "$fqn" || die "ilspycmd failed for $1 in ${owner#"$ROOT/"}"
cp "$saved" "$out"
mapfile -t lines < "$out"
echo "$out (${#lines[@]} lines, from ${owner#"$ROOT/"})"
