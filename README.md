# Year in Review

A Spotify-Wrapped-style year in review for your own Jellyfin, as a tab on the home page. Hours watched,
the titles you actually sat through, genres, which days and hours you watch, your longest binge — built
from your own [Jellystat](https://github.com/Jellystat-Project/Jellystat) history and your own library.
Released on a schedule: a year shows up once, then retires itself.

> [!NOTE]
> Written by an AI, reviewed and tested by a person, not advertised. Read
> [About this code](#about-this-code) at the bottom before installing.

## What it looks like

<!--
  Screenshots go in docs/img/ (drop the files there, then uncomment).
  Worth capturing, in this order:
    tab.png        - the home page with the Year in Review tab, report showing
    totals.png     - the top of the report: hours, movies vs shows, comparison to last year
    tops.png       - top movies and top shows with posters
    charts.png     - day-of-week and time-of-day charts
    highlights.png - first watch, longest binge, longest day
    admin.png      - dashboard settings page
    mobile.png     - the tab on a phone
-->

<!-- ![The Year in Review tab on the home page](docs/img/tab.png) -->
<!-- ![Hours, totals and last year's comparison](docs/img/totals.png) -->
<!-- ![Top movies and shows](docs/img/tops.png) -->
<!-- ![When you watch](docs/img/charts.png) -->
<!-- ![Highlights: first watch, longest binge, longest day](docs/img/highlights.png) -->
<!-- ![Dashboard settings](docs/img/admin.png) -->
<!-- ![On a phone](docs/img/mobile.png) -->

## What it does

- Adds **one tab to the home page** for each signed-in user. Nothing to click through, no separate site,
  no iframe.
- Per user, per year: total hours, movies versus shows, most-watched movies and shows, genres, which days
  of the week and hours of the day the watching happened, number of active days, and highlights - first
  watch of the year, longest binge, biggest single day, favourite device and client.
- **Play history comes from Jellystat**, which records every session with its watched duration. Titles,
  genres, years and posters come from **Jellyfin's own library**, so deleted or renamed items still count
  the time they took and the report still names them.
- **Reports are built once and cached** as JSON on disk, so opening the tab is instant and Jellystat is not
  re-queried per viewer. A scheduled task pre-builds them ahead of the release, so on the day the tab opens
  the work is already done even with a full house.
- **A release window, not a permanent page.** Set it to open on 26 December and close 31 January and the tab
  simply stops appearing afterwards. The computed report stays on disk for next year to compare against.
- **Per-user rankings**, when enabled: 14th most-watched hour on this server, computed from everyone's
  cached totals.
- Admin tools where they are useful: Test connection, Rebuild now, Clear cache - both in the dashboard and
  in a collapsed block at the foot of the tab.
- One Jellyfin administrator supplies the Jellystat API key in the dashboard. The key never reaches a
  browser. See [The Jellystat API key](#the-jellystat-api-key).

Nothing phones home. The plugin talks to your Jellystat and your Jellyfin and nowhere else.

## Requirements

| | |
| --- | --- |
| Jellyfin | 12.4 or newer (`targetAbi` 12.4.0.0, `net10.0`) |
| Jellystat | 2.x, watching this Jellyfin server, with an API key generated in its settings |
| Network | The Jellyfin server must be able to reach Jellystat. A browser URL is often not a server-reachable URL. |
| History | Jellystat only knows what it recorded since it was installed. A first year looks short. |

## Install

### Option A - add the plugin manifest (recommended once published)

A Jellyfin plugin catalog is one JSON file that points at the plugin manifest, which in turn points at the
zip. For this plugin, both are placeholders until they are published:

```text
plugin manifest:   https://REPLACE-ME/YearInReview/manifest.json
repository (repo.json): https://REPLACE-ME/YearInReview/repo.json
```

To add it to Jellyfin:

1. Dashboard → **Plugins** → **Plugin repositories** (or "Catalogs") → add a repository, and paste the
   `repo.json` URL above once it is real.
2. Dashboard → **Plugins** → **Install** → find **Year in Review** → install.
3. Restart Jellyfin when prompted.

Until the URLs above exist, use option B. See [Publishing](#publishing) for what has to change to make them
real, and note that this plugin is deliberately not submitted to the official catalog.

### Option B - install the package by hand

Grab `year-in-review_<version>.zip` from the releases and extract it into a folder named
`year-in-review` inside your plugins directory:

```text
<jellyfin data>/plugins/year-in-review/
    Jellyfin.Plugin.YearInReview.dll
    Jellyfin.Plugin.YearInReview.pdb
    Jellyfin.Plugin.YearInReview.deps.json
    meta.json
```

Keep those four files at the top level of that folder - the loader looks for the DLL next to `meta.json`.
Then restart Jellyfin; a plugin is only read at startup.

On Docker the data directory is usually `/config`, so the path is
`/config/plugins/year-in-review/...`. If Jellyfin runs as a non-root user, make sure the new files are
readable by it.

### First run

1. Dashboard → **Plugins** → **Year in Review**.
2. **Jellystat URL** - from the Jellyfin server's point of view: `http://jellystat:3001` on a shared Docker
   network, `http://192.168.1.20:3001` on a LAN address. No trailing slash.
3. **Jellystat API key** - from Jellystat's Settings.
4. Press **Test connection**. A green answer means the URL, the key and the network all agree.
5. Set the **release window**. To try it today, set the window to today's dates, press **Rebuild now**, and
   open the home page.
6. Everything else has a working default; leave it alone until something bothers you.

The tab is for regular users too. They see only their own year, whatever window and settings you choose.

## How the release window works

The window is a span of calendar dates that repeats every year, in the time zone you pick. Typical setup:
open 26 December, close 31 January.

- Outside the window there is no tab, no fetch, no trace of it.
- `Report year` is the year *before* the window opens, so a window in December 2026 reports 2026 through to
  31 January 2027 and compares it with 2025.
- Set the window to the whole year if you would rather the tab were always there.
- `Show live progress before the window opens` is the one knob that changes this: it puts the tab up early
  with the year still filling in, which is a nice tease or an annoyance depending on how you feel about
  seeing 41 hours of television so far.
- The scheduled task starts building reports `Pre-build lead days` before the window opens, hourly, and
  stops touching them once the window closes.

## Settings worth knowing

| Setting | Default | What it really does |
| --- | --- | --- |
| Jellystat URL | empty | Must be reachable *from the server*. A trailing slash produces double-slash URLs that some proxies reject. |
| Jellystat API key | empty | Sent as `x-api-token`. Nothing is attempted without it. |
| Time zone | server's local | Where a watch session counts as happening. This is what makes 01:00 belong to the right day. |
| Timestamp correction | 0 | Hours to add or subtract if Jellystat's clock is wrong. Prefer fixing the clock. |
| Shortest play counted | 60 s | Below this a row is not watched time. Stops 3-second "opened it, closed it" entries inflating totals. |
| Ignore paused rows | on | Jellystat logs pause events; they are not viewing. |
| Top list length | 10 | How many entries in each top list. |
| Report year override | 0 | Force a year. For testing, not for leaving set. |
| Users to exclude | empty | Case-insensitive names. The tab hides *and* the API refuses them, so it is not just visual. |

## The Jellystat API key

The plugin talks to Jellystat with Jellystat's own API key, sent as the `x-api-token` header on every
request. Jellystat has one key for the whole server rather than a key per user, and it is entered by a
Jellyfin administrator: **Dashboard → Plugins → Year in Review → Jellystat API key**. The field is masked,
with a show/hide toggle, and clearing it and saving disconnects the plugin.

- Where to find it: in Jellystat, Settings, the API key.
- Nothing works without it. With no key the tab stays hidden, `Status` reports Jellystat as not configured,
  and the client refuses to make the call rather than sending an unauthenticated one.
- It is used server-side only. The browser never receives it and no browser request carries it; the tab
  authenticates to *Jellyfin* with the signed-in user's own access token, and the plugin adds the Jellystat
  key when it fetches that user's rows.
- It is stored like every other Jellyfin plugin setting, as plaintext XML in the data directory. Anyone
  with write access to that directory can read it, so treat that directory as you would any file holding
  credentials.
- To rotate: paste the new key, press **Test connection**, save. A wrong key answers `API key rejected
  (401) by <url>` instead of failing silently.

One consequence of a server-wide key: the credentials can read *every* user's history. The plugin narrows
that itself - each request is filtered to the Jellyfin user id taken from the caller's auth header, never
from a form field - but a leaked key is a whole-server problem, not a single-account one.

## Where things live

- Settings: Jellyfin's usual plugin configuration XML.
- Built reports: `<jellyfin data>/plugins/Jellyfin.Plugin.YearInReview/reports/<year>/<user-id>.json`.
  One file per user per year, written atomically. Delete the folder to start over, or use the button.
- Scheduled task: **"Build Year in Review reports"**, hourly. It does nothing outside the lead-up to the
  window, so leaving it enabled all year costs one quick check an hour.

## Privacy

- The tab only ever asks for the signed-in user's own history. There is no endpoint that returns another
  user's report; the caller's identity comes from the Jellyfin auth header, not from a form field.
- Administrative endpoints require an elevated Jellyfin token *and* an administrator account.
- Jellystat's key is one key for the whole server, since that is what Jellystat offers. It is read only
  from the plugin's own settings and never sent to a browser. Settings responses do contain it, because
  the settings page has to show it; that is why those endpoints require elevation.
- The injected script authenticates with the access token alone. It deliberately does not send the
  `Client`, `Device`, `DeviceId` or `Version` headers, since doing so would rename the user's device entry
  in the admin panel as a side effect of viewing a report.
- Nothing is sent anywhere except your Jellystat and your Jellyfin. No analytics, no external requests.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| No tab at all | `GET /YearInReview/Status` and read `reason`. Usual causes: plugin off, Jellystat URL or key empty, outside the window, user excluded. |
| Tab appears, report never arrives | Press **Test connection**. A `401`/`403` from Jellystat means the API key is wrong; a refused connection means the URL is one Jellyfin cannot reach. |
| Hours look too small | Either the shortest-play threshold is high, or the report hit the page cap and says so in its footer, or Jellystat has no history that far back. |
| Everything is on the wrong day | Set the shift above, and check the time zone field. |
| Posters missing | Items were removed from the library, or the report was built while Jellyfin could not resolve those ids. Rebuild. |
| Only titles, no genres | Genres come from the library. If an item cannot be resolved, its time still counts, unnamed. |
| Ranking looks wrong | Rankings are built from cached reports. Rebuild all, then compare again. |
| Works on the server, 404 behind a proxy | The plugin builds its asset URLs absolute, with the path base it was given. Check that your proxy forwards the path base (`X-Forwarded-Prefix` or a configured `BaseUrl`). |

From a terminal, with an administrator's token:

```bash
curl -H "Authorization: MediaBrowser Token=<token>" \
     http://localhost:8096/YearInReview/Status
curl -H "Authorization: MediaBrowser Token=<token>" \
     -X POST http://localhost:8096/YearInReview/Admin/TestConnection
curl -H "Authorization: MediaBrowser Token=<token>" \
     -X POST "http://localhost:8096/YearInReview/Admin/Rebuild?year=2026"
```

## Development

```text
Jellyfin.Plugin.YearInReview/
    Api/YearInReviewController.cs      endpoints: status, report, admin, and the two client assets
    Client/wrapped.js                  the tab: injects itself, fetches, renders
    Client/wrapped.css                 styles, on Jellyfin's theme variables with fallbacks
    Configuration/PluginConfiguration.cs   every setting, plus validation and normalising
    Configuration/configPage.html      the dashboard form
    Jellystat/                         history rows and the paged client
    Models/WrappedReport.cs            what a report contains
    Services/ReleaseCalendar.cs        the window, in a time zone, across a year boundary
    Services/ReportAggregator.cs       rows -> report. Pure and static, the part worth testing
    Services/ReportService.cs          pull, resolve, aggregate, cache, rank
    Services/ItemResolver.cs           item ids -> titles, genres, posters, via ILibraryManager
    Services/ReportStore.cs            the on-disk JSON
    Services/UserAccess.cs             who is asking, and whether they may see this
    Tasks/PrebuildReportsTask.cs       the scheduled task
    WebInjection/                      puts the script tag into the served page
build.sh                               container build + package
meta.json                              the plugin manifest; its version is the release version
tools/ReportHarness/                   console checks for the calendar and the aggregation
tools/smoke/run.sh                     real Jellyfin 12.4, end to end, with a stub Jellystat
tools/apiprobe/                        reflection probe used to check 12.4 API shapes
```

Two things worth knowing before editing:

- **The client bundle is an embedded resource**, so a JavaScript change means rebuilding the DLL and
  restarting Jellyfin. There is no reload. The asset is served with an ETag over its contents, so browsers
  do pick up a new build without a hard refresh.
- **The injection middleware rewrites the served `index.html`** and nothing else: `/`, `/index.html`,
  `/web/index.html`, and `/web/index.html` with a query. Jellyfin 12 routes the SPA with hashes, so there
  are no extensionless server routes to catch, and pretending otherwise swallows API calls. It leaves
  `HEAD` alone and handles a gzipped or brotli body. Emitted URLs are absolute and carry
  `Request.PathBase`, because the document lives under `/web/` while the plugin's routes sit at the server
  root: a URL relative to the document resolves to `/web/YearInReview/...`, which 404s.

To bump the Jellyfin version, change `JellyfinVersion` in `Directory.Build.props`, `targetAbi` in
`meta.json`, and `targetAbi` in `.github/workflows/build.yaml` together, then rebuild and re-check the
tab. `tools/apiprobe` is there to answer "does this still exist in 12.5" without guessing.

### Checks

Nothing here needs a .NET SDK on the host; the build and the checks all run in the SDK container.

```bash
./build.sh                    # compile and package (this is what CI runs)
bash tools/smoke/run.sh       # the whole thing against a real server
```

`tools/ReportHarness` is the fast half: a console program that runs `ReleaseCalendar` and
`ReportAggregator` over a fixture year of history and checks the arithmetic, including the year boundary,
wrap-around windows, rows that arrive as bigint strings, and the settings that switch parts off. Run it
with `docker run --rm -v jwr_nuget:/root/.nuget/packages -v "$PWD":/src -w /src/tools/ReportHarness
--entrypoint bash mcr.microsoft.com/dotnet/sdk:10.0 dotnet run -c Release`.

`tools/smoke/run.sh` is the slow half and the one that catches wiring mistakes: it starts Jellyfin 12.4
plus a stub Jellystat, runs the first-run wizard, installs the freshly built DLL, and checks that the tags
land in the served page, that the assets and the config page serve, that a report builds and lands on disk
and is not rebuilt until the cache is cleared, that anonymous and non-admin callers are refused, that the
Jellystat key is actually sent and never leaks into a browser-visible response, and that the middleware
leaves `/System/Info` and `/Items` alone. It exits non-zero on a failing expectation, and `--keep` leaves
both containers up so the tab can be opened in a browser at `http://127.0.0.1:8097`.

Two known limits: in Docker the server does not adopt a `BaseUrl` path base under a port mapping and does
not honour `X-Forwarded-Prefix`, so the prefixed variant of the injected URLs can only be checked behind
the proxy you actually run; and with Git Bash, `docker -v` needs `MSYS_NO_PATHCONV=1` (or the `C:\...`
form of the path) or the mount silently lands somewhere useless.

### CI

`.github/workflows/build.yaml` builds on push and on tags, and attaches the package to a release. Move it
to `.forgejo/workflows/` unchanged if the repository lives on Forgejo — the syntax it uses is common to
both.

### Publishing

This is the part that has to change before the manifest URLs in [Install](#option-a--add-the-plugin-manifest-recommended-once-published)
stop being placeholders:

1. Edit `meta.json`: `owner`, `ownerUrl`, `url`, and `versions`. `versions` is the URL of the catalog file
   Jellyfin polls, so it has to be wherever you actually host it. `guid` is this plugin's identity - change
   it later and every existing installation has to be removed and re-added.
2. Publish the zip somewhere with a stable URL. A release on the repository is the usual answer; a tagged
   push builds and attaches it.
3. Produce the manifest and catalog. `jprm` does both from the zip and is what `action.yml` drives:
   `python -m jprm repo init <dir>` then `python -m jprm repo add --url <public-url> --plugin-url <zip-url>
   <dir> <zip>`, which writes `manifest.json` and `repo.json` for you. Serving that directory over HTTP gives
   you the two URLs to put in Jellyfin and back in `meta.json`.
4. Re-check the checksum: the catalog pins the package by digest, so an edited-and-reuploaded zip without a
   republished catalog will be refused. The CI log prints `sha256sum` of the package for exactly this reason.

`action.yml` in the root is the manifest manager from the Jellyfin plugin template (it publishes to
`gh-pages`). Its defaults point at LizardByte's repository - set `gh_pages_url`, `repository`,
`committer_name` and `committer_email` if you use it.

## License

GPL-3.0-only, matching Jellyfin itself. See `LICENSE`.

Written from scratch for this server. It shares an idea with other "wrapped" plugins, and the Jellyfin
plugin template's CI files, and nothing else.

## About this code

**This plugin was written by an AI** (the [pi](https://github.com/badlogic/pi-mono) coding agent), then
**reviewed and tested by a person** - me.

By "tested" I mean real checks, not vibes: `./build.sh` compiles clean against Jellyfin 12.4, 77 logic
assertions pass in `tools/ReportHarness`, and 50 end-to-end assertions pass in `tools/smoke/run.sh` against
a real Jellyfin 12.4 server with a stubbed Jellystat, including who is allowed to call what and that the
API key never reaches a browser. That is genuinely more testing than a lot of hobby plugins get.

It is not, however, code that has spent a year surviving other people's servers, odd Jellystat versions,
weird reverse proxies, and the next Jellyfin update. It is a personal project on one server. Use at your
own risk: it touches your media server and reads everyone's watch history, so read the source before you
install it, keep an eye on it the first time, and don't blame me if it costs you an evening. There is no
warranty, of the implied or express kind, and no promise of support or of future updates.

**Because it was made with AI, I am not advertising it.** You will not find it in the official Jellyfin
plugin catalog, I am not posting it around, and I am not asking anyone to install it. If you found it and it
helps, good - the code is here, GPL and all.
