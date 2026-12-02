/*
 * Canned data and a fetch shim for the offline preview. Nothing here ships: the plugin's own
 * wrapped.js is loaded unmodified and asks for YearInReview/Status and YearInReview/Report, which
 * this file answers from the objects below.
 *
 * Choose a scenario with ?view=... - see the toolbar rendered by shell.js.
 */
(function () {
    'use strict';

    /* Posters are generated as SVG data URLs so the preview needs no network and no library. */
    function poster(title, year, hue) {
        var words = title.split(' ');
        var lines = [''];
        for (var i = 0; i < words.length; i++) {
            if ((lines[lines.length - 1] + ' ' + words[i]).trim().length > 13 && lines.length < 3) {
                lines.push(words[i]);
            } else {
                lines[lines.length - 1] = (lines[lines.length - 1] + ' ' + words[i]).trim();
            }
        }

        var text = lines.slice(0, 3).map(function (line, index) {
            return '<text x="150" y="' + (330 + index * 46) + '" text-anchor="middle" '
                + 'font-family="Segoe UI, sans-serif" font-size="38" font-weight="700" fill="#fff">'
                + line.replace(/&/g, '&amp;').replace(/</g, '&lt;') + '</text>';
        }).join('');

        var svg = '<svg xmlns="http://www.w3.org/2000/svg" width="300" height="450" viewBox="0 0 300 450">'
            + '<defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1">'
            + '<stop offset="0" stop-color="hsl(' + hue + ',62%,42%)"/>'
            + '<stop offset="1" stop-color="hsl(' + ((hue + 48) % 360) + ',70%,14%)"/>'
            + '</linearGradient></defs>'
            + '<rect width="300" height="450" fill="url(#g)"/>'
            + '<circle cx="235" cy="90" r="120" fill="hsla(' + hue + ',80%,70%,.18)"/>'
            + text
            + '<text x="150" y="415" text-anchor="middle" font-family="Segoe UI, sans-serif" '
            + 'font-size="24" fill="rgba(255,255,255,.7)">' + year + '</text>'
            + '</svg>';

        return 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
    }

    var STATUS = {
        enabled: true,
        visible: true,
        unlocked: true,
        year: 2025,
        years: [2025, 2024, 2023],
        tabLabel: '2025 Review',
        opensUtc: '2025-12-26T17:00:00+00:00',
        closesUtc: '2026-01-31T23:59:59+00:00',
        isAdmin: true,
        reason: null
    };

    var REPORT = {
        year: 2025,
        generatedAtUtc: '2025-12-27T03:14:00+00:00',
        periodStartUtc: '2025-01-01T00:00:00+00:00',
        periodEndUtc: '2025-12-31T23:59:59+00:00',
        totals: {
            totalHours: 612.4,
            movieHours: 214.2,
            showHours: 398.2,
            moviesWatched: 61,
            moviesFinished: 47,
            episodesWatched: 388,
            seriesWatched: 19,
            activeDays: 231,
            hoursPerActiveDay: 2.7
        },
        previousYear: { totalHours: 505.1 },
        rank: 3,
        rankedUserCount: 12,
        firstWatch: { name: 'The Bear', whenUtc: '2025-01-02T02:14:00+00:00', hours: 1.9, count: 6 },
        longestDay: { name: 'Sunday, 6 April', hours: 11.4 },
        topBinge: { name: 'Severance', hours: 7.6, count: 7 },
        lastWatch: { name: 'Dune: Part Two', whenUtc: '2025-12-31T21:05:00+00:00', hours: 2.4 },
        topMovies: [
            { itemId: 'a1', name: 'Dune: Part Two', hours: 14.2, plays: 3, releaseYear: 2024, genres: ['Science fiction', 'Adventure'], imagePath: poster('Dune Part Two', 2024, 28) },
            { itemId: 'a2', name: 'Oppenheimer', hours: 11.1, plays: 2, releaseYear: 2023, genres: ['Drama', 'History'], imagePath: poster('Oppenheimer', 2023, 12) },
            { itemId: 'a3', name: 'Everything Everywhere All at Once', hours: 9.4, plays: 2, releaseYear: 2022, genres: ['Science fiction', 'Comedy'], imagePath: poster('Everything Everywhere', 2022, 300) },
            { itemId: 'a4', name: 'Killers of the Flower Moon', hours: 7.8, plays: 1, releaseYear: 2023, genres: ['Crime', 'Drama'], imagePath: poster('Killers of the Flower Moon', 2023, 42) },
            { itemId: null, name: 'A movie removed from the library', hours: 2.1, plays: 1, releaseYear: null, genres: [], imagePath: null }
        ],
        topSeries: [
            { itemId: 'b1', name: 'Severance', hours: 32.6, plays: 21, releaseYear: 2022, genres: ['Thriller', 'Drama'], episodesWatched: 21, imagePath: poster('Severance', 2022, 196) },
            { itemId: 'b2', name: 'The Bear', hours: 27.3, plays: 18, releaseYear: 2022, genres: ['Comedy', 'Drama'], episodesWatched: 18, imagePath: poster('The Bear', 2022, 8) },
            { itemId: 'b3', name: 'Shogun', hours: 24.9, plays: 10, releaseYear: 2024, genres: ['History', 'Drama'], episodesWatched: 10, imagePath: poster('Shogun', 2024, 350) },
            { itemId: 'b4', name: 'Fallout', hours: 21.4, plays: 8, releaseYear: 2024, genres: ['Science fiction', 'Action'], episodesWatched: 8, imagePath: poster('Fallout', 2024, 74) },
            { itemId: 'b5', name: 'Slow Horses', hours: 19.8, plays: 12, releaseYear: 2022, genres: ['Thriller'], episodesWatched: 12, imagePath: poster('Slow Horses', 2022, 210) }
        ],
        genres: [
            { name: 'Drama', hours: 186.2, share: 0.304 },
            { name: 'Thriller', hours: 121.7, share: 0.199 },
            { name: 'Science fiction', hours: 98.4, share: 0.161 },
            { name: 'Comedy', hours: 74.1, share: 0.121 },
            { name: 'Crime', hours: 51.9, share: 0.085 },
            { name: 'History', hours: 30.6, share: 0.05 },
            { name: 'Animation', hours: 24.3, share: 0.04 },
            { name: 'Documentary', hours: 14.1, share: 0.023 }
        ],
        /* Index 0 is Monday. Hours. */
        hoursByDayOfWeek: [58.2, 47.9, 52.4, 61.8, 88.6, 149.3, 154.2],
        /* Index 0 is midnight in the user's configured zone. Minutes, not hours. */
        minutesByHourOfDay: [42, 18, 6, 0, 0, 3, 21, 96, 148, 121, 84, 62, 71, 58, 44, 66, 118, 214, 402, 611, 688, 574, 396, 178],
        clients: [
            { name: 'Jellyfin Web', hours: 268.4 },
            { name: 'Jellyfin for Android TV', hours: 191.7 },
            { name: 'Swiftfin', hours: 88.9 },
            { name: 'Infuse', hours: 63.4 }
        ],
        devices: [
            { name: 'Living Room TV', hours: 214.6 },
            { name: 'Office desktop', hours: 187.2 },
            { name: 'Bedroom TV', hours: 102.9 },
            { name: 'Phone', hours: 61.3 },
            { name: 'Laptop', hours: 46.4 }
        ],
        unresolvedItems: 4,
        notes: []
    };

    var EMPTY = {
        year: 2025,
        generatedAtUtc: '2025-12-27T03:20:00+00:00',
        periodStartUtc: '2025-01-01T00:00:00+00:00',
        periodEndUtc: '2025-12-31T23:59:59+00:00',
        totals: {
            totalHours: 0, movieHours: 0, showHours: 0, moviesWatched: 0, moviesFinished: 0,
            episodesWatched: 0, seriesWatched: 0, activeDays: 0, hoursPerActiveDay: 0
        },
        topMovies: [], topSeries: [], genres: [],
        hoursByDayOfWeek: [0, 0, 0, 0, 0, 0, 0],
        minutesByHourOfDay: new Array(24).fill(0),
        clients: [], devices: [], unresolvedItems: 0, notes: []
    };

    function view() {
        var match = /[?&]view=([a-z0-9-]+)/.exec(window.location.search);
        return (match && match[1]) || 'full';
    }

    var wanted = view();

    function clone(value) {
        return JSON.parse(JSON.stringify(value));
    }

    function statusFor(kind) {
        var status = clone(STATUS);
        if (kind === 'locked') {
            status.unlocked = false;
            status.reason = 'The review for 2025 opens on 26 December.';
        }
        if (kind === 'hidden' || kind === 'signedout') {
            status.visible = false;
            status.unlocked = false;
        }
        if (kind === 'nonadmin') {
            status.isAdmin = false;
        }
        if (kind === 'oneyear') {
            status.years = [2025];
        }
        return status;
    }

    function reportFor(kind) {
        if (kind === 'empty') {
            return clone(EMPTY);
        }
        var report = clone(REPORT);
        if (kind === 'capped') {
            report.notes = [
                'Jellystat held more history than the configured page limit, so 1 842 of 6 204 plays were left out of the totals.',
                '21 plays could not be matched to a user in Jellystat.'
            ];
        }
        if (kind === 'nonadmin' || kind === 'oneyear') {
            report.rank = null;
            report.rankedUserCount = null;
        }
        return report;
    }

    /* Enough of the Response surface that wrapped.js touches: ok, status, json() and text(). */
    function reply(body, status) {
        var text = typeof body === 'string' ? body : JSON.stringify(body);
        return Promise.resolve({
            ok: !status || status < 400,
            status: status || 200,
            json: function () {
                return Promise.resolve(typeof body === 'string' ? JSON.parse(body) : body);
            },
            text: function () {
                return Promise.resolve(text);
            }
        });
    }

    var realFetch = window.fetch ? window.fetch.bind(window) : null;

    window.fetch = function (input, init) {
        var url = String(input);
        if (url.indexOf('YearInReview/') === -1) {
            return realFetch ? realFetch(input, init) : Promise.reject(new Error('no fetch'));
        }

        // Data-URL posters load without a server; everything else is answered here.
        if (url.indexOf('Status') !== -1) {
            if (wanted === 'signedout') {
                return reply({ message: 'Access token was missing' }, 401);
            }
            return reply(statusFor(wanted));
        }

        if (url.indexOf('Report') !== -1) {
            // The server refuses a year it will not hand out. The client should show that sentence,
            // not "sign in again", which is what a 403 used to be reported as.
            if (wanted === 'refused') {
                return reply({ message: 'Only the current review year is available.' }, 403);
            }
            if (wanted === 'jellystatdown') {
                return reply({ message: 'Jellystat could not be reached: connection refused.' }, 502);
            }
            if (wanted === 'loading') {
                return new Promise(function (resolve) {
                    setTimeout(function () {
                        resolve(reply(reportFor('full')));
                    }, 2500);
                });
            }
            return reply(reportFor(wanted));
        }

        if (url.indexOf('Admin/TestConnection') !== -1) {
            return new Promise(function (resolve) {
                setTimeout(function () {
                    resolve(reply({ ok: true, message: 'Jellystat answered', latencyMs: 41 }));
                }, 500);
            });
        }

        if (url.indexOf('Admin/Rebuild') !== -1) {
            return new Promise(function (resolve) {
                setTimeout(function () {
                    resolve(reply({ built: 12, failures: 0 }));
                }, 900);
            });
        }

        if (url.indexOf('Admin/ClearCache') !== -1) {
            return reply({ cleared: true });
        }

        return reply({ message: 'not found in the preview' }, 404);
    };

    /* A token-shaped value so the real request() builds its Authorization header as normal. */
    try {
        window.localStorage.setItem('jellyfin_credentials', JSON.stringify({
            servers: [{ Id: 'preview', UserId: 'preview-user', AccessToken: 'preview-token', DateLastUsed: new Date().toISOString() }]
        }));
    } catch (err) {
        /* Preview is being read straight off disk without storage; the shim ignores auth anyway. */
    }

    window.__preview = {
        view: wanted,
        views: ['full', 'locked', 'loading', 'empty', 'capped', 'refused', 'jellystatdown', 'nonadmin', 'oneyear', 'hidden', 'signedout'],
        labels: {
            full: 'Full year',
            locked: 'Locked',
            loading: 'Building',
            empty: 'New user',
            capped: 'Notes',
            refused: 'Refused year',
            jellystatdown: 'Jellystat down',
            nonadmin: 'No tools',
            oneyear: 'One year',
            hidden: 'No tab',
            signedout: 'Signed out'
        }
    };
})();
