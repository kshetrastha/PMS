/* Applies the saved colour theme before the page paints (loaded in <head>, not deferred). No inline script: CSP is script-src 'self'.
   The choice is "light", "dark" or absent (follow the operating system). site.js wires the toggle in the user menu. */
(function () {
    var key = 'pms.theme', root = document.documentElement;
    function system() { return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'; }
    function stored() { try { return localStorage.getItem(key); } catch (e) { return null; } }
    function apply(theme) { root.setAttribute('data-bs-theme', theme || stored() || system()); }
    apply();
    window.PmsTheme = {
        current: function () { return root.getAttribute('data-bs-theme'); },
        toggle: function () {
            var next = this.current() === 'dark' ? 'light' : 'dark';
            try { localStorage.setItem(key, next); } catch (e) { /* private mode: still switch for this page */ }
            apply(next);
            return next;
        }
    };
    if (window.matchMedia) {
        var mq = window.matchMedia('(prefers-color-scheme: dark)');
        var onChange = function () { if (!stored()) apply(); };
        if (mq.addEventListener) mq.addEventListener('change', onChange); else if (mq.addListener) mq.addListener(onChange);
    }
})();
