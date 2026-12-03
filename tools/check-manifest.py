#!/usr/bin/env python3
"""Check manifest.json, the plugin catalog, for the mistakes that reach a user.

    tools/check-manifest.py --manifest manifest.json --guid 4d8b... --name "Year in Review" \
        --repo LaMia-3/jelly-shows-movie-wrapped [--check-urls]

Every problem is reported in one pass rather than stopping at the first: a hand-edit that breaks two
things should cost one round trip. What each check protects:

  structure    Jellyfin wants an array of plugin objects, each with a "versions" list. A single object,
               or a jprm-style repo.json, parses fine and then shows an empty plugin list.
  identity     guid and name have to match the plugin. A catalog whose guid is another plugin's will
               offer that plugin's builds to your users under your name.
  entries      version, changelog, targetAbi, sourceUrl, checksum, timestamp, all non-empty. A blank
               targetAbi means no server matches the build, so nothing is ever offered and no error is
               shown anywhere.
  checksums    32 hex digits, unique per release. Jellyfin compares this after download and reports a
               mismatch with no hint that the catalog is what is wrong.
  ordering     newest first, so the top entry and the latest release are the same thing.
  sourceUrl    has to be the release asset for that version, because that is where CI puts the bytes.
               --check-urls then asks GitHub whether the asset is really there, which catches a deleted
               release: the catalog would keep advertising a download that answers 404 forever.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
import urllib.request
from pathlib import Path

ENTRY_FIELDS = ("version", "changelog", "targetAbi", "sourceUrl", "checksum", "timestamp")
PLUGIN_FIELDS = ("guid", "name", "description", "overview", "owner", "category")
CHECKSUM = re.compile(r"^[0-9a-f]{32}$")
IMAGE_URL = re.compile(r"^https://\S+\.(png|jpe?g|svg|webp)$", re.IGNORECASE)

problems: list[str] = []


def bad(message: str) -> None:
    problems.append(message)


def version_key(text: str):
    return tuple(int(p) for p in text.split(".")) if re.fullmatch(r"(\d+\.)*\d+", text or "") else None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--manifest", required=True, type=Path)
    ap.add_argument("--guid", default="", help="the plugin guid this catalog must describe")
    ap.add_argument("--name", default="", help="the plugin display name this catalog must describe")
    ap.add_argument("--repo", required=True, help="owner/name, as GitHub spells it")
    ap.add_argument("--check-urls", action="store_true", help="HEAD each sourceUrl")
    args = ap.parse_args()

    if not args.manifest.is_file():
        print(f"::error::{args.manifest} does not exist", file=sys.stderr)
        return 1
    try:
        text = args.manifest.read_text(encoding="utf-8")
    except UnicodeDecodeError as exc:
        print(f"::error::{args.manifest} is not UTF-8 text, let alone JSON: {exc}", file=sys.stderr)
        return 1
    try:
        catalog = json.loads(text)
    except json.JSONDecodeError as exc:
        print(f"::error::{args.manifest} is not valid JSON: {exc}", file=sys.stderr)
        return 1

    if not isinstance(catalog, list):
        print(f"::error::{args.manifest} is not a JSON array; Jellyfin expects a list of packages",
              file=sys.stderr)
        return 1
    if len(catalog) != 1:
        print(f"::error::{args.manifest} holds {len(catalog)} plugins; this repository publishes exactly one",
              file=sys.stderr)
        return 1

    package = catalog[0]
    for field in PLUGIN_FIELDS:
        if not package.get(field):
            bad(f"plugin object has no {field}")
    if args.guid and package.get("guid") != args.guid:
        bad(f"guid is {package.get('guid')!r}, expected {args.guid!r}")
    if args.name and package.get("name") != args.name:
        bad(f"name is {package.get('name')!r}, expected {args.name!r}")

    # PackageInfo.imageUrl ("the tile") is optional, so a blank one is only a missed advert. A *broken*
    # one is worse than none: the catalog shows nothing where the artwork should be and there is no
    # error anywhere to say why, so the format is checked here even without --check-urls.
    image_url = package.get("imageUrl") or ""
    if image_url and not IMAGE_URL.match(image_url):
        bad(f"imageUrl {image_url!r} is not an https URL to an image file")

    versions = package.get("versions")
    if not isinstance(versions, list):
        bad("versions is missing, so Jellyfin cannot read this plugin object at all")
        return report(args.manifest)
    if not versions:
        # A state worth distinguishing from a mistake: it is what a catalog looks like after a release
        # gets deleted and before the next tag re-adds its entry. Nothing is installable, which the
        # summary below says in words, but the file is well-formed and every other rule holds.
        print(
            f"::warning::{args.manifest} advertises no versions, so nothing here can be installed yet",
            file=sys.stderr,
        )

    seen_version: dict[str, int] = {}
    seen_digest: dict[str, str] = {}
    order: list[str] = []
    for index, entry in enumerate(versions):
        label = f"versions[{index}] ({entry.get('version') if isinstance(entry, dict) else '?'})"
        if not isinstance(entry, dict):
            bad(f"{label} is not an object")
            continue
        for field in ENTRY_FIELDS:
            if not entry.get(field):
                bad(f"{label} has no {field}")
        version = entry.get("version") or ""
        if version_key(version) is None:
            bad(f"{label} version {version!r} is not dotted digits")
        elif version in seen_version:
            bad(f"{label} repeats version {version}, first seen at versions[{seen_version[version]}]")
        else:
            seen_version[version] = index
            order.append(version)

        digest = entry.get("checksum") or ""
        if digest and not CHECKSUM.match(digest):
            bad(f"{label} checksum {digest!r} is not 32 lowercase hex digits (Jellyfin compares MD5)")
        elif digest and set(digest) == {"0"}:
            bad(f"{label} checksum is all zeros")
        elif digest and digest in seen_digest:
            bad(f"{label} has the same checksum as {seen_digest[digest]}; two advertised versions cannot "
                "be the same bytes")
        elif digest:
            seen_digest[digest] = version

        url = entry.get("sourceUrl") or ""
        want = f"https://github.com/{args.repo}/releases/download/v{version}/"
        if url and version_key(version) is not None and not url.startswith(want):
            bad(f"{label} sourceUrl is not this repository's release asset for {version}; expected it to "
                f"start with {want}")

    sorted_desc = sorted([v for v in order if version_key(v)], key=version_key, reverse=True)
    if order and order != sorted_desc:
        bad(f"versions are not newest first: {', '.join(order)} (expected {', '.join(sorted_desc)})")

    if args.check_urls:
        if image_url:
            request = urllib.request.Request(
                image_url, method="HEAD", headers={"User-Agent": "jellyfin-manifest-check"}
            )
            try:
                with urllib.request.urlopen(request, timeout=30) as response:
                    if response.status >= 400:
                        bad(f"imageUrl {image_url} answers {response.status}")
            except Exception as exc:  # noqa: BLE001 - a moved file is the usual cause
                bad(f"imageUrl {image_url} is not reachable ({exc}); the catalog tile will be blank")
        for entry in versions:
            url = entry.get("sourceUrl") or ""
            if not url:
                continue
            request = urllib.request.Request(url, method="HEAD", headers={"User-Agent": "jellyfin-manifest-check"})
            try:
                with urllib.request.urlopen(request, timeout=30) as response:
                    if response.status >= 400:
                        bad(f"{entry.get('version')}: {url} answers {response.status}")
            except Exception as exc:  # noqa: BLE001 - any failure means a user cannot download this
                bad(f"{entry.get('version')}: {url} is not downloadable ({exc})")

    return report(args.manifest)


def report(manifest: Path) -> int:
    if problems:
        for message in problems:
            print(f"::error::{message}", file=sys.stderr)
        print(f"\n{manifest}: {len(problems)} problem(s)", file=sys.stderr)
        return 1
    # Only reached when nothing was flagged, but it stays total anyway: a summary that throws would hide
    # the fact that the file is fine.
    package = json.loads(manifest.read_text(encoding="utf-8"))[0]
    versions = package["versions"]
    print(f"{manifest}: ok")
    print(f"  plugin:     {package['name']} ({package['guid']})")
    print(
        f"  versions:   {len(versions)}"
        f" ({', '.join(v['version'] for v in versions) or 'none - nothing installable yet'})"
    )
    if versions:
        newest = max(versions, key=lambda v: version_key(v["version"]))
        print(f"  newest:     {newest['version']} for Jellyfin {newest['targetAbi']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
