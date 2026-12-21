#!/usr/bin/env bash
# Builds the plugin and packages the release zip for Jellyfin's plugin installer (Linux and macOS).
#
# Usage: scripts/package-plugin.sh [options]
#
#   --local              Build with the local .NET 10 SDK (dotnet on PATH).
#   --docker             Build in the .NET SDK Docker image, even if a local SDK is installed.
#   --image IMAGE        SDK image for --docker (default: mcr.microsoft.com/dotnet/sdk:10.0,
#                        or $DOTNET_SDK_IMAGE).
#   --test               Run the unit tests in tests/ before packaging; stop if any fails.
#   --repo OWNER/NAME    GitHub repository whose release hosts the zip (default: REPOSITORY in
#                        scripts/plugin-metadata.conf). Only used for the sourceUrl of the manifest entry.
#   --changelog TEXT     Changelog for meta.json and the manifest entry (default: the CHANGELOG.md
#                        section whose heading contains the version).
#   --allow-published    Build even if manifest.json already lists this version. For local tests only:
#                        never upload that zip, its MD5 will not match the published one.
#   -h, --help           Show this help.
#
# Without --local or --docker the script uses a local .NET 10 SDK when there is one, otherwise Docker.
# Docker builds cache NuGet packages in $NUGET_PACKAGES (default: ~/.nuget/packages).
#
# The plugin is always built fresh, so the zip can never hold an old DLL. Output in dist/:
#   <ZIP_PREFIX>_<version>.zip        Jellyfin.Plugin.StreamUI.dll, meta.json, LICENSE, THIRD_PARTY_LICENSES.md
#   manifest-entry_<version>.json     the "versions" entry for manifest.json, with the zip's MD5 checksum
# The repository's manifest.json is never modified. Release steps: docs/RELEASING.md.

set -euo pipefail

die() { printf 'package-plugin: error: %s\n' "$*" >&2; exit 1; }
warn() { printf 'package-plugin: warning: %s\n' "$*" >&2; }

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$script_dir/.." && pwd)

mode=auto
image=${DOTNET_SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
run_tests=0
allow_published=0
repo=
changelog=
changelog_given=0

need_value() { [ $# -ge 2 ] && [ -n "$2" ] || die "$1 needs a value (see --help)"; }

while [ $# -gt 0 ]; do
    case $1 in
        --local) mode=local ;;
        --docker) mode=docker ;;
        --image) need_value "$@"; image=$2; shift ;;
        --image=*) image=${1#*=} ;;
        --test) run_tests=1 ;;
        --allow-published) allow_published=1 ;;
        --repo) need_value "$@"; repo=$2; shift ;;
        --repo=*) repo=${1#*=} ;;
        --changelog) need_value "$@"; changelog=$2; changelog_given=1; shift ;;
        --changelog=*) changelog=${1#*=}; changelog_given=1 ;;
        -h | --help) sed -n '2,/^$/p' "$0" | sed -e 's/^# \{0,1\}//'; exit 0 ;;
        *) die "unknown option: $1 (see --help)" ;;
    esac
    shift
done

# --- Metadata --------------------------------------------------------------------------------------------

meta_file="$script_dir/plugin-metadata.conf"
[ -f "$meta_file" ] || die "missing $meta_file"

# Prints the value of KEY from plugin-metadata.conf. The file is parsed, never executed.
meta() {
    local line
    while IFS= read -r line || [ -n "$line" ]; do
        line=${line%$'\r'}
        case $line in
            "$1="*) printf '%s' "${line#*=}"; return 0 ;;
        esac
    done < "$meta_file"
    die "$1 is missing in $meta_file"
}

guid=$(meta GUID)
name=$(meta NAME)
owner=$(meta OWNER)
category=$(meta CATEGORY)
overview=$(meta OVERVIEW)
description=$(meta DESCRIPTION)
zip_prefix=$(meta ZIP_PREFIX)
[ -n "$repo" ] || repo=$(meta REPOSITORY)

repo_re='^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$'
[[ $repo =~ $repo_re ]] || die "repository must look like owner/name, got: $repo"

plugin_cs="$root/Jellyfin.Plugin.StreamUI/Plugin.cs"
grep -q -F "\"$guid\"" "$plugin_cs" || die "GUID $guid in plugin-metadata.conf is not the one in Plugin.cs"
grep -q -F "\"$name\"" "$plugin_cs" || die "NAME \"$name\" in plugin-metadata.conf is not the one in Plugin.cs"

csproj_rel=Jellyfin.Plugin.StreamUI/Jellyfin.Plugin.StreamUI.csproj
csproj="$root/$csproj_rel"
[ -f "$csproj" ] || die "missing $csproj"

version=$(sed -n '/<Version>/{s|.*<Version>[[:space:]]*\([^<[:space:]]*\)[[:space:]]*</Version>.*|\1|p;q;}' "$csproj")
version_re='^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$'
[[ $version =~ $version_re ]] || die "<Version> in $csproj_rel must have four parts (like 2.1.0.0), got: '$version'"

jellyfin_version=$(sed -n '/Include="Jellyfin.Controller"/{s|.*Version="\([^"]*\)".*|\1|p;q;}' "$csproj")
case $jellyfin_version in
    *.*.*.*) target_abi=$jellyfin_version ;;
    *.*.*) target_abi="$jellyfin_version.0" ;;
    *) die "could not read the Jellyfin.Controller package version from $csproj_rel" ;;
esac
[[ $target_abi =~ $version_re ]] || die "unexpected Jellyfin.Controller version: '$jellyfin_version'"

manifest="$root/manifest.json"
if [ -f "$manifest" ]; then
    grep -q -F "$guid" "$manifest" || die "manifest.json does not list GUID $guid"
    if grep -q -E "\"version\"[[:space:]]*:[[:space:]]*\"${version//./\\.}\"" "$manifest"; then
        [ "$allow_published" -eq 1 ] || die "manifest.json already lists $version. Bump <Version> in the" \
            "csproj for a new release (or use --allow-published for a local test)."
        warn "$version is already published. Do not upload this zip."
    fi
fi

# Prints the body of the CHANGELOG.md section whose heading contains the version as a whole token
# (so 2.1.0.0 does not match 12.1.0.0), up to the next heading of the same or a higher level.
changelog_section() {
    local file="$root/CHANGELOG.md"
    [ -f "$file" ] || return 0
    awk -v ver="$1" '
        function level(s,   n) { n = 0; while (substr(s, n + 1, 1) == "#") n++; return n }
        function has_version(s,   i, before, after) {
            while ((i = index(s, ver)) > 0) {
                before = i > 1 ? substr(s, i - 1, 1) : ""
                after = substr(s, i + length(ver), 1)
                if (before !~ /[0-9.]/ && after !~ /[0-9.]/) return 1
                s = substr(s, i + length(ver))
            }
            return 0
        }
        { sub(/\r$/, "") }
        /^#+[ \t]/ {
            if (found && level($0) <= found_level) exit
            if (!found) { if (has_version($0)) { found = 1; found_level = level($0) } next }
        }
        found { lines[++n] = $0; if ($0 ~ /[^ \t]/) { if (!first) first = n; last = n } }
        END { if (first) for (i = first; i <= last; i++) print lines[i] }
    ' "$file"
}

if [ "$changelog_given" -eq 0 ]; then
    changelog=$(changelog_section "$version")
    if [ -z "$changelog" ]; then
        changelog="See https://github.com/$repo/releases/tag/v$version"
        warn "no CHANGELOG.md section for $version; using: $changelog"
    fi
fi

# JSON string escaping: backslash, quote, tab, CR, LF; other control characters are dropped.
json_escape() {
    local s
    s=$(printf '%s' "$1" | LC_ALL=C tr -d '\000-\010\013\014\016-\037')
    s=${s//\\/\\\\}
    s=${s//\"/\\\"}
    s=${s//$'\t'/\\t}
    s=${s//$'\r'/\\r}
    s=${s//$'\n'/\\n}
    printf '%s' "$s"
}

# --- Build -----------------------------------------------------------------------------------------------

if [ "$mode" = auto ]; then
    if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
        mode=local
    elif command -v docker >/dev/null 2>&1; then
        mode=docker
    else
        die "need the .NET 10 SDK (dotnet) or Docker"
    fi
fi

docker_args=()
if [ "$mode" = docker ]; then
    command -v docker >/dev/null 2>&1 || die "docker not found"
    nuget_cache=${NUGET_PACKAGES:-$HOME/.nuget/packages}
    mkdir -p -- "$nuget_cache"
    nuget_cache=$(cd "$nuget_cache" && pwd)
    docker_args=(--rm -u "$(id -u):$(id -g)"
        -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK=true
        -e NUGET_PACKAGES=/nuget -v "$nuget_cache:/nuget" -v "$root:/src" -w /src)
    # In a git worktree .git is a file that points into the main repository; mount that (read-only) at
    # the same path so the SDK can still read the commit it stamps into the assembly.
    if [ -f "$root/.git" ] && command -v git >/dev/null 2>&1; then
        common=$(git -C "$root" rev-parse --git-common-dir 2>/dev/null || true)
        if [ -n "$common" ]; then
            case $common in /*) ;; *) common="$root/$common" ;; esac
            common=$(cd "$common" && pwd)
            docker_args+=(-v "$common:$common:ro")
        fi
    fi
elif ! command -v dotnet >/dev/null 2>&1; then
    die "dotnet not found (install the .NET 10 SDK or use --docker)"
fi

# Runs dotnet in the repository root, locally or in the SDK container. Paths must be relative to the root.
run_dotnet() {
    if [ "$mode" = docker ]; then
        docker run "${docker_args[@]}" "$image" dotnet "$@"
    else
        (cd "$root" && dotnet "$@")
    fi
}

if command -v git >/dev/null 2>&1 && [ -n "$(git -C "$root" status --porcelain 2>/dev/null)" ]; then
    warn "the working tree has uncommitted changes; they will be in the zip"
fi

dist_dir="$root/dist"
build_rel=dist/.build
build_dir="$root/$build_rel"
stage_dir="$dist_dir/.stage"
zip_name="${zip_prefix}_${version}.zip"
zip_path="$dist_dir/$zip_name"
entry_path="$dist_dir/manifest-entry_${version}.json"

cleanup() { rm -rf -- "$build_dir" "$stage_dir"; }
trap cleanup EXIT
mkdir -p -- "$dist_dir"
cleanup
rm -f -- "$zip_path" "$entry_path"
[ ! -e "$zip_path" ] || die "could not remove the old $zip_path"

if [ "$run_tests" -eq 1 ]; then
    echo "Running tests ($mode)..."
    run_dotnet test tests/Jellyfin.Plugin.StreamUI.Tests/Jellyfin.Plugin.StreamUI.Tests.csproj -c Release --nologo \
        || die "tests failed"
fi

echo "Building $name $version ($mode)..."
# --no-incremental: obj/ may hold a DLL from an earlier build with other settings, so always compile again.
# ContinuousIntegrationBuild maps source paths to /_/ so the DLL does not carry the build machine's paths.
run_dotnet build "$csproj_rel" -c Release -o "$build_rel" --nologo --no-incremental -p:ContinuousIntegrationBuild=true \
    || die "build failed"

dll="$build_dir/Jellyfin.Plugin.StreamUI.dll"
deps="$build_dir/Jellyfin.Plugin.StreamUI.deps.json"
[ -f "$dll" ] || die "the build did not produce $dll"
grep -q -F "\"Jellyfin.Plugin.StreamUI/$version\"" "$deps" 2>/dev/null \
    || die "the built DLL is not version $version (check $deps)"
# In Docker the sources are at /src, so look for both that and the real folder
for dir in "$root" /src/Jellyfin.Plugin.StreamUI; do
    ! LC_ALL=C grep -q -a -F "$dir" "$dll" || die "the DLL contains the build folder path ($dir)"
done

# --- Package ---------------------------------------------------------------------------------------------

for f in LICENSE THIRD_PARTY_LICENSES.md; do
    [ -f "$root/$f" ] || die "missing $f"
done

mkdir -p -- "$stage_dir"
cp -- "$dll" "$stage_dir/Jellyfin.Plugin.StreamUI.dll"
cp -- "$root/LICENSE" "$stage_dir/LICENSE"
cp -- "$root/THIRD_PARTY_LICENSES.md" "$stage_dir/THIRD_PARTY_LICENSES.md"

timestamp=$(date -u +%Y-%m-%dT%H:%M:%SZ)
cat > "$stage_dir/meta.json" <<EOF
{
  "guid": "$(json_escape "$guid")",
  "name": "$(json_escape "$name")",
  "description": "$(json_escape "$description")",
  "overview": "$(json_escape "$overview")",
  "owner": "$(json_escape "$owner")",
  "category": "$(json_escape "$category")",
  "version": "$version",
  "changelog": "$(json_escape "$changelog")",
  "targetAbi": "$target_abi",
  "timestamp": "$timestamp"
}
EOF

zip_entries="Jellyfin.Plugin.StreamUI.dll meta.json LICENSE THIRD_PARTY_LICENSES.md"

# shellcheck disable=SC2086 # zip_entries is a fixed list of names without spaces
if command -v zip >/dev/null 2>&1; then
    (cd "$stage_dir" && zip -q -X -D "$zip_path" $zip_entries) || die "zip failed"
elif command -v bsdtar >/dev/null 2>&1; then
    (cd "$stage_dir" && bsdtar -a -cf "$zip_path" $zip_entries) || die "bsdtar failed"
elif command -v python3 >/dev/null 2>&1; then
    (cd "$stage_dir" && python3 -I -m zipfile -c "$zip_path" $zip_entries) || die "python3 zipfile failed"
elif command -v pwsh >/dev/null 2>&1; then
    # The .NET SDK images have PowerShell but none of the tools above
    STAGE_DIR=$stage_dir ZIP_PATH=$zip_path ZIP_ENTRIES=$zip_entries pwsh -NoLogo -NoProfile -NonInteractive -Command '
        $ErrorActionPreference = "Stop"
        $files = $env:ZIP_ENTRIES -split " " | ForEach-Object { Join-Path $env:STAGE_DIR $_ }
        Compress-Archive -LiteralPath $files -DestinationPath $env:ZIP_PATH -CompressionLevel Optimal' \
        || die "Compress-Archive failed"
else
    die "need zip, bsdtar, python3 or pwsh to write the zip"
fi
[ -s "$zip_path" ] || die "no zip was written"

list_zip() {
    if command -v unzip >/dev/null 2>&1; then
        unzip -Z1 "$1"
    elif command -v python3 >/dev/null 2>&1; then
        python3 -I -c 'import sys, zipfile; print("\n".join(zipfile.ZipFile(sys.argv[1]).namelist()))' "$1"
    elif command -v pwsh >/dev/null 2>&1; then
        ZIP_PATH=$1 pwsh -NoLogo -NoProfile -NonInteractive -Command '
            $ErrorActionPreference = "Stop"
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip = [System.IO.Compression.ZipFile]::OpenRead($env:ZIP_PATH)
            try { $zip.Entries | ForEach-Object { $_.FullName } } finally { $zip.Dispose() }'
    else
        return 1
    fi
}
listed=$(list_zip "$zip_path") || die "could not read the zip back to check it (needs unzip, python3 or pwsh)"
expected=$(printf '%s\n' $zip_entries | LC_ALL=C sort)
[ "$(printf '%s\n' "$listed" | tr -d '\r' | LC_ALL=C sort)" = "$expected" ] \
    || die "unexpected zip contents: $(printf '%s ' $listed)"

if command -v md5sum >/dev/null 2>&1; then
    md5=$(md5sum "$zip_path" | cut -d ' ' -f 1)
elif command -v md5 >/dev/null 2>&1; then
    md5=$(md5 -q "$zip_path")
else
    md5=$(openssl dgst -md5 -r "$zip_path" | cut -d ' ' -f 1)
fi
md5_re='^[0-9a-f]{32}$'
[[ $md5 =~ $md5_re ]] || die "could not compute the MD5 of $zip_path"

cat > "$entry_path" <<EOF
{
  "version": "$version",
  "changelog": "$(json_escape "$changelog")",
  "targetAbi": "$target_abi",
  "sourceUrl": "https://github.com/$repo/releases/download/v$version/$zip_name",
  "checksum": "$md5",
  "timestamp": "$timestamp"
}
EOF

echo
echo "Packaged $name $version (targetAbi $target_abi)"
echo "  zip:            dist/$zip_name"
echo "  MD5:            $md5"
echo "  manifest entry: dist/$(basename "$entry_path")"
echo "Next: upload the zip to the GitHub release v$version of $repo, then add the entry at the top of"
echo "\"versions\" in manifest.json and commit it (docs/RELEASING.md)."
