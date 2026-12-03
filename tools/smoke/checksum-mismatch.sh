#!/usr/bin/env bash
# Reproduce and clear "The checksum of the received data doesn't match."
#
# That message is not a missing package - the download succeeded. It means manifest.json promised one MD5
# and the asset served another, which is what happens to a server holding an older copy of the catalog
# after a tag is re-cut: same version number, same URL, different bytes.
#
# Phase 1 serves the real zip behind a wrong checksum and installs it: the failure and its activity-log
# row should look like the screenshot. Phase 2 writes the correct checksum over the same file, same
# version, same URL, and asks the question that decides what a person has to do: does Jellyfin notice,
# or does the catalog stay wrong until restart?
#
# Needs the jwr-cat test server up (tools/smoke/run.sh brings one up) and dist/ built.
set -euo pipefail
export MSYS_NO_PATHCONV=1
ROOT=$(cd "$(dirname "$0")" && pwd)
ROOTW=$(cd "$ROOT" && pwd -W 2>/dev/null || echo "$ROOT")
PUB="${PUB:-jwr-pub}"
ZIP="${ZIP:-dist/year-in-review_0.1.0.3.zip}"
VERSION="${VERSION:-0.1.0.9}"

docker rm -f "$PUB" >/dev/null 2>&1 || true
docker run -d --name "$PUB" --network jwr-net -v "$ROOTW:/src" -w /src/dist \
  python:3.12-slim python -m http.server 8000 >/dev/null
sleep 2

write_catalog() {
  docker run -i --rm -v "$ROOTW:/src" -w /src python:3.12-slim python - "$ZIP" "$VERSION" "$1" <<'PY'
import hashlib, json, pathlib, shutil, sys
zip_path, version, checksum = pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3]
out = pathlib.Path("dist/local-catalog")
shutil.copy(zip_path, out / f"year-in-review_{version}.zip")
catalog = [{
    "category": "General",
    "guid": "4d8b0b04-9e5c-477d-ae86-3c11ba93e217",
    "name": "Year in Review",
    "description": "checksum experiment",
    "overview": "checksum experiment",
    "owner": "experiment",
    "versions": [{
        "version": version,
        "changelog": "checksum experiment",
        "targetAbi": "12.4.0.0",
        "sourceUrl": f"http://jwr-pub:8000/local-catalog/year-in-review_{version}.zip",
        "checksum": checksum,
        "timestamp": "2026-12-03T00:00:00Z",
    }],
}]
(out / "manifest.json").write_text(json.dumps(catalog, indent=2) + "\n")
print(f"   serving checksum {checksum}")
PY
}

REAL=$(docker run -i --rm -v "$ROOTW:/src" -w /src python:3.12-slim \
  python -c "import hashlib,sys;print(hashlib.md5(open(sys.argv[1],'rb').read()).hexdigest())" "$ZIP")

echo "==> phase 1: catalog promises a checksum the zip does not have"
echo "    zip is      $REAL"
write_catalog "0123456789abcdef0123456789abcdef"
docker run -i --rm --network jwr-net -v "$ROOTW:/src" -w /src python:3.12-slim \
  python tools/smoke/catalog-probe.py add

echo
echo "==> phase 2: same version, same URL, checksum corrected in place (server untouched)"
echo "    zip is      $REAL"
write_catalog "$REAL"
docker run -i --rm --network jwr-net -v "$ROOTW:/src" -w /src python:3.12-slim \
  python tools/smoke/catalog-probe.py refetch
