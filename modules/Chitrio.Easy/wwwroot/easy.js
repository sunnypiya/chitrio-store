/* Chitrio Easy: small helpers. Every page also works without this file. */
(function () {
  'use strict';
  var $ = function (s, r) { return (r || document).querySelector(s); };
  var $$ = function (s, r) { return Array.prototype.slice.call((r || document).querySelectorAll(s)); };

  // Busy state: one tap only, so an order never moves two steps.
  $$('form').forEach(function (f) {
    f.addEventListener('submit', function (e) {
      var msg = f.getAttribute('data-confirm');
      if (msg && !window.confirm(msg)) { e.preventDefault(); return; }
      var b = $('[data-busy]', f);
      if (b) {
        if (b.dataset.sent) { e.preventDefault(); return; }
        b.dataset.sent = '1';
        setTimeout(function () { b.disabled = true; var t = b.getAttribute('data-busy'); if (t) b.textContent = t; }, 0);
      }
    });
  });

  // Stock: show the pieces box only for "count".
  var qty = $('#ez-qty');
  if (qty) {
    $$('input[name="StockMode"]').forEach(function (r) {
      r.addEventListener('change', function () { qty.hidden = r.value !== 'count' || !r.checked; if (!qty.hidden) $('input', qty).focus(); });
    });
  }

  // Share (shops without WhatsApp): the phone's own share sheet, else the link's mail fallback.
  $$('[data-share]').forEach(function (a) {
    a.addEventListener('click', function (e) {
      if (!navigator.share) return;
      e.preventDefault();
      navigator.share({ text: a.getAttribute('data-share') }).catch(function () { });
    });
  });

  // Copy shop link.
  $$('[data-copy]').forEach(function (b) {
    b.addEventListener('click', function () {
      var t = $(b.getAttribute('data-copy')).textContent.trim();
      var done = function () { var o = b.textContent; b.textContent = b.getAttribute('data-done'); setTimeout(function () { b.textContent = o; }, 1800); };
      if (navigator.clipboard) navigator.clipboard.writeText(t).then(done, function () { window.prompt('', t); });
      else window.prompt('', t);
    });
  });

  // Photo: preview, and shrink big camera photos before upload (slow networks).
  var input = $('#ez-photo-input'), img = $('#ez-photo-img'), box = $('#ez-photo');
  var resized = null;
  if (input) {
    input.addEventListener('change', function () {
      var f = input.files && input.files[0];
      resized = null;
      if (!f) return;
      img.src = URL.createObjectURL(f); img.hidden = false; box.classList.add('has');
      var lbl = $('.ez-photo-cta span', box); if (lbl) lbl.textContent = lbl.getAttribute('data-has');
      // Several photos at once (gallery): shrink every one, keep the order. The first one is the main photo.
      var all = Array.prototype.slice.call(input.files || []), out = new Array(all.length), left = all.length;
      all.forEach(function (one, i) {
        shrink(one, 1600, function (blob) {
          out[i] = blob && blob.size < one.size ? new File([blob], (one.name || 'photo').replace(/\.[^.]+$/, '') + '.jpg', { type: 'image/jpeg' }) : one;
          if (--left) return;
          try {
            var dt = new DataTransfer(); out.forEach(function (x) { dt.items.add(x); }); input.files = dt.files; resized = out[0];
          } catch (e) { /* old browser: upload the originals */ }
          var hint = document.querySelector('.cz-photo-hint');
          if (hint && out.length > 1) hint.textContent = (hint.getAttribute('data-t') || '{0}').replace('{0}', out.length);
        });
      });
      var ai = $('#ez-ai'); if (ai) ai.classList.add('on');
    });
  }
  function shrink(file, max, cb) {
    if (!window.createImageBitmap || !/^image\/(jpe?g|png|webp|heic|heif)/i.test(file.type)) return cb(null);
    createImageBitmap(file).then(function (bmp) {
      var s = Math.min(1, max / Math.max(bmp.width, bmp.height));
      if (s === 1 && file.size < 1500000) return cb(null);
      var c = document.createElement('canvas');
      c.width = Math.round(bmp.width * s); c.height = Math.round(bmp.height * s);
      c.getContext('2d').drawImage(bmp, 0, 0, c.width, c.height);
      c.toBlob(function (b) { cb(b); }, 'image/jpeg', 0.85);
    }).catch(function () { cb(null); });
  }

  // Optional: fill name and description from the photo (Chitrio AI module). Shows the cost first.
  var ai = $('#ez-ai');
  if (ai) {
    var btn = $('#ez-ai-btn'), msg = $('#ez-ai-msg'), info = null;
    var setMsg = function (t, err) { msg.textContent = t; msg.style.color = err ? '#b42318' : ''; };
    fetch(ai.dataset.info, { credentials: 'same-origin' }).then(function (r) { return r.json(); }).then(function (r) {
      info = r;
      if (!r.configured || !r.ok) { ai.remove(); return; }
      setMsg(ai.dataset.tCost.replace('{0}', r.photoCredits).replace('{1}', r.balance));
      if (r.balance < r.photoCredits) { btn.disabled = true; setMsg(ai.dataset.tLow, true); }
    }).catch(function () { ai.remove(); });
    btn.addEventListener('click', function () {
      var f = resized || (input.files && input.files[0]);
      if (!f || !info) return;
      var fd = new FormData(); fd.append('photo', f); fd.append('hint', ($('#Name') || {}).value || '');
      btn.disabled = true; setMsg(ai.dataset.tWorking);
      fetch(ai.dataset.photo, { method: 'POST', body: fd, credentials: 'same-origin' })
        .then(function (r) { if (!r.ok) throw r; return r.json(); })
        .then(function (r) {
          var d = r.draft || {};
          var set = function (id, v) { var e = document.getElementById(id); if (e && v) e.value = v; };
          set('Name', d.title_en); set('Desc', d.short_desc_en); set('NameHi', d.title_hi); set('DescHi', d.short_desc_hi);
          if (d.title_hi || d.short_desc_en) { var det = $('details.ez-more'); if (det) det.open = true; }
          if (d.price_suggestion_inr && !($('#Price') || {}).value) set('Price', d.price_suggestion_inr.min);
          try { document.dispatchEvent(new CustomEvent('ez-ai-draft', { detail: d })); } catch (e) { /* old browser */ }
          setMsg(ai.dataset.tDone);
        })
        .catch(function () { setMsg(ai.dataset.tFailed, true); btn.disabled = false; });
    });
  }

  // Add to home screen (owner app).
  var inst = $('#ez-install'), deferred = null;
  window.addEventListener('beforeinstallprompt', function (e) { e.preventDefault(); deferred = e; if (inst) inst.hidden = false; });
  if (inst) inst.addEventListener('click', function (e) { e.preventDefault(); if (deferred) { deferred.prompt(); deferred = null; inst.hidden = true; } });
  if ('serviceWorker' in navigator) {
    window.addEventListener('load', function () { navigator.serviceWorker.register('/sw.js', { scope: '/' }).catch(function () {}); });
  }
})();
