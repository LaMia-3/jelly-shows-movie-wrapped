#!/usr/bin/env bash
#
# Assemble and serve an offline preview of the Year in Review tab.
#
#   bash tools/preview/build.sh              # build, then serve on http://127.0.0.1:8090
#   bash tools/preview/build.sh --no-serve    # only write tools/preview/.preview/
#   bash tools/preview/build.sh --port 9000   # different port
#
# The preview loads the plugin's real wrapped.js and wrapped.css, copied verbatim, from the same
# extensionless routes the plugin registers, and answers Status and Report from tools/preview/data.js.
# So what you see is the shipped layout and styling; only the numbers and the host page are invented.
#
# Nothing is committed: tools/preview/.preview/ is generated. Requires Docker; no .NET, no browser.

set -euo pipefail

# Git Bash rewrites absolute paths inside arguments to anything it recognises as a path, including
# container-internal paths. Stop it from doing that to /src.
export MSYS_NO_PATHCONV=1

root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/tools/preview/.preview"
port=8090
serve=true

while [ $# -gt 0 ]; do
    case "$1" in
    --no-serve) serve=false ;;
    --port)
        port="$2"
        shift
        ;;
    *)
        echo "unknown option: $1" >&2
        exit 2
        ;;
    esac
    shift
done

client="$root/Jellyfin.Plugin.YearInReview/Client"
for file in wrapped.js wrapped.css; do
    if [ ! -f "$client/$file" ]; then
        echo "missing $client/$file" >&2
        exit 1
    fi
done

rm -rf "$out"
mkdir -p "$out/web" "$out/YearInReview/Client" "$out/preview"

cp "$client/wrapped.js" "$out/YearInReview/Client/Script"
cp "$client/wrapped.css" "$out/YearInReview/Client/Styles"
cp "$root/tools/preview/chrome.css" "$root/tools/preview/data.js" "$root/tools/preview/shell.js" "$out/preview/"

cat >"$out/index.html" <<'HTML'
<!doctype html>
<meta charset="utf-8">
<meta http-equiv="refresh" content="0;url=/web/index.html">
<title>Year in Review preview</title>
<p>Opening the preview at <a href="/web/index.html">/web/index.html</a>.</p>
HTML

cat >"$out/web/index.html" <<'HTML'
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Year in Review - offline preview</title>

<!-- Host chrome first, then the plugin's own stylesheet, exactly as the plugin injects it. -->
<link rel="stylesheet" href="/preview/chrome.css">
<link rel="stylesheet" href="/YearInReview/Client/Styles">

<!-- data.js must run before the plugin boots: it answers the plugin's two requests. -->
<script src="/preview/data.js"></script>
<script src="/YearInReview/Client/Script" defer></script>
</head>
<body>
<div class="headerShell">
    <a class="logo" href="/web/index.html"><span class="logoGlyph"></span>Jellyfin</a>

    <div class="headerTabs">
        <div is="emby-tabs" class="tabs-viewmenubar emby-tabs" role="tablist">
            <div class="emby-tabs-slider" role="presentation">
                <button type="button" is="emby-button" class="emby-tab-button emby-tab-button-active" data-index="0">Home</button>
                <button type="button" is="emby-button" class="emby-tab-button" data-index="1">Movies</button>
                <button type="button" is="emby-button" class="emby-tab-button" data-index="2">TV</button>
                <button type="button" is="emby-button" class="emby-tab-button" data-index="3">Music</button>
                <button type="button" is="emby-button" class="emby-tab-button" data-index="4">Live TV</button>
            </div>
        </div>
    </div>

    <div class="headerRight">
        <span class="headerIcon" title="Search"></span>
        <span class="headerIcon" title="Notifications"></span>
        <span class="avatar" title="miapr"></span>
    </div>
</div>

<div class="homePage pageWithAbsoluteTabs withTabs">
    <div class="tabContent is-active" data-index="0">
        <h2 class="mockHome">Continue watching</h2>
        <div class="mockRow">
            <div class="mockTile"></div><div class="mockTile"></div><div class="mockTile"></div>
            <div class="mockTile"></div><div class="mockTile"></div><div class="mockTile"></div>
            <div class="mockTile"></div><div class="mockTile"></div>
        </div>
        <h2 class="mockHome">Recently added movies</h2>
        <div class="mockRow">
            <div class="mockTile"></div><div class="mockTile"></div><div class="mockTile"></div>
            <div class="mockTile"></div><div class="mockTile"></div><div class="mockTile"></div>
            <div class="mockTile"></div><div class="mockTile"></div>
        </div>
        <p class="mockHome">This is stand-in Jellyfin. The Year in Review tab is the real plugin.</p>
    </div>

    <div class="tabContent" data-index="1"><p class="mockHome">Movies tab - stand-in content.</p></div>
    <div class="tabContent" data-index="2"><p class="mockHome">TV tab - stand-in content.</p></div>
    <div class="tabContent" data-index="3"><p class="mockHome">Music tab - stand-in content.</p></div>
    <div class="tabContent" data-index="4"><p class="mockHome">Live TV tab - stand-in content.</p></div>
</div>

<script src="/preview/shell.js"></script>
</body>
</html>
HTML

echo "assembled $out"
find "$out" -type f | sed "s|$out|  /|" | sort

if [ "$serve" != true ]; then
    echo
    echo "Open $out/web/index.html in a browser."
    echo "Note: read straight off disk, the plugin's fetch calls will fail; serve it instead."
    exit 0
fi

if ! command -v docker >/dev/null 2>&1; then
    echo "docker is not installed, so the preview cannot be served." >&2
    exit 1
fi

docker rm -f jwr-preview >/dev/null 2>&1 || true
docker run -d --name jwr-preview \
    --label jwr.preview=1 \
    -p "127.0.0.1:${port}:8090" \
    -v "$root/tools/preview:/src:ro" \
    python:3.12-slim python /src/serve.py /src/.preview 8090 >/dev/null

# The container needs a moment before it answers, or the first load lands on a refused connection.
for _ in 1 2 3 4 5 6 7 8 9 10; do
    if docker exec jwr-preview python -c "import urllib.request;urllib.request.urlopen('http://127.0.0.1:8090/web/index.html')" >/dev/null 2>&1; then
        break
    fi
    sleep 0.5
done

cat <<INFO

  preview    http://127.0.0.1:${port}/web/index.html
  scenarios  http://127.0.0.1:${port}/web/index.html?view=...

             full        the whole report, admin tools visible
             locked      release window has not opened yet
             loading     report still being built (2.5s delay, then it renders)
             empty       user with no plays this year
             capped      data-quality notes shown in the footer
             refused     server refuses that year (403) - shows the server's sentence
             jellystatdown  Jellystat unreachable (502)
             nonadmin    no rank line, no tools
             oneyear     single year, so no year picker
             hidden      plugin hidden - the page stays plain Jellyfin
             signedout   server answers 401

  stop       docker rm -f jwr-preview
INFO
