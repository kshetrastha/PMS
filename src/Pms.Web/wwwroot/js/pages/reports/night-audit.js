// Night audit wizard (Phase 8): confirms the start, then polls the run's state through the same-origin MVC action
// /Reports/NightAudit/State/{id} every 2 seconds while it runs, updating the steps; when it stops, the page reloads to show the next action.
(function ($) {
    'use strict';

    $(document).on('submit', 'form[data-pms-confirm]', function (e) {
        const form = this;
        if (form.dataset.pmsConfirmed === 'true') return;
        e.preventDefault();
        Pms.confirm(form.getAttribute('data-pms-confirm'), '', 'Yes').then(function (r) {
            if (r.isConfirmed) { form.dataset.pmsConfirmed = 'true'; form.submit(); }
        });
    });

    const list = document.getElementById('audit-steps');
    if (!list || list.getAttribute('data-pms-audit-active') !== 'true') return;
    const url = list.getAttribute('data-pms-audit-state');
    const badge = document.getElementById('audit-status');

    function render(state) {
        if (badge) { badge.textContent = state.statusText; badge.className = 'badge fs-6 ' + state.statusClass; }
        state.steps.forEach(function (s) {
            const item = list.querySelector('[data-pms-step="' + s.step + '"]');
            if (!item) return;
            const icon = item.querySelector('i.bi');
            if (icon) { icon.className = 'bi ' + s.icon; icon.title = s.status; }
            const msg = item.querySelector('[data-pms-step-message]');
            if (msg) msg.textContent = (s.message || '') + (s.attempts > 1 ? ' (attempt ' + s.attempts + ')' : '') + (s.duration ? ' · ' + s.duration : '');
        });
    }

    let failures = 0;
    function poll() {
        $.ajax({ url: url, method: 'GET', cache: false, headers: { 'X-Requested-With': 'XMLHttpRequest' } })
            .done(function (state) {
                failures = 0;
                render(state);
                if (state.active) setTimeout(poll, 2000);
                else window.location.reload();
            })
            .fail(function () {
                if (++failures < 5) setTimeout(poll, 4000);
                else Pms.error('Lost contact with the server. Refresh the page to see the audit.');
            });
    }
    setTimeout(poll, 1000);
})(jQuery);
