# Year in Review

A Spotify-Wrapped-style year in review for your own Jellyfin, as a tab on the home page. Hours watched,
the titles you actually sat through, genres, which days and hours you watch, your longest binge - built
from your own [Jellystat](https://github.com/Jellystat-Project/Jellystat) history and your own library.
Released on a schedule: a year shows up once, then retires itself.

> [!NOTE]
> Written by an AI, reviewed and tested by a person, not advertised. Read
> [About this code](#about-this-code) at the bottom before installing.

## What it looks like

One scrolling page per year: the hours first, then how they split between movies and shows, the
highlights, the titles you actually sat through with their posters, the genres, when in the week you
watch, and which devices did it. Screenshots are the last thing missing from this file; the list of them
lives in [`docs/img/`](docs/img/).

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

| Requirement | Notes |
| --- | --- |
| Jellyfin | 12.4 or newer (`targetAbi` 12.4.0.0, `net10.0`) |
| Jellystat | 2.x, watching this Jellyfin server, with an API key generated in its settings |
| Network | The Jellyfin server must be able to reach Jellystat. A browser URL is often not a server-reachable URL. |
| History | Jellystat only knows what it recorded since it was installed. A first year looks short. |

## Install

### Option A - add the plugin catalog (recommended)

A Jellyfin plugin catalog is one JSON file: a list of packages, each with its versions, the URL of the
zip, and the zip's checksum. You add that file's address to Jellyfin once and installs come from it:

```text
https://raw.githubusercontent.com/LaMia-3/jelly-shows-movie-wrapped/main/manifest.json
```

That file is `manifest.json` in this repository, committed rather than deployed. Pushing a `v*` tag builds
the package, appends one entry to the file, and commits the package itself under `packages/` in the same
commit - so the catalog and the bytes it promises arrive together, and nothing you install depends on the
GitHub release staying put. There is no site to keep alive, and the catalog's history is a git log you can
read. A version already advertised is never rewritten: its number is spent. A second build of the same
version serves different bytes from the same URL, and every server that read the first checksum then fails
with "The checksum of the received data doesn't match" - an error that names nothing which could explain
it. CI refuses to publish a version the catalog already promises, for that reason. The code itself lives
on `git.nuggies.dev/LaMia` too; the GitHub repository is what runs CI and what Jellyfin reads, and it is a
commit ahead of the mirror between a release and the next sync.

Use that address and only that address. GitHub Pages may also serve this branch at
`https://lamia-3.github.io/jelly-shows-movie-wrapped/manifest.json`, a second copy of the same file that
lags `main` by however long a Pages build takes, so it can offer a checksum the release no longer serves.
If your server has it, switch to the address above and turn Pages off under repository settings.

To add it:

1. Dashboard → **Plugins** → **Plugin repositories** → **Add plugin repository**, paste the URL above, save.
2. Dashboard → **Plugins** → **Install** → **Year in Review** → install.
3. Restart Jellyfin when prompted. The plugin is only loaded at startup, so the tab will not appear until
   you do.

### Option B - install the package by hand

Grab `year-in-review_<version>.zip` from the releases - the same bytes the catalog points at - and
extract it into a folder named `year-in-review` inside your plugins directory:

```text
<jellyfin data>/plugins/year-in-review/
    Jellyfin.Plugin.YearInReview.dll
    Jellyfin.Plugin.YearInReview.pdb
    Jellyfin.Plugin.YearInReview.deps.json
    meta.json
```

Keep those four files at the top level of that folder - the loader looks for `meta.json` next to the DLL.
The folder name is yours to choose; when Jellyfin installs a plugin from a catalog it names the folder
after the plugin and version, which is why you may see `Year in Review_0.1.0.0` there instead.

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
- **The dashboard settings page is open all year.** It used to close itself with the tab, and that turned
  into a lockout: set the plugin up in November and by December you could no longer reach the page that
  sets the dates, because the page that sets the dates was inside the window. A scheduled task cannot
  answer "is the API key correct yet?" either, so the key has to be enterable before the window opens.
  The cost is one menu entry for a plugin that is used once a year; the alternative was worse.
- `Development mode` counts the window as open for everyone, tab and reports, whatever the dates say. It
  is for trying things out; the reports it shows are live ones, so switch it off before you believe them.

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
| Development mode | off | Treats the window as open for everyone, tab and live reports alike, whatever the dates say. For testing; switch it off before believing the numbers. |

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

- Settings: `<jellyfin data>/plugins/configurations/Jellyfin.Plugin.YearInReview.xml` - named after the
  plugin's assembly rather than its display name, and not in the plugin's own folder. Stop Jellyfin before
  editing it: the running server writes the whole file back whenever anything is saved, and where an element
  appears twice the first one wins.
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

## License

GPL-3.0

## About this code

**This plugin was written by an AI** (the [pi](https://github.com/badlogic/pi-mono) coding agent), then
**reviewed and tested by a person** - me.

It is a personal project on one server. Use at your own risk: it touches your media server and reads
everyone's watch history, so read the source before you install it, keep an eye on it the first time, and
don't blame me if it costs you an evening. There is no warranty, of the implied or express kind, and no
promise of support or of future updates.

**Because it was made with AI, I am not advertising it.** I am not posting it around, and I am not asking
anyone to install it. If you found it and it helps, good - the code is here and available for you to change.
