#!/usr/bin/env bash
# End-to-end smoke test: real Jellyfin 12.4 with the built plugin, plus a stub Jellystat that
# answers the two routes the plugin calls. Checks script injection, the plugin's own endpoints,
# who may call them, and that a report actually gets built and written to disk.
#
#   ./tools/smoke/run.sh              run and clean up
#   ./tools/smoke/run.sh --keep       leave both containers running for a browser look
#   PORT=8099 ./tools/smoke/run.sh    another port if 8097 is taken
#   BASE_URL=http://127.0.0.1:8097/jellyfin ./tools/smoke/run.sh --keep
#                                     behind a path base, to check the injected URLs
#
# Needs Docker and curl. Nothing here is part of the build.
set -uo pipefail

PORT=${PORT:-8097}
BASE_URL=${BASE_URL:-}
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
WORK="$ROOT/tools/smoke/.run"
# Git Bash hands docker a /d/... path that the daemon misreads; the Windows form is what it wants.
ROOTW=$(cd "$ROOT" && pwd -W 2>/dev/null || echo "$ROOT")
export MSYS_NO_PATHCONV=1
PASS='Sm0keTest!2026'

# Jellyfin 12 reads the client identity from the standard Authorization header. The old
# X-Emby-Authorization header is ignored, and a sign-in without a client name answers 400.
AUTH_CLI='Authorization: MediaBrowser Client="smoke-cli", Device="smoke-cli", DeviceId="smoke-1", Version="12.4.0"'
J="http://127.0.0.1:$PORT${BASE_URL#http://127.0.0.1:$PORT}"
DOC="$J/web/index.html"
ROOTDOC="http://127.0.0.1:$PORT/web/index.html"
# What a browser actually asks for. The "#/home" in an address like /web/#/home never reaches the
# server, so the document that arrives is "/web/"; "/web/index.html" is the same file addressed
# directly, and the only spelling this script used to request - which is how a middleware matching
# only that URL came to inject a tab nobody had ever seen.
WEBDOC="$J/web/"

fails=0
step() { printf '\n=== %s ===\n' "$1"; }
code() { curl -s -o /dev/null -w '%{http_code}' "$@"; }
# expect <what> <actual> <wanted>
expect() {
    if [ "$2" = "$3" ]; then
        printf '  ok    %s\n' "$1"
    else
        printf '  FAIL  %s: got %s, want %s\n' "$1" "$2" "$3"
        fails=$((fails + 1))
    fi
}
# expect_contains <what> <haystack> <needle>
expect_contains() {
    if printf '%s' "$2" | grep -q -- "$3"; then
        printf '  ok    %s\n' "$1"
    else
        printf '  FAIL  %s: %q not in\n%s\n' "$1" "$3" "$(printf '%s' "$2" | head -c 500)"
        fails=$((fails + 1))
    fi
}

NODE_IMAGE=${NODE_IMAGE:-node:22-alpine}
# The parser has to be someone's job, because nothing else notices. A client script with a syntax error
# is served with HTTP 200, the right content type and the exact bytes that were packaged: the entry just
# never appears and the server log stays clean. One was committed half-written and shipped that way.
check_js() { # <label> <file>
    if docker run --rm -i "$NODE_IMAGE" sh -c 'cat > /candidate.js && node --check /candidate.js' < "$2" 2>"$WORK/js.err"; then
        printf '  ok    %s\n' "$1"
    else
        sed 's/^/        /' "$WORK/js.err" | grep -v '^ *$' | head -5
        printf '  FAIL  %s\n' "$1"
        fails=$((fails + 1))
    fi
}

# --- stub Jellystat -------------------------------------------------------
# Answers /api/getLibraries (what TestConnection calls) and /api/getUserHistory (paged), in the
# field names Jellystat's activity view uses. Seven rows, so a small page size exercises paging.
mkdir -p "$WORK"
cat > "$WORK/jellystat_stub.mjs" <<'STUB'
import http from 'node:http';

// Deterministic year of watching for one user. Dune twice, a two-episode sitting, one abandoned.
const ROWS = [
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000001', NowPlayingItemName: 'Dune',
      ActivityDateInserted: '2025-03-01 20:15:00', PlaybackDuration: 7200, Client: 'Firefox', DeviceName: 'Laptop' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000002', NowPlayingItemName: 'Arrival',
      ActivityDateInserted: '2025-03-02 21:15:00', PlaybackDuration: 3600, Client: 'Firefox', DeviceName: 'Laptop' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000003', NowPlayingItemName: 'Good News About Hell',
      SeriesName: 'Severance', FullName: 'Severance: S1 E1 - Good News About Hell',
      ActivityDateInserted: '2025-03-03 18:00:00', PlaybackDuration: 2700, Client: 'Android', DeviceName: 'Living Room TV' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000004', NowPlayingItemName: 'The Weirdest One',
      SeriesName: 'Severance', FullName: 'Severance: S1 E2 - The Weirdest One',
      ActivityDateInserted: '2025-03-03 18:50:00', PlaybackDuration: 2700, Client: 'Android', DeviceName: 'Living Room TV' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000001', NowPlayingItemName: 'Dune',
      ActivityDateInserted: '2025-06-01 22:00:00', PlaybackDuration: 900, Client: 'Firefox', DeviceName: 'Laptop' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000005', NowPlayingItemName: 'Abandoned after four seconds',
      ActivityDateInserted: '2025-06-02 12:00:00', PlaybackDuration: 4, Client: 'Firefox', DeviceName: 'Laptop' },
    { NowPlayingItemId: 'aaaaaaaa-0000-0000-0000-000000000006', NowPlayingItemName: 'Time Heist',
      SeriesName: 'Gravity Falls', FullName: 'Gravity Falls: S2 E1 - Time Heist',
      ActivityDateInserted: '2025-11-11 09:00:00', PlaybackDuration: 1200, Client: 'Safari', DeviceName: 'Phone' }
];

// Eighteen more rows that were abandoned after three seconds. They are here to push the response
// over a page boundary without changing any of the totals below.
for (let i = 0; i < 18; i++) {
    ROWS.push({
        NowPlayingItemId: `bbbbbbbb-0000-0000-0000-0000000000${String(i).padStart(2, '0')}`,
        NowPlayingItemName: `Walked away from this one ${i}`,
        ActivityDateInserted: `2025-04-${String((i % 28) + 1).padStart(2, '0')} 07:0${i % 6}:00`,
        PlaybackDuration: 3,
        Client: 'Firefox',
        DeviceName: 'Laptop'
    });
}

http.createServer((req, res) => {
    const url = new URL(req.url, 'http://x');
    const json = (status, body) => {
        res.writeHead(status, { 'content-type': 'application/json' });
        res.end(JSON.stringify(body));
    };

    if (req.headers['x-api-token'] !== 'stub-key') {
        console.log('rejected: wrong api token');
        return json(401, { message: 'bad key' });
    }

    if (url.pathname === '/api/getLibraries') {
        return json(200, [{ Id: '1', CollectionType: 'movies', Name: 'Movies', Path: '/media' }]);
    }

    if (url.pathname === '/api/getUserHistory') {
        let body = '';
        req.on('data', c => body += c);
        req.on('end', () => {
            const userid = (JSON.parse(body || '{}').userid) || 'nobody';
            const size = Math.max(1, parseInt(url.searchParams.get('size') || '500', 10));
            const page = Math.max(1, parseInt(url.searchParams.get('page') || '1', 10));
            // Shapes the real stack produces, learned the hard way: Id is a `text` column in Jellystat's
            // schema, so it is text here and not a number (declaring it a long cost six users their
            // year), and PlaybackDuration is a bigint, which node-postgres hands over as a string.
            const mine = ROWS.map((row, i) => ({
                Id: `act-${1000 + i}-${String(userid).slice(0, 8)}`, ...row,
                PlaybackDuration: row.PlaybackDuration === undefined ? null : String(row.PlaybackDuration),
                UserId: userid, UserName: 'root', IsPaused: false, PlayMethod: 'DirectPlay'
            }));

            // One element that is not a row at all, on the first page. The plugin is expected to drop it
            // with a warning and build the report from everything else.
            const pageItems = mine.slice((page - 1) * size, page * size);
            if (page === 1) {
                pageItems.unshift('this element is not a row');
            }
            console.log(`history page=${page} size=${size} filters=${url.searchParams.get('filters')}`);
            return json(200, {
                current_page: page,
                pages: Math.ceil(mine.length / size),
                size,
                totals: mine.length,
                results: pageItems
            });
        });
        return;
    }

    json(404, { message: 'no such route' });
}).listen(3001, () => console.log('stub jellystat on 3001'));
STUB

step 'scripts parse'
for f in "$ROOT"/Jellyfin.Plugin.YearInReview/Client/*.js; do
    check_js "$(basename "$f") parses" "$f"
done
check_js 'the jellystat stub parses' "$WORK/jellystat_stub.mjs"

# The settings page's script is inline in an embedded HTML resource, so the loop above misses it. One
# block, both delimiters on their own lines; if that ever stops being true this extraction has to be
# told, which is why the byte count is checked rather than trusted.
awk '/<script type="text\/javascript">/{flag=1;next} /<\/script>/{flag=0} flag' \
    "$ROOT/Jellyfin.Plugin.YearInReview/Configuration/configPage.html" > "$WORK/configpage.js"
if [ -s "$WORK/configpage.js" ]; then
    check_js 'the settings page script parses' "$WORK/configpage.js"
else
    echo "  FAIL  could not find the settings page script to check (the extraction is stale)"
    fails=$((fails + 1))
fi

docker network create jwr-net >/dev/null 2>&1 || true
docker rm -f jwr-stub jwr-smoke >/dev/null 2>&1
docker run -d --name jwr-stub --network jwr-net --network-alias jellystat \
    -v "$ROOTW/tools/smoke/.run:/app" -w /app node:22-alpine node jellystat_stub.mjs >/dev/null

# --- fresh Jellyfin with the freshly built plugin -------------------------
rm -rf "$WORK/config"
mkdir -p "$WORK/config/plugins/year-in-review" "$WORK/media"
DLL="$ROOT/dist/publish/Jellyfin.Plugin.YearInReview.dll"
if [ ! -f "$DLL" ]; then
    echo "no build found; run ./build.sh first" >&2
    exit 1
fi
# This script tests whatever is in dist/publish rather than building, so an old build quietly passes for
# a new one - and a run that failed on code that had already been fixed is worse than no run at all.
# (It has to stay a separate step from the build: the build runs in a container, this one needs the
# Docker daemon and a browser-shaped view of a real server.)
stale=$(find "$ROOT/Jellyfin.Plugin.YearInReview" \
    \( -name '*.cs' -o -name '*.js' -o -name '*.css' -o -name '*.csproj' \) -newer "$DLL" | head -3)
if [ -n "$stale" ]; then
    echo 'the build in dist/publish is older than this source - run ./build.sh:' >&2
    printf '  %s\n' $stale >&2
    exit 1
fi
cp "$ROOT"/dist/publish/Jellyfin.Plugin.YearInReview.{dll,pdb,deps.json} \
   "$ROOT/meta.json" "$WORK/config/plugins/year-in-review/"

# Traffic arrives through Docker's bridge, so Jellyfin would call it a remote connection and refuse
# to sign in the passwordless first-run administrator. Declaring the bridge ranges local fixes that.
cat > "$WORK/config/network.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<NetworkConfiguration xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <BaseUrl>$BASE_URL</BaseUrl>
  <EnableRemoteAccess>true</EnableRemoteAccess>
  <LocalNetworkSubnets>
    <string>172.16.0.0/12</string>
    <string>192.168.65.0/24</string>
  </LocalNetworkSubnets>
  <KnownProxies />
  <EnablePublishedServerUriByRequest>false</EnablePublishedServerUriByRequest>
</NetworkConfiguration>
XML

docker run -d --name jwr-smoke -p "127.0.0.1:$PORT:8096" \
    -v "$ROOTW/tools/smoke/.run/config:/config" -v "$ROOTW/tools/smoke/.run/media:/media" \
    --network jwr-net jellyfin/jellyfin:12.4 >/dev/null

step "waiting for jellyfin"
# The document is served before ApplicationHost finishes its first-run database work, and until that
# is done everything else answers 503, so the document and the API get separate readiness loops.
for _ in $(seq 1 90); do
    curl -s "$WEBDOC" | grep -q '</head>' && break
    # A path base Jellyfin refuses looks like this: the root document serves, the prefixed one does not.
    [ -n "$BASE_URL" ] && [ "$(code "$ROOTDOC")" = "200" ] && break
    sleep 2
done
for _ in $(seq 1 60); do
    c=$(code -X POST -H 'Content-Type: application/json' \
        -d '{"UICulture":"en-us","PreferredMetadataLanguage":"en","MetadataCountryCode":"US"}' \
        "$J/Startup/Configuration")
    [ "$c" != "503" ] && [ "$c" != "000" ] && break
    sleep 2
done
expect 'plugin loaded' "$(docker logs jwr-smoke 2>&1 | grep -c 'Loaded plugin: Year in Review')" '1'

step 'injected tags'
if ! curl -s "$WEBDOC" | grep -q '</head>'; then
    echo "nothing served at $WEBDOC"
    if [ -n "$BASE_URL" ]; then
        echo "Jellyfin ignored BaseUrl=$BASE_URL - under Docker's port mapping it does not adopt a"
        echo "path base, and it does not honour X-Forwarded-Prefix either. Check the prefix behaviour"
        echo "behind the reverse proxy you actually intend to use."
    fi
    exit 2
fi
# Both spellings, every run. One of them is what a browser sends, and the tab only exists if the
# document served *there* carries the tags.
prefix=${BASE_URL#http://127.0.0.1:$PORT}
for spelling in "$WEBDOC" "$DOC"; do
    HTML=$(curl -s "$spelling")
    echo "$HTML" | grep -o '<link rel="stylesheet"[^>]*YearInReview[^>]*>'
    echo "$HTML" | grep -o '<script src="[^"]*YearInReview[^>]*>'
    expect_contains "stylesheet tag at $spelling" "$HTML" "$prefix/YearInReview/Client/Styles"
    expect_contains "script tag at $spelling" "$HTML" "$prefix/YearInReview/Client/Script"
    expect "exactly one script tag at $spelling, never stacked" \
        "$(printf '%s\n' "$HTML" | grep -c 'YearInReview/Client/Script')" '1'
done

step 'first-run wizard'
# Jellyfin 12 starts with a pending "root" administrator that the web wizard hands a password. The
# wizard reads the pending user before writing it, and skipping that read leaves the account
# unmaterialised: the POST then 404s and there is nothing to sign in as afterwards.
curl -s -o /dev/null "$J/Startup/User"
expect 'password set for the administrator' "$(code -X POST -H 'Content-Type: application/json' \
    -d "{\"Name\":\"root\",\"Password\":\"$PASS\"}" "$J/Startup/User")" '204'
expect 'wizard closed' "$(code -X POST "$J/Startup/Complete")" '204'

step 'sign in'
TOKEN=$(curl -s -X POST -H 'Content-Type: application/json' -H "$AUTH_CLI" \
    -d "{\"Username\":\"root\",\"Pw\":\"$PASS\"}" "$J/Users/AuthenticateByName" \
    | grep -o '"[Aa]ccessToken":"[^"]*"' | head -1 | cut -d'"' -f4)
if [ -z "$TOKEN" ]; then
    echo 'could not sign in; nothing below is worth reading' >&2
    exit 1
fi
HDR="Authorization: MediaBrowser Token=\"$TOKEN\""
echo "signed in as root (${#TOKEN} character token)"

step 'plugin assets'
expect 'script serves' "$(code -H "$HDR" "$J/YearInReview/Client/Script")" '200'
expect 'styles serve' "$(code -H "$HDR" "$J/YearInReview/Client/Styles")" '200'
ETAG=$(curl -s -o /dev/null -D - -H "$HDR" "$J/YearInReview/Client/Script" | grep -i '^etag:' | tr -d '\r' | cut -d' ' -f2)
expect 'asset is etagged' "$([ -n "$ETAG" ] && echo yes || echo no)" 'yes'
# Parsed from the served bytes, not the file on disk: what matters is what the browser is handed. The
# source check above would catch the same mistake earlier; this one catches a stale or mis-embedded
# resource, which is the failure that shows up as a report tab nobody can find.
# Redirection rather than curl -o: the curl on this shell is the MinGW build, and it reads the
# /d/... path bash uses as D:\d\..., so the file lands somewhere else and the check below has nothing
# to read. Bash opens the file itself when the shell does the redirecting.
curl -s -H "$HDR" "$J/YearInReview/Client/Script" > "$WORK/served-script.js"
check_js 'the served script parses' "$WORK/served-script.js"
expect 'etag round trip is a 304' "$(curl -s -o /dev/null -w '%{http_code}' -H "$HDR" -H "If-None-Match: $ETAG" "$J/YearInReview/Client/Script")" '304'

step 'status while Jellystat is unconfigured'
STATUS=$(curl -s -H "$HDR" "$J/YearInReview/Status")
expect_contains 'says what is missing' "$STATUS" 'not configured'
expect_contains 'tells the admin it is an admin' "$STATUS" '"isAdmin":true'

step 'write settings through the plugin endpoint'
CONFIG=$(curl -s -H "$HDR" "$J/YearInReview/Admin/Configuration")
PATCHED=$(printf '%s' "$CONFIG" | sed \
    -e 's#"jellystatUrl":"[^"]*"#"jellystatUrl":"http://jellystat:3001"#' \
    -e 's#"jellystatApiKey":"[^"]*"#"jellystatApiKey":"stub-key"#' \
    -e 's#"jellystatPageSize":[0-9]*#"jellystatPageSize":10#' \
    -e 's#"reportYearOverride":[0-9]*#"reportYearOverride":2025#' \
    -e 's#"releaseStartMonth":[0-9]*#"releaseStartMonth":1#' \
    -e 's#"releaseStartDay":[0-9]*#"releaseStartDay":1#' \
    -e 's#"releaseEndMonth":[0-9]*#"releaseEndMonth":12#' \
    -e 's#"releaseEndDay":[0-9]*#"releaseEndDay":28#' \
    -e 's#"minimumPlaySeconds":[0-9]*#"minimumPlaySeconds":10#')
expect 'save accepted' "$(code -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$PATCHED" "$J/YearInReview/Admin/Configuration")" '200'
expect_contains 'url was stored' "$(curl -s -H "$HDR" "$J/YearInReview/Admin/Configuration")" 'jellystat:3001'

step 'reject a settings mistake instead of storing it'
BAD=$(printf '%s' "$PATCHED" | sed -e 's#"timeZoneId":"[^"]*"#"timeZoneId":"Mars/Olympus"#;s#"timeZoneId":null#"timeZoneId":"Mars/Olympus"#')
expect 'bad timezone refused' "$(code -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$BAD" "$J/YearInReview/Admin/Configuration")" '400'
expect 'bad url refused' "$(code -X POST -H "$HDR" -H 'Content-Type: application/json' \
    -d "$(printf '%s' "$PATCHED" | sed 's#"jellystatUrl":"[^"]*"#"jellystatUrl":"not-a-url"#')" "$J/YearInReview/Admin/Configuration")" '400'

step 'test connection'
PROBE=$(curl -s -H "$HDR" -X POST "$J/YearInReview/Admin/TestConnection")
echo "$PROBE"
expect_contains 'the stub was reached' "$PROBE" '"ok":true'

step 'the api key travels to Jellystat, and nowhere else'
# The stub answers 401 for anything but stub-key, so this proves the header is really sent rather than
# the plugin talking to itself.
WRONG=$(printf '%s' "$PATCHED" | sed 's#"jellystatApiKey":"[^"]*"#"jellystatApiKey":"wrong-key"#')
curl -s -o /dev/null -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$WRONG" "$J/YearInReview/Admin/Configuration"
BADPROBE=$(curl -s -H "$HDR" -X POST "$J/YearInReview/Admin/TestConnection")
echo "$BADPROBE"
expect_contains 'a wrong key is refused' "$BADPROBE" '"ok":false'
expect_contains 'and the plugin names the reason' "$BADPROBE" 'API key rejected'
expect 'the stub saw the bad key' "$(docker logs jwr-stub 2>&1 | grep -c 'rejected: wrong api token')" '1'
curl -s -o /dev/null -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$PATCHED" "$J/YearInReview/Admin/Configuration"
expect_contains 'the good key works again' "$(curl -s -H "$HDR" -X POST "$J/YearInReview/Admin/TestConnection")" '"ok":true'

step 'build the report'
REPORT=$(curl -s -H "$HDR" "$J/YearInReview/Report?year=2025")
echo "$REPORT" | head -c 900
echo
expect_contains 'the year came through' "$REPORT" '"year":2025'
expect_contains 'watched time was totalled' "$REPORT" '"totalSeconds":18300'
expect_contains 'the four second abandon was dropped' "$REPORT" '"moviesWatched":2'
expect_contains 'episodes were counted' "$REPORT" '"episodesWatched":3'
expect_contains 'the top movie is the most watched' "$REPORT" '"name":"Dune"'
expect_contains 'series are grouped by series' "$REPORT" 'Severance'
expect_contains 'unresolved library items are reported' "$REPORT" '"unresolvedItems":6'
expect_contains 'a binge was found' "$REPORT" '"count":2'
expect_contains 'a row that is not an object is skipped, not fatal' "$(docker logs jwr-smoke 2>&1)" 'Ignoring a Jellystat activity row'

step 'the report is cached on disk'
FILES=$(find "$WORK/config" -path '*reports*' -name '*.json' | head -3)
echo "$FILES"
expect 'a report file was written' "$([ -n "$FILES" ] && echo yes || echo no)" 'yes'
before=$(docker logs jwr-stub 2>&1 | grep -c 'history page=')
curl -s -o /dev/null -H "$HDR" "$J/YearInReview/Report?year=2025"
expect 'a second call does not re-pull history' "$(docker logs jwr-stub 2>&1 | grep -c 'history page=')" "$before"
expect_contains 'history was paged' "$(docker logs jwr-stub 2>&1)" 'history page=3'
expect_contains 'the year was filtered server side' "$(docker logs jwr-stub 2>&1)" 'ActivityDateInserted'

step 'the dashboard config page is served'
expect 'configurationpage answers' "$(code -H "$HDR" "$J/web/ConfigurationPage?name=Year%20in%20Review")" '200'
expect_contains 'and is really ours' "$(curl -s -H "$HDR" "$J/web/ConfigurationPage?name=Year%20in%20Review")" 'jiurUrl'

step 'who may call what'
expect 'anonymous: status refused' "$(code "$J/YearInReview/Status")" '401'
expect 'anonymous: settings refused' "$(code "$J/YearInReview/Admin/Configuration")" '401'
expect 'anonymous: rebuild refused' "$(code -X POST "$J/YearInReview/Admin/Rebuild")" '401'
curl -s -o /dev/null -X POST -H "$HDR" -H 'Content-Type: application/json' \
    -d "{\"Name\":\"viewer\",\"Password\":\"$PASS\"}" "$J/Users/New"
VTOKEN=$(curl -s -X POST -H 'Content-Type: application/json' -H "$AUTH_CLI" \
    -d "{\"Username\":\"viewer\",\"Pw\":\"$PASS\"}" "$J/Users/AuthenticateByName" \
    | grep -o '"[Aa]ccessToken":"[^"]*"' | head -1 | cut -d'"' -f4)
if [ -n "$VTOKEN" ]; then
    VH="Authorization: MediaBrowser Token=\"$VTOKEN\""
    expect_contains 'a plain user sees the tab like anyone' "$(curl -s -H "$VH" "$J/YearInReview/Status")" '"isAdmin":false'
    expect 'plain user: settings refused' "$(code -H "$VH" "$J/YearInReview/Admin/Configuration")" '403'
    expect 'plain user: rebuild refused' "$(code -X POST -H "$VH" "$J/YearInReview/Admin/Rebuild")" '403'
else
    echo '  FAIL  could not create a viewer to test with'
    fails=$((fails + 1))
fi

step 'the key stays on the server'
REPORT_FILE=$(find "$WORK/config" -path '*reports*' -name '*.json' | head -1)
expect 'not in the report the browser reads' "$(grep -c 'stub-key' "$REPORT_FILE")" '0'
expect 'not in the script the browser runs' "$(curl -s -H "$HDR" "$J/YearInReview/Client/Script" | grep -c 'stub-key')" '0'
expect 'not in a plain user status' "$(curl -s -H "$VH" "$J/YearInReview/Status" | grep -c 'stub-key')" '0'
expect 'not readable by a plain user' "$(curl -s -H "$VH" "$J/YearInReview/Admin/Configuration" | grep -c 'stub-key')" '0'

step 'the injection middleware leaves the rest of the server alone'
expect_contains 'system info is still json' "$(curl -s -H "$HDR" -H 'Accept: text/html' "$J/System/Info")" '"ServerName"'
expect_contains 'items are still json' "$(curl -s -H "$HDR" -H 'Accept: text/html' "$J/Items?Limit=1")" 'TotalRecordCount'
expect 'an unknown path is still 404' "$(code -H "$HDR" -H 'Accept: text/html' "$J/YearInReview/Nope")" '404'

step 'clearing the cache forces a rebuild'
expect 'clear accepted' "$(code -X POST -H "$HDR" "$J/YearInReview/Admin/ClearCache")" '200'
curl -s -o /dev/null -H "$HDR" "$J/YearInReview/Report?year=2025"
expect 'history was pulled again' "$([ "$(docker logs jwr-stub 2>&1 | grep -c 'history page=')" -gt "$before" ] && echo yes || echo no)" 'yes'

step 'the release window gates the tab, and nothing else'
# Two windows are derived from today so this passes whenever it runs: one that certainly contains
# today, one that certainly excludes it. The dates are compared as MMDD numbers; the 10# base keeps
# "08" and "09" out of octal.
TODAY=$((10#$(date -u +%m%d)))
if [ "$TODAY" -ge 1226 ] || [ "$TODAY" -le 131 ]; then
    SM=3; SD=1; EM=3; ED=31      # running inside Dec 26 - Jan 31, so shut it with a March window
else
    SM=12; SD=26; EM=1; ED=31
fi
SHUT=$(printf '%s' "$PATCHED" | sed     -e "s#\"releaseStartMonth\":[0-9]*#\"releaseStartMonth\":$SM#"     -e "s#\"releaseStartDay\":[0-9]*#\"releaseStartDay\":$SD#"     -e "s#\"releaseEndMonth\":[0-9]*#\"releaseEndMonth\":$EM#"     -e "s#\"releaseEndDay\":[0-9]*#\"releaseEndDay\":$ED#"     -e 's#"showToAdministratorsOutsideWindow":[a-z]*#"showToAdministratorsOutsideWindow":false#'     -e 's#"adminOnly":[a-z]*#"adminOnly":false#')
put() { curl -s -o /dev/null -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$1" "$J/YearInReview/Admin/Configuration"; }
menu() { curl -s -H "$HDR" "$J/web/ConfigurationPages" | grep -c 'Year in Review'; }
page() { code -H "$HDR" "$J/web/ConfigurationPage?name=Year%20in%20Review"; }

# Development mode first: the window is shut, but the admin is working on it.
put "$(printf '%s' "$SHUT" | sed 's#"adminOnly":false#"adminOnly":true#')"
expect_contains 'development mode was stored' "$(curl -s -H "$HDR" "$J/YearInReview/Admin/Configuration")" '"adminOnly":true'
expect 'development mode keeps the page in the menu' "$(menu)" '1'
expect 'and the page still opens' "$(page)" '200'
expect_contains 'administrators still get the tab' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"visible":true'
if [ -n "$VTOKEN" ]; then
    expect 'development mode hides the tab from a plain user'         "$(curl -s -H "$VH" "$J/YearInReview/Status" | grep -c '"visible":true')" '0'
    expect_contains 'and tells them why' "$(curl -s -H "$VH" "$J/YearInReview/Status")" 'administrators only'
fi

# Out of season, development mode off, administrator preview off: the tab goes away for everybody. The
# settings page does not. Until 0.1.0.3 it did, and a plugin installed out of season - which is when
# plugins get installed - could only be configured by stopping the server and editing
# plugins/configurations/Jellyfin.Plugin.YearInReview.xml, because its menu entry was gone, its address
# 404ed and its endpoints answered 403. Jellyfin lists dashboard pages for administrators only, so
# there was never anything for that to protect.
put "$SHUT"
expect 'out of season the entry stays in the dashboard menu' "$(menu)" '1'
expect 'out of season the page opens' "$(page)" '200'
expect 'out of season the settings endpoint answers' "$(code -H "$HDR" "$J/YearInReview/Admin/Configuration")" '200'
expect_contains 'and the settings say nothing about being closed'     "$(curl -s -H "$HDR" "$J/YearInReview/Admin/Configuration")" '"jellystatUrl"'
expect 'out of season a rebuild can still be started' "$(code -X POST -H "$HDR" "$J/YearInReview/Admin/Rebuild")" '200'
# The body and not only the status: the settings page reads these fields, and until 0.1.0.7 it read a
# list where a count belonged, so `if (result.failures)` said yes to an empty list and a clean run
# announced failures it could not name. A rebuild that worked has to be able to say so, in a number.
expect_contains 'a rebuild that worked says so with a number' "$(curl -s -X POST -H "$HDR" "$J/YearInReview/Admin/Rebuild")" '"failed":0'
expect_contains 'the window itself reports that it is shut' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"unlocked":false'
expect_contains 'an administrator who turned the preview off loses the tab' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"visible":false'
if [ -n "$VTOKEN" ]; then
    expect 'out of season a plain user loses it too'         "$(curl -s -H "$VH" "$J/YearInReview/Status" | grep -c '"visible":true')" '0'
fi

step 'and the tab comes back when the window opens'
put "$PATCHED"
expect 'the page is still listed' "$(menu)" '1'
expect_contains 'the window is open' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"unlocked":true'
expect_contains 'the tab is back for everyone' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"visible":true'

step 'server side complaints about this plugin'
# The stub puts one element in "results" that is not an object at all, on purpose, and the plugin is
# expected to say so and carry on (checked with the report above). That warning is the point; any other
# WRN or ERR from this plugin means something went wrong.
WARNINGS=$(docker logs jwr-smoke 2>&1 | grep -E '\[(WRN|ERR)\]' | grep -i 'yearinreview' \
    | grep -v -e 'Jellystat activity row that could not be read' -e 'Jellystat row(s) for this user' | tail -10)
if [ -n "$WARNINGS" ]; then
    echo "$WARNINGS"
    echo '  FAIL  the plugin logged warnings or errors'
    fails=$((fails + 1))
else
    echo '  ok    none'
fi

printf '\n'
if [ "${1:-}" = '--keep' ]; then
    echo "left running: http://127.0.0.1:$PORT$BASE_URL - sign in as root / $PASS"
    echo "teardown:     docker rm -f jwr-smoke jwr-stub"
else
    docker rm -f jwr-smoke jwr-stub >/dev/null
    rm -rf "$WORK"
fi

if [ "$fails" -gt 0 ]; then
    echo "FAIL  $fails check(s)"
    exit 1
fi
echo 'PASS'
