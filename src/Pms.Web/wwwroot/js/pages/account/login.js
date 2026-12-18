/* Sign-in page: show or hide the password, and show progress once the form is valid and sent. */
(function ($) {
    $(document).on('click', '[data-pms-password-toggle]', function () {
        var $btn = $(this), $input = $btn.siblings('input');
        var show = $input.attr('type') === 'password';
        $input.attr('type', show ? 'text' : 'password');
        $btn.attr({ 'aria-pressed': show ? 'true' : 'false', 'aria-label': show ? 'Hide password' : 'Show password' })
            .find('.bi').toggleClass('bi-eye', !show).toggleClass('bi-eye-slash', show);
        $input.trigger('focus');
    });

    $(document).on('submit', '.pms-auth-form form', function () {
        var $form = $(this);
        if ($form.valid && !$form.valid()) { return; }
        $form.find('[data-pms-submit]').prop('disabled', true)
            .html('<span class="spinner-border spinner-border-sm me-2" aria-hidden="true"></span>Signing in…');
    });
})(jQuery);
