/* Availability calendar: choose the nights of a stay (drag, two clicks, or arrow keys and Enter), open the breakdown, and stay up to date.
   Without this script each free night is a plain link that starts a one-night booking. The API decides what can really be sold. */
(function ($, Pms) {
    'use strict';
    const page = document.querySelector('[data-avail-page]');
    if (!page) { return; }
    const root = document.getElementById('availability');
    const bar = page.querySelector('[data-avail-bar]');
    const note = page.querySelector('[data-avail-note]');
    const bookUrl = page.dataset.bookUrl;
    const holdUrl = page.dataset.holdUrl;
    const OPEN = 'pms.avail.open';

    let stay = null;       // { type, first, last }: dates of the first and last night
    let drag = null;       // { cell, moved } while a mouse button is down on a night
    let skipClick = false; // the click that ends a drag
    let anchor = null;     // the first night chosen; the next click sets the last

    // ---- Dates (ISO text; UTC, so no clock change can move a day) ----
    function addDays(iso, n) { const d = new Date(iso + 'T00:00:00Z'); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10); }
    function nightsBetween(a, b) { return Math.round((Date.parse(b) - Date.parse(a)) / 864e5); }
    function show(iso) { return new Date(iso + 'T00:00:00Z').toLocaleDateString('en-GB', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' }); }

    // ---- The chosen stay ----
    function typeOf(cell) { return cell.closest('[data-avail-type]'); }
    function body(id) { return Array.prototype.find.call(root.querySelectorAll('[data-avail-type]'), function (t) { return t.dataset.availType === id; }); }
    function cellAt(type, iso) { return type.querySelector('.avail-cell[data-date="' + iso + '"]'); }

    function choose(type, a, b) {
        stay = { type: type, first: a < b ? a : b, last: a < b ? b : a };
        paint();
    }

    function clear() { stay = null; anchor = null; paint(); }

    function plural(n, word) { return n + ' ' + word + (n === 1 ? '' : 's'); }

    // The reasons a stay may be refused, in the words of the calendar. The booking form and the API check them again.
    function problems(type, cells, nights, departure) {
        const out = [];
        const a = cells[0].dataset;
        if (cells.some(function (c) { return c.dataset.stop === 'true'; })) { out.push('Stop sell on one or more nights.'); }
        if (a.cta === 'true') { out.push('Closed to arrival on ' + show(stay.first) + '.'); }
        if (a.min && nights < +a.min) { out.push('Arrivals on ' + show(stay.first) + ' need at least ' + plural(+a.min, 'night') + '.'); }
        if (a.max && nights > +a.max) { out.push('Arrivals on ' + show(stay.first) + ' allow at most ' + plural(+a.max, 'night') + '.'); }
        const d = cellAt(type, departure);
        if (d && d.dataset.ctd === 'true') { out.push('Closed to departure on ' + show(departure) + '.'); }
        return out;
    }

    function paint() {
        root.querySelectorAll('.is-chosen, .is-blocked').forEach(function (c) { c.classList.remove('is-chosen', 'is-blocked'); });
        const type = stay && body(stay.type);
        const cells = type ? Array.prototype.filter.call(type.querySelectorAll('.avail-cell'), function (c) { return c.dataset.date >= stay.first && c.dataset.date <= stay.last; }) : [];
        if (!cells.length) { bar.hidden = true; return; }

        const nights = nightsBetween(stay.first, stay.last) + 1;
        const departure = addDays(stay.last, 1);
        const full = cells.filter(function (c) { return +c.dataset.left <= 0; });
        cells.forEach(function (c) { c.classList.add(+c.dataset.left > 0 ? 'is-chosen' : 'is-blocked'); });
        const left = Math.min.apply(null, cells.map(function (c) { return +c.dataset.left; }));

        page.querySelector('[data-avail-title]').textContent = type.dataset.name;
        const text = show(stay.first) + ' to ' + show(departure) + ', ' + plural(nights, 'night') + (full.length ? '' : ', ' + plural(left, 'room') + ' free');
        page.querySelector('[data-avail-stay]').textContent = text;
        note.textContent = full.length
            ? 'Full on ' + full.slice(0, 3).map(function (c) { return show(c.dataset.date); }).join(', ') + (full.length > 3 ? ' and ' + (full.length - 3) + ' more' : '') + '.'
            : problems(type, cells, nights, departure).join(' ');

        const query = new URLSearchParams({ arrival: stay.first, departure: departure, roomTypeId: stay.type });
        const book = page.querySelector('[data-avail-book]');
        const hold = page.querySelector('[data-avail-hold]');
        if (book) {
            const channel = root.querySelector('[name=channelId]');
            const q = new URLSearchParams(query);
            if (channel && channel.value) { q.set('channelId', channel.value); }
            if (full.length) { book.removeAttribute('href'); } else { book.href = bookUrl + '?' + q; }
            book.classList.toggle('disabled', full.length > 0);
            book.setAttribute('aria-disabled', full.length ? 'true' : 'false');
        }
        if (hold) { hold.disabled = full.length > 0; hold.dataset.url = holdUrl + '?' + query; }
        bar.hidden = false;
        if (!drag) { page.querySelector('[data-avail-say]').textContent = type.dataset.name + ', ' + text + '. ' + note.textContent; }
    }

    // First click: arrival night. Second click later in the same row: last night. Anything else starts again.
    function pick(cell) {
        const type = typeOf(cell).dataset.availType;
        const date = cell.dataset.date;
        if (anchor && anchor.type === type && date > anchor.date) {
            const from = anchor.date;
            anchor = null;
            choose(type, from, date);
        } else {
            anchor = { type: type, date: date };
            choose(type, date, date);
        }
    }

    $(root).on('click', '[data-avail-pick]', function (e) {
        if (e.ctrlKey || e.metaKey || e.shiftKey) { return; } // open the link in a new tab or window
        e.preventDefault();
        if (skipClick) { skipClick = false; return; }
        pick(this.closest('.avail-cell'));
    });

    // Drag with a mouse or pen. A finger scrolls the calendar, so touch uses two taps.
    root.addEventListener('pointerdown', function (e) {
        skipClick = false;
        const link = e.button === 0 && e.pointerType !== 'touch' && !e.ctrlKey && !e.metaKey && !e.shiftKey && e.target.closest('[data-avail-pick]');
        drag = link ? { cell: link.closest('.avail-cell'), moved: false } : null;
    });
    document.addEventListener('pointermove', function (e) {
        if (!drag) { return; }
        const under = document.elementFromPoint(e.clientX, e.clientY);
        const cell = under && under.closest('.avail-cell');
        if (!cell || typeOf(cell) !== typeOf(drag.cell) || cell.classList.contains('is-past')) { return; }
        if (cell !== drag.cell) { drag.moved = true; }
        if (drag.moved) { choose(typeOf(cell).dataset.availType, drag.cell.dataset.date, cell.dataset.date); }
    });
    document.addEventListener('pointerup', function () {
        if (!drag) { return; }
        const moved = drag.moved;
        drag = null;
        if (moved) {
            anchor = null;
            skipClick = true;
            window.setTimeout(function () { skipClick = false; }, 0); // no click follows when the drag ended on another cell
            paint();
        }
    });
    document.addEventListener('pointercancel', function () { drag = null; });

    $(page).on('click', '[data-avail-clear]', clear);
    $(page).on('click', '[data-avail-hold]', function () {
        Pms.modal.open(this.dataset.url, function () { clear(); reload(); });
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape' && stay && !document.querySelector('.modal.show')) { clear(); }
    });

    // ---- Keyboard: one tab stop, arrow keys between the free nights ----
    function roving() {
        const picks = root.querySelectorAll('[data-avail-pick]');
        picks.forEach(function (p, i) { p.tabIndex = i === 0 ? 0 : -1; });
    }
    $(root).on('keydown', '[data-avail-pick]', function (e) {
        const step = { ArrowLeft: [0, -1], ArrowRight: [0, 1], ArrowUp: [-1, 0], ArrowDown: [1, 0] }[e.key];
        if (e.key === ' ') { e.preventDefault(); this.click(); return; }
        if (!step) { return; }
        e.preventDefault();
        const types = Array.prototype.slice.call(root.querySelectorAll('[data-avail-type]'));
        const cell = this.closest('.avail-cell');
        let row = types.indexOf(typeOf(cell));
        let date = cell.dataset.date;
        for (;;) {   // step over nights that cannot be chosen
            row += step[0];
            date = addDays(date, step[1]);
            const next = types[row] && cellAt(types[row], date);
            if (!next) { return; }
            const target = next.querySelector('[data-avail-pick]');
            if (target) { this.tabIndex = -1; target.tabIndex = 0; target.focus(); return; }
        }
    });

    // ---- Breakdown rows: remembered per browser ----
    function opened() { try { return JSON.parse(localStorage.getItem(OPEN) || '[]'); } catch (e) { return []; } }
    function expand(type, open) {
        type.querySelectorAll('[data-avail-detail]').forEach(function (r) { r.hidden = !open; });
        type.querySelector('[data-avail-toggle]').setAttribute('aria-expanded', open ? 'true' : 'false');
    }
    function syncAll() {
        const all = root.querySelector('[data-avail-all]');
        const open = !root.querySelector('[data-avail-toggle][aria-expanded="false"]');
        if (all) { all.setAttribute('aria-pressed', open ? 'true' : 'false'); all.classList.toggle('active', open); }
    }
    function save() {
        const ids = new Set(opened());
        root.querySelectorAll('[data-avail-type]').forEach(function (t) {
            const open = t.querySelector('[data-avail-toggle]').getAttribute('aria-expanded') === 'true';
            if (open) { ids.add(t.dataset.availType); } else { ids.delete(t.dataset.availType); }
        });
        try { localStorage.setItem(OPEN, JSON.stringify(Array.from(ids))); } catch (e) { /* private window */ }
        syncAll();
    }
    $(root).on('click', '[data-avail-toggle]', function () {
        expand(this.closest('[data-avail-type]'), this.getAttribute('aria-expanded') !== 'true');
        save();
    });
    $(root).on('click', '[data-avail-all]', function () {
        const open = this.getAttribute('aria-pressed') !== 'true';
        root.querySelectorAll('[data-avail-type]').forEach(function (t) { expand(t, open); });
        save();
    });

    // ---- Loading ----
    let keep = null;
    function scroller() { return root.querySelector('[data-avail-scroll]'); }
    function reload() { Pms.list.reload('#availability'); }
    // The grid fills the window, so the dates and occupancy stay in view.
    function fit() {
        const s = scroller();
        if (s) { s.style.maxHeight = Math.max(352, window.innerHeight - (s.getBoundingClientRect().top + window.scrollY) - 96) + 'px'; }
    }
    function ready() {
        const ids = opened();
        root.querySelectorAll('[data-avail-type]').forEach(function (t) { if (ids.indexOf(t.dataset.availType) >= 0) { expand(t, true); } });
        syncAll();
        roving();
        fit();
        paint();
    }
    $(root).on('pms:listLoading', function () {
        const s = scroller();
        const f = document.activeElement && document.activeElement.closest('[data-avail-pick]');
        keep = s ? {
            from: s.dataset.from, top: s.scrollTop, left: s.scrollLeft,
            type: f ? typeOf(f).dataset.availType : null, date: f ? f.closest('.avail-cell').dataset.date : null
        } : null;
    });
    $(root).on('pms:listLoaded', function () {
        page.querySelector('[data-avail-error]').hidden = true;
        drag = null;
        ready();
        const s = scroller();
        if (s && keep) {
            s.scrollTop = keep.top;
            if (s.dataset.from === keep.from) { s.scrollLeft = keep.left; }
            const type = keep.type && body(keep.type);
            const again = type && cellAt(type, keep.date) && cellAt(type, keep.date).querySelector('[data-avail-pick]');
            if (again) { root.querySelectorAll('[data-avail-pick][tabindex="0"]').forEach(function (p) { p.tabIndex = -1; }); again.tabIndex = 0; again.focus({ preventScroll: true }); }
        }
    });
    $(root).on('pms:listFailed', function () { page.querySelector('[data-avail-error]').hidden = false; });
    $(page).on('click', '[data-avail-retry]', reload);
    window.addEventListener('resize', fit);

    // Someone booked, held or blocked rooms: show it, but not in the middle of a drag or while a filter is open.
    let timer = null;
    document.addEventListener('pms:staysChanged', function later() {
        window.clearTimeout(timer);
        timer = window.setTimeout(function () {
            if (drag || root.querySelector('.avail-filters :focus')) { later(); return; }
            reload();
        }, 400);
    });

    ready();
})(jQuery, window.Pms);
