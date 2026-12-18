/* Reservations area (booking wizard, reservation detail, groups, waitlist). Calls only same-origin MVC actions. */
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

    // ---- Booking wizard: option hours only for On hold; new-guest fields only when no guest is picked --
    function syncStatus() {
        var onHold = $('[data-pms-booking-status]').val() === 'OnHold';
        $('[data-pms-option-hours]').toggleClass('d-none', !onHold);
    }
    function syncGuest() {
        var picked = !!$('[data-pms-booker]').val();
        $('[data-pms-new-guest], [data-pms-new-guest-hint]').toggleClass('d-none', picked);
        if (picked) { $('input[name=GuestName]').val($('[data-pms-booker] option:selected').text()); }
    }
    $(document).on('change', '[data-pms-booking-status]', syncStatus);
    $(document).on('change', '[data-pms-booker]', syncGuest);
    $(function () { syncStatus(); syncGuest(); });
})(jQuery, window.Pms);

// A submit button with data-pms-set-field sets a hidden field first (modal forms are sent with serialize(), which drops the clicked button):
// the extension dialog's "Check price and availability" versus "Extend".
$(document).on('click', 'form [data-pms-set-field]', function () {
    $(this).closest('form').find('input[type=hidden][name="' + $(this).attr('data-pms-set-field') + '"]').val($(this).attr('data-pms-set-value'));
});
