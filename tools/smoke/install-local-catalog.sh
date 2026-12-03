#!/usr/bin/env bash
# Install the plugin into a running Jellyfin from a locally built zip, with no GitHub in the loop.
#
# This is the check the release-based smoke test cannot make: it proves that a Jellyfin server will take
# the artifact build.sh produces - add the catalog, list the plugin, download it, verify the checksum,
# unpack it, load the assembly, serve the settings page - without depending on a release existing, or on
# a tag surviving long enough to install from.
#
# Needs: Docker, a Jellyfin reachable on the given network (tools/smoke brings one up), and dist/ built.
#
#   ./tools/smoke/install-local-catalog.sh                       # jwr-cat on the default network
#   BASE=http://jellyfin:8096 USER=admin ./tools/smoke/install-local-catalog.sh
#
# The catalog is served over plain HTTP from a throwaway container on that network, so this only ever
# runs against a test server - a real one would be adding an unencrypted repository.
set -euo pipefail
export MSYS_NO_PATHCONV=1

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
# Docker on Windows wants a Windows-shaped path in -v, Git Bash hands out POSIX ones.
ROOTW=$(cd "$ROOT" && pwd -W 2>/dev/null || echo "$ROOT")
BASE="${BASE:-http://jwr-cat:8096}"
# Not USERNAME: Git Bash already exports USERNAME as the Windows logon, which would be sent to Jellyfin
# as the user to sign in as.
JELLY_USER="${JELLY_USER:-root}"
PASSWORD="${PASSWORD:-Sm0keTest!2026}"
NETWORK="${NETWORK:-jwr-net}"
PUBLISHER="${PUBLISHER:-jwr-pub}"

# Same precedence the build uses: VersionPrefix when the file splits it, Version when it does not.
VERSION="$(grep -oE '<(VersionPrefix|Version)>[^<]+' "$ROOT/Directory.Build.props" | head -1 | sed 's/.*>//')"
[ -n "$VERSION" ] || { echo "cannot read a version out of $ROOT/Directory.Build.props" >&2; exit 1; }
ZIP="${ZIP:-$ROOT/dist/year-in-review_${VERSION}.zip}"
[ -f "$ZIP" ] || { echo "no $ZIP - run ./build.sh first" >&2; exit 1; }

echo "==> staging a catalog around $ZIP"
docker run -i --rm -v "$ROOTW:/src" -w /src python:3.12-slim python - "$VERSION" "$PUBLISHER" <<'PY'
"""Write dist/local-catalog/{manifest.json,<zip>} from the built package.

Same shape the published catalog has, except sourceUrl points at the local HTTP server. The checksum is
computed over the bytes that server is about to hand out, since Jellyfin compares it before installing.
"""
import hashlib, json, pathlib, sys, zipfile

version, publisher = sys.argv[1], sys.argv[2]
src = pathlib.Path(f"dist/year-in-review_{version}.zip")
out = pathlib.Path("dist/local-catalog")
out.mkdir(parents=True, exist_ok=True)
data = src.read_bytes()
with zipfile.ZipFile(src) as archive:
    name = sorted((n for n in archive.namelist() if n.lower().endswith("meta.json")), key=len)[0]
    meta = json.loads(archive.read(name).decode("utf-8"))

package = {
    "category": meta.get("category", "General"),
    "guid": meta["guid"],
    "name": meta["name"],
    "description": meta.get("description", ""),
    "overview": meta.get("overview", ""),
    "owner": meta.get("owner", ""),
    "versions": [
        {
            "version": meta["version"],
            "changelog": "locally built package",
            "targetAbi": meta["targetAbi"],
            "sourceUrl": f"http://{publisher}:8000/{src.name}",
            "checksum": hashlib.md5(data).hexdigest(),
            "timestamp": "2026-01-01T00:00:00Z",
        }
    ],
}
(out / src.name).write_bytes(data)
(out / "manifest.json").write_text(json.dumps([package], indent=2) + "\n", encoding="utf-8")
print(f"  {meta['name']} {meta['version']} abi {meta['targetAbi']} checksum {package['versions'][0]['checksum']}")
PY

echo "==> serving it on the $NETWORK network"
docker rm -f "$PUBLISHER" >/dev/null 2>&1 || true
docker run -d --name "$PUBLISHER" --network "$NETWORK" \
  -v "$ROOTW/dist/local-catalog:/srv:ro" -w /srv python:3.12-slim python -m http.server 8000 >/dev/null
trap 'docker rm -f "$PUBLISHER" >/dev/null 2>&1 || true' EXIT

echo "==> installing from http://$PUBLISHER:8000/manifest.json into $BASE"
# Values cross into the container as environment and are expanded by its own shell. Interpolating them
# into sh -c means the quotes arrive as part of the argument, and the server then rejects a user named
# 'root' with the quotes in it.
docker run --rm --network "$NETWORK" \
  -v "$ROOTW/tools:/t:ro" \
  -e JBASE="$BASE" -e JUSER="$JELLY_USER" -e JPASS="$PASSWORD" \
  -e JURL="http://$PUBLISHER:8000/manifest.json" -e JVER="$VERSION" \
  ${RESTART:+-e JRESTART=--restart} \
  python:3.12-slim sh -c '
    cp -r /t /tmp/t &&
    python3 /tmp/t/smoke/install-from-catalog.py \
      --base "$JBASE" --user "$JUSER" --password "$JPASS" \
      --url "$JURL" --expect-above "$JVER" ${JRESTART:-}'


echo
echo "PASS: the plugin installs from this repository's own catalog format - catalog, checksum, unpack,"
echo "      assembly load, and settings page - with nothing hosted outside this machine."
