#!/usr/bin/env python3
"""Install this plugin into a clean Jellyfin from the published catalog.

Answers the only question the other checks cannot: after CI releases and the manifest updates, does
Jellyfin's own plugin installer offer it, download it, and load it? Run it inside a Jellyfin
container, or anywhere that can reach one:

    docker run --rm --network host -v "$PWD/tools:/t" jellyfin/jellyfin:latest \\
        python3 /t/install-from-catalog.py --url-file /t/catalog-url.txt

Use --url-file rather than --url on the command line because the catalog URL contains a personal
account name, and a command line shows up in the shell history of whatever machine runs this.

Run it from a python container attached to the same Docker network as the Jellyfin under test, since
the server image ships neither python nor curl:

    docker network create jwr-net
    docker run -d --name jwr-cat --network jwr-net -v jwr_cat_data:/config jellyfin/jellyfin:latest
    docker run --rm --network jwr-net -v "$PWD:/src" python:3.12-slim \\
        python3 /src/tools/smoke/install-from-catalog.py --base http://jwr-cat:8096 \\
        --url-file /src/.catalog-url.txt
"""
from __future__ import annotations

import argparse
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from urllib.parse import quote, urlencode

def field(obj: dict, name: str):
    """Read a property whichever casing this endpoint happens to use.

    Jellyfin 12's /Packages answers in camelCase while /Plugins and /Repositories still use PascalCase,
    and this script reads all three.
    """
    for key in (name, name[:1].lower() + name[1:], name[:1].upper() + name[1:]):
        if isinstance(obj, dict) and key in obj:
            return obj[key]
    return None


def version_key(text: str) -> tuple:
    parts = (text or "0").split(".")
    return tuple(int(part) if part.isdigit() else 0 for part in (parts + ["0", "0", "0", "0"])[:4])


def pick_version(package: dict):
    """Newest version entry of a package, or None when it has none."""
    releases = field(package, "versions") or []
    if not releases:
        return None
    return max(releases, key=lambda release: version_key(field(release, "version")))


class Api:
    def __init__(self, base: str) -> None:
        self.base = base.rstrip("/")
        self.token: str | None = None

    def call(self, method: str, path: str, body=None, form=None):
        data = None
        # Jellyfin 12 rejects API calls that do not identify a client, device and device id, and it wants
        # the token in that same header: sending X-Emby-Token alongside it leaves the token ignored and
        # every authenticated call answers 401.
        identity = 'MediaBrowser Client="catalog-test", Device="catalog-test", DeviceId="catalog-test", Version="0"'
        headers = {
            "Authorization": identity if not self.token else f'{identity}, Token="{self.token}"',
            "Accept": "application/json",
        }
        if body is not None:
            data = json.dumps(body).encode()
            headers["Content-Type"] = "application/json"
        elif form is not None:
            data = "&".join(f"{k}={v}" for k, v in form.items()).encode()
            headers["Content-Type"] = "application/x-www-form-urlencoded"
        request = urllib.request.Request(self.base + path, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                raw = response.read()
                try:
                    return response.status, (json.loads(raw) if raw else None)
                except Exception:  # noqa: BLE001 - plugin pages come back as HTML, not JSON
                    return response.status, raw.decode("utf-8", "replace")
        except urllib.error.HTTPError as error:
            raw = error.read()
            try:
                return error.code, json.loads(raw) if raw else None
            except Exception:  # noqa: BLE001 - an error body is not always JSON
                return error.code, raw.decode(errors="replace")


def sign_in(api: Api, user: str, password: str) -> str:
    """Complete first-run setup if this is a fresh server, then sign in.

    Returns the account actually used. Jellyfin 12 seeds a passwordless administrator called root and
    GET /Startup/User hands back that one account as an object, not a list; the password has to be set
    against the name it reports, so inventing a name here gets a 401 on the sign-in afterwards.
    """
    status, body = api.call("GET", "/Startup/User")
    if status == 200 and isinstance(body, dict) and body.get("Name") and not body.get("Password"):
        seeded = body["Name"]
        if user in ("admin", ""):
            user = seeded  # --user was left at the default, so follow the server's lead
        status, _ = api.call("POST", "/Startup/User", {"Name": user, "Password": password})
        print(f"  first-run: password set for {user} (HTTP {status})")
        api.call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US"})
        api.call("POST", "/Startup/Complete")

    status, body = api.call("POST", "/Users/AuthenticateByName", {"Username": user, "Pw": password})
    if status != 200:
        raise SystemExit(
            f"cannot sign in as {user}: HTTP {status} {body}\n"
            "  A server already past its wizard needs --user/--password that exist; only a fresh one "
            "accepts a password from here."
        )
    api.token = body["AccessToken"]
    return user


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base", default="http://127.0.0.1:8096", help="Jellyfin to install into")
    parser.add_argument("--user", default="admin")
    parser.add_argument("--password", default="Catalog!Test1")
    parser.add_argument("--url", help="catalog URL; prefer --url-file")
    parser.add_argument("--url-file", help="file containing only the catalog URL")
    parser.add_argument("--name", default="Year in Review")
    parser.add_argument("--expect-above", default="0.0.0", help="fail if the newest offered version is lower")
    parser.add_argument("--restart", action="store_true", help="restart the server and re-check afterwards")
    args = parser.parse_args()

    if args.url_file:
        with open(args.url_file, encoding="utf-8") as handle:
            url = handle.read().strip()
    elif args.url:
        url = args.url
    else:
        raise SystemExit("pass --url or --url-file")

    api = Api(args.base)
    print(f"server: {args.base}")
    signed_in_as = sign_in(api, args.user, args.password)

    # Jellyfin 12 keeps the repository list at /Repositories and POST replaces the whole list, so the
    # ones already configured have to be sent back with ours or the server loses the official catalog.
    status, repos = api.call("GET", "/Repositories")
    if status != 200:
        raise SystemExit(f"cannot read the repository list: HTTP {status} {repos}")
    if any((repo.get("Url") or repo.get("url")) == url for repo in repos):
        print(f"repository already configured: {[r.get('Name') for r in repos]}")
    else:
        added = repos + [{"Name": "year-in-review", "Url": url, "Enabled": True}]
        status, body = api.call("POST", "/Repositories", added)
        if status not in (200, 204):
            raise SystemExit(f"adding the repository failed: HTTP {status} {body}")
        print(f"added repository; server now has {[r.get('Name') for r in repos + added[-1:]]}")

    # GET /Packages is the merged catalog: every version this server can see from its repositories.
    mine = None
    for attempt in range(8):
        status, packages = api.call("GET", "/Packages")
        if status != 200:
            raise SystemExit(f"reading the catalog failed: HTTP {status} {packages}")
        mine = next((p for p in packages if field(p, "name") == args.name), None)
        if mine:
            break
        if attempt == 0:
            print("  not listed yet, giving the server a moment to fetch it")
        time.sleep(3)

    if not mine:
        print(
            f"FAIL: {args.name} is not offered. {len(packages)} package(s) came back from the server's "
            "repositories; the manifest may not have parsed.",
            file=sys.stderr,
        )
        for package in packages[:8]:
            print(f"  {field(package, 'name')} abi={field(pick_version(package) or {}, 'targetAbi')}", file=sys.stderr)
        return 1

    guid = field(mine, "guid") or ""
    guid_n = guid.replace("-", "")
    release = pick_version(mine) or {}
    version = field(release, "version") or "0"
    print(f"offered: {field(mine, 'name')} {version} for Jellyfin {field(release, 'targetAbi')}")
    print(f"  downloaded from {field(release, 'sourceUrl')}")
    print(f"  checksum     {field(release, 'checksum')}")
    if field(mine, "imageUrl") or field(release, "imageUrl"):
        print(f"  tile {field(mine, 'imageUrl') or field(release, 'imageUrl')}")
    if field(release, "changelog"):
        print(f"  changelog {field(release, 'changelog')[:70]}")

    expected = tuple(int(part) for part in args.expect_above.split("."))
    if version_key(version) < expected:
        print(f"FAIL: newest offered is {version}, expected at least {args.expect_above}", file=sys.stderr)
        return 1

    print("installing (this downloads the zip and unpacks it server-side)")
    query = urlencode(
        {"assemblyGuid": field(mine, "guid"), "version": version, "repositoryUrl": field(release, "repositoryUrl") or url}
    )
    status, body = api.call("POST", f"/Packages/Installed/{quote(args.name)}?{query}")
    print(f"  HTTP {status}")
    if status not in (200, 204):
        print(
            f"FAIL: install refused: {body}\n"
            "  A 500 here with 'Response status code does not indicate success: 404' in the server log "
            "means the advertised sourceUrl no longer points at a package - check that the release and "
            "its asset still exist.",
            file=sys.stderr,
        )
        return 1

    installed = None
    for _ in range(20):
        status, plugins = api.call("GET", "/Plugins")
        installed = next((p for p in plugins or [] if field(p, "name") == args.name), None)
        if installed and field(installed, "status") in ("Active", "Loaded"):
            break
        time.sleep(2)

    if not installed:
        print("FAIL: the plugin is not present after installing", file=sys.stderr)
        return 1
    print(f"installed: {field(installed, 'name')} {field(installed, 'version')} status={field(installed, 'status')}")
    # A freshly installed plugin sits at Restart until the server comes back up, so the restart - which
    # is the part that proves the unpacked assembly actually loads - has to happen before this is called
    # a failure.
    if field(installed, "status") not in ("Active", "Loaded"):
        if not args.restart:
            print(
                "  note: Jellyfin loads a freshly installed plugin on the next server restart. Re-run "
                "with --restart (RESTART=1) if this container is disposable.",
                file=sys.stderr,
            )
            return 1
        print("restarting the server to prove the plugin loads from disk too")
        status, _ = api.call("POST", "/Reboot")
        if status == 404:
            status, _ = api.call("POST", "/System/Restart")
        print(f"  reboot requested: HTTP {status}")
        time.sleep(25)
        for _ in range(20):
            try:
                signed_in_as = sign_in(api, signed_in_as, args.password)
                break
            except (ApiError, SystemExit):
                time.sleep(5)
        status, plugins = api.call("GET", "/Plugins")
        installed = next((p for p in plugins or [] if field(p, "name") == args.name), None)
        print(f"after restart: {installed and field(installed, 'status')}")
        if not installed or field(installed, "status") not in ("Active", "Loaded"):
            print(
                "FAIL: the package downloaded and unpacked but the assembly did not load. Look for the "
                "plugin's own exception in the server log.",
                file=sys.stderr,
            )
            return 1

    # Two things only answer if the assembly really loaded, and both are what an admin touches first.
    # /Plugins/{id}/Configuration needs an administrator, so it is checked with the token we hold.
    status, _ = api.call("GET", f"/Plugins/{guid_n}/Configuration")
    print(f"plugin configuration: HTTP {status}")
    if status != 200:
        print("FAIL: the plugin loaded but its configuration endpoint did not answer", file=sys.stderr)
        return 1

    # The settings page is served as HTML by the plugin; Jellyfin resolves it by the page name the plugin
    # registers, not by its guid. Anonymous, because that is how the dashboard fetches it.
    page = "/web/ConfigurationPage?" + urlencode({"name": args.name})
    status, body = api.call("GET", page)
    html = body if isinstance(body, str) else ""
    marker = "yearInReviewConfigForm"
    print(f"settings page: HTTP {status}, {len(html)} bytes, form present: {marker in html}")
    if status != 200 or marker not in html:
        print(
            f"FAIL: {page} did not serve the plugin's own form (looked for {marker!r})",
            file=sys.stderr,
        )
        return 1

    print("PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
