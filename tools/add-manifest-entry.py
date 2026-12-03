#!/usr/bin/env python3
"""Add one release to manifest.json, the plugin catalog a Jellyfin admin adds to their server.

    tools/add-manifest-entry.py --manifest manifest.json --zip dist/year-in-review_0.1.0.0.zip \
        --repo LaMia-3/jelly-shows-movie-wrapped --tag v0.1.0.0 [--changelog "..."] [--image-url URL]

    tools/add-manifest-entry.py --manifest manifest.json --drop 0.1.0.0
    tools/add-manifest-entry.py --manifest manifest.json --zip ... --tag v0.1.0.0 --replace

The catalog is a committed file, not a build output: one JSON array holding one plugin object whose
"versions" list grows by one entry per release. Jellyfin reads the whole list, offers the newest entry
whose targetAbi it can run, and after downloading a zip compares its MD5 against the entry's checksum.
That makes two properties worth dying on, and the guards below exist for them:

  * the checksum has to be the MD5 of the exact bytes at sourceUrl, and
  * a published entry is a promise to every server already polling this file, so entries are only ever
    added, never rewritten.

The three flags above are the exceptions, and they exist because releases here get deleted and re-cut
while the plugin is young. --drop retires an entry whose package no longer exists; --replace rewrites one
version's entry from a file, for a tag that was released twice and now serves different bytes than the
catalog promises; --drop-gone does the first of those for every entry answering 404 at once, which is what
the scheduled catalog-health job runs so a release deleted from the web UI cannot leave the catalog
offering an install that 404s. The release job itself only ever appends.

Everything identifying the plugin is read out of the meta.json inside the zip, because that is the file
Jellyfin itself reads once the package is unpacked. Trusting the repository's copy instead is how a
catalog ends up advertising a version the assembly disagrees with.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import shutil
import sys
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

USER_AGENT = "year-in-review-catalog/1.0"

CHECKSUM = re.compile(r"^[0-9a-f]{32}$")
# Fields Jellyfin needs per release; a missing one is a plugin that silently never offers an update.
ENTRY_FIELDS = ("version", "changelog", "targetAbi", "sourceUrl", "checksum", "timestamp")
# Fields of the plugin object itself. imageUrl is optional and only kept when already present.
PLUGIN_FIELDS = ("guid", "name", "description", "overview", "owner", "category")


def fail(message: str) -> None:
    print(f"::error::{message}", file=sys.stderr)
    raise SystemExit(1)


def package_url(repo: str, tag: str, asset: str, package_dir: str) -> str:
    """The address the bytes will be served from.

    Without --package-dir that is the release asset, which is where a person goes to look at a build. With
    it, the catalog advertises a copy committed to the default branch, and that is the one to use: a
    release is as easy to delete as to make, and an entry whose asset went away is an install failing on
    someone else's machine with nothing pointing back here. A committed file goes only when somebody
    deletes it and commits that, and the file name carries the version, so it never changes underneath a
    checksum.
    """
    if package_dir:
        return f"https://raw.githubusercontent.com/{repo}/main/{package_dir.strip('/')}/{asset}"
    return f"https://github.com/{repo}/releases/download/{tag}/{asset}"


def stage_package(package_dir: str, zip_path: Path, asset: str, digest: str) -> None:
    """Put the package in the repository, and prove the copy is the bytes the entry promises."""
    directory = Path(package_dir)
    directory.mkdir(parents=True, exist_ok=True)
    target = directory / asset
    shutil.copyfile(zip_path, target)
    copied = hashlib.md5(target.read_bytes()).hexdigest()
    if copied != digest:
        fail(f"{target} holds {copied} while the entry advertises {digest}")


def version_key(text: str) -> tuple[int, ...]:
    parts = text.split(".")
    if not all(p.isdigit() for p in parts):
        fail(f"version {text!r} is not dotted digits; Jellyfin and this script both sort on that")
    return tuple(int(p) for p in parts)


def read_meta(zip_path: Path) -> dict:
    try:
        archive = zipfile.ZipFile(zip_path)
    except (zipfile.BadZipFile, IsADirectoryError) as error:
        # CI hands this the artifact it just downloaded; a truncated or plain-text download reads worse
        # as a traceback than as the one line that says what arrived.
        fail(f"{zip_path} is not a readable zip ({error}); download the release asset again")
    with archive:
        names = [n for n in archive.namelist() if n.lower().endswith("meta.json")]
        if not names:
            fail(f"{zip_path} has no meta.json; Jellyfin cannot identify an unnamed plugin")
        # A zip of a plugin folder holds meta.json at the root; tolerate a single wrapper directory.
        return json.loads(archive.read(sorted(names, key=len)[0]).decode("utf-8"))


def write_manifest(path: Path, package: dict, version: str, digest: str, dry_run: bool) -> None:
    """Write the catalog back, then read it again to be certain the entry landed exactly once.

    A file that does not parse, or that lists a version twice, poisons the feed for every server polling
    it - which is worse than a failed build.
    """
    if dry_run:
        print(json.dumps([package], indent=2, ensure_ascii=False))
        print(f"\n(dry run: {path} not written)", file=sys.stderr)
        return
    path.write_text(json.dumps([package], indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    written = json.loads(path.read_text(encoding="utf-8"))
    matches = [v for v in written[0]["versions"] if v["version"] == version]
    if len(matches) != 1 or matches[0]["checksum"] != digest:
        fail(f"{path} does not hold exactly one entry for {version} with checksum {digest}")


def drop_version(manifest: Path, version: str, dry_run: bool) -> None:
    """Remove one advertised version, for when the release behind it has been deleted.

    A published entry is a promise that the package can be downloaded: a server polling this file offers
    whatever it lists, and a pruned release turns that into a 404 or a checksum mismatch on someone
    else's machine with nothing pointing back here. Prune the entry in the same breath as the tag.
    """
    catalog = json.loads(manifest.read_text(encoding="utf-8"))
    if not isinstance(catalog, list) or not catalog:
        fail(f"{manifest} is not a catalog I can edit")
    versions = catalog[0].get("versions") or []
    target = next((v for v in versions if v.get("version") == version), None)
    if not target:
        fail(
            f"{version} is not advertised in {manifest} "
            f"(has: {', '.join(v.get('version', '?') for v in versions) or 'nothing'})"
        )
    rest = [v for v in versions if v.get("version") != version]
    if not rest:
        fail(
            f"{version} is the only entry, and removing it leaves a catalog that offers nothing. Retiring "
            "the plugin means deleting its object from manifest.json and the install note from README.md."
        )
    catalog[0]["versions"] = rest
    if dry_run:
        print(json.dumps(catalog, indent=2, ensure_ascii=False))
        print(f"\n(dry run: {manifest} not written)", file=sys.stderr)
        return
    manifest.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    written = json.loads(manifest.read_text(encoding="utf-8"))
    if any(v.get("version") == version for v in written[0]["versions"]):
        fail(f"{manifest} still advertises {version}")
    print(f"Dropped {version} (was checksum {target.get('checksum')}) from {manifest}")
    print(f"  still advertised: {', '.join(v['version'] for v in written[0]['versions'])}")


def probe(url: str, timeout: float = 20.0) -> tuple[str, str]:
    """Ask the package URL whether it still serves bytes: "live", "gone", or "unknown".

    Only a definitive 404/410 counts as gone. A timeout, a DNS failure or a host that answers 405 to
    HEAD says nothing about whether the package exists, and pruning on those would delete good entries.
    """
    if not url:
        return "unknown", "no sourceUrl"
    request = urllib.request.Request(url, method="HEAD", headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return "live", f"HTTP {response.status}"
    except urllib.error.HTTPError as error:
        if error.code in (404, 410):
            return "gone", f"HTTP {error.code}"
        return "unknown", f"HTTP {error.code}"
    except Exception as error:  # noqa: BLE001 - network shape varies, none of it is evidence of deletion
        return "unknown", str(error)


def prune_gone(manifest: Path, dry_run: bool) -> int:
    """Drop every advertised version whose package is no longer downloadable.

    The rule this enforces: a published entry is a promise that the bytes at sourceUrl can be fetched.
    When a release is deleted the promise outlives it, and a server polling this file offers an install
    that fails with 404 on someone else's machine. Pruning is safe here and only here - a version nobody
    can download is worth nothing to anybody, whereas rewriting a live entry would corrupt a real one.
    """
    catalog = json.loads(manifest.read_text(encoding="utf-8"))
    if not isinstance(catalog, list) or not catalog:
        fail(f"{manifest} is not a catalog I can edit")
    versions = catalog[0].get("versions") or []

    keep: list[dict] = []
    dropped: list[tuple[str, str]] = []
    for entry in versions:
        version = entry.get("version") or "?"
        state, detail = probe(entry.get("sourceUrl") or "")
        if state == "gone":
            dropped.append((version, detail))
            print(f"gone:    {version} - {entry.get('sourceUrl')} ({detail})")
        else:
            keep.append(entry)
            print(f"{state + ':':8} {version} ({detail})")

    if not dropped:
        print(f"Nothing to prune: all {len(versions)} advertised versions are downloadable.")
        return 0

    catalog[0]["versions"] = keep
    if dry_run:
        print(json.dumps(catalog, indent=2, ensure_ascii=False))
        print(f"\n(dry run: {manifest} not written)", file=sys.stderr)
        return 1
    manifest.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    written = json.loads(manifest.read_text(encoding="utf-8"))
    advertised = {v.get("version") for v in written[0].get("versions") or []}
    for version, _ in dropped:
        if version in advertised:
            fail(f"{manifest} still advertises {version}")
    for entry in keep:
        if entry not in written[0]["versions"]:
            fail(f"{manifest} lost the entry for {entry.get('version')} while pruning others")

    print(f"\nDropped {len(dropped)} from {manifest}: {', '.join(v for v, _ in dropped)}")
    print(f"  still advertised: {', '.join(sorted(advertised)) or 'nothing'}")
    if not advertised:
        print(
            "  the catalog now offers nothing, which is honest; README's install note installs nothing "
            "until a release exists again"
        )
    names = ", ".join(v for v, _ in dropped)
    print(f"COMMIT_MESSAGE=Catalog: drop {names}, its release is gone [skip ci]")
    return 0


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--manifest", required=True, type=Path)
    ap.add_argument("--zip", type=Path, help="the package exactly as it was uploaded")
    ap.add_argument("--repo", default="", help="owner/name, as GitHub spells it")
    ap.add_argument("--tag", default="", help="the tag being released, e.g. v0.1.0.0")
    ap.add_argument(
        "--drop",
        metavar="VERSION",
        default="",
        help="remove that version's entry instead of adding one, for a release that has been deleted",
    )
    ap.add_argument(
        "--drop-gone",
        action="store_true",
        help="check every advertised sourceUrl and remove the ones answering 404 or 410; a host that is "
        "merely unreachable is left alone, because that is not evidence the package was deleted",
    )
    ap.add_argument(
        "--package-dir",
        default="",
        metavar="DIR",
        help="copy the zip into DIR (in the working checkout) and advertise that committed file instead "
        "of the release asset, so deleting the release cannot break the catalog",
    )
    ap.add_argument("--changelog", default="", help="defaults to the changelog stamped in the zip")
    ap.add_argument("--image-url", default="", help="sets imageUrl; omitted when the file has none")
    ap.add_argument("--dry-run", action="store_true", help="print the entry, write nothing")
    ap.add_argument(
        "--replace",
        action="store_true",
        help="point an already advertised version at these bytes instead of refusing; for a tag whose "
        "release was cut twice, where the file must describe the package that actually exists",
    )
    ap.add_argument(
        "--asset-name",
        default="",
        help="file name the release serves; defaults to the zip's own name, which is right in CI where "
        "the artifact is downloaded under that name",
    )
    args = ap.parse_args()

    if args.drop:
        drop_version(args.manifest, args.drop, args.dry_run)
        return 0
    if args.drop_gone:
        prune_gone(args.manifest, args.dry_run)
        return 0
    if not (args.zip and args.repo and args.tag):
        fail("--zip, --repo and --tag are all needed to advertise a release")

    if not args.zip.is_file():
        fail(f"no such package: {args.zip}")
    if not args.tag.startswith("v"):
        fail(f"tag {args.tag!r} does not start with v")
    version = args.tag[1:]

    # The URL is built from the name of the file handed to the script, so a copy named anything else -
    # /tmp/live.zip on the way to fixing a release, say - would advertise a path that 404s.
    asset = args.asset_name or args.zip.name
    if version not in asset:
        fail(
            f"{args.zip.name} does not look like the package for {version}; the release serves "
            f"'year-in-review_{version}.zip', so rename the file or pass --asset-name"
        )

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
        "sourceUrl": package_url(args.repo, args.tag, asset, args.package_dir),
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
    same_version = [other for other in versions if other.get("version") == version]
    if same_version and args.replace:
        # A tag released twice leaves the catalog advertising bytes that no longer exist: the second
        # build produced a different file, and Jellyfin checks the md5 before it will install anything.
        # Refusing here would strand the catalog, so --replace rewrites that one entry from these bytes.
        existing = same_version[0]
        replaced = dict(entry)
        if not replaced.get("changelog"):
            replaced["changelog"] = existing.get("changelog", "")
        for field in ("category",):
            replaced[field] = replaced.get(field) or existing.get(field)
        versions[versions.index(existing)] = replaced
        package["versions"] = sorted(versions, key=lambda v: version_key(v["version"]), reverse=True)
        print(
            f"::warning::{version} was already advertised with checksum {existing.get('checksum')}; "
            f"the entry now points at these bytes ({digest}). Servers that already installed the old "
            "file will re-download on their next catalog poll."
        )
        if not args.dry_run and args.package_dir:
            stage_package(args.package_dir, args.zip, asset, digest)
        write_manifest(args.manifest, package, version, digest, args.dry_run)
        print(f"Replaced {version} in {args.manifest}")
        print(f"  checksum:   {digest}")
        print(f"  sourceUrl:  {replaced['sourceUrl']}")
        return 0
    if same_version:
        existing = same_version[0]
        if existing.get("checksum") == digest and existing.get("sourceUrl") == entry["sourceUrl"]:
            # Re-running a release whose entry already landed must not fail: the catalog job of a retried
            # tag, or a manual append followed by the job, both end up here with nothing to do. Compared
            # on checksum and URL rather than on the whole object, since changelog wording may have been
            # fixed in the meantime and rewriting a published entry's prose is a diff, not a hazard.
            if not args.dry_run and args.package_dir:
                # Nothing to add to the catalog, but the package the entry points at still has to exist.
                # Staging it again covers the case where the file was deleted from the branch while the
                # entry stayed.
                stage_package(args.package_dir, args.zip, asset, digest)
            print(f"{version} is already advertised with these exact bytes; nothing to add")
            print(f"  checksum:   {digest}")
            print(f"  versions:   {', '.join(v['version'] for v in versions)}")
            return 0
        fail(
            f"{version} is already in {args.manifest} (has: {', '.join(map(str, known))}) but with a "
            f"different package: existing checksum {existing.get('checksum')}, these bytes {digest}. "
            "A published entry is a promise to servers polling this file. If this tag was released twice "
            f"and the catalog must follow, re-run with --replace; otherwise bump the version."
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

    if not args.dry_run and args.package_dir:
        # Before the manifest, not after: an entry whose package failed to be committed is the exact
        # broken promise this whole file exists to avoid.
        stage_package(args.package_dir, args.zip, asset, digest)
    write_manifest(args.manifest, updated, version, digest, args.dry_run)

    print(f"Added {version} to {args.manifest}")
    print(f"  targetAbi:  {target_abi}")
    print(f"  checksum:   {digest}")
    print(f"  sourceUrl:  {entry['sourceUrl']}")
    print(f"  versions:   {', '.join(v['version'] for v in updated['versions'])}")

if __name__ == "__main__":
    main()
