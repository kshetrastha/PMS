/* Admin › Interfaces (configuration, API keys, monitor, channel mapping). Calls only same-origin MVC actions. */
(function ($, Pms) {
    'use strict';

    // Confirm before submitting: <form data-pms-confirm="Question?">
    $(document).on('submit', 'form[data-pms-confirm]', function (e) {
        var form = this;
        if ($(form).data('pms-confirmed')) { return; }
        e.preventDefault();
        Pms.confirm($(form).data('pms-confirm'), '', 'Yes').then(function (ok) {
            if (ok) { $(form).data('pms-confirmed', true); form.submit(); }
        });
    });

    // Copy a one-time secret: <button data-pms-copy="#input-id">
    $(document).on('click', '[data-pms-copy]', function () {
        var input = document.querySelector($(this).data('pms-copy'));
        if (!input) { return; }
        input.select();
        var done = function () { Pms.toast('success', 'Copied.'); };
        if (navigator.clipboard && window.isSecureContext) {
            navigator.clipboard.writeText(input.value).then(done, function () { document.execCommand('copy'); done(); });
        } else {
            document.execCommand('copy');
            done();
        }
    });
})(jQuery, window.Pms);
