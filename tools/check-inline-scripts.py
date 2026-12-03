#!/usr/bin/env python3
"""Run `node --check` over the JavaScript that lives inside HTML pages.

Client/*.js gets parsed by CI and by the smoke test. The plugin's settings page does not, because its
script is an inline <script> block in an embedded HTML resource, and nothing hands that to a parser.
That is the same shape of mistake that shipped a broken wrapped.js: a page whose script does not parse
still returns HTTP 200, still shows its form, and simply never wires anything up - so every button on
it is dead and the only symptom is an administrator shrugging.

Extracts each inline block to a temporary file and asks node to parse it. Nothing is executed.

    python tools/check-inline-scripts.py Jellyfin.Plugin.YearInReview/Configuration/configPage.html
"""

from __future__ import annotations

import argparse
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

# Blocks with a src= are references, not code. The non-greedy close is fine because an inline script
# cannot contain a literal "</script>" without ending itself.
SCRIPT_BLOCK = re.compile(r"<script\b([^>]*)>(.*?)</script>", re.IGNORECASE | re.DOTALL)


def inline_blocks(html: str) -> list[tuple[int, str]]:
    """Return (line number, source) for every inline script in the page."""
    found: list[tuple[int, str]] = []
    for match in SCRIPT_BLOCK.finditer(html):
        attributes, body = match.group(1), match.group(2)
        if re.search(r"\bsrc\s*=", attributes, re.IGNORECASE):
            continue
        if not body.strip():
            continue
        line = html.count("\n", 0, match.start()) + 1
        found.append((line, body))
    return found


def parse_ok(path: Path) -> tuple[bool, str]:
    """Ask node to parse one file. Returns (parsed, first lines of its complaint)."""
    node = shutil.which("node")
    if node is None:
        return False, "node is not on PATH, so nothing was checked"
    result = subprocess.run(  # noqa: S603 - fixed argument list, no shell
        [node, "--check", str(path)],
        capture_output=True,
        text=True,
        timeout=60,
        check=False,
    )
    complaint = (result.stderr or result.stdout or "").strip()
    return result.returncode == 0, complaint.splitlines()[0] if complaint else ""


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("files", nargs="+", type=Path, help="HTML files containing inline scripts")
    args = parser.parse_args()

    checked = 0
    broken = 0
    with tempfile.TemporaryDirectory(prefix="inline-scripts-") as workdir:
        for source in args.files:
            try:
                html = source.read_text(encoding="utf-8")
            except OSError as error:
                print(f"FAIL  {source}: {error}")
                broken += 1
                continue

            blocks = inline_blocks(html)
            if not blocks:
                print(f"ok    {source}: no inline scripts")
                continue

            for number, (line, body) in enumerate(blocks, start=1):
                temp = Path(workdir) / f"{source.stem}-{number}.js"
                # Keep the line numbers honest so node's report points into the real page.
                temp.write_text("\n" * line + body, encoding="utf-8")
                parsed, complaint = parse_ok(temp)
                checked += 1
                if parsed:
                    print(f"ok    {source}: inline script #{number} (line {line}) parses")
                else:
                    broken += 1
                    print(f"FAIL  {source}:{line}: inline script #{number}: {complaint}")

    if broken:
        print(f"{broken} of {checked} inline script(s) could not be parsed")
        return 1
    print(f"{checked} inline script(s) parse")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
