/* Guests area (profiles, duplicates, merge, setup). Calls only same-origin MVC actions; the antiforgery header comes from site.js. */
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

    // ---- Profile tabs: keep the open tab in the URL so a reload (after a modal save) returns to it ----
    $(document).on('shown.bs.tab', '[data-pms-tab]', function () {
        var url = new URL(window.location.href);
        url.searchParams.set('tab', $(this).data('pms-tab'));
        window.history.replaceState(window.history.state, '', url.toString());
    });

    // ---- Reveal a document number (POST; audited by the API). Hidden again after 30 seconds. ---------
    $(document).on('click', '[data-pms-reveal]', function () {
        var $btn = $(this);
        var $number = $btn.siblings('[data-pms-doc-number]');
        $btn.prop('disabled', true);
        $.post($btn.data('pms-reveal'))
            .done(function (r) {
                $number.text(r.number);
                $btn.addClass('d-none');
                window.setTimeout(function () {
                    $number.text($btn.data('pms-masked'));
                    $btn.removeClass('d-none').prop('disabled', false);
                }, 30000);
            })
            .fail(function () { $btn.prop('disabled', false); });
    });

    // ---- Communication log pager (loads in place; the profile URL does not change) -------------------
    $(document).on('click', 'a[data-pms-comm-link]', function (e) {
        e.preventDefault();
        var $c = $('#communications-list').addClass('pms-loading');
        $.get($(this).attr('href'))
            .done(function (html) { $c.html(html); })
            .always(function () { $c.removeClass('pms-loading'); });
    });

    // ---- Duplicate review: "Not a duplicate" without leaving the page -------------------------------
    $(document).on('submit', 'form[data-pms-dismiss-pair]', function (e) {
        e.preventDefault();
        var $form = $(this);
        $form.find('[type=submit]').prop('disabled', true);
        $.post($form.attr('action'), $form.serialize())
            .done(function (r) {
                if (r && r.message) { Pms.success(r.message); }
                Pms.list.reload('#duplicates-list');
            })
            .fail(function () { $form.find('[type=submit]').prop('disabled', false); });
    });

    // ---- Guest form: primary phone radio drives the hidden IsPrimary flags --------------------------
    $(document).on('change', '[data-pms-primary-phone]', function () {
        var chosen = String($(this).data('pms-primary-phone'));
        $('[data-pms-primary-flag]').each(function () {
            $(this).val(String($(this).data('pms-primary-flag')) === chosen ? 'true' : 'false');
        });
    });

    // ---- Guest form: duplicate warning as the name, email, phone or date of birth is typed ----------
    var $guestForm = $('form[data-pms-duplicate-check]');
    if ($guestForm.length) {
        var timer = null, last = null, pending = null;
        var check = function () {
            var data = $guestForm.serialize();
            if (data === last) { return; }
            last = data;
            if (pending) { pending.abort(); }
            pending = $.ajax({ url: $guestForm.data('pms-duplicate-check'), type: 'POST', data: data, pmsHandled: true })
                .done(function (html) { $($guestForm.data('pms-duplicate-target')).html(html); })
                .always(function () { pending = null; });
        };
        $guestForm.on('input change', '[data-pms-dup-field]', function () {
            window.clearTimeout(timer);
            timer = window.setTimeout(check, 600);
        });
        if ($guestForm.find('#FirstName').val() && $guestForm.find('#LastName').val()) { check(); }
    }

    // ---- Company form: IATA number and commission apply to travel agents only ----------------------
    function syncCompanyType(scope) {
        var $type = $(scope).find('[data-pms-company-type]');
        if (!$type.length) { return; }
        $(scope).find('[data-pms-agent-only]').toggleClass('d-none', $type.val() !== 'TravelAgent');
    }
    $(document).on('change', '[data-pms-company-type]', function () { syncCompanyType($(this).closest('form')); });
    $('#pms-modal').on('shown.bs.modal', function () { syncCompanyType(this); });
    $(document).on('ajaxComplete', function () { syncCompanyType('#pms-modal'); });
})(jQuery, window.Pms);
