// Reports centre and shifts (Phase 8): confirmations, the shift difference hint, and export links that follow the current filters.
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

    // Shows the difference against the expected cash as the cashier types the count.
    $(document).on('input', 'input[data-pms-expected]', function () {
        const expected = parseFloat(this.getAttribute('data-pms-expected'));
        const counted = parseFloat(this.value);
        const hint = $(this).siblings('[data-pms-variance]');
        if (isNaN(counted) || !hint.length) return;
        const diff = Math.round((counted - expected) * 100) / 100;
        hint.text(diff === 0 ? 'Matches the expected cash.' : 'Difference ' + (diff > 0 ? '+' : '') + diff.toFixed(2) + ': give the reason below.');
    });

    // After an AJAX reload of the table, point the CSV/PDF links at the same filters and sort (the table carries its query string).
    function syncExports() {
        const table = document.querySelector('#report-table table[data-pms-export-query]');
        if (!table) return;
        const current = new URLSearchParams(table.getAttribute('data-pms-export-query') || '');
        document.querySelectorAll('a[data-pms-export]').forEach(function (a) {
            const link = new URL(a.href, window.location.origin);
            const params = new URLSearchParams();
            params.set('name', link.searchParams.get('name') || current.get('name') || '');
            params.set('format', link.searchParams.get('format') || 'Csv');
            current.forEach(function (v, k) { if (v && k !== 'page' && k !== 'pageSize' && k !== 'name' && k !== 'format') params.set(k, v); });
            link.search = params.toString();
            a.href = link.pathname + link.search;
        });
    }
    const target = document.getElementById('report-table');
    if (target && window.MutationObserver) new MutationObserver(syncExports).observe(target, { childList: true });
})(jQuery);
