#!/usr/bin/env python3
"""Print the first line of an annotated tag's message, or nothing at all.

The changelog Jellyfin shows in Dashboard -> Plugins is a single line, and the honest source for it is
the annotated tag the release was cut from. Reading it out of the working copy does not work: fetching
``refs/tags/<tag>`` directly stores the *peeled commit*, because the server advertises tags peeled and
this build checks out by commit, so ``git cat-file -t refs/tags/<tag>`` answers ``commit`` even when the
tag is a real annotated tag object, and ``%(contents:subject)`` then hands back the commit's subject as
somebody's release notes. The API says what the ref points at, unpeeled, and what the tag says.

Deliberately silent on stdout when there is no annotated message, with the reason on stderr and a
non-zero exit: the caller's fallback ("Release 0.1.0.6.") is correct in every one of those cases, and a
wrong changelog is worse than a plain one. A lightweight tag, a tag deleted while the build that was
triggered by it is still running, and a token that cannot read the repository all land there.

The token is read from the environment, never from an argument: command lines end up in the process
list, and in the log of whatever wrapper printed them.

    python tools/tag-changelog.py --repo LaMia-3/jelly-shows-movie-wrapped --tag v0.1.0.6
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request


def fetch(url: str, token: str) -> dict:
    """GET one API document. Raises urllib.error.HTTPError for anything that is not 2xx."""
    headers = {
        "Accept": "application/vnd.github+json",
        "User-Agent": "jelly-shows-year-in-review-release",
        # GitHub answers anonymously for a public repository, so a missing token costs the check rather
        # than the build. A rate-limited or rejected token takes the same path: no text, plain changelog.
        "X-GitHub-Api-Version": "2022-11-28",
    }
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(request, timeout=30) as response:  # noqa: S310 - fixed https host below
        return json.load(response)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--repo", required=True, help="OWNER/NAME as GITHUB_REPOSITORY has it")
    parser.add_argument("--tag", required=True, help="tag name, without refs/tags/")
    parser.add_argument(
        "--token-env",
        default="GITHUB_TOKEN",
        help="environment variable holding a token with contents:read (default GITHUB_TOKEN; "
        "an empty one means an anonymous request, which works for a public repository)",
    )
    parser.add_argument(
        "--api",
        default=os.environ.get("GITHUB_API_URL", "https://api.github.com"),
        help="API base, for a GitHub Enterprise host",
    )
    args = parser.parse_args()

    token = os.environ.get(args.token_env, "").strip()
    base = f"{args.api.rstrip('/')}/repos/{args.repo}"
    ref_url = f"{base}/git/ref/tags/{urllib.parse.quote(args.tag, safe='@/')}"
    target, reason = None, None

    try:
        ref = fetch(ref_url, token)
        target = ref.get("object") or {}
    except urllib.error.HTTPError as error:
        if error.code in (404,):
            reason = f"{args.tag} is not on {args.repo} (it may have been deleted after triggering this)"
        elif error.code in (401, 403):
            reason = f"the API refused the request ({error.code}); {args.token_env} is absent or cannot read it"
        else:
            reason = f"the API answered {error.code} for {ref_url}"
    except (urllib.error.URLError, TimeoutError) as error:
        reason = f"the API could not be reached: {error}"

    if reason is None:
        if not target or target.get("type") != "tag":
            # A lightweight tag carries no message of its own, and its commit subject is somebody else's
            # sentence. This is the mistake that gave v0.1.0.0 "Fix the Pages host..." as release notes.
            print(
                f"{args.tag} points straight at a commit (a lightweight tag), so it has no message of "
                "its own; cut it with 'git tag -a'.",
                file=sys.stderr,
            )
            return 1

        try:
            message = fetch(f"{base}/git/tags/{target['sha']}", token).get("message") or ""
        except (urllib.error.HTTPError, urllib.error.URLError, TimeoutError) as error:
            message = ""
            reason = f"the tag object could not be read: {error}"

        line = next((raw.strip() for raw in message.splitlines() if raw.strip()), "")
        if line:
            print(line)
            return 0
        reason = reason or f"{args.tag} is annotated but its message is empty"

    print(reason, file=sys.stderr)
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
