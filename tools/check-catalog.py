#!/usr/bin/env python3
"""Check a generated Jellyfin plugin catalog against the package it was built from.

jprm writes the catalog and nothing checks it afterwards. The failures that reach a user are all the
same shape: the manifest names bytes that are not there, or names them with a digest that no longer
matches, and Jellyfin's only response is a download that fails. This checks, in order:

  * the plugin is in the catalog at all, with the guid it should have;
  * exactly one version, and it is the version that was just built;
  * sourceUrl resolves to a file that exists inside the site directory;
  * the checksum is the MD5 of both the built package and the copy that will be served;
  * imageUrl is not the literal "/None" that "image": null in meta.json produces.

Exit code 0 means the catalog is safe to publish. Run it in CI after `jprm repo add`.
"""

import argparse
import hashlib
import json
import os
import sys
from urllib.parse import urlparse


def md5(path):
    with open(path, "rb") as handle:
        return hashlib.md5(handle.read()).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--site", required=True, help="directory jprm wrote (contains manifest.json)")
    parser.add_argument("--zip", required=True, help="the package that was built")
    parser.add_argument("--pages", required=True, help="public base URL the site will be served from")
    parser.add_argument("--version", required=True, help="version the build claims to be")
    parser.add_argument("--name", required=True, help="plugin name as meta.json spells it")
    parser.add_argument("--guid", help="plugin guid that must appear in the catalog")
    args = parser.parse_args()

    def fail(message):
        print(f"catalog check failed: {message}", file=sys.stderr)
        return 1

    manifest_path = os.path.join(args.site, "manifest.json")
    if not os.path.isfile(manifest_path):
        return fail(f"no {manifest_path}; run 'jprm repo init' and 'repo add' first")

    with open(manifest_path, encoding="utf-8") as handle:
        catalog = json.load(handle)

    if not isinstance(catalog, list):
        return fail("manifest.json is not a JSON array; Jellyfin expects a list of packages")

    matches = [package for package in catalog if package.get("name") == args.name]
    if not matches:
        return fail(f"no package named {args.name!r} in the catalog")
    if len(matches) > 1:
        return fail(f"{args.name!r} appears {len(matches)} times; a user would see two entries")

    package = matches[0]
    if args.guid and str(package.get("guid", "")).lower() != args.guid.lower():
        return fail(
            f"catalog guid {package.get('guid')} is not {args.guid}; "
            "changing a guid means every existing install has to be removed and re-added"
        )

    versions = package.get("versions") or []
    if len(versions) != 1:
        return fail(f"expected exactly one version in a freshly built catalog, found {len(versions)}")

    entry = versions[0]
    if entry.get("version") != args.version:
        return fail(f"catalog advertises {entry.get('version')!r} but the build was {args.version!r}")

    for field in ("targetAbi", "sourceUrl", "checksum", "timestamp"):
        if not entry.get(field):
            return fail(f"version entry is missing {field}")

    source = entry["sourceUrl"]
    if not source.startswith(args.pages):
        return fail(f"sourceUrl {source} is not under the site root {args.pages}")

    # Map the public URL back to a path inside the site directory. The site root is not necessarily the
    # URL root: GitHub Pages serves a project site under /<repo>/, so strip the base URL's path rather
    # than only the leading slash - otherwise every project page looks like a missing package.
    base_path = urlparse(args.pages).path.rstrip("/")
    source_path = urlparse(source).path
    if not source_path.startswith(base_path + "/"):
        return fail(f"sourceUrl path {source_path} is not under the site path {base_path!r}")

    served = os.path.join(args.site, source_path[len(base_path):].lstrip("/"))
    if not os.path.isfile(served):
        return fail(f"sourceUrl {source} has no file behind it at {served}")

    digest = md5(args.zip)
    if str(entry["checksum"]).lower() != digest:
        return fail(f"catalog checksum {entry['checksum']} is not the built package's md5 {digest}")
    if md5(served) != digest:
        return fail("the copy that would be served is not the package that was built")

    image = str(entry.get("imageUrl") or "")
    if image.endswith("/None"):
        return fail('imageUrl ends in /None - remove "image": null from meta.json or give it a real file')

    print(f"catalog ok: {args.name} {entry['version']}")
    print(f"  advertised:  {source}")
    print(f"  served from: {served}")
    print(f"  md5:         {digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
