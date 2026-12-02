#!/usr/bin/env bash
# Stamp the packaged meta.json with the values that only a release knows: the version that was built,
# the moment it was built, and the changelog the catalog will show.
#
#   tools/stamp-meta.sh <staging-dir> <version> [changelog]
#
# The version has to be stamped rather than kept in the repository file: the catalog reads the version
# out of the meta.json *inside the zip*, so a zip that still says 0.1.0.0 gets advertised as 0.1.0.0 no
# matter what the tag or the assembly said. jprm additionally refuses to build a catalog at all when
# "changelog" is missing, so this writes it too.
set -euo pipefail

if [ $# -lt 2 ]; then
    echo "usage: $0 <staging-dir> <version> [changelog]" >&2
    exit 2
fi

stage=$1
version=$2
changelog=${3:-Release $2.}
meta="$stage/meta.json"

if [ ! -f "$meta" ]; then
    echo "no meta.json in $stage" >&2
    exit 1
fi

# Kept as sed rather than jq or python: this runs inside the dotnet SDK container, which has neither.
escape() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | tr -d '\n' | tr -d '\r'; }

tmp=$(mktemp)
sed \
    -e "s#\"version\": *\"[^\"]*\"#\"version\": \"$(escape "$version")\"#" \
    -e "s#\"timestamp\": *\"[^\"]*\"#\"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"#" \
    -e "s#\"changelog\": *\"[^\"]*\"#\"changelog\": \"$(escape "$changelog")\"#" \
    "$meta" >"$tmp"
mv "$tmp" "$meta"

# A meta.json written by hand can be missing the key entirely, and sed above only replaces what is there.
grep -q '"changelog"' "$meta" || {
    echo "meta.json has no \"changelog\" field; add one (jprm needs it to build a catalog)" >&2
    exit 1
}

# Fail here rather than in a published catalog four steps later.
if ! grep -q "\"version\": \"$version\"" "$meta"; then
    echo "version did not land in meta.json - check its formatting" >&2
    exit 1
fi

# Parse the JSON if a real interpreter is around. On Windows "python3" often exists as a store stub
# that only prints an advertisement, so probe it by running code rather than trusting command -v.
checked=no
for candidate in python3 python; do
    if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import json' >/dev/null 2>&1; then
        # set -e: a file that does not parse stops the build here, not in a published catalog.
        "$candidate" -c 'import json,sys; json.load(open(sys.argv[1], encoding="utf-8"))' "$meta"
        checked=yes
        break
    fi
done

echo "stamped meta.json: $(grep -o '"version": *"[^"]*"' "$meta")"$(
    [ "$checked" = yes ] && echo ' (parses as JSON)' || echo ' (no python available, skipped the JSON parse check)')
