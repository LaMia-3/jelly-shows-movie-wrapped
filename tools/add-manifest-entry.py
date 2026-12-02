#!/usr/bin/env python3
"""Add one release to manifest.json, the plugin catalog a Jellyfin admin adds to their server.

    tools/add-manifest-entry.py --manifest manifest.json --zip dist/year-in-review_0.1.0.0.zip \
        --repo LaMia-3/jelly-shows-movie-wrapped --tag v0.1.0.0 [--changelog "..."] [--image-url URL]

The catalog is a committed file, not a build output: one JSON array holding one plugin object whose
"versions" list grows by one entry per release. Jellyfin reads the whole list, offers the newest entry
whose targetAbi it can run, and after downloading a zip compares its MD5 against the entry's checksum.
That makes two properties worth dying on, and the guards below exist for them:

  * the checksum has to be the MD5 of the exact bytes at sourceUrl, and
  * a published entry is a promise to every server already polling this file, so entries are only ever
    added, never rewritten.

Everything identifying the plugin is read out of the meta.json inside the zip, because that is the file
Jellyfin itself reads once the package is unpacked. Trusting the repository's copy instead is how a
catalog ends up advertising a version the assembly disagrees with.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path

CHECKSUM = re.compile(r"^[0-9a-f]{32}$")
# Fields Jellyfin needs per release; a missing one is a plugin that silently never offers an update.
ENTRY_FIELDS = ("version", "changelog", "targetAbi", "sourceUrl", "checksum", "timestamp")
# Fields of the plugin object itself. imageUrl is optional and only kept when already present.
PLUGIN_FIELDS = ("guid", "name", "description", "overview", "owner", "category")


def fail(message: str) -> None:
    print(f"::error::{message}", file=sys.stderr)
    raise SystemExit(1)


def version_key(text: str) -> tuple[int, ...]:
    parts = text.split(".")
    if not all(p.isdigit() for p in parts):
        fail(f"version {text!r} is not dotted digits; Jellyfin and this script both sort on that")
    return tuple(int(p) for p in parts)


def read_meta(zip_path: Path) -> dict:
    with zipfile.ZipFile(zip_path) as archive:
        names = [n for n in archive.namelist() if n.lower().endswith("meta.json")]
        if not names:
            fail(f"{zip_path} has no meta.json; Jellyfin cannot identify an unnamed plugin")
        # A zip of a plugin folder holds meta.json at the root; tolerate a single wrapper directory.
        return json.loads(archive.read(sorted(names, key=len)[0]).decode("utf-8"))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--manifest", required=True, type=Path)
    ap.add_argument("--zip", required=True, type=Path, help="the package exactly as it was uploaded")
    ap.add_argument("--repo", required=True, help="owner/name, as GitHub spells it")
    ap.add_argument("--tag", required=True, help="the tag being released, e.g. v0.1.0.0")
    ap.add_argument("--changelog", default="", help="defaults to the changelog stamped in the zip")
    ap.add_argument("--image-url", default="", help="sets imageUrl; omitted when the file has none")
    ap.add_argument("--dry-run", action="store_true", help="print the entry, write nothing")
    args = ap.parse_args()

    if not args.zip.is_file():
        fail(f"no such package: {args.zip}")
    if not args.tag.startswith("v"):
        fail(f"tag {args.tag!r} does not start with v")
    version = args.tag[1:]

    digest = hashlib.md5(args.zip.read_bytes()).hexdigest()
    # An empty or zero digest makes an uninstallable release that Jellyfin reports as a checksum
    # mismatch on the user's machine, with nothing pointing back at our pipeline.
    if not CHECKSUM.match(digest) or set(digest) == {"0"}:
        fail(f"md5 of {args.zip} is {digest}; refusing to publish it")
    if digest.count("0") > 24:
        fail(f"md5 of {args.zip} is {digest}, which is suspiciously empty")

    meta = read_meta(args.zip)
    # The release URL is built from the tag, so a zip built with a different number would be advertised
    # under a version that does not match its own assembly.
    if meta.get("version") != version:
        fail(
            f"package meta.json says version {meta.get('version')!r} but the tag is {args.tag}; "
            "bump the version and rebuild so the entry, the release URL and the assembly agree"
        )
    target_abi = meta.get("targetAbi") or ""
    if not target_abi:
        fail("meta.json inside the zip has no targetAbi; Jellyfin cannot tell who can install this")

    entry = {
        "version": version,
        "changelog": (args.changelog or meta.get("changelog") or f"Release {version}.").strip(),
        "targetAbi": target_abi,
        # The release holds the bytes: no site to keep alive, and the asset is immutable once uploaded.
        "sourceUrl": f"https://github.com/{args.repo}/releases/download/{args.tag}/{args.zip.name}",
        "checksum": digest,
        "timestamp": meta.get("timestamp") or "",
    }
    if not entry["timestamp"]:
        fail("meta.json inside the zip has no timestamp")

    if args.manifest.is_file():
        catalog = json.loads(args.manifest.read_text(encoding="utf-8"))
    else:
        catalog = []

    if not isinstance(catalog, list):
        fail(f"{args.manifest} is not a JSON array")
    if len(catalog) > 1:
        fail(f"{args.manifest} holds {len(catalog)} plugins; this workflow publishes one")

    package = catalog[0] if catalog else {}
    guid = meta.get("guid") or ""
    if not guid:
        fail("meta.json inside the zip has no guid")
    if package.get("guid") and package["guid"] != guid:
        fail(
            f"{args.manifest} is for guid {package['guid']}, the package is {guid}; "
            "this catalog belongs to another plugin - do not append to it"
        )

    versions = package.get("versions") or []
    known = [v.get("version") for v in versions]
    if version in known:
        fail(
            f"{version} is already in {args.manifest} (has: {', '.join(map(str, known))}). "
            "A published entry is a promise to servers polling this file: bump the version instead of "
            "re-releasing a number that is already advertised."
        )
    for other in versions:
        if other.get("checksum") == digest:
            fail(
                f"{other.get('version')} is already advertised with this exact checksum; the tag and the "
                "bytes disagree about which release this is"
            )
    for other in versions:
        missing = [f for f in ENTRY_FIELDS if not other.get(f)]
        if missing:
            fail(f"existing entry {other.get('version')} is missing {missing}; fix that entry first")

    # Copy the identity off the package. Descriptive text changes are rare and are reviewed as a diff.
    updated = {"category": meta.get("category") or "General"}
    for field in ("guid", "name", "description", "overview"):
        updated[field] = meta.get(field) or ""
    if package.get("imageUrl") or args.image_url:
        updated["imageUrl"] = args.image_url or package["imageUrl"]
    updated["owner"] = meta.get("owner") or ""
    for field in PLUGIN_FIELDS:
        if not updated.get(field):
            fail(f"meta.json inside the zip has no {field}; the catalog entry would be incomplete")

    updated["versions"] = [entry] + versions
    # Newest first: that is the order the dashboard's version list reads best in, and it makes the top
    # entry of a `git show main:manifest.json` the answer to "what is the latest release".
    updated["versions"].sort(key=lambda v: version_key(v["version"]), reverse=True)

    if args.dry_run:
        print(json.dumps(updated, indent=2, ensure_ascii=False))
        print(f"\n(dry run: {args.manifest} not written)", file=sys.stderr)
        return

    args.manifest.write_text(
        json.dumps([updated], indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    # Read it back: a file that does not parse, or that holds the entry twice, poisons the feed for
    # every server polling it, and that is worse than a failed build.
    written = json.loads(args.manifest.read_text(encoding="utf-8"))
    matches = [v for v in written[0]["versions"] if v["version"] == version]
    if len(matches) != 1 or matches[0]["checksum"] != digest:
        fail(f"{args.manifest} does not hold exactly one entry for {version} with checksum {digest}")

    print(f"Added {version} to {args.manifest}")
    print(f"  targetAbi:  {target_abi}")
    print(f"  checksum:   {digest}")
    print(f"  sourceUrl:  {entry['sourceUrl']}")
    print(f"  versions:   {', '.join(v['version'] for v in written[0]['versions'])}")

if __name__ == "__main__":
    main()
