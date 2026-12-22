// Stay View: opens the side panel and the forms, and turns drags into the same form the panel offers.
//  - Dragging a bar changes room and dates, dragging its edge the length, dragging a booking from the unassigned list gives it a room,
//    and dragging over empty days starts a booking. Mouse: press and move. Touch: hold, then move (a plain swipe scrolls).
//  - A drop shows the bar in its new place at once and opens the change form with the price checked. Closing it without saving, or any
//    failure, puts the bar back.
// Rules and prices are the API's; nothing is decided here.
(function ($, window, document) {
    'use strict';
    const Pms = window.Pms;
    const page = document.querySelector('[data-stay-page]');
    if (!page) { return; }
    const GRID = '#stay-grid';
    const grid = document.querySelector(GRID);
    const tip = document.getElementById('stay-tip');
    const url = page.dataset;
    const panelEl = document.getElementById('stay-panel');
    const panel = window.bootstrap.Offcanvas.getOrCreateInstance(panelEl);
    const $modal = $('#pms-modal');
    const FOLDED = 'pms.stay.folded';

    // ---- Dates (whole days in UTC, so no time zone can shift them) ----
    const DAY = 86400000;
    const toDay = function (iso) { return Date.parse(iso + 'T00:00:00Z') / DAY; };
    const toIso = function (day) { return new Date(day * DAY).toISOString().slice(0, 10); };
    const short = function (day) { return new Date(day * DAY).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' }); };
    const say = function (text) { document.querySelector('[data-stay-say]').textContent = text; };
    const scroller = function () { return grid.querySelector('[data-stay-scroll]'); };
    const withQuery = function (base, values) {
        const q = new URLSearchParams();
        Object.keys(values).forEach(function (k) { if (values[k] !== undefined && values[k] !== null && values[k] !== '') { q.set(k, values[k]); } });
        return base + (base.indexOf('?') < 0 ? '?' : '&') + q;
    };

    // ---- Grid: loading, errors, and what must survive a reload ----
    let keep = null;              // scroll position and focus before a reload of the same dates
    let goTo = null;              // booking to show once the grid with its dates has loaded
    let unassignedOpen = false;

    function folded() { try { return JSON.parse(localStorage.getItem(FOLDED) || '[]'); } catch (e) { return []; } }
    function fold(section, closed) {
        section.querySelector('[data-stay-rows]').hidden = closed;
        section.querySelector('[data-stay-toggle]').setAttribute('aria-expanded', closed ? 'false' : 'true');
    }
    function applyFolds() {
        const ids = folded();
        grid.querySelectorAll('[data-stay-type]').forEach(function (s) { if (ids.indexOf(s.dataset.stayType) >= 0) { fold(s, true); } });
    }

    function remember() {
        const s = scroller();
        keep = s ? { from: s.dataset.from, days: s.dataset.days, top: s.scrollTop, left: s.scrollLeft, focus: grid.contains(document.activeElement) ? document.activeElement : null } : null;
    }
    function reload() { Pms.list.reload(GRID); }

    // The grid fills the window, so its header and side column stay in view and the page itself hardly scrolls.
    function fit() {
        const s = scroller();
        if (s) { s.style.maxHeight = Math.max(352, window.innerHeight - (s.getBoundingClientRect().top + window.scrollY) - 24) + 'px'; }
    }
    window.addEventListener('resize', fit);

    $(document).on('pms:listLoading', function () { remember(); hideTip(); });
    $(document).on('pms:listLoaded', function () {
        document.querySelector('[data-stay-error]').hidden = true;
        applyFolds();
        fit();
        const s = scroller();
        if (s && keep) {
            s.scrollTop = keep.top;
            if (keep.from === s.dataset.from && keep.days === s.dataset.days) { s.scrollLeft = keep.left; }
        }
        const f = keep && keep.focus;
        const again = f && (f.id ? document.getElementById(f.id) : f.dataset.id ? grid.querySelector('.stay-bar[data-id="' + f.dataset.id + '"]') : null);
        if (again) { again.focus({ preventScroll: true }); }
        if (unassignedOpen) { showUnassigned(); }
        if (goTo) { const id = goTo; goTo = null; highlight(id); }
    });
    $(document).on('pms:listFailed', function () { document.querySelector('[data-stay-error]').hidden = false; });
    $(document).on('click', '[data-stay-retry]', reload);

    $(document).on('click', '[data-stay-toggle]', function () {
        const section = this.closest('[data-stay-type]');
        const closed = this.getAttribute('aria-expanded') === 'true';
        fold(section, closed);
        const ids = folded().filter(function (i) { return i !== section.dataset.stayType; });
        if (closed) { ids.push(section.dataset.stayType); }
        try { localStorage.setItem(FOLDED, JSON.stringify(ids)); } catch (e) { /* not remembered: fine */ }
    });

    // Someone else changed something: reload, but never under the user's hands.
    let live = null;
    function changed() {
        window.clearTimeout(live);
        live = window.setTimeout(function () {
            if (drag || pending || $modal.hasClass('show') || grid.classList.contains('pms-loading') || grid.contains(document.activeElement) && document.activeElement.matches('select, input')) { changed(); return; }
            reload();
            if (panelEl.classList.contains('show')) { refreshPanel(); }
        }, 1200);
    }
    ['staysChanged', 'roomStatus', 'tasksChanged'].forEach(function (n) { document.addEventListener('pms:' + n, changed); });

    // ---- Hover details ----
    function hideTip() { tip.hidden = true; }
    function showTip(bar) {
        if (drag) { return; }
        tip.textContent = bar.getAttribute('aria-label');
        tip.hidden = false;
        const b = bar.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight;
        const left = Math.max(b.left, scroller().getBoundingClientRect().left);
        tip.style.left = Math.max(8, Math.min(left, window.innerWidth - w - 8)) + 'px';
        tip.style.top = (b.bottom + h + 8 < window.innerHeight ? b.bottom + 6 : Math.max(8, b.top - h - 6)) + 'px';
    }
    grid.addEventListener('pointerover', function (e) {
        const bar = e.pointerType !== 'touch' && e.target.closest('.stay-bar');
        if (bar) { showTip(bar); }
    });
    grid.addEventListener('pointerout', function (e) { if (e.target.closest('.stay-bar') && !(e.relatedTarget && e.relatedTarget.closest && e.relatedTarget.closest('.stay-bar'))) { hideTip(); } });
    grid.addEventListener('focusin', function (e) { if (e.target.matches('.stay-bar:focus-visible')) { showTip(e.target); } });
    grid.addEventListener('focusout', hideTip);
    grid.addEventListener('scroll', hideTip, true);

    // ---- Side panel ----
    let panelUrl = null;
    function openPanel(address) {
        panelUrl = address;
        const box = panelEl.querySelector('[data-stay-panel]');
        box.innerHTML = '<div class="p-4 text-body-secondary" role="status"><span class="spinner-border spinner-border-sm me-2"></span>Loading…</div>';
        panel.show();
        refreshPanel();
    }
    function refreshPanel() {
        if (!panelUrl) { return; }
        const asked = panelUrl;
        const box = panelEl.querySelector('[data-stay-panel]');
        $.get({ url: asked, cache: false }).done(function (html) { if (asked === panelUrl) { box.innerHTML = html; } })
            .fail(function () {
                if (asked !== panelUrl) { return; }
                box.innerHTML = '<div class="p-4"><p>The details could not be loaded.</p><button type="button" class="btn btn-outline-secondary" data-stay-panel-retry>Try again</button> <button type="button" class="btn btn-link" data-bs-dismiss="offcanvas">Close</button></div>';
            });
    }
    $(document).on('click', '[data-stay-panel-retry]', refreshPanel);
    panelEl.addEventListener('hidden.bs.offcanvas', function () { panelUrl = null; });
    const openBooking = function (id) { openPanel(url.panelUrl + '/' + id); };

    $(document).on('click', '.stay-bar[data-open="true"]', function () {
        if (swallowClick) { return; }
        hideTip();
        if (this.dataset.block) {
            const row = this.closest('.stay-row');
            openPanel(withQuery(url.blockPanelUrl + '/' + this.dataset.id, { roomId: row.dataset.room, room: row.dataset.number }));
        } else { openBooking(this.dataset.id); }
    });

    // Buttons that post without a form (take off room, release a block).
    $(document).on('click', '[data-stay-post]', function () {
        const btn = this;
        Pms.confirm(btn.dataset.confirm, '', 'Yes').then(function (yes) {
            if (!yes) { return; }
            btn.disabled = true;
            $.post(btn.dataset.stayPost).done(function (r) {
                Pms.success(r.message);
                reload();
                if (btn.hasAttribute('data-stay-close')) { panel.hide(); } else { refreshPanel(); }
            }).always(function () { btn.disabled = false; });
        });
    });

    $(document).on('pms:modalSaved', function (e, result) {
        settle(true);
        reload();
        if (result && result.open) { openBooking(result.open); } else if (panelEl.classList.contains('show')) { refreshPanel(); }
    });

    // ---- Finding ----
    let searchTimer = null, searchCall = null;
    const $results = $('[data-stay-search-results]');
    $(document).on('input', '[data-stay-search]', function () {
        const term = this.value.trim();
        window.clearTimeout(searchTimer);
        if (searchCall) { searchCall.abort(); }
        if (term.length < 2) { $results.prop('hidden', true); return; }
        searchTimer = window.setTimeout(function () {
            $results.prop('hidden', false).html('<p class="p-3 mb-0 small text-body-secondary">Searching…</p>');
            searchCall = $.get(url.searchUrl, { term: term }).done(function (html) { $results.html(html); })
                .fail(function (xhr) { if (xhr.statusText !== 'abort') { $results.html('<p class="p-3 mb-0 small text-danger">The search failed. Try again.</p>'); } });
        }, 300);
    });
    $(document).on('keydown', '.stay-search', function (e) {
        const items = $results.find('.stay-result').get();
        if (e.key === 'Escape') { $results.prop('hidden', true); document.getElementById('stay-search').focus(); }
        if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && items.length) {
            e.preventDefault();
            const at = items.indexOf(document.activeElement) + (e.key === 'ArrowDown' ? 1 : -1);
            (at < 0 ? document.getElementById('stay-search') : items[Math.min(at, items.length - 1)]).focus();
        }
    });
    $(document).on('click', function (e) { if (!e.target.closest('.stay-search')) { $results.prop('hidden', true); } });

    function highlight(id) {
        const bar = grid.querySelector('.stay-bar[data-id="' + id + '"]');
        if (!bar) { return false; }
        const section = bar.closest('[data-stay-type]');
        fold(section, false);
        bar.scrollIntoView({ block: 'center', inline: 'center' });
        bar.classList.add('is-found');
        window.setTimeout(function () { bar.classList.remove('is-found'); }, 3000);
        return true;
    }
    $(document).on('click', '[data-stay-goto]', function () {
        const id = this.dataset.stayGoto;
        $results.prop('hidden', true);
        openBooking(id);
        if (highlight(id)) { return; }
        goTo = id;                                       // on other dates, or hidden by a filter: show its dates without filters
        Pms.list.load(GRID, withQuery(url.gridUrl, { from: this.dataset.from, days: scroller() ? scroller().dataset.days : 15 }), true);
    });

    // ---- Unassigned list ----
    function showUnassigned() {
        const box = grid.querySelector('[data-stay-unassigned]'), s = scroller();
        const toggle = grid.querySelector('[data-stay-unassigned-toggle]');
        if (!box || !toggle) { return; }
        box.hidden = !unassignedOpen;
        toggle.setAttribute('aria-expanded', unassignedOpen ? 'true' : 'false');
        toggle.classList.toggle('active', unassignedOpen);
        fit();
        if (!unassignedOpen || !s) { return; }
        $.get(url.unassignedUrl, { from: s.dataset.from, to: s.dataset.to }).done(function (html) { box.innerHTML = html; fit(); })
            .fail(function () { box.innerHTML = '<p class="mb-0 text-danger small">The list could not be loaded.</p>'; });
    }
    $(document).on('click', '[data-stay-unassigned-toggle]', function () { unassignedOpen = !unassignedOpen; showUnassigned(); });
    $(document).on('click', '.stay-chip', function () {
        if (swallowClick) { return; }
        if (this.dataset.canAssign) { openForm(withQuery(url.changeUrl + '/' + this.dataset.id, { lineId: this.dataset.line })); } else { openBooking(this.dataset.id); }
    });

    // ---- Dragging ----
    let drag = null;              // the drag in progress
    let pending = null;           // a dropped change waiting for its form: { undo }
    let swallowClick = false;

    function settle(saved) {
        if (!pending) { return; }
        const p = pending;
        pending = null;
        if (saved) { return; }
        p.undo();
        if (p.moved) { say('Not saved. The booking is back where it was.'); }
    }
    $modal.on('hidden.bs.modal', function () { settle(false); });
    function openForm(address) { Pms.modal.open(address).fail(function () { settle(false); }); }   // it could not open: nothing may stay "moved"

    function placeGhost(d) {
        const s = scroller(), from = toDay(s.dataset.from), days = Number(s.dataset.days);
        const track = d.row.querySelector('[data-stay-track]');
        if (d.ghost.parentNode !== track) { track.appendChild(d.ghost); }
        d.ghost.style.setProperty('--s', Math.max(0, d.from - from + 0.5));
        d.ghost.style.setProperty('--e', Math.min(days, d.to - from + 0.5));
        d.ghost.textContent = short(d.from) + ' – ' + short(d.to) + ', room ' + d.row.dataset.number;
        grid.querySelectorAll('.stay-row.is-target').forEach(function (r) { if (r !== d.row) { r.classList.remove('is-target'); } });
        d.row.classList.add('is-target');
    }
    function dayAt(x) {
        const s = scroller(), t = grid.querySelector('[data-stay-track]').getBoundingClientRect();
        const i = Math.floor((x - t.left) / (t.width / Number(s.dataset.days)));
        return toDay(s.dataset.from) + Math.max(0, Math.min(Number(s.dataset.days) - 1, i));
    }
    const rowAt = function (x, y) { const el = document.elementFromPoint(x, y); return el && el.closest('.stay-row'); };

    function begin(d) {
        d.active = true;
        hideTip();
        document.body.classList.add('is-dragging');
        d.ghost = document.createElement('div');
        d.ghost.className = 'stay-ghost';
        if (d.bar) { d.bar.classList.add('is-moving'); }
        if (d.chip) { d.carry = document.createElement('div'); d.carry.className = 'stay-carry'; d.carry.textContent = d.chip.dataset.title; document.body.appendChild(d.carry); }
        d.timer = window.setInterval(function () { autoScroll(d); }, 30);
        update(d);
    }
    function autoScroll(d) {
        const s = scroller(), b = s.getBoundingClientRect(), edge = 48;
        const side = s.querySelector('.stay-side').offsetWidth;
        if (d.y < b.top - 80 || d.y > b.bottom + 80) { return; }
        const dx = d.x > b.right - edge ? 14 : d.x < b.left + side + edge && d.x > b.left + side - 40 ? -14 : 0;
        const dy = d.y > b.bottom - edge ? 12 : d.y < b.top + edge + 40 && d.y > b.top ? -12 : 0;
        if ((dx && d.kind !== 'chip') || dy) { s.scrollBy(d.kind === 'chip' ? 0 : dx, dy); update(d); }
    }
    function update(d) {
        const row = rowAt(d.x, d.y);
        if (d.kind === 'chip') {
            d.carry.style.left = d.x + 12 + 'px'; d.carry.style.top = d.y + 12 + 'px';
            d.row = row;
            if (row) { placeGhost(d); } else { d.ghost.remove(); grid.querySelectorAll('.is-target').forEach(function (r) { r.classList.remove('is-target'); }); }
            return;
        }
        const day = dayAt(d.x);
        if (d.kind === 'new') { d.from = Math.min(day, d.anchor); d.to = Math.max(day, d.anchor) + 1; }
        else {
            const by = day - d.anchor;
            if (d.kind === 'move') {
                if (d.mode === 'move') { d.from = d.oldFrom + by; d.to = d.oldTo + by; }
                if (row) { d.row = row; }
            } else if (d.kind === 'left') { d.from = Math.min(d.oldFrom + by, d.to - 1); }
            else { d.to = Math.max(d.oldTo + by, d.from + 1); }
        }
        placeGhost(d);
    }
    function clear(d) {
        window.clearInterval(d.timer);
        window.clearTimeout(d.hold);
        document.body.classList.remove('is-dragging');
        if (d.carry) { d.carry.remove(); }
        drag = null;
    }
    function undoOf(d) {
        return function () {
            if (d.ghost) { d.ghost.remove(); }
            if (d.bar) { d.bar.classList.remove('is-moving'); }
            grid.querySelectorAll('.is-target').forEach(function (r) { r.classList.remove('is-target'); });
        };
    }
    function drop(d) {
        clear(d);
        const undo = undoOf(d);
        swallowClick = true;
        window.setTimeout(function () { swallowClick = false; }, 50);
        if (!d.row || (d.bar && d.from === d.oldFrom && d.to === d.oldTo && d.row === d.oldRow)) { undo(); return; }
        settle(false);
        pending = { undo: undo, moved: d.kind !== 'new' };
        d.ghost.classList.add('is-saving');
        if (d.kind === 'new') {
            openForm(withQuery(url.canCreate ? url.newUrl : url.blockUrl, { roomId: d.row.dataset.room, from: toIso(d.from), to: toIso(d.to) }));
            return;
        }
        const data = (d.bar || d.chip).dataset;
        say('Moved to room ' + d.row.dataset.number + ', ' + short(d.from) + ' to ' + short(d.to) + '. Checking the price.');
        // The bar may be only the last part of a stay that changed rooms, so its dates are moved by the same number of days, not copied.
        openForm(withQuery(url.changeUrl + '/' + data.id, {
            lineId: data.line, version: data.version, preview: true, roomId: d.row.dataset.room,
            arrival: d.bar && d.mode === 'move' ? toIso(toDay(data.arrival) + d.from - d.oldFrom) : data.arrival,
            departure: d.bar ? toIso(toDay(data.departure) + d.to - d.oldTo) : data.departure
        }));
    }

    document.addEventListener('pointerdown', function (e) {
        if (e.button !== 0 || drag || pending || $modal.hasClass('show')) { return; }
        const chip = e.target.closest('.stay-chip[data-can-assign="true"]');
        const bar = e.target.closest('.stay-bar');
        const track = !bar && e.target.closest('[data-stay-track]');
        let d = null;
        if (chip) { d = { kind: 'chip', chip: chip, from: toDay(chip.dataset.arrival), to: toDay(chip.dataset.departure) }; }
        else if (bar && bar.dataset.drag) {
            const grip = e.target.closest('[data-grip]');
            const row = bar.closest('.stay-row');
            d = { kind: grip ? grip.dataset.grip : 'move', mode: bar.dataset.drag, bar: bar, row: row, oldRow: row, anchor: dayAt(e.clientX) };
            d.from = d.oldFrom = toDay(bar.dataset.from);
            d.to = d.oldTo = toDay(bar.dataset.to);
        } else if (track && (url.canCreate || url.canBlock)) { d = { kind: 'new', row: track.closest('.stay-row'), anchor: dayAt(e.clientX) }; }
        if (!d) { return; }
        d.id = e.pointerId; d.x = d.x0 = e.clientX; d.y = d.y0 = e.clientY; d.touch = e.pointerType === 'touch';
        if (d.kind === 'new') { d.from = d.anchor; d.to = d.anchor + 1; }
        if (d.touch) { d.hold = window.setTimeout(function () { if (drag === d) { begin(d); if (navigator.vibrate) { navigator.vibrate(15); } } }, 350); }
        drag = d;
    });
    document.addEventListener('pointermove', function (e) {
        const d = drag;
        if (!d || e.pointerId !== d.id) { return; }
        d.x = e.clientX; d.y = e.clientY;
        if (!d.active) {
            const far = Math.hypot(d.x - d.x0, d.y - d.y0);
            if (d.touch) { if (far > 10) { clear(d); } return; }   // a swipe: let the page scroll
            if (far < 5) { return; }
            begin(d);
        }
        update(d);
    });
    document.addEventListener('pointerup', function (e) {
        const d = drag;
        if (!d || e.pointerId !== d.id) { return; }
        if (d.active) { drop(d); return; }
        clear(d);
        if (d.kind === 'new' && rowAt(e.clientX, e.clientY) === d.row) { begin(d); drop(d); }     // a click on one empty day
    });
    document.addEventListener('pointercancel', function () { if (drag) { const d = drag; clear(d); undoOf(d)(); } });
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape') { return; }
        if (drag) { const d = drag; clear(d); undoOf(d)(); return; }
        // The panel leaves the page usable, so Escape closes it wherever the focus is; a form or question on top goes first.
        if (panelEl.classList.contains('show') && !document.querySelector('.modal.show, .swal2-modal, .dropdown-menu.show, .flatpickr-calendar.open') && !e.target.closest('.stay-search')) { panel.hide(); }
    });
    // While a held finger drags, it must not scroll as well.
    document.addEventListener('touchmove', function (e) { if (drag && drag.active) { e.preventDefault(); } }, { passive: false });
    document.addEventListener('contextmenu', function (e) { if (drag && drag.touch) { e.preventDefault(); } });
    document.addEventListener('dragstart', function (e) { if (drag) { e.preventDefault(); } });

    // ---- Forms in the modal ----
    // Changing a value makes the price on show stale: the button goes back to checking it.
    $(document).on('input change', '[data-stay-change] :input:not([type=hidden]), [data-stay-change] .flatpickr-input', function () {
        const $f = $(this).closest('form'), $b = $f.find('[data-stay-submit]');
        $f.find('[data-stay-confirm]').val('False');
        $f.find('[data-stay-preview]').empty();
        $b.text($b.data('check'));
    });

    let rateTimer = null, rateCall = null;
    function total(form) {
        const pick = form.querySelector('[data-stay-rates] input:checked');
        form.querySelector('[data-stay-expected]').value = pick ? pick.dataset.total : '';
        form.querySelector('[data-stay-book-total]').textContent = pick ? ' for ' + pick.closest('.stay-rate').querySelector('strong').textContent : '';
    }
    function loadRates(form) {
        window.clearTimeout(rateTimer);
        if (rateCall) { rateCall.abort(); }
        const box = form.querySelector('[data-stay-rates]'), book = form.querySelector('[data-stay-book]');
        book.disabled = true;
        rateTimer = window.setTimeout(function () {
            box.style.opacity = '.5';
            const fields = $(form).serializeArray().filter(function (f) { return /^(Kind|Arrival|Departure|RatePlanId|Rooms)/.test(f.name); });
            rateCall = $.ajax({ url: url.ratesUrl, method: 'POST', data: $.param(fields), pmsHandled: true })
                .done(function (html) { box.innerHTML = html; total(form); book.disabled = false; })
                .fail(function (xhr) {
                    if (xhr.statusText === 'abort') { return; }
                    box.innerHTML = '<p class="text-danger small mb-0">The rates could not be loaded. <button type="button" class="btn btn-link btn-sm p-0" data-stay-rates-retry>Try again</button></p>';
                }).always(function () { box.style.opacity = ''; });
        }, 300);
    }
    $(document).on('change', '[data-stay-priced]', function () { loadRates(this.form); });
    $(document).on('click', '[data-stay-rates-retry]', function () { loadRates(this.closest('form')); });
    $(document).on('change', '[data-stay-rates] input', function () { total(this.form); });

    function renumber(form) {
        form.querySelectorAll('[data-stay-room-row]').forEach(function (row, i) {
            row.querySelectorAll('[name]').forEach(function (el) {
                el.name = el.name.replace(/^Rooms\[\d+\]/, 'Rooms[' + i + ']');
                const id = el.id.replace(/^Rooms_\d+__/, 'Rooms_' + i + '__');
                const label = row.querySelector('label[for="' + el.id + '"]');
                el.id = id;
                if (label) { label.htmlFor = id; }
            });
        });
        const all = form.querySelectorAll('[data-stay-room-remove]');
        all.forEach(function (b) { b.disabled = all.length === 1; });
    }
    $(document).on('click', '[data-stay-room-add]', function () {
        const form = this.closest('form'), rows = form.querySelectorAll('[data-stay-room-row]'), last = rows[rows.length - 1];
        const row = last.cloneNode(true), select = row.querySelector('select'), used = last.querySelector('select');
        // The next room of the same type that is not in the list yet.
        const taken = Array.from(form.querySelectorAll('[data-stay-room-row] select')).map(function (s) { return s.value; });
        const type = used.value.split('|')[0];
        const next = Array.from(used.options).find(function (o) { return o.value.indexOf(type + '|') === 0 && o.value.length > type.length + 1 && taken.indexOf(o.value) < 0; });
        select.value = type ? (next ? next.value : type + '|') : '';
        row.querySelectorAll('.text-danger').forEach(function (s) { s.textContent = ''; });
        last.after(row);
        renumber(form);
        loadRates(form);
        select.focus();
    });
    $(document).on('click', '[data-stay-room-remove]', function () {
        const form = this.closest('form');
        this.closest('[data-stay-room-row]').remove();
        renumber(form);
        loadRates(form);
    });

    function sync(root) {
        root.querySelectorAll('[data-stay-booking-form]').forEach(function (form) {
            const guest = form.querySelector('[data-stay-guest]');
            form.querySelector('[data-stay-new-guest]').hidden = !!(guest && guest.value);
            if (guest) { form.querySelector('[name="GuestText"]').value = guest.value ? guest.options[guest.selectedIndex].text : ''; }
            total(form);
            renumber(form);
        });
        root.querySelectorAll('[data-stay-method]').forEach(function (m) {
            const card = m.closest('form').querySelector('[data-stay-card]');
            if (card) { card.hidden = m.value !== 'Card'; }
        });
        root.querySelectorAll('[data-stay-settle]:checked').forEach(function (r) {
            r.closest('form').querySelectorAll('[data-stay-settle-part]').forEach(function (p) { p.hidden = p.dataset.staySettlePart !== r.value; });
        });
    }
    $(document).on('change', '[data-stay-guest], [data-stay-method], [data-stay-settle]', function () { sync($modal[0]); });
    $(document).on('pms:modalLoaded', function () { sync($modal[0]); });

    // ---- Start ----
    applyFolds();
    fit();
    const s0 = scroller();
    if (s0 && s0.classList.contains('has-today')) {      // on a narrow screen, bring today beside the room column
        const today = s0.querySelector('.stay-day.is-today');
        s0.scrollLeft = Math.max(0, today.offsetLeft - s0.querySelector('.stay-side').offsetWidth - today.offsetWidth);
    }
})(jQuery, window, document);
