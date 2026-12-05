/* Chitrio Try On: per-product "Customer try" picker on the admin product page. Saves on change. */
(function () {
  'use strict';
  function boot() {
    var box = document.querySelector('[data-chlook-admin]'); if (!box) return;
    var cfg = JSON.parse(box.getAttribute('data-chlook-admin'));
    var mode = box.querySelector('[data-chlook=mode]'), place = box.querySelector('[data-chlook=placement]');
    function sync() { place.style.display = mode.value === 'tryon' || mode.value === 'off' ? 'none' : ''; }
    function save() {
      sync();
      var fd = new FormData();
      fd.append('productId', cfg.productId); fd.append('mode', mode.value); fd.append('placement', place.value);
      var t = document.querySelector('input[name="__RequestVerificationToken"]'); if (t) fd.append('__RequestVerificationToken', t.value);
      fetch(cfg.url, { method: 'POST', body: fd, credentials: 'same-origin' }).then(function (r) {
        if (window.displayNotification) displayNotification(r.ok ? 'Saved' : 'Could not save', r.ok ? 'success' : 'error');
      });
    }
    mode.addEventListener('change', save); place.addEventListener('change', save); sync();
    if (!document.querySelector('link[href*="chitrio-look.css"]')) {
      var l = document.createElement('link'); l.rel = 'stylesheet'; l.href = '/Modules/Chitrio.TryOn/chitrio-look.css?v=1'; document.head.appendChild(l);
    }
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot); else boot();
})();
