/*!
 * PMS global client script. Loaded on every page by _Layout.
 *  - Sends the antiforgery token on every jQuery AJAX request
 *  - Central AJAX error handling: 401 -> login, 403 -> message, 400/409/422/5xx -> toast
 *  - Pms.toast / Pms.confirm (SweetAlert2), Pms.modal (partial-view forms)
 *  - Paged lists: Razor-rendered _List partials refreshed by AJAX (pager, sort, filters, debounced search, pushState)
 *  - Responsive tables: labels cells so small screens can show one card per row
 *  - Select2, including AJAX sources backed by the API's paged endpoints (data-pms-select2-url)
 * jQuery only ever calls MVC actions on this origin; the MVC controllers call the API.
 * Page-specific code lives in wwwroot/js/pages/<area>/<page>.js. No inline <script> blocks.
 */
(function ($, window) {
    'use strict';

    var Pms = window.Pms = window.Pms || {};
    var token = $('meta[name="request-verification-token"]').attr('content');
    var loginUrl = $('meta[name="login-url"]').attr('content') || '/Account/Login';

    // ---- Toasts & confirm -------------------------------------------------
    var Toast = window.Swal ? window.Swal.mixin({
        toast: true, position: 'top-end', showConfirmButton: false, timer: 4000, timerProgressBar: true
    }) : null;

    Pms.toast = function (icon, title) {
        if (Toast) { Toast.fire({ icon: icon, title: title }); } else { window.alert(title); }
    };
    Pms.success = function (msg) { Pms.toast('success', msg); };
    Pms.error = function (msg) { Pms.toast('error', msg); };

    Pms.confirm = function (title, text, confirmText) {
        return window.Swal.fire({
            title: title, text: text, icon: 'warning', showCancelButton: true,
            confirmButtonText: confirmText || 'Yes', focusCancel: true
        }).then(function (r) { return r.isConfirmed; });
    };

    Pms.escape = function (s) {
        return $('<div>').text(s == null ? '' : String(s)).html();
    };

    // ---- AJAX defaults ------------------------------------------------------
    $.ajaxSetup({
        headers: { 'RequestVerificationToken': token, 'X-Requested-With': 'XMLHttpRequest' }
    });

    function problemMessage(xhr) {
        var p = xhr.responseJSON;
        if (p && p.errors) {
            return Object.keys(p.errors).map(function (k) { return p.errors[k].join(' '); }).join('\n');
        }
        if (p && (p.detail || p.title)) { return p.detail || p.title; }
        return null;
    }

    $(document).ajaxError(function (event, xhr, settings) {
        if (settings.pmsHandled) { return; }            // caller handles its own errors
        switch (xhr.status) {
            case 0: return;                              // aborted
            case 401:                                    // session ended (refresh failed): sign in again
                window.location.href = loginUrl + '?returnUrl=' + encodeURIComponent(window.location.pathname + window.location.search);
                return;
            case 403:
                Pms.error('You do not have permission to do that.');
                return;
            case 404:
                Pms.error(problemMessage(xhr) || 'Not found.');
                return;
            case 400: case 409: case 422:
                Pms.error(problemMessage(xhr) || 'The request could not be completed.');
                return;
            default:
                var ref = xhr.responseJSON && xhr.responseJSON.correlationId;
                Pms.error('Something went wrong.' + (ref ? ' Reference: ' + ref : ''));
        }
    });

    // ---- Select2 -------------------------------------------------------------
    // <select data-pms-select2>                         static options
    // <select data-pms-select2 data-pms-select2-url=…>  AJAX: the MVC action returns { results, pagination: { more } }
    //                                                   from an API paged endpoint (?term=&page=)
    Pms.initSelect2 = function (container) {
        $(container || document).find('select[data-pms-select2]').each(function () {
            var $s = $(this);
            var $modal = $s.closest('.modal');
            var options = { theme: 'bootstrap-5', width: '100%', dropdownParent: $modal.length ? $modal : $(document.body) };
            var url = $s.data('pms-select2-url');
            if (url) {
                options.minimumInputLength = $s.data('pms-select2-min') || 0;
                options.ajax = {
                    url: url, dataType: 'json', delay: 400,
                    data: function (params) { return { term: params.term || '', page: params.page || 1 }; }
                };
            }
            $s.select2(options);
        });
    };

    // ---- Modal forms (PartialView loaded by AJAX) ------------------------------
    var $modal = $('#pms-modal');
    var modal = $modal.length ? window.bootstrap.Modal.getOrCreateInstance($modal[0]) : null;
    var onSaved = null;

    function bindModalContent(html) {
        var $content = $modal.find('.modal-content').html(html);
        var $form = $content.find('form');
        $form.removeData('validator').removeData('unobtrusiveValidation');
        if ($.validator && $.validator.unobtrusive) { $.validator.unobtrusive.parse($form); }
        Pms.initSelect2($content);
    }

    Pms.modal = {
        open: function (url, savedCallback) {
            onSaved = savedCallback || null;
            $.get(url).done(function (html) {
                bindModalContent(html);
                modal.show();
            });
        },
        close: function () { modal.hide(); }
    };

    $(document).on('submit', 'form[data-pms-modal-form]', function (e) {
        e.preventDefault();
        var $form = $(this);
        if ($.fn.valid && !$form.valid()) { return; }
        var $btn = $form.find('[type=submit]').prop('disabled', true);

        // multipart forms (file uploads) are sent as FormData; the antiforgery header is added by the AJAX defaults
        var multipart = ($form.attr('enctype') || '').toLowerCase() === 'multipart/form-data';
        var request = multipart
            ? { url: $form.attr('action'), type: 'POST', data: new FormData(this), processData: false, contentType: false, pmsHandled: true }
            : { url: $form.attr('action'), type: 'POST', data: $form.serialize(), pmsHandled: true };
        $.ajax(request)
            .done(function (result) {
                modal.hide();
                if (result && result.message) { Pms.success(result.message); }
                if (onSaved) { onSaved(result); }
            })
            .fail(function (xhr) {
                if (xhr.status === 422 && xhr.responseText) {   // re-rendered form with ModelState errors
                    bindModalContent(xhr.responseText);
                    return;
                }
                $btn.prop('disabled', false);
                $(document).trigger('ajaxError', [xhr, { pmsHandled: false }]);
            })
            .always(function () { $btn.prop('disabled', false); });
    });

    // <button data-pms-modal="/Area/Ctrl/Create" data-pms-reload="#list-id"> (or data-pms-reload-page="true" to reload the page)
    $(document).on('click', '[data-pms-modal]', function () {
        var reload = $(this).data('pms-reload');
        var reloadPage = $(this).data('pms-reload-page');
        Pms.modal.open($(this).data('pms-modal'), function () {
            if (reload) { Pms.list.reload(reload); }
            if (reloadPage) { window.setTimeout(function () { window.location.reload(); }, 600); }
        });
    });

    // ---- Paged lists (server-rendered _List partial) ---------------------------
    // Markup: <form data-pms-list-filter="#x"> filter bar (GET), <div id="x" data-pms-list> containing the _List partial.
    // Pager and sort links carry data-pms-list-link; without JS they are plain GET links to the full page.
    var listRequest = null;

    Pms.list = {
        load: function (container, url, push) {
            var $c = $(container);
            if (!$c.length) { return; }
            if (listRequest) { listRequest.abort(); }
            $c.addClass('pms-loading').attr('aria-busy', 'true');
            listRequest = $.get(url)
                .done(function (html) {
                    $c.html(html);
                    localTimes($c);
                    syncFilter(container, url);
                    if (push) { window.history.pushState({ pmsList: container }, '', url); }
                })
                .always(function () {
                    listRequest = null;
                    $c.removeClass('pms-loading').removeAttr('aria-busy');
                });
        },
        reload: function (container) {
            Pms.list.load(container, window.location.pathname + window.location.search, false);
        }
    };

    // Keep the filter bar's hidden list state (sort, page size) in step with the list that is shown,
    // so a new search keeps the current sort.
    function syncFilter(container, url) {
        var params = new URL(url, window.location.href).searchParams;
        $('form[data-pms-list-filter="' + container + '"]').find('input[type=hidden][name]').each(function () {
            $(this).val(params.get(this.name) || '');
        });
    }

    function listContainerOf(el) {
        var $c = $(el).closest('[data-pms-list]');
        return $c.length ? '#' + $c.attr('id') : null;
    }

    // Pager, sort headers
    $(document).on('click', '[data-pms-list] a[data-pms-list-link]', function (e) {
        var container = listContainerOf(this);
        var href = $(this).attr('href');
        if (!container || !href || $(this).closest('.disabled').length) { return; }
        e.preventDefault();
        Pms.list.load(container, href, true);
    });

    // Page-size selector inside the pager
    $(document).on('change', '[data-pms-list] form[data-pms-page-size] select', function () {
        var $form = $(this).closest('form');
        var container = listContainerOf(this);
        Pms.list.load(container, window.location.pathname + '?' + $form.serialize(), true);
    });

    // Filter bar: submit/change => page 1 with the filters (empty values dropped to keep URLs short)
    function submitFilter($form) {
        var container = $form.data('pms-list-filter');
        var query = $form.serializeArray().filter(function (p) { return p.value !== ''; });
        var url = ($form.attr('action') || window.location.pathname) + (query.length ? '?' + $.param(query) : '');
        Pms.list.load(container, url, true);
    }

    $(document).on('submit', 'form[data-pms-list-filter]', function (e) {
        e.preventDefault();
        submitFilter($(this));
    });
    $(document).on('change', 'form[data-pms-list-filter] select', function () {
        submitFilter($(this).closest('form'));
    });

    // Debounced search box (~400 ms)
    var searchTimer = null;
    $(document).on('input', 'form[data-pms-list-filter] [data-pms-search]', function () {
        var $form = $(this).closest('form');
        window.clearTimeout(searchTimer);
        searchTimer = window.setTimeout(function () { submitFilter($form); }, 400);
    });

    // Back/forward: reload the list for the restored URL and sync the filter inputs
    window.addEventListener('popstate', function () {
        $('[data-pms-list]').each(function () {
            var container = '#' + this.id;
            var params = new URLSearchParams(window.location.search);
            $('form[data-pms-list-filter="' + container + '"]').find('input[name], select[name]').each(function () {
                $(this).val(params.get(this.name) || '');
            });
            Pms.list.load(container, window.location.pathname + window.location.search, false);
        });
    });

    // ---- Misc ------------------------------------------------------------------
    // <time data-pms-local-time datetime="ISO"> shows the browser's local time.
    function localTimes(root) {
        $(root).find('time[data-pms-local-time]').each(function () {
            var d = new Date($(this).attr('datetime'));
            if (!isNaN(d)) { $(this).text(d.toLocaleString()).attr('title', $(this).attr('datetime')); }
        });
    }

    // ---- Responsive tables ---------------------------------------------------------
    // Below 992px a table of five or more columns is shown as one card per row (.pms-stack in site.css). Each cell needs its
    // column's name for that; it is read from the header here, so views keep plain Bootstrap tables. Without JS they scroll.
    // Grids that only make sense as a grid (calendars, the permission matrix, reports) keep scrolling: .pms-scroll-table.
    var gridTables = '.pms-scroll-table, .pms-rate-grid, .pms-availability, .pms-matrix';

    function stackTable(table) {
        var head = table.tHead && table.tHead.rows.length === 1 ? table.tHead.rows[0] : null;
        var declared = table.classList.contains('pms-stack');
        if (table.matches(gridTables) || (!declared && (!head || head.cells.length < 5))) { return; }

        var labels = head ? Array.prototype.map.call(head.cells, function (th) {
            return th.querySelector('.visually-hidden') ? '' : th.textContent.trim();
        }) : [];
        table.classList.add('pms-stack');
        // display:block drops the table semantics in some browsers; the roles keep them for screen readers.
        table.setAttribute('role', 'table');
        $(table).children('thead, tbody, tfoot').attr('role', 'rowgroup').children('tr').attr('role', 'row');
        if (head) { $(head.cells).attr('role', 'columnheader'); }

        $(table).children('tbody, tfoot').children('tr').each(function () {
            var column = 0;
            $(this.cells).each(function () {
                var label = this.colSpan === 1 ? labels[column] : '';
                column += this.colSpan;
                this.setAttribute('role', this.tagName === 'TH' ? 'rowheader' : 'cell');
                if (label) { this.setAttribute('data-label', label); } else { this.removeAttribute('data-label'); }
                this.classList.toggle('pms-stack-empty', !this.children.length && !this.textContent.trim());
            });
        });
    }

    function stackTables() { document.querySelectorAll('table.table').forEach(stackTable); }

    // Lists, modals and added form rows arrive later: label them before the next paint.
    function watchTables() {
        var queued = false;
        new MutationObserver(function () {
            if (queued) { return; }
            queued = true;
            window.requestAnimationFrame(function () { queued = false; stackTables(); });
        }).observe(document.body, { childList: true, subtree: true });
    }

    // Section tabs scroll sideways on small screens: bring the current one into view.
    function showActiveTab() {
        document.querySelectorAll('.nav-pills, .nav-underline').forEach(function (nav) {
            var active = nav.querySelector('.nav-link.active');
            if (!active || nav.scrollWidth <= nav.clientWidth) { return; }
            var n = nav.getBoundingClientRect(), a = active.getBoundingClientRect();
            nav.scrollLeft += a.left - n.left - (n.width - a.width) / 2;
        });
    }

    $(document).on('change', 'select[data-pms-autosubmit]', function () { $(this).closest('form').trigger('submit'); });

    // ---- Shell: theme toggle, remembered sidebar sections --------------------------
    $(document).on('click', '[data-pms-theme-toggle]', function () {
        if (window.PmsTheme) { window.PmsTheme.toggle(); }
    });

    var navKey = 'pms.nav';
    function navState() { try { return JSON.parse(localStorage.getItem(navKey) || '{}'); } catch (e) { return {}; } }
    function restoreNav() {
        var state = navState();
        $('[data-pms-nav-section]').each(function () {
            var id = $(this).data('pms-nav-section'), saved = state[id];
            // The section holding the current page always stays open.
            if (saved === undefined || $(this).data('pms-nav-current')) { return; }
            var target = document.getElementById(id);
            if (!target) { return; }
            $(target).toggleClass('show', saved);
            $(this).toggleClass('collapsed', !saved).attr('aria-expanded', saved ? 'true' : 'false');
        });
    }
    $(document).on('shown.bs.collapse hidden.bs.collapse', '[data-pms-nav] .collapse', function (e) {
        if (e.target !== this) { return; }
        var state = navState();
        state[this.id] = e.type === 'shown';
        try { localStorage.setItem(navKey, JSON.stringify(state)); } catch (err) { /* not saved: fine */ }
    });

    $(function () {
        restoreNav();
        var active = document.querySelector('.pms-nav-link.active');
        // Desktop: bring the current page into view inside a long sidebar (the drawer on small screens opens at the top).
        if (active && window.matchMedia('(min-width: 1200px)').matches) {
            var nav = active.closest('.pms-nav');
            if (nav && active.offsetTop > nav.clientHeight - 48) { nav.scrollTop = active.offsetTop - nav.clientHeight / 2; }
        }
        Pms.initSelect2(document);
        localTimes(document);
        stackTables();
        watchTables();
        showActiveTab();
        $('[data-pms-flash]').each(function () { Pms.success($(this).data('pms-flash')); });
    });
})(jQuery, window);
