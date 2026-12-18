// Role editor: tick a whole module, keep the counts current, and filter the permission list. Plain form post; no API calls.
(function () {
    'use strict';
    const form = document.querySelector('[data-pms-role-form]');
    if (!form) return;

    const boxes = function (scope) { return Array.from(scope.querySelectorAll('input[name="Permissions"]')); };

    function refresh() {
        form.querySelectorAll('[data-pms-perm-group]').forEach(function (group) {
            const all = boxes(group), on = all.filter(function (b) { return b.checked; }).length;
            const master = group.querySelector('[data-pms-perm-module]');
            master.checked = on === all.length;
            master.indeterminate = on > 0 && on < all.length;
            group.querySelector('[data-pms-perm-module-count]').textContent = on + '/' + all.length;
        });
        const count = form.querySelector('[data-pms-perm-count]');
        if (count) count.textContent = boxes(form).filter(function (b) { return b.checked; }).length;
    }

    form.addEventListener('change', function (e) {
        const t = e.target;
        if (t.matches('[data-pms-perm-module]')) {
            // Only the visible permissions follow the module box, so "filter, then tick" works as expected.
            boxes(t.closest('[data-pms-perm-group]')).forEach(function (b) {
                if (!b.closest('[data-pms-perm-item]').hidden) b.checked = t.checked;
            });
        }
        refresh();
    });

    form.querySelectorAll('[data-pms-perm-all]').forEach(function (btn) {
        btn.addEventListener('click', function () {
            const on = btn.getAttribute('data-pms-perm-all') === 'true';
            boxes(form).forEach(function (b) { b.checked = on; });
            refresh();
        });
    });

    const filter = form.querySelector('[data-pms-perm-filter]');
    if (filter) {
        filter.addEventListener('input', function () {
            const q = filter.value.trim().toLowerCase();
            form.querySelectorAll('[data-pms-perm-group]').forEach(function (group) {
                let visible = 0;
                group.querySelectorAll('[data-pms-perm-item]').forEach(function (item) {
                    item.hidden = q !== '' && item.getAttribute('data-pms-perm-text').indexOf(q) < 0;
                    if (!item.hidden) visible++;
                });
                group.hidden = visible === 0;
            });
        });
    }

    refresh();
})();
