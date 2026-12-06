/* Chitrio Try On: "Mujh par try karein" / "Apni jagah mein dekhein" shopper sheet. Mobile first, no framework.
   The photo is shrunk in the browser (max 1600 px JPEG, which also drops location data) and sent to this store, which
   forwards it to the shop's Chitrio account. Nothing is saved in the store. */
(function () {
  'use strict';
  var T = {
    hi: {
      tryonTitle: 'मुझ पर ट्राई करें', roomTitle: 'अपनी जगह में देखें',
      tryonTip: 'अपनी पूरी फ़ोटो लें: सिर से पैर तक, अकेले, सीधे खड़े होकर, अच्छी रोशनी में।',
      roomTip: 'जहाँ रखना है उस जगह की फ़ोटो सामने से लें: कमरा, दुकान या दीवार।',
      consent: 'मैं सहमत हूँ: मेरी फ़ोटो सिर्फ़ यह तस्वीर बनाने के लिए इस्तेमाल होगी, 24 घंटे में अपने आप डिलीट हो जाएगी, दुकान को नहीं दिखेगी और AI ट्रेनिंग में इस्तेमाल नहीं होगी।',
      camera: 'फ़ोटो खींचें', gallery: 'गैलरी से चुनें', making: 'आपकी तस्वीर बन रही है...',
      makingSub: 'लगभग 30 से 60 सेकंड। यह पेज खुला रखें।',
      note: 'यह AI से बनी एक झलक है। असली रंग और फ़िट थोड़ा अलग हो सकता है।',
      cart: 'कार्ट में डालें', share: 'WhatsApp पर भेजें', again: 'दूसरी फ़ोटो से ट्राई करें', del: 'मेरी फ़ोटो अभी हटाएँ',
      deleted: 'आपकी फ़ोटो हटा दी गई।', close: 'बंद करें', save: 'फ़ोटो सेव करें',
      err: {
        not_full_body: 'सिर से पैर तक की पूरी फ़ोटो चाहिए, एक ही व्यक्ति की, सीधे खड़े होकर।',
        no_person: 'सिर से पैर तक की पूरी फ़ोटो चाहिए, एक ही व्यक्ति की, सीधे खड़े होकर।',
        many_people: 'फ़ोटो में सिर्फ़ एक व्यक्ति होना चाहिए।',
        minor: 'सुरक्षा के लिए हम सिर्फ़ बड़ों (18+) की फ़ोटो इस्तेमाल करते हैं।',
        unsafe: 'यह फ़ोटो इस्तेमाल नहीं हो सकती। कृपया दूसरी फ़ोटो लें।',
        not_room: 'कृपया अपने कमरे, दुकान या दीवार की फ़ोटो लें।',
        unclear: 'फ़ोटो साफ़ नहीं है। अच्छी रोशनी में दोबारा लें।',
        failed_quality: 'इस फ़ोटो से अच्छी तस्वीर नहीं बनी। कृपया साफ़ फ़ोटो से दोबारा ट्राई करें।',
        limit_shopper: 'आज आपने काफ़ी बार ट्राई किया है। थोड़ी देर बाद फिर ट्राई करें।',
        limit_shop: 'आज के लिए यह सुविधा पूरी हो गई। कल फिर ट्राई करें।',
        expired: 'पेज पुराना हो गया है। पेज रीफ़्रेश करके फिर ट्राई करें।',
        too_big: 'फ़ोटो बहुत बड़ी है। दूसरी फ़ोटो चुनें।', bad_image: 'यह फ़ोटो पढ़ी नहीं जा सकी। JPG या PNG फ़ोटो चुनें।',
        busy: 'अभी यह सुविधा व्यस्त है। थोड़ी देर बाद ट्राई करें।', any: 'कुछ गड़बड़ हो गई। कृपया फिर ट्राई करें।'
      }
    },
    en: {
      tryonTitle: 'Try it on me', roomTitle: 'See it in your place',
      tryonTip: 'Take a full-length photo: head to toe, only you, standing straight, in good light.',
      roomTip: 'Take a photo of the spot from the front: your room, shop or wall.',
      consent: 'I agree: my photo is used only to make this picture, deleted automatically within 24 hours, never shown to the shop and never used for AI training.',
      camera: 'Take a photo', gallery: 'Choose from gallery', making: 'Making your picture...',
      makingSub: 'About 30 to 60 seconds. Keep this page open.',
      note: 'This is an AI preview. Real colour and fit can differ a little.',
      cart: 'Add to cart', share: 'Send on WhatsApp', again: 'Try another photo', del: 'Delete my photo now',
      deleted: 'Your photo is deleted.', close: 'Close', save: 'Save photo',
      err: {
        not_full_body: 'Please use a full-length photo of one person, head to toe, standing straight.',
        no_person: 'Please use a full-length photo of one person, head to toe, standing straight.',
        many_people: 'Please use a photo with only one person in it.',
        minor: 'For safety we only use photos of adults (18+).',
        unsafe: 'This photo cannot be used. Please take a different photo.',
        not_room: 'Please take a photo of your room, shop or wall.',
        unclear: 'The photo is not clear. Please take it again in good light.',
        failed_quality: 'We could not make a good picture from this photo. Please try a clearer photo.',
        limit_shopper: 'You have tried many times today. Please try again a little later.',
        limit_shop: 'This option is done for today. Please try again tomorrow.',
        expired: 'This page is old. Please refresh the page and try again.',
        too_big: 'The photo is too big. Please choose another one.', bad_image: 'We could not read this photo. Please choose a JPG or PNG photo.',
        busy: 'Thodi der baad try karein: this is busy right now. Please try again in a little while.', any: 'Something went wrong. Please try again.'
      }
    }
  };

  function el(tag, cls, html) { var e = document.createElement(tag); if (cls) e.className = cls; if (html != null) e.innerHTML = html; return e; }
  function esc(s) { return String(s || '').replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }

  function shrink(file) {
    return new Promise(function (resolve, reject) {
      var done = function (img, w, h) {
        var max = 1600, s = Math.min(1, max / Math.max(w, h));
        var c = document.createElement('canvas'); c.width = Math.round(w * s); c.height = Math.round(h * s);
        c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
        c.toBlob(function (b) { b ? resolve(b) : reject(new Error('bad_image')); }, 'image/jpeg', 0.88);
      };
      if (window.createImageBitmap) {
        createImageBitmap(file, { imageOrientation: 'from-image' }).then(function (bmp) { done(bmp, bmp.width, bmp.height); })
          .catch(function () { viaImg(); });
      } else viaImg();
      function viaImg() {
        var u = URL.createObjectURL(file), im = new Image();
        im.onload = function () { done(im, im.naturalWidth, im.naturalHeight); URL.revokeObjectURL(u); };
        im.onerror = function () { reject(new Error('bad_image')); };
        im.src = u;
      }
    });
  }

  function init(root) {
    var cfg; try { cfg = JSON.parse(root.getAttribute('data-chlook')); } catch (e) { return; }
    var L = cfg.hi ? T.hi : T.en, tryon = cfg.mode === 'tryon';
    var tokenInput = document.querySelector('#pd-form input[name="__RequestVerificationToken"]') || document.querySelector('input[name="__RequestVerificationToken"]');
    var sheet, body, lookId = null, resultBlob = null, pollTimer = null;

    function open() {
      sheet = el('div', 'chlook-sheet');
      sheet.setAttribute('role', 'dialog'); sheet.setAttribute('aria-modal', 'true');
      var panel = el('div', 'chlook-panel');
      var head = el('div', 'chlook-head', '<b>' + esc(tryon ? L.tryonTitle : L.roomTitle) + '</b>');
      var x = el('button', 'chlook-x', '&times;'); x.type = 'button'; x.setAttribute('aria-label', L.close); x.onclick = close;
      head.appendChild(x);
      body = el('div', 'chlook-body');
      panel.appendChild(head); panel.appendChild(body); sheet.appendChild(panel);
      sheet.addEventListener('click', function (e) { if (e.target === sheet) close(); });
      document.body.appendChild(sheet);
      document.documentElement.classList.add('chlook-lock');
      showPick();
    }
    function close() {
      if (pollTimer) clearTimeout(pollTimer);
      if (sheet) sheet.remove();
      sheet = null;
      document.documentElement.classList.remove('chlook-lock');
    }

    function showPick() {
      body.innerHTML = '';
      body.appendChild(el('p', 'chlook-tip', esc(tryon ? L.tryonTip : L.roomTip)));
      var lab = el('label', 'chlook-consent');
      var cb = el('input'); cb.type = 'checkbox';
      lab.appendChild(cb); lab.appendChild(el('span', null, esc(L.consent)));
      body.appendChild(lab);
      var row = el('div', 'chlook-row');
      var cam = el('label', 'chlook-cta is-off', '📷 ' + esc(L.camera));
      var gal = el('label', 'chlook-cta chlook-cta-2 is-off', '🖼️ ' + esc(L.gallery));
      var f1 = el('input'); f1.type = 'file'; f1.accept = 'image/*'; f1.setAttribute('capture', tryon ? 'user' : 'environment'); f1.disabled = true;
      var f2 = el('input'); f2.type = 'file'; f2.accept = 'image/*'; f2.disabled = true;
      cam.appendChild(f1); gal.appendChild(f2);
      row.appendChild(cam); row.appendChild(gal); body.appendChild(row);
      cb.onchange = function () {
        [f1, f2].forEach(function (f) { f.disabled = !cb.checked; });
        [cam, gal].forEach(function (b) { b.classList.toggle('is-off', !cb.checked); });
      };
      [f1, f2].forEach(function (f) { f.onchange = function () { if (f.files && f.files[0]) send(f.files[0]); }; });
    }

    function showMaking(previewUrl) {
      body.innerHTML = '';
      var w = el('div', 'chlook-making');
      if (previewUrl) { var im = el('img', 'chlook-prev'); im.src = previewUrl; im.alt = ''; w.appendChild(im); }
      w.appendChild(el('div', 'chlook-spin'));
      w.appendChild(el('b', null, esc(L.making)));
      w.appendChild(el('small', null, esc(L.makingSub)));
      var bar = el('div', 'chlook-bar'); var fill = el('i'); bar.appendChild(fill); w.appendChild(bar);
      body.appendChild(w);
      var t0 = Date.now();
      (function tick() { if (!sheet || !fill.isConnected) return; var p = Math.min(95, (Date.now() - t0) / 600); fill.style.width = p + '%'; setTimeout(tick, 500); })();
    }

    function showError(code) {
      body.innerHTML = '';
      body.appendChild(el('p', 'chlook-err', esc(L.err[code] || L.err.any)));
      var again = el('button', 'chlook-cta', esc(code === 'expired' ? L.close : L.again)); again.type = 'button';
      again.onclick = code === 'expired' ? function () { location.reload(); } : showPick;
      body.appendChild(again);
    }

    function showResult(b64) {
      var bin = atob(b64), arr = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
      resultBlob = new Blob([arr], { type: 'image/jpeg' });
      var url = URL.createObjectURL(resultBlob);
      body.innerHTML = '';
      var im = el('img', 'chlook-result'); im.src = url; im.alt = esc(cfg.name || ''); body.appendChild(im);
      body.appendChild(el('p', 'chlook-note', esc(L.note)));
      var row = el('div', 'chlook-row');
      var cart = el('button', 'chlook-cta', '🛒 ' + esc(L.cart)); cart.type = 'button';
      cart.onclick = function () {
        close();
        var b = document.querySelector('#pd-form .btn-add-to-cart') || document.querySelector('.btn-add-to-cart');
        if (b) b.click(); else { var f = document.getElementById('pd-form'); if (f) f.scrollIntoView({ behavior: 'smooth' }); }
      };
      var wa = el('button', 'chlook-cta chlook-wa', esc(cfg.wa === false ? 'Share' : L.share)); wa.type = 'button';
      wa.onclick = function () {
        var text = (cfg.name ? cfg.name + ' ' : '') + location.href.split('#')[0];
        try {
          var file = new File([resultBlob], 'chitrio-look.jpg', { type: 'image/jpeg' });
          if (navigator.canShare && navigator.canShare({ files: [file] })) { navigator.share({ files: [file], text: text }).catch(function () {}); return; }
        } catch (e) { }
        if (cfg.wa === false) {
          if (navigator.share) { navigator.share({ text: text }).catch(function () {}); }
          else if (navigator.clipboard) { navigator.clipboard.writeText(text); }
          return;
        }
        window.open('https://wa.me/?text=' + encodeURIComponent(text), '_blank', 'noopener');
      };
      row.appendChild(cart); row.appendChild(wa); body.appendChild(row);
      var row2 = el('div', 'chlook-row chlook-row-small');
      var save = el('a', 'chlook-link', esc(L.save)); save.href = url; save.download = 'chitrio-look.jpg';
      var again = el('button', 'chlook-link', esc(L.again)); again.type = 'button'; again.onclick = showPick;
      var del = el('button', 'chlook-link', esc(L.del)); del.type = 'button';
      del.onclick = function () {
        if (!lookId) return;
        var fd = new FormData(); if (tokenInput) fd.append('__RequestVerificationToken', tokenInput.value);
        fetch(cfg.del + lookId, { method: 'POST', body: fd, credentials: 'same-origin' }).then(function () {
          lookId = null; body.innerHTML = ''; body.appendChild(el('p', 'chlook-tip', esc(L.deleted)));
        });
      };
      row2.appendChild(save); row2.appendChild(again); row2.appendChild(del); body.appendChild(row2);
    }

    function send(file) {
      var preview = URL.createObjectURL(file);
      showMaking(preview);
      shrink(file).then(function (blob) {
        var fd = new FormData();
        fd.append('productId', cfg.productId); fd.append('token', cfg.token);
        fd.append('photo', blob, 'photo.jpg');
        if (tokenInput) fd.append('__RequestVerificationToken', tokenInput.value);
        return fetch(cfg.start, { method: 'POST', body: fd, credentials: 'same-origin' });
      }).then(function (r) { return r.json().catch(function () { return { code: 'any' }; }); })
        .then(function (j) {
          if (!j || !j.id) { showError(j && j.code); return; }
          lookId = j.id; poll(Date.now());
        }).catch(function (e) { showError(e && e.message === 'bad_image' ? 'bad_image' : 'any'); });
    }

    function poll(t0) {
      if (!sheet || !lookId) return;
      if (Date.now() - t0 > 7 * 60 * 1000) { showError('busy'); return; }
      fetch(cfg.status + lookId, { credentials: 'same-origin', cache: 'no-store' })
        .then(function (r) { return r.json(); })
        .then(function (j) {
          if (j.status === 'done' && j.image) showResult(j.image);
          else if (j.status === 'failed' || j.code) showError(j.code || 'failed_quality');
          else pollTimer = setTimeout(function () { poll(t0); }, 2500);
        }).catch(function () { pollTimer = setTimeout(function () { poll(t0); }, 4000); });
    }

    root.querySelector('[data-chlook-open]').addEventListener('click', open);
  }

  function boot() { document.querySelectorAll('.chlook[data-chlook]').forEach(init); }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot); else boot();
})();
