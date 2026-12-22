#!/usr/bin/env bash
# Publishes a build of the plugin from this machine to a tenebris server, the way the Release workflow does from a
# GitHub release. See the README's "Publishing from your machine".
set -euo pipefail

usage() {
    cat <<'EOF'
Usage: scripts/publish.sh [--release] [--notes TEXT | --notes-file FILE] <tenebris URL>

Builds the plugin and publishes it to the tenebris server at <tenebris URL> (https://test.pfsear.ch, say), with
the release token in TENEBRIS_RELEASE_TOKEN.

By default it's a testing build, for those who turned on pfsear.ch's testing builds in Dalamud: numbered after the
server's latest release (0.1.0.1, 0.1.0.2...), whatever Tenebris.csproj says, with the commit as its notes.

  --release           Publish the version in Tenebris.csproj (0.2.0.0 is 0.2.0) as a release, for everyone.
  --notes TEXT        The notes: Dalamud's changelog and the downloads page show them.
  --notes-file FILE   The notes, from a file.
EOF
}

die() {
    echo "publish.sh: $*" >&2
    exit 1
}

release=0
notes=
notes_given=0
url=
while (($#)); do
    case $1 in
        --release) release=1 ;;
        --notes) (($# > 1)) || die "--notes needs the text"; notes=$2; notes_given=1; shift ;;
        --notes-file) (($# > 1)) || die "--notes-file needs a file"; notes=$(<"$2"); notes_given=1; shift ;;
        -h | --help) usage; exit 0 ;;
        -*) usage >&2; exit 2 ;;
        *) [[ -z $url ]] || die "one server at a time"; url=${1%/} ;;
    esac
    shift
done
[[ -n $url ]] || { usage >&2; exit 2; }
[[ -n ${TENEBRIS_RELEASE_TOKEN:-} ]] || die "set TENEBRIS_RELEASE_TOKEN to the release token of $url"

root=$(cd "$(dirname "$0")/.." && pwd)
project_version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Tenebris/Tenebris.csproj")
[[ $project_version =~ ^([0-9]+\.[0-9]+\.[0-9]+)\.0$ ]] || die "Tenebris.csproj's <Version> isn't major.minor.patch.0: $project_version"
project_release=${BASH_REMATCH[1]}

api() {
    curl -sS --fail-with-body -H "Authorization: Bearer $TENEBRIS_RELEASE_TOKEN" "$@"
}

published=$(api "$url/api/plugin-releases") || die "couldn't list what $url has published: $published"

if ((release)); then
    version=$project_release
    assembly_version=$project_version
    testing=0
    if jq -e --arg v "$version" 'any(.[]; .version == $v)' <<<"$published" >/dev/null; then
        die "$url already has $version: bump <Version> in Tenebris.csproj"
    fi
else
    # The server lists the highest version first, so the first release is the latest
    base=$(jq -r '[.[] | select(.testing | not) | .version][0] // empty' <<<"$published")
    if [[ -z $base ]]; then
        base=$project_release
        echo "$url has no release yet: numbering after $base, and only testers will see it." >&2
    fi
    last=$(jq -r --arg base "$base." '[.[] | select(.testing and (.version | startswith($base))) | .version | ltrimstr($base) | tonumber] | max // 0' <<<"$published")
    version=$base.$((last + 1))
    assembly_version=$version
    testing=1
    if ((!notes_given)); then
        notes="Testing build of $(git -C "$root" rev-parse --short HEAD): $(git -C "$root" log -1 --format=%s)"
        git -C "$root" diff --quiet HEAD || notes+=" (with uncommitted changes)"
    fi
fi

# A build of its own, so the bin/ folders Dalamud loads dev builds from stay as they are
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT
echo "Building $version..." >&2
dotnet build "$root/Tenebris/Tenebris.csproj" -c Release -nologo -v:q -p:Version="$assembly_version" -p:OutputPath="$out/bin/" >&2
zip=$out/bin/PfSearchCompanion/latest.zip
[[ -f $zip ]] || die "the build made no $zip"
unzip -p "$zip" PfSearchCompanion.json >"$out/manifest.json"
built=$(jq -r .AssemblyVersion "$out/manifest.json")
[[ $built == "$assembly_version" ]] || die "the build's manifest says $built, not $assembly_version"

echo "Publishing $version to $url..." >&2
response=$(api -X POST "$url/api/plugin-releases" \
    --form-string "version=$version" \
    --form-string "testing=$testing" \
    --form-string "notes=$notes" \
    --form "manifest=<$out/manifest.json" \
    --form "package=@$zip;type=application/zip") || die "$url refused it: $response"

if ((testing)); then
    echo "Published testing build $version: Dalamud offers it to those who turned on pfsear.ch's testing builds."
else
    echo "Published $version: Dalamud updates everyone to it."
fi
jq -r .url <<<"$response"
