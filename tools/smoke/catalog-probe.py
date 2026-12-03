"""One phase of the checksum experiment, run against a Jellyfin on the docker network.

usage: catalog-probe.py <phase>
  add      add the experiment repository, show what it offers, install, show the activity log
  refetch  show what the catalog offers now (without any refresh), then re-POST the repository list
           and show it again, install, show the activity log
"""

import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

BASE = "http://jwr-cat:8096"
IDENT = 'MediaBrowser Client="probe", Device="probe", DeviceId="probe", Version="0"'
REPO_URL = "http://jwr-pub:8000/local-catalog/manifest.json"
REPO_NAME = "checksum-experiment"
GUID_FALLBACK = "4d8b0b04-9e5c-477d-ae86-3c11ba93e217"


def call(path, method="GET", body=None, tok=None):
    headers = {"Authorization": IDENT + (', Token="%s"' % tok if tok else "")}
    data = json.dumps(body).encode() if body is not None else None
    if data:
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            raw, status = response.read(), response.status
    except urllib.error.HTTPError as error:
        raw, status = error.read(), error.code
    try:
        return status, json.loads(raw) if raw else None
    except Exception:
        return status, raw.decode("utf-8", "replace")[:200] if isinstance(raw, bytes) else str(raw)[:200]


def f(obj, key):
    """Jellyfin 12.4 mixes camelCase and PascalCase between endpoints."""
    for candidate in (key, key[0].lower() + key[1:], key[0].upper() + key[1:]):
        if isinstance(obj, dict) and candidate in obj:
            return obj[candidate]
    return None


def rows(body):
    return body if isinstance(body, list) else (body or {}).get("Items") or []


T = call("/Users/AuthenticateByName", "POST", {"Username": "root", "Pw": "Sm0keTest!2026"})[1]["AccessToken"]


def repositories():
    return [
        {"Name": f(r, "Name"), "Url": f(r, "Url"), "Enabled": f(r, "Enabled")}
        for r in rows(call("/Repositories", tok=T)[1])
    ]


def show_offer():
    for item in rows(call("/Packages", tok=T)[1]):
        if f(item, "Name") == "Year in Review":
            entry = (f(item, "Versions") or [{}])[0]
            print(f"   catalog offers {f(entry, 'version')}  checksum {f(entry, 'checksum')}")
            return entry
    print("   catalog offers NOTHING for Year in Review")
    return None


def install(entry):
    if not entry:
        return
    guid = f(entry, "guid") or GUID_FALLBACK
    repo = urllib.parse.quote(f(entry, "repositoryUrl") or REPO_URL, safe="")
    status, body = call(
        f"/Packages/Installed/Year%20in%20Review?assemblyGuid={guid}"
        f"&version={f(entry, 'version')}&repositoryUrl={repo}",
        "POST",
        {},
        T,
    )
    detail = body if isinstance(body, str) else json.dumps(body)[:200] if body else ""
    print(f"   install -> HTTP {status} {detail}")


def show_activity():
    for entry in rows(call("/System/ActivityLog/Entries?startIndex=0&limit=8", tok=T)[1]):
        kind = f(entry, "Type") or ""
        if kind.startswith("Installation"):
            print(f"   activity: {kind} | {f(entry, 'Name')} | {f(entry, 'ShortOverview')}")
            print(f"             {f(entry, 'Overview')}")


phase = sys.argv[1] if len(sys.argv) > 1 else "add"

if phase == "add":
    keep = [r for r in repositories() if r["Name"] != REPO_NAME and r["Url"] != REPO_URL]
    print("   repositories:", [r["Name"] for r in keep])
    print("   add experiment repo ->", call("/Repositories", "POST", keep + [
        {"Name": REPO_NAME, "Url": REPO_URL, "Enabled": True}], T)[0])
    time.sleep(4)
    show_offer()
    install(show_offer())
    time.sleep(1)
    show_activity()
else:
    print("   without touching anything:")
    entry = show_offer()
    print("   re-POST the same repository list ->", call("/Repositories", "POST", repositories(), T)[0])
    time.sleep(4)
    entry = show_offer() or entry
    install(entry)
    time.sleep(1)
    show_activity()
