/*
 * Preview-only host behaviour: enough of jellyfin-web's home-tab mechanism to drive the real
 * wrapped.js, plus a toolbar to switch scenarios. Nothing here ships.
 *
 * The mechanism the plugin relies on is small: one button per tab inside the emby-tabs element, one
 * .tabContent.pageTabContent panel per tab keyed by data-index, and a "tabchange" event carrying
 * detail.selectedTabIndex. maintabsmanager does that in the real client.
 */
(function () {
    'use strict';

    var tabsEl = document.querySelector('.headerTabs [is="emby-tabs"]');
    var page = document.querySelector('.homePage.pageWithAbsoluteTabs');
    var slider = tabsEl.querySelector('.emby-tabs-slider');

    function buttons() {
        return Array.prototype.slice.call(slider.querySelectorAll('.emby-tab-button'));
    }

    function activate(index) {
        buttons().forEach(function (button, position) {
            button.classList.toggle('emby-tab-button-active', position === index);
        });

        Array.prototype.slice.call(page.querySelectorAll('.tabContent')).forEach(function (panel) {
            panel.classList.toggle('is-active', String(panel.getAttribute('data-index')) === String(index));
        });

        tabsEl.dispatchEvent(new CustomEvent('beforetabchange', { bubbles: false, detail: { selectedTabIndex: index } }));
        tabsEl.dispatchEvent(new CustomEvent('tabchange', { bubbles: false, detail: { selectedTabIndex: index } }));
    }

    slider.addEventListener('click', function (event) {
        var button = event.target.closest ? event.target.closest('.emby-tab-button') : null;
        if (!button) {
            return;
        }
        activate(buttons().indexOf(button));
    });

    /* The plugin resolves its own script URL, so a poster or details link points at this preview
       origin. Show what it would have been instead of navigating away from the mock. */
    var toast = document.createElement('div');
    toast.className = 'previewToast';
    toast.setAttribute('role', 'status');
    document.body.appendChild(toast);

    var toastTimer = null;
    function say(message) {
        toast.textContent = message;
        toast.classList.add('is-shown');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () {
            toast.classList.remove('is-shown');
        }, 2600);
    }

    document.addEventListener('click', function (event) {
        var link = event.target.closest ? event.target.closest('a.wrCard') : null;
        if (!link) {
            return;
        }
        event.preventDefault();
        say('Would open ' + link.getAttribute('href') + ' - item pages need a real server.');
    });

    /* Keep the plugin's tab selected until you click a tab yourself, so landing on the preview shows
       the report and rebuilding the header puts you back on it the way a real client would. */
    var userPicked = false;

    slider.addEventListener('click', function () {
        userPicked = true;
    });

    function followPluginTab() {
        if (window.__preview.view === 'hidden' || window.__preview.view === 'signedout') {
            say('This scenario shows no tab at all: the plugin stays out of the DOM entirely.');
            return;
        }

        new MutationObserver(function () {
            if (userPicked) {
                return;
            }
            var mine = slider.querySelector('.wrTabButton');
            if (!mine || mine.classList.contains('emby-tab-button-active')) {
                return;
            }
            activate(buttons().indexOf(mine));
        }).observe(document.body, { childList: true, attributes: true, subtree: true });
    }

    /* Dev toolbar. */
    var bar = document.createElement('div');
    bar.className = 'previewBar';

    var title = document.createElement('h2');
    title.textContent = 'Preview only';
    title.title = 'Click to collapse this box';
    title.addEventListener('click', function () {
        bar.classList.toggle('is-collapsed');
    });
    bar.appendChild(title);

    // Screenshots and small windows: ?bar=off starts it folded away.
    if (/[?&]bar=off/.test(window.location.search)) {
        bar.classList.add('is-collapsed');
    }

    var row = document.createElement('div');
    row.className = 'previews';
    window.__preview.views.forEach(function (name) {
        var link = document.createElement('a');
        link.href = '?view=' + name;
        link.textContent = window.__preview.labels[name] || name;
        link.setAttribute('aria-current', String(name === window.__preview.view));
        row.appendChild(link);
    });
    bar.appendChild(row);

    var second = document.createElement('div');
    second.className = 'previews';
    second.style.marginTop = '.4rem';

    var narrow = document.createElement('label');
    narrow.innerHTML = '<input type="checkbox" style="margin-right:.35em"> phone width';
    narrow.querySelector('input').addEventListener('change', function (event) {
        document.body.classList.toggle('previewNarrow', event.target.checked);
    });
    second.appendChild(narrow);

    var rebuild = document.createElement('label');
    rebuild.textContent = 'simulate page change';
    rebuild.addEventListener('click', function () {
        // jellyfin-web rebuilds the header and the home page when you navigate, which wipes
        // everything the plugin added. Its MutationObserver is expected to put it back.
        var mine = slider.querySelector('.wrTabButton');
        if (mine) {
            mine.parentNode.removeChild(mine);
        }
        var panel = document.getElementById('yearInReviewTab');
        if (panel) {
            panel.parentNode.removeChild(panel);
        }
        document.dispatchEvent(new CustomEvent('HEADER_RENDERED'));
        say('Header rebuilt; the plugin should re-add its tab on its own.');
    });
    second.appendChild(rebuild);

    bar.appendChild(second);

    var note = document.createElement('p');
    note.textContent = 'Hardcoded data. The real wrapped.js and wrapped.css from the plugin are '
        + 'running against this fake shell, so layout and styling are the shipped ones.';
    bar.appendChild(note);

    document.body.appendChild(bar);

    followPluginTab();
})();
