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
            const mine = ROWS.map((row, i) => ({
                Id: i + 1, ...row, UserId: userid, UserName: 'root', IsPaused: false, PlayMethod: 'DirectPlay'
            }));
            console.log(`history page=${page} size=${size} filters=${url.searchParams.get('filters')}`);
            return json(200, {
                current_page: page,
                pages: Math.ceil(mine.length / size),
                size,
                totals: mine.length,
                results: mine.slice((page - 1) * size, page * size)
            });
        });
        return;
    }

    json(404, { message: 'no such route' });
}).listen(3001, () => console.log('stub jellystat on 3001'));
STUB

docker network create jwr-net >/dev/null 2>&1 || true
docker rm -f jwr-stub jwr-smoke >/dev/null 2>&1
docker run -d --name jwr-stub --network jwr-net --network-alias jellystat \
    -v "$ROOTW/tools/smoke/.run:/app" -w /app node:22-alpine node jellystat_stub.mjs >/dev/null

# --- fresh Jellyfin with the freshly built plugin -------------------------
rm -rf "$WORK/config"
mkdir -p "$WORK/config/plugins/year-in-review" "$WORK/media"
if [ ! -f "$ROOT/dist/publish/Jellyfin.Plugin.YearInReview.dll" ]; then
    echo "no build found; run ./build.sh first" >&2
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
    curl -s "$DOC" | grep -q '</head>' && break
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
if ! curl -s "$DOC" | grep -q '</head>'; then
    echo "nothing served at $DOC"
    if [ -n "$BASE_URL" ]; then
        echo "Jellyfin ignored BaseUrl=$BASE_URL - under Docker's port mapping it does not adopt a"
        echo "path base, and it does not honour X-Forwarded-Prefix either. Check the prefix behaviour"
        echo "behind the reverse proxy you actually intend to use."
    fi
    exit 2
fi
HTML=$(curl -s "$DOC")
echo "$HTML" | grep -o '<link rel="stylesheet"[^>]*YearInReview[^>]*>'
echo "$HTML" | grep -o '<script src="[^"]*YearInReview[^>]*>'
prefix=${BASE_URL#http://127.0.0.1:$PORT}
expect_contains 'stylesheet tag points at the plugin' "$HTML" "$prefix/YearInReview/Client/Styles"
expect_contains 'script tag points at the plugin' "$HTML" "$prefix/YearInReview/Client/Script"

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

step 'the settings page follows the release window, without a restart'
# Two windows are derived from today so this passes whenever it runs: one that certainly contains
# today, one that certainly excludes it. The dates are compared as MMDD numbers; the 10# base keeps
# "08" and "09" out of octal.
TODAY=$((10#$(date -u +%m%d)))
if [ "$TODAY" -ge 1226 ] || [ "$TODAY" -le 131 ]; then
    SM=3; SD=1; EM=3; ED=31      # running inside Dec 26 - Jan 31, so shut it with a March window
else
    SM=12; SD=26; EM=1; ED=31
fi
SHUT=$(printf '%s' "$PATCHED" | sed \
    -e "s#\"releaseStartMonth\":[0-9]*#\"releaseStartMonth\":$SM#" \
    -e "s#\"releaseStartDay\":[0-9]*#\"releaseStartDay\":$SD#" \
    -e "s#\"releaseEndMonth\":[0-9]*#\"releaseEndMonth\":$EM#" \
    -e "s#\"releaseEndDay\":[0-9]*#\"releaseEndDay\":$ED#" \
    -e 's#"showToAdministratorsOutsideWindow":[a-z]*#"showToAdministratorsOutsideWindow":false#' \
    -e 's#"hideDashboardPageOutsideWindow":[a-z]*#"hideDashboardPageOutsideWindow":true#' \
    -e 's#"keepAdminDashboardLink":[a-z]*#"keepAdminDashboardLink":false#' \
    -e 's#"adminOnly":[a-z]*#"adminOnly":false#')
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
    expect 'development mode hides the tab from a plain user' \
        "$(curl -s -H "$VH" "$J/YearInReview/Status" | grep -c '"visible":true')" '0'
    expect_contains 'and tells them why' "$(curl -s -H "$VH" "$J/YearInReview/Status")" 'administrators only'
fi

# Sealed: dev mode off, no back door. Nothing here restarts the server - Jellyfin asks the plugin what
# pages it has every time the dashboard loads, which is the whole reason this is possible at all.
put "$SHUT"
expect 'sealed: absent from the dashboard menu' "$(menu)" '0'
expect 'sealed: the page address stops answering' "$(page)" '404'
expect 'sealed: the settings endpoint refuses' "$(code -H "$HDR" "$J/YearInReview/Admin/Configuration")" '403'
expect_contains 'and says how to get back in' "$(curl -s -H "$HDR" "$J/YearInReview/Admin/Configuration")" \
    'plugins/configurations/Jellyfin.Plugin.YearInReview.xml'
expect 'sealed: a rebuild refuses too' "$(code -X POST -H "$HDR" "$J/YearInReview/Admin/Rebuild")" '403'
expect_contains 'sealed: administrators lose the tab as well' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"visible":false'

# Sealed means sealed: the api cannot undo it, which is why the refusal names a file instead of a
# button. Asserting that keeps the message honest - it is the only instruction anyone gets.
expect 'sealed: it cannot be reopened over the api' \
    "$(code -X POST -H "$HDR" -H 'Content-Type: application/json' -d "$PATCHED" "$J/YearInReview/Admin/Configuration")" '403'

step 'the way back in is the settings file'
# The refusal names one file, so the harness performs that recovery instead of trusting the wording -
# and performs it the way the sentence says: stopped, editing the element that is already in the file.
# Appending a second element while the server runs is the mistake to avoid: Jellyfin writes the whole
# settings object back in its own order, and the reader keeps the first copy of a repeated element, so
# the appended one loses. That was learned from this test failing.
# Edited from the host: the settings directory is bind mounted, which is also the point - this is the
# file an administrator would open, at the path the refusal message gives.
SETTINGS="$WORK/config/plugins/configurations/Jellyfin.Plugin.YearInReview.xml"
wait_up() {
    for _ in $(seq 1 60); do
        [ "$(code -H "$HDR" "$J/System/Info")" = '200' ] && return 0
        sleep 2
    done
    return 1
}
docker stop jwr-smoke >/dev/null
if grep -q KeepAdminDashboardLink "$SETTINGS"; then
    sed -i 's#<KeepAdminDashboardLink>[a-z]*</KeepAdminDashboardLink>#<KeepAdminDashboardLink>true</KeepAdminDashboardLink>#' "$SETTINGS"
else
    sed -i 's#</PluginConfiguration>#  <KeepAdminDashboardLink>true</KeepAdminDashboardLink></PluginConfiguration>#' "$SETTINGS"
fi
expect 'the file says the page may be opened' \
    "$([ "$(grep -c '<KeepAdminDashboardLink>true<' "$SETTINGS")" -ge 1 ] && echo yes || echo no)" 'yes'
docker start jwr-smoke >/dev/null
wait_up
expect 'the page answers again' "$(page)" '200'
expect 'and the endpoints with it' "$(code -H "$HDR" "$J/YearInReview/Admin/Configuration")" '200'
expect 'still absent from the menu while the window is shut' "$(menu)" '0'

step 'and everything comes back when the window opens'
put "$PATCHED"
expect 'the menu lists it again' "$(menu)" '1'
expect 'the page opens' "$(page)" '200'
expect_contains 'the tab is back for everyone' "$(curl -s -H "$HDR" "$J/YearInReview/Status")" '"visible":true'

step 'server side complaints about this plugin'
WARNINGS=$(docker logs jwr-smoke 2>&1 | grep -E '\[(WRN|ERR)\]' | grep -i 'yearinreview' | tail -10)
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
