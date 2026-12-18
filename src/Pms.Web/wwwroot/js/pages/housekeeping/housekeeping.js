// Housekeeping pages (Phase 7): drag-to-assign on the task board (SortableJS), confirmations and the date picker.
(function ($) {
    'use strict';

    // Forms with data-pms-confirm ask first (SweetAlert2 through Pms.confirm).
    $(document).on('submit', 'form[data-pms-confirm]', function (e) {
        const form = this;
        if (form.dataset.pmsConfirmed === 'true') return;
        e.preventDefault();
        Pms.confirm(form.getAttribute('data-pms-confirm'), '', 'Yes').then(function (r) {
            if (r.isConfirmed) { form.dataset.pmsConfirmed = 'true'; form.submit(); }
        });
    });

    $(document).on('change', 'input[data-pms-autosubmit-date]', function () { $(this).closest('form').trigger('submit'); });

    // ---- Task board ----
    const board = document.getElementById('task-board');
    if (!board || !window.Sortable) return;
    const assignUrl = board.getAttribute('data-pms-assign-url');

    function init() {
        board.querySelectorAll('.pms-task-column').forEach(function (column) {
            if (column.dataset.pmsSortable) return;
            column.dataset.pmsSortable = 'true';
            Sortable.create(column, {
                group: 'tasks',
                animation: 150,
                draggable: '.pms-task[data-pms-open="true"]',
                filter: '.dropdown, .dropdown *',
                preventOnFilter: false,
                onEnd: function (evt) {
                    if (evt.from === evt.to && evt.oldDraggableIndex === evt.newDraggableIndex) return;
                    const attendant = evt.to.getAttribute('data-pms-attendant');
                    $.ajax({
                        url: assignUrl, method: 'POST',
                        headers: { 'X-Requested-With': 'XMLHttpRequest' },
                        data: { taskId: evt.item.getAttribute('data-pms-task'), attendantId: attendant || '', sortOrder: evt.newDraggableIndex }
                    }).done(function () {
                        Pms.toast('success', attendant ? 'Task assigned.' : 'Task unassigned.');
                    }).always(function () {
                        Pms.list.reload('#task-board'); // counts and order as the API sees them
                    });
                }
            });
        });
    }

    init();
    new MutationObserver(init).observe(board, { childList: true });
})(jQuery);
