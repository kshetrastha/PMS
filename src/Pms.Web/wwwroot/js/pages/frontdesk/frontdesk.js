// Front desk pages: confirmations, payment-field toggles and the walk-in summary. No business rules here; the API decides.
(function ($) {
    'use strict';

    // <form data-pms-confirm="Question?">: ask before submitting.
    $(document).on('submit', 'form[data-pms-confirm]', function (e) {
        var form = this;
        if ($(form).data('pms-confirmed')) { return; }
        e.preventDefault();
        Pms.confirm($(form).data('pms-confirm'), '', 'Yes').then(function (ok) {
            if (ok) { $(form).data('pms-confirmed', true); form.submit(); }
        });
    });

    // Check-out: the card token is needed for a card payment unless the hold is captured.
    function syncWindow($w) {
        var method = $w.find('[data-pms-payment-method]').val();
        var pre = $w.find('[data-pms-use-preauth]').is(':checked');
        $w.find('[data-pms-card-token]').toggleClass('d-none', method !== 'Card' || pre);
    }
    $('[data-pms-window]').each(function () { syncWindow($(this)); });
    $(document).on('change', '[data-pms-window] [data-pms-payment-method], [data-pms-use-preauth]', function () { syncWindow($(this).closest('[data-pms-window]')); });

    // Express check-out carries the early departure reason typed in the main form.
    $(document).on('input', '[data-pms-early-reason]', function () { $('[data-pms-early-copy]').val($(this).val()); });
    $(document).on('input', '[data-pms-fee]', function () { $('[data-pms-fee-copy]').val($(this).val()); });
    $(document).on('input', '[data-pms-fee-reason]', function () { $('[data-pms-fee-reason-copy]').val($(this).val()); });

    // Walk-in: payment fields and the live summary.
    var $walk = $('form[data-pms-walkin]');
    if ($walk.length) {
        var text = function (name) {
            var $el = $walk.find('[data-pms-summary="' + name + '"]');
            if ($el.is('select')) { return $el.val() ? $el.find('option:selected').text() : ''; }
            return $el.val() || '';
        };
        var syncWalk = function () {
            var pay = $walk.find('[data-pms-walkin-payment]').val();
            $walk.find('[data-pms-walkin-amount]').toggleClass('d-none', pay === 'PreAuthorize' || pay === 'None');
            $walk.find('[data-pms-walkin-token]').toggleClass('d-none', !(pay === 'Card' || pay === 'PreAuthorize'));
            var guest = text('guest') && $walk.find('[data-pms-summary="guest"]').val() ? text('guest') : (text('first') + ' ' + text('last')).trim();
            $walk.find('[data-pms-summary-out="guest"]').text(guest || '–');
            ['type', 'rate', 'nights', 'total', 'payment'].forEach(function (k) { $walk.find('[data-pms-summary-out="' + k + '"]').text(text(k) || '–'); });
        };
        $walk.on('change input', 'input, select', syncWalk);
        syncWalk();
    }
})(jQuery);
