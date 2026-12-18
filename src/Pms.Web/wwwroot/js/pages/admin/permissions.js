// Permission matrix: filter rows by text and module in the page (the catalogue is small and fixed; no server round trip).
(function () {
    'use strict';
    const table = document.getElementById('permission-matrix');
    if (!table) return;
    const text = document.querySelector('[data-pms-matrix-filter]');
    const module = document.querySelector('[data-pms-matrix-module]');
    const empty = table.querySelector('[data-pms-matrix-empty]');

    function apply() {
        const q = text.value.trim().toLowerCase(), m = module.value;
        let shown = 0;
        table.querySelectorAll('[data-pms-matrix-group]').forEach(function (group) {
            let visible = 0;
            const inModule = m === '' || group.getAttribute('data-pms-matrix-group') === m;
            group.querySelectorAll('[data-pms-matrix-row]').forEach(function (row) {
                row.hidden = !inModule || (q !== '' && row.getAttribute('data-pms-perm-text').indexOf(q) < 0);
                if (!row.hidden) visible++;
            });
            group.hidden = visible === 0;
            shown += visible;
        });
        empty.hidden = shown > 0;
    }

    text.addEventListener('input', apply);
    module.addEventListener('change', apply);
})();
