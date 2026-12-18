/* Billing area (folio screen, invoices, codes, room charges, deposits). Calls only same-origin MVC actions. */
(function ($, Pms) {
    'use strict';

    // ---- Confirm before submitting: <form data-pms-confirm="Question?"> ----------------------------
    $(document).on('submit', 'form[data-pms-confirm]', function (e) {
        var form = this;
        if ($(form).data('pms-confirmed')) { return; }
        e.preventDefault();
        Pms.confirm($(form).data('pms-confirm'), '', 'Yes').then(function (ok) {
            if (ok) { $(form).data('pms-confirmed', true); form.submit(); }
        });
    });

    // ---- Modal forms are loaded after page load, so state is synced on every change and when a modal opens ----
    function sync(root) {
        var $r = $(root || document);
        // Card token only for card and OTA virtual card.
        $r.find('[data-pms-payment-method]').each(function () {
            var v = $(this).val();
            $(this).closest('form').find('[data-pms-card-token]').toggleClass('d-none', !(v === 'Card' || v === 'OtaVirtualCard'));
        });
        // Window choice only when routing is not choosing.
        $r.find('[data-pms-autoroute]').each(function () {
            $(this).closest('form').find('[data-pms-window-pick]').toggleClass('d-none', $(this).is(':checked'));
        });
        // Guest or company picker for a window payee.
        $r.find('form').has('[data-pms-payee-type]').each(function () {
            var type = $(this).find('[data-pms-payee-type]:checked').val();
            $(this).find('[data-pms-payee]').each(function () { $(this).toggleClass('d-none', $(this).data('pms-payee') !== type); });
        });
    }
    $(document).on('change', '[data-pms-payment-method], [data-pms-autoroute], [data-pms-payee-type]', function () { sync($(this).closest('form')); });
    $(document).on('shown.bs.modal', function (e) { sync(e.target); });
    $(document).ajaxComplete(function () { sync(document); });
    $(function () { sync(document); });
})(jQuery, window.Pms);
