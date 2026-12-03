#!/usr/bin/env python3
"""Refuse to publish a version number the live catalog already promises.

    tools/check-recut.py --url https://raw.githubusercontent.com/owner/repo/main/manifest.json --version 0.1.0.3
    tools/check-recut.py --manifest manifest.json --version 0.1.0.3

Why this exists: builds here are not reproducible. The same source compiled twice produces different
bytes, as it must - embedded metadata, different toolchain, different machine. So publishing version
0.1.0.3 twice means one URL answering with two different files, and the catalog carries a checksum for
whichever build was current when the entry was written.

A server that read the catalog before the second publish holds the first checksum. It downloads, gets
the second build's bytes, and refuses them: "The checksum of the received data doesn't match." Nothing
in that message names the release, the tag, or this repository, which is why it costs someone an hour.

Therefore: once a version has been advertised its number is spent. Delete the release and prune the entry
(tools/add-manifest-entry.py --drop, or the scheduled catalog-health job) and the number is free again.
While the entry stands, publishing over it is refused here, before the release job attaches anything.

If the live catalog cannot be read at all, this warns and allows the release. A network blip should not
stop a publish; a promise that is still standing should.
"""

from __future__ import annotations

import argparse
import json
import sys
import urllib.request
from pathlib import Path

USER_AGENT = "jellyfin-recut-check"


def advertised(url: str = "", manifest: Path | None = None) -> dict[str, str]:
    """Version -> promised checksum, from the live catalog file."""
    if url:
        request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
        with urllib.request.urlopen(request, timeout=30) as response:
            text = response.read().decode("utf-8")
    else:
        assert manifest is not None
        text = manifest.read_text(encoding="utf-8")
    catalog = json.loads(text)
    found: dict[str, str] = {}
    for package in catalog if isinstance(catalog, list) else []:
        for entry in package.get("versions") or []:
            version = entry.get("version")
            if version:
                found[version] = entry.get("checksum") or "?"
    return found


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    source = ap.add_mutually_exclusive_group(required=True)
    source.add_argument("--url", default="", help="the catalog address users have configured")
    source.add_argument("--manifest", type=Path, help="a local copy, for testing")
    ap.add_argument("--version", required=True, help="the version this build is about to publish")
    args = ap.parse_args()

    try:
        known = advertised(args.url, args.manifest)
    except Exception as exc:  # noqa: BLE001 - cannot prove anything either way
        print(
            f"::warning::could not read the live catalog ({exc}), so this release cannot be checked "
            f"against it. Confirm by hand that {args.version} has not been published before.",
            file=sys.stderr,
        )
        return 0

    if args.version not in known:
        others = ", ".join(sorted(known)) or "nothing yet"
        print(f"{args.version} has never been advertised. Clear to publish. (currently: {others})")
        return 0

    print(
        f"::error::{args.version} is already in the catalog with checksum {known[args.version]}. "
        f"Rebuilding it produces different bytes under the same URL, and every server that read the "
        f"catalog already holds the old checksum: their installs will fail with a checksum error.",
        file=sys.stderr,
    )
    print(
        "::error::Either bump the version (Directory.Build.props, meta.json, commit, tag the new "
        "commit), or retire the number first with tools/add-manifest-entry.py --drop "
        f"{args.version} and push that, then re-cut the tag.",
        file=sys.stderr,
    )
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
