// Live room status (Phase 7). Connects to the API's SignalR hub with a short-lived access token from POST /Realtime/Token (same origin,
// antiforgery), joins the selected property's group and re-dispatches hub messages as DOM events:
//   pms:roomStatus (detail: { rooms }), pms:tasksChanged, pms:ticketsChanged, pms:staysChanged (bookings, blocks or balances).
// Elements with data-pms-live="<event names>" reload themselves (AJAX GET of their data-pms-live-url, or the current URL) when one fires.
(function ($) {
    'use strict';
    const root = document.querySelector('[data-pms-realtime]');
    if (!root || !window.signalR) return;
    const tokenUrl = root.getAttribute('data-pms-realtime');
    let propertyId = null;

    function token() {
        return $.ajax({ url: tokenUrl, method: 'POST', dataType: 'json', cache: false }).then(function (r) {
            propertyId = r.propertyId;
            return r;
        });
    }

    function status(text, cls) {
        const el = document.querySelector('[data-pms-live-status]');
        if (!el) return;
        el.textContent = text;
        el.className = 'badge ' + cls;
    }

    token().then(function (first) {
        const connection = new signalR.HubConnectionBuilder()
            // The bearer token is the only credential: no cookies go to the API, and its CORS policy does not allow them.
            .withUrl(first.hubUrl, { withCredentials: false, accessTokenFactory: function () { return token().then(function (r) { return r.accessToken; }); } })
            .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
            .configureLogging(signalR.LogLevel.Warning)
            .build();

        function join() { return connection.invoke('Join', propertyId); }
        function fire(name, detail) { document.dispatchEvent(new CustomEvent('pms:' + name, { detail: detail || {} })); }

        connection.on('roomStatus', function (m) { fire('roomStatus', m); });
        connection.on('tasksChanged', function () { fire('tasksChanged'); });
        connection.on('ticketsChanged', function () { fire('ticketsChanged'); });
        connection.on('staysChanged', function () { fire('staysChanged'); });
        connection.onreconnecting(function () { status('Reconnecting…', 'text-bg-warning'); });
        connection.onreconnected(function () { join().then(function () { status('Live', 'text-bg-success'); fire('roomStatus', { rooms: [] }); }); });
        connection.onclose(function () { status('Offline: reload to update', 'text-bg-secondary'); });

        connection.start().then(join).then(function () { status('Live', 'text-bg-success'); })
            .catch(function () { status('Offline: reload to update', 'text-bg-secondary'); });
    }).catch(function () { status('Offline: reload to update', 'text-bg-secondary'); });

    // Self-reloading regions, debounced so a burst of changes is one request.
    const timers = new Map();
    function reload(el) {
        clearTimeout(timers.get(el));
        timers.set(el, setTimeout(function () {
            if (el.querySelector('.dropdown-menu.show, .sortable-chosen')) return; // the user is in the middle of something
            const url = el.getAttribute('data-pms-live-url') || window.location.href;
            $.ajax({ url: url, method: 'GET', headers: { 'X-Requested-With': 'XMLHttpRequest' }, cache: false })
                .done(function (html) { $(el).html(html); document.dispatchEvent(new CustomEvent('pms:liveReloaded', { detail: { element: el } })); });
        }, 400));
    }
    ['roomStatus', 'tasksChanged', 'ticketsChanged', 'staysChanged'].forEach(function (name) {
        document.addEventListener('pms:' + name, function () {
            document.querySelectorAll('[data-pms-live]').forEach(function (el) {
                if (el.getAttribute('data-pms-live').split(/\s+/).indexOf(name) >= 0) reload(el);
            });
        });
    });
})(jQuery);
