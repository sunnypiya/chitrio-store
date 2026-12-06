/* Chitrio Store admin shell (AGPL-3.0, part of Chitrio Store). Brand mark, favicon, and on phones: bottom tabs, back
   button, sticky main action, pull to refresh, data grids as cards. Any error leaves the stock admin working. */
(function () {
    'use strict';
    var C = window.ChxAdmin || { t: {} }, T = C.t || {};
    var M = '/Modules/Chitrio.Admin/';
    var phone = window.matchMedia('(max-width: 767.98px)');

    function safe(fn) { try { fn(); } catch (e) { if (window.console) console.warn('chitrio admin', e); } }
    function svg(path) { return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + path + '</svg>'; }
    var I = {
        home: svg('<path d="M3 10.5 12 3l9 7.5"/><path d="M5 9.5V21h14V9.5"/><path d="M10 21v-6h4v6"/>'),
        orders: svg('<path d="M6 2h12l2 4v15a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V6z"/><path d="M4 6h16"/><path d="M9 11h6M9 15h6"/>'),
        products: svg('<path d="M21 8 12 3 3 8v8l9 5 9-5z"/><path d="m3 8 9 5 9-5"/><path d="M12 13v8"/>'),
        customers: svg('<circle cx="9" cy="8" r="3.5"/><path d="M2.5 20c.8-3.5 3.4-5.5 6.5-5.5s5.7 2 6.5 5.5"/><path d="M16 4.6a3.5 3.5 0 0 1 0 6.8M18.5 14.8c1.6.8 2.6 2.6 3 5.2"/>'),
        more: svg('<circle cx="5" cy="12" r="1.6"/><circle cx="12" cy="12" r="1.6"/><circle cx="19" cy="12" r="1.6"/>'),
        back: svg('<path d="M15 18l-6-6 6-6"/>'),
        refresh: svg('<path d="M21 12a9 9 0 1 1-2.6-6.4"/><path d="M21 3v6h-6"/>')
    };

    // ---------- brand mark + favicon (all sizes) ----------
    safe(function () {
        var b = document.querySelector('#navbar .navbar-brand');
        if (b && !b.querySelector('.chx-brand')) {
            var s = document.createElement('span');
            s.className = 'chx-brand';
            s.innerHTML = '<img src="' + M + 'brand/icon-192.png" alt="Chitrio Store" width="30" height="30"><span class="chx-brand-name">' + (T.brand || 'Chitrio Store') + '<small>' + (T.admin || 'Shop admin') + '</small></span>';
            b.appendChild(s);
            b.setAttribute('aria-label', 'Chitrio Store');
        }
        document.querySelectorAll('link[rel="shortcut icon"]').forEach(function (l) { if (/admin\/favicon/.test(l.href)) l.remove(); });
        document.querySelectorAll('link[rel="preload"][href*="smartstore.svg"]').forEach(function (l) { l.remove(); });
    });

    // ---------- vendor links (help, forums, marketplace) hidden; the About page keeps its legal links ----------
    function hideVendorLinks() {
        if (/\/admin\/home\/about/i.test(location.pathname)) return;
        document.querySelectorAll('a[href*="smartstore.com"], a[href*="smartstore.net"]').forEach(function (a) {
            var item = a.closest('.dropdown-item, li, .nav-item') || a;
            item.style.display = 'none';
        });
    }

    // ---------- data grids: label every cell so a row can show as a card ----------
    function labelGrid(grid) {
        var heads = {};
        grid.querySelectorAll('thead th.dg-th-column').forEach(function (th) {
            var v = th.querySelector('.dg-cell-value');
            if (th.dataset.index != null && v) heads[th.dataset.index] = v.textContent.trim();
        });
        grid.querySelectorAll('tbody tr.dg-tr').forEach(function (tr) {
            var first = true;
            tr.querySelectorAll('td.dg-td[data-index]').forEach(function (td) {
                var shown = td.style.display !== 'none';
                var lab = heads[td.dataset.index];
                if (lab && td.getAttribute('data-chx-label') !== lab) td.setAttribute('data-chx-label', lab);
                td.classList.toggle('chx-first', shown && first);
                if (shown && first) first = false;
            });
        });
    }
    function watchGrids() {
        document.querySelectorAll('.datagrid').forEach(function (g) {
            if (g.__chx) return;
            g.__chx = true;
            var pending = false;
            var run = function () { pending = false; safe(function () { labelGrid(g); }); };
            new MutationObserver(function () { if (!pending) { pending = true; requestAnimationFrame(run); } })
                .observe(g, { childList: true, subtree: true, attributes: true, attributeFilter: ['style'] });
            run();
        });
    }

    // ---------- phone shell ----------
    function tab(key, href, label, icon, active) {
        return '<a href="' + href + '" class="' + (active ? 'active' : '') + '" data-tab="' + key + '"' + (active ? ' aria-current="page"' : '') + '>' + icon + '<span>' + label + '</span></a>';
    }
    function currentTab() {
        var p = location.pathname.toLowerCase();
        if (p === '/admin' || p === '/admin/' || /^\/admin\/home(\/index)?\/?$/.test(p)) return 'home';
        if (/^\/admin\/(order|shipment|returncase)/.test(p)) return 'orders';
        if (/^\/admin\/(product|category|manufacturer|productattribute|specificationattribute)/.test(p)) return 'products';
        if (/^\/admin\/(customer|customerrole)/.test(p)) return 'customers';
        return 'more';
    }
    function buildShell() {
        if (document.querySelector('.chx-tabbar')) return;
        document.body.classList.add('chx-shell');
        var cur = currentTab();
        var nav = document.createElement('nav');
        nav.className = 'chx-tabbar';
        nav.setAttribute('aria-label', 'Main');
        nav.innerHTML =
            tab('home', '/admin/', T.home || 'Home', I.home, cur === 'home') +
            tab('orders', '/admin/order/list/', T.orders || 'Orders', I.orders, cur === 'orders') +
            tab('products', '/admin/product/list/', T.products || 'Products', I.products, cur === 'products') +
            tab('customers', '/admin/customer/list/', T.customers || 'Customers', I.customers, cur === 'customers') +
            '<button type="button" data-tab="more" class="' + (cur === 'more' ? 'active' : '') + '">' + I.more + '<span>' + (T.more || 'More') + '</span></button>';
        document.body.appendChild(nav);
        nav.querySelector('[data-tab=more]').addEventListener('click', function () {
            var t = document.getElementById('navbar-mobile-toggle');
            if (t) t.click();
            document.body.classList.add('chx-menu-open');
        });
        var nb = document.getElementById('navbar');
        if (nb) new MutationObserver(function () { if (nb.hasAttribute('inert')) document.body.classList.remove('chx-menu-open'); })
            .observe(nb, { attributes: true, attributeFilter: ['inert'] });

        // Back button in the top bar (not on the home screen).
        var title = document.querySelector('#content .section-header .title');
        var stockBack = title && title.querySelector('a[href]');
        if (stockBack && /arrow|back|left/i.test(stockBack.innerHTML)) { stockBack.classList.add('chx-back'); }
        else if (title && cur !== 'home' && !title.querySelector('.chx-back')) {
            var back = document.createElement('button');
            back.type = 'button';
            back.className = 'chx-back';
            back.setAttribute('aria-label', T.back || 'Back');
            back.innerHTML = I.back;
            back.addEventListener('click', function () {
                if (history.length > 1 && document.referrer && document.referrer.indexOf(location.host) > -1) history.back();
                else location.href = cur === 'more' ? '/admin/' : nav.querySelector('[data-tab=' + cur + ']').getAttribute('href');
            });
            title.insertBefore(back, title.firstChild);
        }

        // Sticky main action: the page's Save button, kept in thumb reach.
        var save = document.querySelector('#content .section-header .options button[name="save"], #content .section-header .options button.btn-primary[type="submit"], #content .section-header .options .btn-primary:not(.dropdown-toggle)');
        if (save && !document.querySelector('.chx-sticky-action')) {
            var bar = document.createElement('div');
            bar.className = 'chx-sticky-action';
            var b = document.createElement('button');
            b.type = 'button';
            b.className = 'btn btn-primary';
            b.innerHTML = save.innerHTML;
            b.addEventListener('click', function () { save.click(); });
            bar.appendChild(b);
            document.body.appendChild(bar);
            document.body.classList.add('chx-has-action');
        }

        // Pull to refresh (only at the very top, one finger, list and home pages).
        var ptr = document.createElement('div');
        ptr.className = 'chx-ptr';
        ptr.innerHTML = I.refresh;
        document.body.appendChild(ptr);
        var y0 = null, dy = 0;
        window.addEventListener('touchstart', function (e) { y0 = (window.scrollY <= 0 && e.touches.length === 1 && !document.body.classList.contains('canvas-slid')) ? e.touches[0].clientY : null; dy = 0; }, { passive: true });
        window.addEventListener('touchmove', function (e) {
            if (y0 == null) return;
            dy = e.touches[0].clientY - y0;
            if (dy > 0) ptr.style.transform = 'translateY(' + Math.min(dy * .5, 70) + 'px) rotate(' + dy * 2 + 'deg)';
        }, { passive: true });
        window.addEventListener('touchend', function () {
            if (y0 == null) return;
            if (dy > 120) { ptr.classList.add('go'); ptr.style.transform = 'translateY(60px)'; location.reload(); }
            else ptr.style.transform = '';
            y0 = null;
        });

        // Soft page transition on in-app links.
        document.addEventListener('click', function (e) {
            var a = e.target.closest && e.target.closest('a[href^="/admin"]');
            if (!a || a.target || e.defaultPrevented || e.metaKey || e.ctrlKey || a.getAttribute('href').indexOf('#') > -1 || a.hasAttribute('data-toggle')) return;
            document.body.classList.add('chx-leaving');
            setTimeout(function () { document.body.classList.remove('chx-leaving'); }, 1500);
        });
    }

    // ---------- one-tap language switch (English / Hindi) on the home screen ----------
    function langToggle() {
        if (C.hindiOk === false) return;
        var other = document.querySelector('#language-selector a[data-lang-id]:not(.disabled)');
        var opts = document.querySelector('.dashboard-page #content .section-header .options');
        if (!other || !opts || document.querySelector('.chx-lang')) return;
        var b = document.createElement('button');
        b.type = 'button';
        b.className = 'btn btn-secondary chx-lang';
        b.textContent = C.lang === 'hi' ? 'English' : 'हिंदी';
        b.setAttribute('lang', C.lang === 'hi' ? 'en' : 'hi');
        b.addEventListener('click', function () { b.disabled = true; other.click(); });
        opts.insertBefore(b, opts.firstChild);
    }

    function init() {
        safe(langToggle);
        safe(watchGrids);
        safe(hideVendorLinks);
        if (phone.matches) safe(buildShell);
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
    window.addEventListener('pageshow', function () { document.body.classList.remove('chx-leaving'); });
    setTimeout(function () { safe(watchGrids); }, 1500);
    phone.addEventListener && phone.addEventListener('change', function (e) { if (e.matches) safe(buildShell); });
})();
