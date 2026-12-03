/*
 * Jellyfin Year in Review - the header entry and the report it opens.
 *
 * This runs inside the prebuilt web client, which offers no plugin API for adding a page, so the
 * plugin injects this script into index.html and this script adds its own entry point.
 *
 * Where the entry goes depends on which header the client is actually showing:
 *
 *   - Modern layout (Jellyfin 10.9+ / 12.x, the default): the visible header is a MUI AppBar and
 *     the client keeps the legacy header markup only as a compatibility stub, in a wrapper it
 *     hides itself - upstream RootAppRouter renders
 *     <AppHeader isHidden={layoutManager.modern || isNewLayoutPath} /> with the comment "these
 *     components are not used with the new layouts ... we use display: none to hide them". So the
 *     old .headerTabs strip, and Home and Favorites with it, is in the DOM at height zero: a tab
 *     added there can never be seen. The entry is added to the AppBar's own nav instead, styled by
 *     borrowing the class list of a neighbouring button, and clicking it opens the report in a
 *     full-screen layer this file owns.
 *   - Legacy layout (an older client, or a client forced off the modern layout): the old
 *     emby-tabs mechanism still works and is the nicer fit, so the tab and panel are added the way
 *     the client adds its own.
 *
 * The header is rebuilt whenever the client changes page, so a MutationObserver re-adds whatever
 * disappeared. Everything here is additive: remove the plugin and the client is exactly what it was.
 */
(function () {
    'use strict';

    /* ---------------------------------------------------------------- where things live ---- */

    // Derived from this script's own URL rather than hardcoded, so a server mounted under a path
    // base ("/jellyfin") still resolves. This file is served from
    // <root>/YearInReview/Client/Script.
    var APP_ROOT = '/';
    var API = '/YearInReview/';
    try {
        if (document.currentScript && document.currentScript.src) {
            APP_ROOT = new URL('../../', document.currentScript.src).href;
            API = new URL('../', document.currentScript.src).href;
        }
    } catch (err) {
        // Ancient browser without URL: the defaults work for the common single-server install.
    }

    // The nav row of the modern MUI header: the server button and the library links live in this
    // Stack, which is where third-party header links already land. Not rendered on narrow screens,
    // where the same links move into a drawer, so the toolbar itself is the fallback.
    var MODERN_HEADER = 'header.MuiAppBar-root';
    var MODERN_NAV = 'header.MuiAppBar-root .MuiToolbar-root .MuiStack-root';
    var MODERN_TOOLBAR = 'header.MuiAppBar-root .MuiToolbar-root';
    var LINK_ID = 'wrHeaderLink';

    var PAGE_SELECTOR = '.homePage.pageWithAbsoluteTabs';
    var TABS_SELECTOR = '.headerTabs [is="emby-tabs"], .headerTabs .tabs-viewmenubar';
    var TAB_BUTTON = 'emby-tab-button';

    /* ----------------------------------------------------------------------- session ---- */

    function serverMatches(server, origin) {
        var addresses = [server.ManualAddress, server.LocalAddress, server.RemoteAddress, server.Address];
        for (var i = 0; i < addresses.length; i++) {
            if (!addresses[i]) {
                continue;
            }
            try {
                if (new URL(addresses[i]).href.toLowerCase().replace(/\/+$/, '') === origin) {
                    return true;
                }
            } catch (err) {
                // Not a URL, ignore.
            }
        }
        return false;
    }

    /**
     * The access token the web client is signed in with.
     *
     * jellyfin-web keeps its ApiClient module-private, so the credential store it writes is the
     * supported-looking way for injected code to authenticate. Only the token is taken: putting
     * Client/Device in the header makes the server rename the device row the token belongs to,
     * which would silently rewrite the user's "Jellyfin Web" entry in their device list.
     */
    function readToken() {
        var raw = null;
        try {
            raw = localStorage.getItem('jellyfin_credentials');
        } catch (err) {
            return null;
        }
        if (!raw) {
            return null;
        }

        var parsed;
        try {
            parsed = JSON.parse(raw);
        } catch (err) {
            return null;
        }

        var servers = (parsed && parsed.Servers) || [];
        var origin = (location.protocol + '//' + location.host).toLowerCase();
        var token = null;
        var tokenFromThisServer = false;
        var tokenTime = -1;

        for (var i = 0; i < servers.length; i++) {
            var server = servers[i];
            if (!server || !server.AccessToken) {
                continue;
            }
            var here = serverMatches(server, origin);
            var when = server.DateLastAccessed || 0;
            if ((here && !tokenFromThisServer) || (here === tokenFromThisServer && when > tokenTime)) {
                token = server.AccessToken;
                tokenFromThisServer = here;
                tokenTime = when;
            }
        }

        return token;
    }

    function request(path, method) {
        var headers = { Accept: 'application/json' };
        var token = readToken();
        if (token) {
            headers.Authorization = 'MediaBrowser Token="' + token + '"';
        }

        return fetch(API + path, {
            method: method || 'GET',
            headers: headers,
            cache: 'no-store'
        }).then(function (response) {
            if (response.status === 401) {
                throw new Error('not-signed-in');
            }
            if (!response.ok) {
                return response.text().then(function (body) {
                    throw new Error(messageFrom(response.status, body));
                });
            }
            return response.json();
        });
    }

    /* The plugin's own refusals are already sentences - a closed window, another user's year, a
       Jellystat that will not answer - so pass those through rather than show a status code. A 403
       is not a sign-in problem and must not be reported as one. */
    function messageFrom(status, body) {
        try {
            var parsed = JSON.parse(body);
            if (parsed && parsed.message) {
                return parsed.message;
            }
        } catch (err) {
            // An error page from a reverse proxy rather than the plugin.
        }

        if (status === 403) {
            return 'forbidden';
        }
        return 'The server answered ' + status + '.';
    }

    function messageFor(err) {
        if (err && err.message === 'not-signed-in') {
            return 'Sign in again to load your year.';
        }
        if (err && err.message === 'forbidden') {
            return 'This account is not allowed to see the review.';
        }
        return (err && err.message) || 'Could not reach the Year in Review plugin.';
    }

    /* ------------------------------------------------------------------- tiny DOM kit ---- */

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) {
            node.className = className;
        }
        if (text !== undefined && text !== null) {
            node.textContent = text;
        }
        return node;
    }

    function add(parent, tag, className, text) {
        var node = el(tag, className, text);
        parent.appendChild(node);
        return node;
    }

    function number(value) {
        return Math.round(value || 0).toLocaleString();
    }

    function hours(value) {
        var rounded = Math.round((value || 0) * 10) / 10;
        return rounded.toLocaleString(undefined, { maximumFractionDigits: 1 });
    }

    function when(iso, options) {
        if (!iso) {
            return '';
        }
        var date = new Date(iso);
        return isNaN(date.getTime()) ? '' : date.toLocaleString(undefined, options);
    }

    function urlFor(path) {
        try {
            return new URL(path, APP_ROOT).href;
        } catch (err) {
            return null;
        }
    }

    /* A link to a page of the client, which lives under /web and routes by fragment: "#/details"
       on the modern layout, the deprecated "#!/details" on the legacy one. Pointing straight at
       /details?id=... instead would ask the server for a file and get index.html back, which then
       loads a second copy of the client. */
    function routeLink(path) {
        return location.pathname + (state.mode === 'legacy' ? '#!/' : '#/') + path;
    }

    /* ---------------------------------------------------------------------- state ---- */

    var state = {
        status: null,
        statusAt: 0,
        report: null,
        year: null,
        selectedYear: null,
        busy: false,
        error: null,
        mode: null,
        link: null,
        overlay: null,
        index: -1,
        button: null,
        panel: null,
        tabsEl: null,
        bodyEl: null
    };

    /* ------------------------------------------------------------ which layout is this ---- */

    // "#/home" and the deprecated "#!/home" both mean the route "/home".
    function currentRoute() {
        var hash = (location.hash || '').replace(/^#!?\/?/, '');
        return '/' + hash.split('?')[0];
    }

    /* Not offsetParent: it is null for position: fixed, which is exactly what the client header
       uses, so it would report the visible header as missing. */
    function visible(node) {
        if (!node) {
            return false;
        }
        var box = node.getBoundingClientRect();
        if (box.width <= 0 || box.height <= 0) {
            return false;
        }
        var style = getComputedStyle(node);
        return style.display !== 'none' && style.visibility !== 'hidden';
    }

    /* Puts the tab's word in a span of its own.

       The rainbow lives on that span rather than on the entry, because a colour declared on the entry
       loses to the client: jellyfin-web paints hover and active-tab colours with rules that match the
       button, and a rule matching the element always beats an inherited colour. Nothing but wrapped.css
       matches the span, so the word keeps its gradient in both header layouts. */
    function setLabel(container, text) {
        var span = container.querySelector(':scope > .wrLabel');
        if (!span) {
            container.textContent = '';
            span = el('span', 'wrLabel');
            container.appendChild(span);
        }
        if (span.textContent !== text) {
            span.textContent = text;
        }
    }

    /* A link that opens a report has no business sitting over the player, and the full-screen
       player route keeps its AppBar in the DOM even though it renders no toolbar buttons. */
    function inPlayer() {
        return currentRoute() === '/video' || !!document.querySelector('.nowPlayingPage, .videoOsdBottom');
    }

    /* ---------------------------------------------------------- injection: both modes ---- */

    function label() {
        /* The word the server would have used. Status answers for the label normally, and says
           Wrapped when the setting is empty; this is only for the moment before the first answer. */
        return (state.status && state.status.tabLabel) || 'Wrapped';
    }

    function sync() {
        forget();

        if (inPlayer()) {
            closeReport();
            return;
        }

        // Modern first: while the AppBar exists and is on screen, the legacy tab strip under it is
        // the hidden compatibility stub and adding a tab there would be invisible.
        var host = visible(document.querySelector(MODERN_HEADER)) ? modernHost() : null;
        if (host) {
            state.mode = 'modern';
            syncHeaderLink(host);
            return;
        }

        state.mode = 'legacy';
        syncLegacyTab();
    }

    function forget() {
        if (state.link && !state.link.isConnected) {
            state.link = null;
        }
        if (state.overlay && !state.overlay.isConnected) {
            state.overlay = null;
            state.bodyEl = null;
        }
        if (state.button && !state.button.isConnected) {
            state.button = null;
        }
        if (state.panel && !state.panel.isConnected) {
            state.panel = null;
        }
    }

    /* ------------------------------------------------ injection: the modern header link ---- */

    /* Always the same shape - { node, before } - because an element cannot be distinguished from a
       descriptor by probing it: elements have .before and .insertBefore of their own. */
    function modernHost() {
        var nav = document.querySelector(MODERN_NAV);
        if (visible(nav)) {
            return { node: nav, before: null };
        }

        var toolbar = document.querySelector(MODERN_TOOLBAR);
        if (!visible(toolbar)) {
            return null;
        }

        // Narrow screens: no nav row, so sit in front of the icon group on the right rather than
        // after it, where a text link would push the avatar off screen.
        var children = toolbar.children;
        for (var i = 0; i < children.length; i++) {
            if (/MuiBox-root/.test(children[i].className || '')) {
                return { node: toolbar, before: children[i] };
            }
        }
        return { node: toolbar, before: null };
    }

    function syncHeaderLink(host) {
        if (!state.link) {
            var existing = document.getElementById(LINK_ID);
            if (existing && existing.parentNode === host.node) {
                state.link = existing;
            }
        }

        if (!state.link) {
            state.link = makeLink(host);
            if (host.before) {
                host.node.insertBefore(state.link, host.before);
            } else {
                host.node.appendChild(state.link);
            }
        }

        setLabel(state.link, label());
    }

    function makeLink(host) {
        var link = document.createElement('a');
        link.id = LINK_ID;
        link.href = location.pathname + location.search + location.hash;

        // Borrowing the class list of a real MUI button is what makes this look like the rest of
        // the row, icons, padding, hover and theme colours included, without shipping a copy of
        // emotion's generated CSS. An <a> rather than a <button> because the neighbours are links.
        var neighbour = host.node.querySelector('a.MuiButton-root');
        link.className = neighbour
            ? neighbour.className
            : 'MuiButtonBase-root MuiButton-root MuiButton-text MuiButton-textInherit MuiButton-sizeMedium MuiButton-colorInherit';
        setLabel(link, label());

        // The href is the page it is already on, so a click that somehow misses this handler - a
        // re-render that swaps the node and drops the listener, say - changes nothing instead of
        // navigating to a route the client does not have.
        link.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
            toggleReport();
        });

        return link;
    }

    /* ------------------------------------------------------------ the report layer ---- */

    function toggleReport() {
        if (state.overlay && state.overlay.isConnected) {
            closeReport();
        } else {
            openReport();
        }
    }

    function openReport() {
        if (state.overlay && state.overlay.isConnected) {
            return;
        }

        var overlay = el('div', 'wrOverlay');
        overlay.id = 'wrOverlay';
        overlay.setAttribute('role', 'region');
        overlay.setAttribute('aria-label', label());

        // Sits below the client header rather than over it, so the library nav stays usable and
        // the layer reads as content instead of a modal the client does not know about.
        var header = document.querySelector(MODERN_HEADER);
        var offset = header ? Math.round(header.getBoundingClientRect().height) : 0;
        overlay.style.setProperty('--wrOverlayTop', offset + 'px');

        var bar = add(overlay, 'div', 'wrOverlayBar');
        add(bar, 'div', 'wrOverlayTitle', label());
        var close = add(bar, 'button', 'wrOverlayClose', 'Close');
        close.type = 'button';
        close.addEventListener('click', closeReport);

        var scroll = add(overlay, 'div', 'wrOverlayScroll');
        state.bodyEl = add(scroll, 'div', 'wrInner');

        document.body.appendChild(overlay);
        document.body.classList.add('wrOverlayOpen');
        state.overlay = overlay;
        if (state.link) {
            state.link.setAttribute('aria-current', 'page');
        }

        ensureLoaded();
    }

    function closeReport() {
        if (state.overlay && state.overlay.parentNode) {
            state.overlay.parentNode.removeChild(state.overlay);
        }
        state.overlay = null;
        state.bodyEl = null;
        document.body.classList.remove('wrOverlayOpen');
        if (state.link) {
            state.link.removeAttribute('aria-current');
        }
    }

    /* The client owns navigation and this layer is not part of its router, so anything that moves
       the client elsewhere - a poster link, the back button, a keyboard shortcut - has to take the
       layer with it or it would hang over an unrelated page. */
    function onCloseTriggers() {
        document.addEventListener('keydown', function (event) {
            if (event.key === 'Escape') {
                closeReport();
            }
        });
        window.addEventListener('hashchange', closeReport);
        window.addEventListener('popstate', closeReport);
    }

    /* ------------------------------------------- injection: the legacy tab, old clients ---- */

    function makeButton(index) {
        // Built as markup because the tab buttons are custom-element upgrades ("is=emby-button"),
        // which the polyfill only applies to parsed nodes, and then upgraded if the polyfill is
        // present. Without the upgrade it is still a plain button and still clicks.
        var holder = el('div');
        holder.innerHTML = '<button type="button" is="emby-button" class="' + TAB_BUTTON + ' wrTabButton" data-index="' + index + '">'
            + '<div class="emby-button-foreground"></div></button>';
        var button = holder.firstChild;
        setLabel(button.querySelector('.emby-button-foreground'), label());
        return button;
    }

    function upgrade(node) {
        if (window.CustomElements && window.CustomElements.upgradeSubtree) {
            window.CustomElements.upgradeSubtree(node);
        }
    }

    function makePanel(index) {
        var panel = el('div', 'tabContent pageTabContent wrPanel');
        panel.setAttribute('data-index', String(index));
        panel.id = 'yearInReviewTab';
        state.bodyEl = add(panel, 'div', 'wrInner');
        return panel;
    }

    function syncLegacyTab() {
        var page = document.querySelector(PAGE_SELECTOR);
        var tabs = document.querySelector(TABS_SELECTOR);
        if (!page || !tabs) {
            // Not on the home page, or the header has not been built yet. Nothing to do; the
            // observer will call again once it has.
            return;
        }

        var slider = tabs.querySelector('.emby-tabs-slider') || tabs;

        if (!state.button) {
            var mine = slider.querySelector('.wrTabButton');
            if (mine) {
                state.button = mine;
                state.index = parseInt(mine.getAttribute('data-index'), 10);
            } else {
                state.index = slider.querySelectorAll('.' + TAB_BUTTON).length;
                state.button = makeButton(state.index);
                slider.appendChild(state.button);
                upgrade(slider);
            }
        }

        if (!state.panel || state.panel.parentNode !== page) {
            var stale = page.querySelector('#yearInReviewTab');
            if (stale && stale !== state.panel) {
                stale.parentNode.removeChild(stale);
            }
            state.panel = makePanel(state.index);
            page.appendChild(state.panel);
        }

        if (state.tabsEl !== tabs) {
            tabs.addEventListener('tabchange', onTabChange);
            state.tabsEl = tabs;
        }

        // A direct load can land with the tab already selected, in which case no event will come.
        if (state.panel.classList.contains('is-active')) {
            ensureLoaded();
        }
    }

    function onTabChange(event) {
        var index = event && event.detail ? parseInt(event.detail.selectedTabIndex, 10) : NaN;
        if (index === state.index) {
            ensureLoaded();
        }
    }

    /* ------------------------------------------------------------------- data loading ---- */

    function ensureLoaded() {
        if (!state.status) {
            loadStatus().then(function () {
                if (state.status && state.status.visible) {
                    sync();
                    ensureLoaded();
                }
            });
            return;
        }

        // The tab is normally absent outside the release window, but a window that closes while the
        // home page sits open, or a tab opened before the plugin noticed, still lands here. Asking
        // for that report only earns a refusal, so show the locked card instead.
        if (state.status.unlocked === false && !state.report) {
            state.busy = false;
            render();
            return;
        }

        if (state.busy || state.report) {
            render();
            return;
        }

        state.busy = true;
        render();

        var year = state.selectedYear || state.status.year;
        request('Report' + (year ? '?year=' + year : ''))
            .then(function (report) {
                state.report = report;
                state.year = report.year;
                state.error = null;
            })
            .catch(function (err) {
                state.error = messageFor(err);
            })
            .then(function () {
                state.busy = false;
                render();
            });
    }

    function loadStatus() {
        return request('Status')
            .then(function (status) {
                state.status = status;
                state.statusAt = Date.now();
                return status;
            })
            .catch(function (err) {
                state.error = messageFor(err);
                return null;
            });
    }

    /* ---------------------------------------------------------------------- rendering ---- */

    function render() {
        if (!state.bodyEl || !state.bodyEl.isConnected) {
            return;
        }

        while (state.bodyEl.firstChild) {
            state.bodyEl.removeChild(state.bodyEl.firstChild);
        }

        if (state.error && !state.report) {
            add(state.bodyEl, 'div', 'wrNotice', state.error);
            return;
        }

        if (!state.status) {
            add(state.bodyEl, 'div', 'wrNotice', 'Loading your year...');
            return;
        }

        if (!state.status.unlocked && !state.report) {
            renderLocked(state.bodyEl);
            return;
        }

        if (state.busy && !state.report) {
            add(state.bodyEl, 'div', 'wrNotice', 'Adding up every play from ' + (state.selectedYear || state.status.year) + '...');
            return;
        }

        if (!state.report) {
            add(state.bodyEl, 'div', 'wrNotice', 'Nothing to show yet.');
            return;
        }

        renderReport(state.bodyEl, state.report);
    }

    function renderLocked(parent) {
        var card = add(parent, 'div', 'wrNotice wrLocked');
        add(card, 'div', 'wrLockedTitle', 'Not unlocked yet');
        var opens = when(state.status.opensUtc, { dateStyle: 'long', timeStyle: 'short' });
        add(card, 'div', 'wrLockedBody', opens
            ? 'Your year opens ' + opens + '.'
            : 'The review window for ' + state.status.year + ' has not opened.');
    }

    function renderReport(parent, report) {
        renderHeader(parent, report);
        renderHero(parent, report);
        renderTiles(parent, report);
        renderSplit(parent, report);
        renderHighlights(parent, report);
        renderPosters(parent, 'Most-watched movies', report.topMovies);
        renderPosters(parent, 'Most-watched shows', report.topSeries);
        renderGenres(parent, report);
        renderDayAndHour(parent, report);
        renderDevices(parent, report);
        renderFooter(parent, report);
    }

    function renderHeader(parent, report) {
        var header = add(parent, 'div', 'wrHeader');
        var title = add(header, 'h1', 'wrHeading', report.year + ' in review');
        title.setAttribute('tabindex', '-1');

        var years = (state.status && state.status.years) || [];
        if (years.length > 1) {
            var picker = add(header, 'select', 'wrSelect');
            picker.setAttribute('aria-label', 'Year');
            years.forEach(function (year) {
                var option = add(picker, 'option', null, String(year));
                option.value = String(year);
                option.selected = year === report.year;
            });
            picker.addEventListener('change', function () {
                state.selectedYear = parseInt(picker.value, 10) || null;
                state.report = null;
                state.error = null;
                ensureLoaded();
            });
        }
    }

    function renderHero(parent, report) {
        var totals = report.totals || {};
        var hero = add(parent, 'div', 'wrHero');
        var big = add(hero, 'div', 'wrHeroNumber', hours(totals.totalHours) + ' h');
        add(hero, 'div', 'wrHeroLabel', 'watched in ' + report.year);

        var bits = [];
        if (totals.moviesWatched) {
            bits.push(number(totals.moviesWatched) + (totals.moviesWatched === 1 ? ' movie' : ' movies'));
        }
        if (totals.episodesWatched) {
            bits.push(number(totals.episodesWatched) + (totals.episodesWatched === 1 ? ' episode' : ' episodes'));
        }
        if (totals.activeDays) {
            bits.push(number(totals.activeDays) + (totals.activeDays === 1 ? ' day' : ' days'));
        }
        if (bits.length) {
            add(hero, 'div', 'wrHeroBits', bits.join(' - '));
        }

        if (report.rank && report.rankedUserCount) {
            add(hero, 'div', 'wrRank', '#' + number(report.rank) + ' of ' + number(report.rankedUserCount) + ' on this server');
        }

        var delta = deltaAgainst(totals, report.previousYear);
        if (delta !== null) {
            var sign = delta > 0 ? '+' : '';
            add(hero, 'div', 'wrDelta', sign + delta + '% against ' + (report.year - 1));
        }
    }

    function deltaAgainst(totals, previous) {
        if (!previous || !previous.totalHours) {
            return null;
        }
        var current = totals.totalHours || 0;
        return Math.round(((current - previous.totalHours) / previous.totalHours) * 100);
    }

    function renderTiles(parent, report) {
        var totals = report.totals || {};
        var grid = add(parent, 'div', 'wrTiles');
        tile(grid, hours(totals.totalHours), 'total hours');
        tile(grid, number(totals.movieHours), 'hours of movies');
        tile(grid, number(totals.showHours), 'hours of TV');
        tile(grid, number(totals.seriesWatched), 'series started');
        tile(grid, number(totals.moviesFinished), 'movies finished');
        tile(grid, hours(totals.hoursPerActiveDay), 'hours per active day');
    }

    function tile(parent, value, caption) {
        var card = add(parent, 'div', 'wrTile');
        add(card, 'div', 'wrTileValue', value);
        add(card, 'div', 'wrTileCaption', caption);
    }

    function renderSplit(parent, report) {
        var totals = report.totals || {};
        var movies = totals.movieHours || 0;
        var shows = totals.showHours || 0;
        if (movies + shows <= 0) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', 'Movies against TV');

        var movieShare = Math.round((movies / (movies + shows)) * 100);
        var bar = add(section, 'div', 'wrSplit');
        var left = add(bar, 'div', 'wrSplitMovies', movieShare + '% movies');
        left.style.width = movieShare + '%';
        var right = add(bar, 'div', 'wrSplitShows', (100 - movieShare) + '% TV');
        right.style.width = (100 - movieShare) + '%';
    }

    function renderHighlights(parent, report) {
        var cards = [];

        if (report.firstWatch) {
            cards.push(['First watch of the year', report.firstWatch.name, when(report.firstWatch.whenUtc, { dateStyle: 'medium', timeStyle: 'short' })]);
        }
        if (report.longestDay) {
            cards.push(['Biggest day', report.longestDay.name, hours(report.longestDay.hours) + ' hours in one day']);
        }
        if (report.topBinge) {
            cards.push(['Longest sitting', report.topBinge.name, hours(report.topBinge.hours) + ' hours'
                + (report.topBinge.count > 1 ? ' across ' + report.topBinge.count + ' episodes' : '')]);
        }
        if (report.lastWatch) {
            cards.push(['Most recent watch', report.lastWatch.name, when(report.lastWatch.whenUtc, { dateStyle: 'medium', timeStyle: 'short' })]);
        }

        if (!cards.length) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', 'Moments');
        var grid = add(section, 'div', 'wrCards wrCardsText');
        cards.forEach(function (card) {
            var box = add(grid, 'div', 'wrTextCard');
            add(box, 'div', 'wrTextCardLabel', card[0]);
            add(box, 'div', 'wrTextCardName', card[1]);
            add(box, 'div', 'wrTextCardMeta', card[2]);
        });
    }

    function renderPosters(parent, title, items) {
        if (!items || !items.length) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', title);

        var row = add(section, 'div', 'wrCards wrCardsPosters');
        items.forEach(function (item, position) {
            var card;
            if (item.itemId) {
                card = el('a', 'wrCard');
                card.href = routeLink('details?id=' + encodeURIComponent(item.itemId));
                card.setAttribute('is', 'emby-linkbutton');
            } else {
                card = el('div', 'wrCard wrCardGone');
            }

            var poster = add(card, 'div', 'wrPoster');
            add(poster, 'span', 'wrCardRank', String(position + 1));

            var image = item.imagePath ? urlFor(item.imagePath) : null;
            if (image) {
                var picture = add(poster, 'img', 'wrPosterImg');
                picture.src = image;
                picture.loading = 'lazy';
                picture.alt = '';
                picture.addEventListener('error', function () {
                    poster.classList.add('wrNoPoster');
                    if (picture.parentNode) {
                        picture.parentNode.removeChild(picture);
                    }
                });
            } else {
                poster.classList.add('wrNoPoster');
            }

            var meta = add(card, 'div', 'wrCardMeta');
            var name = add(meta, 'div', 'wrCardName', item.name);
            name.title = item.name;

            var bits = [hours(item.hours) + ' h'];
            if (item.releaseYear) {
                bits.push(String(item.releaseYear));
            }
            if (item.episodesWatched) {
                bits.push(number(item.episodesWatched) + ' eps');
            }
            if (item.plays > 1) {
                bits.push(number(item.plays) + ' plays');
            }
            add(meta, 'div', 'wrCardSub', bits.join(' - '));

            if (item.genres && item.genres.length) {
                add(meta, 'div', 'wrCardGenres', item.genres.slice(0, 2).join(' / '));
            }

            row.appendChild(card);
        });
    }

    function renderGenres(parent, report) {
        var genres = report.genres || [];
        if (!genres.length) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', 'Genres by time');

        var list = add(section, 'div', 'wrBars');
        genres.forEach(function (genre) {
            var row = add(list, 'div', 'wrBarRow');
            add(row, 'div', 'wrBarLabel', genre.name);
            var track = add(row, 'div', 'wrBarTrack');
            var fill = add(track, 'div', 'wrBarFill');
            fill.style.width = Math.max(2, Math.round((genre.share || 0) * 100)) + '%';
            add(row, 'div', 'wrBarValue', hours(genre.hours) + ' h');
        });
    }

    var DAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

    function renderDayAndHour(parent, report) {
        var byDay = report.hoursByDayOfWeek || [];
        var byHour = report.minutesByHourOfDay || [];
        if (!sum(byDay) && !sum(byHour)) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', 'When you watched');
        var grid = add(section, 'div', 'wrTwoColumns');

        columns(grid, 'Weekday', DAYS, byDay, 'hours');
        columns(grid, 'Time of day', hours24(), byHour, 'minutes');
    }

    function hours24() {
        var labels = [];
        for (var i = 0; i < 24; i++) {
            labels.push(i % 3 === 0 ? (i < 10 ? '0' + i : String(i)) : '');
        }
        return labels;
    }

    function sum(values) {
        var total = 0;
        for (var i = 0; i < values.length; i++) {
            total += values[i] || 0;
        }
        return total;
    }

    function columns(parent, title, labels, values, unit) {
        var block = add(parent, 'div', 'wrColumns');
        add(block, 'div', 'wrColumnsTitle', title);

        var biggest = Math.max.apply(null, values.length ? values : [1]) || 1;
        var plot = add(block, 'div', 'wrColumnsPlot');

        values.forEach(function (value, index) {
            var column = add(plot, 'div', 'wrColumn');
            var bar = add(column, 'div', 'wrColumnBar');
            var share = Math.round(((value || 0) / biggest) * 100);
            bar.style.height = Math.max(2, share) + '%';
            bar.title = amount(value, unit);

            var label = labels[index];
            if (labels.length === 24) {
                add(column, 'div', 'wrColumnTick wrColumnTickHour', label);
            } else {
                add(column, 'div', 'wrColumnTick', label);
            }
        });
    }

    /* Weekday time arrives in hours and hour-of-day time in minutes, which the bars do not care
       about because they are only ever relative to the tallest one. The tooltips do care. */
    function amount(value, unit) {
        if (unit === 'minutes') {
            return value >= 60 ? hours(value / 60) + ' h' : Math.round(value || 0) + ' min';
        }
        return hours(value) + ' h';
    }

    function renderDevices(parent, report) {
        var clients = report.clients || [];
        var devices = report.devices || [];
        if (!clients.length && !devices.length) {
            return;
        }

        var section = add(parent, 'div', 'wrSection');
        add(section, 'h2', 'wrSectionTitle', 'What you watched on');
        var grid = add(section, 'div', 'wrTwoColumns');

        namedList(grid, 'Apps', clients);
        namedList(grid, 'Devices', devices);
    }

    function namedList(parent, title, entries) {
        if (!entries.length) {
            return;
        }
        var block = add(parent, 'div', 'wrNamed');
        add(block, 'div', 'wrColumnsTitle', title);
        entries.slice(0, 6).forEach(function (entry) {
            var row = add(block, 'div', 'wrNamedRow');
            add(row, 'div', 'wrNamedName', entry.name);
            add(row, 'div', 'wrNamedValue', hours(entry.hours) + ' h');
        });
    }

    function renderFooter(parent, report) {
        var footer = add(parent, 'div', 'wrFooter');

        var range = when(report.periodStartUtc, { dateStyle: 'medium' }) + ' - ' + when(report.periodEndUtc, { dateStyle: 'medium' });
        add(footer, 'div', 'wrFooterLine', 'Counts plays from ' + range + ' (server time).');
        add(footer, 'div', 'wrFooterLine', 'Calculated ' + when(report.generatedAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) + '.');

        if (report.unresolvedItems) {
            add(footer, 'div', 'wrFooterLine', report.unresolvedItems
                + ' watched ' + (report.unresolvedItems === 1 ? 'title has' : 'titles have')
                + ' since left the library, so their time is counted but not named.');
        }

        (report.notes || []).forEach(function (note) {
            add(footer, 'div', 'wrFooterWarn', note);
        });

        if (state.error) {
            add(footer, 'div', 'wrFooterWarn', state.error);
        }

        if (state.status && state.status.isAdmin) {
            renderAdminTools(footer);
        }
    }

    function renderAdminTools(footer) {
        var tools = add(footer, 'details', 'wrTools');
        add(tools, 'summary', null, 'Tools');

        var row = add(tools, 'div', 'wrToolsRow');
        var status = add(tools, 'div', 'wrToolsStatus', '');

        toolButton(row, 'Check Jellystat', function (done) {
            request('Admin/TestConnection', 'POST').then(function (result) {
                status.textContent = result.ok
                    ? 'Jellystat answered in ' + result.latencyMs + ' ms.'
                    : 'Jellystat: ' + result.message;
            }).catch(function (err) {
                status.textContent = messageFor(err);
            }).then(done);
        });

        toolButton(row, 'Rebuild all reports', function (done) {
            status.textContent = 'Rebuilding every user, this can take a while...';
            request('Admin/Rebuild' + (state.year ? '?year=' + state.year : ''), 'POST').then(function (result) {
                status.textContent = 'Rebuilt ' + number(result.built) + ' user reports.'
                    + (result.failures ? ' ' + number(result.failures) + ' failed; see the server log.' : '');
                state.report = null;
                ensureLoaded();
            }).catch(function (err) {
                status.textContent = messageFor(err);
            }).then(done);
        });

        toolButton(row, 'Clear cached reports', function (done) {
            request('Admin/ClearCache', 'POST').then(function () {
                status.textContent = 'Cache cleared. Reports rebuild when a tab opens.';
                state.report = null;
            }).catch(function (err) {
                status.textContent = messageFor(err);
            }).then(done);
        });
    }

    function toolButton(parent, text, run) {
        var button = add(parent, 'button', 'wrToolButton', text);
        button.type = 'button';
        button.addEventListener('click', function () {
            button.disabled = true;
            run(function () {
                button.disabled = false;
            });
        });
    }

    /* ----------------------------------------------------------------------- boot ---- */

    var queued = false;
    function queueSync() {
        if (queued) {
            return;
        }
        queued = true;
        requestAnimationFrame(function () {
            queued = false;
            sync();
        });
    }

    function boot() {
        loadStatus().then(function (status) {
            if (!status || !status.visible) {
                // Disabled, outside the release window, or this user is excluded. Staying out of
                // the DOM entirely is the point: no tab, no observer, no cost.
                return;
            }

            sync();
            onCloseTriggers();

            // The header is rebuilt whenever the client changes page, which wipes everything this
            // file adds. Watching for nodes is the only signal the client offers.
            new MutationObserver(queueSync).observe(document.body, { childList: true, subtree: true });
            document.addEventListener('HEADER_RENDERED', queueSync);
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', boot);
    } else {
        boot();
    }
})();
