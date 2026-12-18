/*
 * Rates area helpers (delegated, so they also work inside forms loaded into #pms-modal):
 *  - [data-pms-show-when="#selectId"][data-pms-show-values="A,B"]  show the element only for those values
 *    ("*" = any non-empty value, "" = empty). Hidden inputs are disabled so they are not posted.
 *  - [data-pms-rows="Prefix"] with a <template data-pms-row-template> (index placeholder __i__), [data-pms-add-row],
 *    [data-pms-remove-row]: repeatable rows; names are re-indexed Prefix[0..n] so MVC binds the list.
 *  - [data-pms-package-preview="url"]: live package breakdown, posted (debounced) when a [data-pms-package-input] changes.
 */
(function ($) {
    'use strict';

    function matches(value, spec) {
        return String(spec).split(',').some(function (v) {
            return v === '*' ? value !== '' : v === value;
        });
    }

    function applyShowWhen(root) {
        $(root).find('[data-pms-show-when]').addBack('[data-pms-show-when]').each(function () {
            var $el = $(this);
            var $src = $($el.data('pms-show-when'));
            if (!$src.length) { return; }
            var show = matches(String($src.val() || ''), $el.attr('data-pms-show-values'));
            $el.toggleClass('d-none', !show);
            $el.find('input, select, textarea').prop('disabled', !show);
        });
    }

    function reindex($container) {
        var prefix = $container.data('pms-rows');
        var pattern = new RegExp('^' + prefix + '\\[[^\\]]*\\]');
        var idPattern = new RegExp('^' + prefix + '_[^_]*_');
        $container.find('[data-pms-row]').each(function (i) {
            $(this).find('[name]').each(function () {
                this.name = this.name.replace(pattern, prefix + '[' + i + ']');
                if (this.id) { this.id = this.id.replace(idPattern, prefix + '_' + i + '_'); }
            });
        });
    }

    $(document).on('change', 'select', function () {
        var id = this.id;
        if (!id) { return; }
        $('[data-pms-show-when="#' + id + '"]').each(function () { applyShowWhen(this); });
    });

    $(document).on('click', '[data-pms-add-row]', function () {
        var $scope = $(this).parent();
        var $container = $scope.find('[data-pms-rows]').first();
        var template = $scope.find('template[data-pms-row-template]').first().html();
        var $body = $container.find('[data-pms-rows-body]').first();
        $body.append(template.replace(/__i__/g, String($body.children('[data-pms-row]').length)));
        reindex($container);
        $body.children('[data-pms-row]').last().find('input, select').first().trigger('focus');
    });

    $(document).on('click', '[data-pms-remove-row]', function () {
        var $container = $(this).closest('[data-pms-rows]');
        $(this).closest('[data-pms-row]').remove();
        reindex($container);
        $container.closest('form').find('[data-pms-package-input]').first().trigger('change');
    });

    // Live package breakdown
    var timer = null;
    function refreshBreakdown($form) {
        var $preview = $form.find('[data-pms-package-preview]');
        if (!$preview.length || $preview.closest('.d-none').length) { return; }
        $.ajax({ url: $preview.data('pms-package-preview'), type: 'POST', data: $form.serialize(), pmsHandled: true })
            .done(function (html) { $preview.html(html); })
            .fail(function () { $preview.html('<div class="text-danger small">The breakdown could not be calculated.</div>'); });
    }
    $(document).on('input change', '[data-pms-package-input]', function () {
        var $form = $(this).closest('form');
        window.clearTimeout(timer);
        timer = window.setTimeout(function () { refreshBreakdown($form); }, 400);
    });
    $(document).on('change', '#Type', function () { refreshBreakdown($(this).closest('form')); });

    // Forms loaded into the modal: apply the show/hide rules once the content is in.
    var observer = new MutationObserver(function () { applyShowWhen(document.getElementById('pms-modal')); });
    $(function () {
        applyShowWhen(document);
        var modal = document.getElementById('pms-modal');
        if (modal) { observer.observe(modal, { childList: true, subtree: true }); }
        var $form = $('[data-pms-package-preview]').closest('form');
        if ($form.length) { refreshBreakdown($form); }
    });
})(jQuery);
