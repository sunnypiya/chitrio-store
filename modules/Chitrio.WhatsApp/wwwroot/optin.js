/* Chitrio WhatsApp: the checkout opt-in box. A tick (or untick) is saved at once with the phone typed on the page. */
(function () {
  'use strict';
  if (window.__chitrioWaOptIn) return;
  window.__chitrioWaOptIn = true;
  function phone() {
    var f = document.querySelector('input[name$="PhoneNumber"], input[type="tel"]');
    return f && f.value ? f.value : '';
  }
  function token() {
    var t = document.querySelector('input[name="__RequestVerificationToken"]');
    return t ? t.value : '';
  }
  function save(box) {
    var body = new URLSearchParams();
    body.append('optin', box.checked ? 'true' : 'false');
    body.append('phone', phone());
    body.append('__RequestVerificationToken', token());
    fetch(box.getAttribute('data-url'), { method: 'POST', credentials: 'same-origin', body: body }).catch(function () { });
  }
  function place() {
    var all = document.querySelectorAll('.chitrio-wa-optin');
    var fixed = [], floats = [];
    for (var i = 0; i < all.length; i++) (all[i].getAttribute('data-float') ? floats : fixed).push(all[i]);
    if (fixed.length) { floats.forEach(function (f) { f.remove(); }); return; }
    var f = floats[0];
    if (!f) return;
    for (var j = 1; j < floats.length; j++) floats[j].remove();
    var form = document.querySelector('form#qc-form, form[action*="checkout"]');
    if (!form) { f.remove(); return; }
    var hint = form.querySelector('#Phone-hint');
    var note = form.querySelector('#qc-comment');
    if (hint) hint.parentNode.insertBefore(f, hint.nextSibling);
    else if (note && note.closest('section')) note.closest('section').parentNode.insertBefore(f, note.closest('section'));
    else form.appendChild(f);
    f.style.display = '';
  }
  function wire() {
    place();
    var boxes = document.querySelectorAll('.chitrio-wa-optin-box');
    // The same box can be in two zones of one page: keep only the first.
    for (var i = 1; i < boxes.length; i++) { var w = boxes[i].closest('.chitrio-wa-optin'); if (w) w.remove(); }
    var box = boxes[0];
    if (!box) return;
    box.addEventListener('change', function () { save(box); });
    if (box.getAttribute('data-auto') === '1') save(box);
    // A phone typed after the tick still counts.
    document.addEventListener('change', function (e) {
      if (box.checked && e.target && e.target.matches && e.target.matches('input[name$="PhoneNumber"], input[type="tel"]')) save(box);
    });
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wire); else wire();
})();
