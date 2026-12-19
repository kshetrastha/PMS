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

    // Check-out: the late fee (with tax) is posted before settlement, so the payment on its window follows the fee typed in.
    // The API's suggested total is exact; a typed fee uses the tax factor and fixed part it sent, as a prefill the desk can still change.
    $(document).on('input', '[data-pms-fee]', function () {
        var $form = $(this).closest('[data-pms-checkout]');
        var typed = $(this).val();
        var fee = typed === '' ? parseFloat($form.data('pms-fee-suggested')) : parseFloat(typed);
        if (isNaN(fee) || fee < 0) { return; }
        var gross = fee > 0 ? Math.round((fee * parseFloat($form.data('pms-fee-factor')) + parseFloat($form.data('pms-fee-fixed'))) * 100) / 100 : 0;
        var $amount = $form.find('[data-pms-fee-window]');
        var toPay = Math.round((parseFloat($amount.data('pms-balance')) + gross) * 100) / 100;
        var money = function (v) { return v.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }); };
        var currency = function ($el) { return $el.text().split(' ')[0]; };
        $form.find('[data-pms-fee-gross]').each(function () { $(this).text(currency($(this)) + ' ' + money(gross)); });
        $form.find('[data-pms-fee-topay]').each(function () { $(this).text(currency($(this)) + ' ' + money(toPay)); });
        $amount.val(toPay > 0 ? toPay.toFixed(2) : '');
    });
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
            syncParty();
        };
        // Other guests: one row per extra adult or child. Rows past the party are hidden and disabled, so they are not posted
        // (they are always the last rows, which keeps the posted list contiguous for model binding).
        var syncParty = function () {
            var adults = Math.max(1, parseInt($walk.find('#Adults').val(), 10) || 1);
            var children = Math.max(0, parseInt($walk.find('#Children').val(), 10) || 0);
            var $rows = $walk.find('[data-pms-walkin-companion]');
            var others = Math.min(adults + children - 1, $rows.length);
            $rows.each(function (i) {
                var on = i < others;
                $(this).toggleClass('d-none', !on).find('input, select').prop('disabled', !on);
                $(this).find('[data-pms-walkin-kind]').text(i < adults - 1 ? '· adult' : '· child');
            });
            $walk.find('[data-pms-walkin-companions-help]').toggleClass('d-none', others === 0);
            $walk.find('[data-pms-walkin-companions-none]').toggleClass('d-none', others > 0);
            $walk.find('[data-pms-walkin-party]').text(adults + (adults === 1 ? ' adult' : ' adults') +
                (children ? ', ' + children + (children === 1 ? ' child' : ' children') : ''));
            $walk.find('[data-pms-summary-out="party"]').text(adults + ' + ' + children);
        };
        $walk.on('change input', 'input, select', syncWalk);
        syncWalk();
    }
})(jQuery);
