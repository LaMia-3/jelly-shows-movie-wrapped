# Year in Review

A yearly playback retrospective for Jellyfin, in the shape of a tab on the home page. Each user gets
their own: hours watched, split between movies and TV, most-watched titles with posters, favourite
genres, which weekdays and hours they watch at, the longest binge, and a rank against everyone else on
the server.

The tab is released rather than always there. Set a window — December 26 to January 31 by default — and
it appears for everyone on those dates every year and hides itself again afterwards. The computed report
stays on disk, so nothing is lost when the window closes.

Built for **Jellyfin 12.4** (.NET 10). Play history comes from a self-hosted
[Jellystat](https://github.com/CyberMonads/jellyfin-stats); titles, genres and posters come from this
Jellyfin library.

## What it does

- Adds one tab to the home tab strip, next to Movies, TV, Music.
- Minutes watched this year, movies versus TV, as an honest share rather than a rounded boast.
- Top movies and top shows by time watched, linking to the item page.
- Top genres, top apps and devices, busiest day of the week, busiest hour of the day.
- Longest binge in one sitting, first and last thing watched, and a handful of one-line highlights.
- Total comparison against the previous year, if you want it.
- Rank: what number you are among the users on this server.
- Admin tools in the tab footer and a settings page in the dashboard: test the Jellystat connection,
  rebuild for everyone, clear the cache.

## Requirements

| | |
| --- | --- |
| Jellyfin | 12.4 or newer. Earlier 12.x builds need a rebuild against their own `Jellyfin.Controller`. |
| Jellystat | 2.x, watching this Jellyfin server, with an API key generated in its settings. |
| Users | The user must exist in Jellystat. It syncs accounts from Jellyfin, so this is normally automatic; a user created after Jellystat last synced has no history to read. |
| History | Jellystat only knows what happened while it was running, and only what its own retention setting kept. A retrospective of a year that predates your Jellystat install will look thin, and no amount of plugin work will fix that. |

## Install

No catalog entry yet, so this is a manual install.

1. Build the package:

   ```sh
   ./build.sh
   ```

   Needs Docker only. It runs the .NET 10 SDK inside a container, so nothing has to be installed on the
   build machine, and caches NuGet packages in a named volume (`jwr_nuget`) so later builds are quick.

2. Extract `dist/year-in-review_<version>.zip` into a folder of your own naming under Jellyfin's plugin
   directory, keeping the files at the top level of it:

   ```text
   <jellyfin data>/plugins/year-in-review/
       Jellyfin.Plugin.YearInReview.dll
       Jellyfin.Plugin.YearInReview.pdb
       Jellyfin.Plugin.YearInReview.deps.json
       meta.json
   ```

3. Restart Jellyfin. Catalog-installed plugins hot-load; a manually placed folder is picked up on start.

4. Jellyfin dashboard → **Plugins → Year in Review**. Fill in the Jellystat URL and API key, press
   **Test connection**, then save.

5. Still in the settings page, press **Rebuild reports for everyone** once. Otherwise the first person to
   open the tab waits for their report while it builds.

6. Open the home page. If the tab is not there, the reason is in the server log with a `Year in Review`
   prefix, and the status endpoint answers directly:

   ```sh
   curl -H "Authorization: MediaBrowser Token=<token>" \
        http://<server>:8096/YearInReview/Status
   ```

   It returns `visible`, plus a `reason` string saying which rule stopped it.

## How the release window works

One pair of dates, repeating every year: opens on month/day, closes on month/day. A close date *earlier*
than the open date means the window runs across a new year, which is what a December-to-January release
needs. The review year is the year the window *opened* in, so a window opening 2026-12-26 reviews 2026 and
stays open until 2027-01-31.

Everything is evaluated in one time zone, yours, so "opens on the 26th" means the 26th where you are, not
00:00 UTC.

Related settings:

- **Show administrators the tab outside the window** — preview before release day.
- **Offer the year still in progress as a running total** — off means numbers only appear once the
  reviewed year has finished, so nobody sees a partial year mistook for a final one.
- **Review this year regardless of the calendar** — testing escape hatch; set 2024 and the tab points at
  2024 today.

## Settings worth knowing

- **Jellystat URL** — the address *Jellyfin* can reach, not the one in your browser. From a container,
  that is usually a Docker network name, not `localhost`.
- **Shift Jellystat timestamps by this many hours** — Jellystat stores its inserted-at column as a
  timestamp without a time zone, so what it wrote depends on how that container was configured. If
  late-night watching lands on the following day, or early-morning watching on the day before, set this to
  your UTC offset.
- **Shortest play that counts** — drops scrubbing. 30 seconds is a reasonable default.
- **Maximum pages per report** — a stop loss on how much history one report reads. If it truncates, the
  report says so in its footer instead of quietly reporting a smaller number.
- **Never show the tab for these users** — shared and service accounts. The exclusion is enforced in the
  API too, not only in the browser.
- **Include administrators in the pre-build and the ranking** — off leaves you out of the totals everybody
  is ranked against, while your own report still builds on demand.

## The Jellystat API key

The plugin talks to Jellystat with Jellystat's own API key, sent as the `x-api-token` header on every
request. Jellystat has one key for the whole server rather than a key per user, and it is entered by a
Jellyfin administrator: **Dashboard -> Plugins -> Year in Review -> Jellystat API key**. The field is
masked, with a show toggle, and clearing it and saving disconnects the plugin.

- Where to find it: in Jellystat, Settings, the API key.
- Nothing works without it. With no key the tab stays hidden, `Status` reports `reason` as Jellystat not
  being configured, and the client refuses to make the call rather than sending an unauthenticated one.
- It is used server-side only. The browser never receives it and no browser request carries it; the tab
  authenticates to *Jellyfin* with the signed-in user's own access token, and the plugin adds the Jellystat
  key when it fetches that user's rows.
- It is stored like every other Jellyfin plugin setting, as plaintext XML in the data directory. Anyone
  with write access to that directory can read it, so treat the data directory as you would any file
  holding credentials.
- To rotate: paste the new key, press **Test connection**, save. A wrong key answers `API key rejected
  (401) by <url>` instead of failing silently.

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
| Works on the LAN, broken behind a reverse proxy | Every asset URL the plugin emits is relative on purpose, so a `/jellyfin` path base resolves. If it still breaks, check that the proxy passes `Authorization` through on `/YearInReview/*`. |
| Tab visible for a service account | Add it to the exclusion list; saving clears the cache, so it disappears on the next page load. |
| Nothing in the log | The log category is `Jellyfin.Plugin.YearInReview`. Set that to `Debug` for one page-by-page account of what was read and dropped. |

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
meta.json                              manifest; its version is the release version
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
  `HEAD` alone and handles a gzipped or brotli body. Emitted URLs are absolute and carry `Request.PathBase`,
  because the document lives under `/web/` while the plugin's routes sit at the server root: a URL relative
  to the document resolves to `/web/YearInReview/...`, which 404s.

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
and is not rebuilt until the cache is cleared, that anonymous and non-admin callers are refused, and that
the middleware leaves `/System/Info` and `/Items` alone. It exits non-zero on the first failing expectation,
and `--keep` leaves both containers up so the tab can be opened in a browser at `http://127.0.0.1:8097`.

Two known limits: in Docker the server does not adopt a `BaseUrl` path base under a port mapping and does
not honour `X-Forwarded-Prefix`, so the prefixed variant of the injected URLs can only be checked behind
the proxy you actually run; and with Git Bash, `docker -v` needs `MSYS_NO_PATHCONV=1` (or the `C:\...`
form of the path) or the mount silently lands somewhere useless.

### CI

`.github/workflows/build.yaml` builds on push and on tags, and attaches the package to a release. Move it
to `.forgejo/workflows/` unchanged if the repository lives on Forgejo — the syntax it uses is common to
both. `action.yml` in the root is the plugin-repository publishing step from the Jellyfin plugin template;
it only matters if you intend to serve a plugin catalog from `gh-pages`.

Before publishing anywhere, edit `meta.json`: `ownerUrl`, `url` and `versions` point at
`example.invalid` placeholders, and `guid` is this plugin's identity — changing it later means every
installation has to be re-added.

## License

GPL-3.0-only, matching Jellyfin itself. See `LICENSE`.

Written from scratch for this server. It shares an idea with other "wrapped" plugins, and the Jellyfin
plugin template's CI files, and nothing else.
