/* Chitrio AI for the store admin: "Photo se product" and "Video banao".
   Nothing is saved or published from here: the photo dialog only fills the product form, the owner presses Save.
   The video dialog shows the price and balance first and starts only after the owner confirms. */
(function () {
  'use strict';
  var holder = document.getElementById('chitrio-ai-config');
  if (!holder || window.__chitrioAi) return;
  window.__chitrioAi = true;
  var cfg = JSON.parse(holder.getAttribute('data-config'));
  var $ = window.jQuery;

  function esc(s) { var d = document.createElement('div'); d.textContent = s == null ? '' : String(s); return d.innerHTML; }
  // Only p/ul/ol/li/strong/b/em/br, without attributes (Chitrio already cleans it; this is the store's own guard).
  function safeHtml(h) {
    return String(h || '').replace(/<(script|style|iframe|object)[^>]*>[\s\S]*?<\/\1\s*>/gi, ' ')
      .replace(/<\s*(\/?)\s*([a-zA-Z0-9]+)[^>]*>/g, function (m, slash, tag) {
        tag = tag.toLowerCase();
        return /^(p|ul|ol|li|strong|b|em|br)$/.test(tag) ? '<' + slash + tag + '>' : ' ';
      });
  }
  function el(html) { var t = document.createElement('template'); t.innerHTML = html.trim(); return t.content.firstChild; }
  function errOf(xhr, fallback) {
    try { var j = xhr.responseJSON || JSON.parse(xhr.responseText); if (j && j.error) return j.error; } catch (e) { }
    return fallback || 'Kuch gadbad hui. Dobara try karein.';
  }

  // ---------------------------------------------------------------- dialog shell (works on a phone-width screen)
  var overlay = null;
  function open(title, bodyHtml) {
    close();
    overlay = el('<div class="cai-overlay" role="dialog" aria-modal="true"><div class="cai-box">' +
      '<div class="cai-head"><strong>' + esc(title) + '</strong><button type="button" class="cai-x" aria-label="Band karein">&times;</button></div>' +
      '<div class="cai-body">' + bodyHtml + '</div></div></div>');
    document.body.appendChild(overlay);
    overlay.querySelector('.cai-x').addEventListener('click', close);
    overlay.addEventListener('click', function (e) { if (e.target === overlay) close(); });
    return overlay.querySelector('.cai-body');
  }
  function close() { if (overlay) { overlay.remove(); overlay = null; } if (pollTimer) { clearTimeout(pollTimer); pollTimer = null; } }
  function body() { return overlay && overlay.querySelector('.cai-body'); }
  function setBody(html) { var b = body(); if (b) b.innerHTML = html; return b; }

  function notConfigured(info) {
    setBody('<p>Chitrio AI abhi set nahi hai.</p><p>Chitrio app me <b>Settings &gt; API keys</b> se key banayein aur yahan daalein.</p>' +
      '<a class="btn btn-primary cai-wide" href="' + esc(info.configureUrl || cfg.urls.configure) + '">Settings kholen</a>');
  }

  function loadInfo(done) {
    $.ajax({ url: cfg.urls.info, cache: false }).done(function (info) {
      if (!info.configured) return notConfigured(info);
      if (!info.ok) return setBody('<p class="cai-err">' + esc(info.error) + '</p>');
      done(info);
    }).fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p>'); });
  }

  // ---------------------------------------------------------------- 📷 Photo se product
  function photoDialog() {
    open('📷 Photo se product', '<p class="cai-muted">Ek second...</p>');
    loadInfo(function (info) {
      var b = setBody(
        '<p>Product ki ek saaf photo lein ya gallery se chunein. Hum naam, description, tags aur category bhar denge. Aap check karke <b>Save</b> dabayein.</p>' +
        '<label class="cai-file"><input type="file" accept="image/jpeg,image/png,image/webp" capture="environment" class="cai-photo"><span>📷 Photo chunein</span></label>' +
        '<img class="cai-preview" alt="" hidden>' +
        '<label class="cai-label">Kuch batana hai? (optional)</label>' +
        '<input type="text" class="form-control cai-hint" maxlength="300" placeholder="jaise: pure cotton, size M, handmade">' +
        '<div class="cai-cost">Kharcha: <b>' + info.photoCredits + ' credits</b> &middot; Aapke paas: <b>' + info.balance + ' credits</b></div>' +
        '<button type="button" class="btn btn-primary cai-wide cai-go" disabled>Banao (' + info.photoCredits + ' credits)</button>');
      var file = b.querySelector('.cai-photo'), go = b.querySelector('.cai-go'), prev = b.querySelector('.cai-preview');
      if (info.balance < info.photoCredits) {
        go.insertAdjacentHTML('beforebegin', '<p class="cai-err">Credits kam hain. Chitrio app me credits add karein.</p>');
      }
      file.addEventListener('change', function () {
        var f = file.files && file.files[0];
        go.disabled = !f || info.balance < info.photoCredits;
        if (f) { prev.src = URL.createObjectURL(f); prev.hidden = false; b.querySelector('.cai-file span').textContent = '📷 Photo badlein'; }
      });
      go.addEventListener('click', function () {
        var f = file.files && file.files[0];
        if (!f) return;
        var fd = new FormData();
        fd.append('photo', f);
        fd.append('hint', b.querySelector('.cai-hint').value || '');
        setBody('<div class="cai-spin"></div><p class="cai-center">Photo dekh rahe hain... 10-20 second</p>');
        $.ajax({ url: cfg.urls.photo, type: 'POST', data: fd, processData: false, contentType: false })
          .done(function (r) { showDraft(r); })
          .fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p><button type="button" class="btn btn-secondary cai-wide cai-again">Dobara try karein</button>'); body().querySelector('.cai-again').addEventListener('click', photoDialog); });
      });
    });
  }

  function showDraft(r) {
    var d = r.draft || {};
    var price = d.price_suggestion_inr;
    var html =
      '<div class="cai-draft">' +
      '<div class="cai-field"><span>Naam</span><b>' + esc(d.title_en) + '</b>' + (d.title_hi ? '<em>' + esc(d.title_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Chhota description</span><div>' + esc(d.short_desc_en) + '</div>' + (d.short_desc_hi ? '<em>' + esc(d.short_desc_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Tags</span><div>' + (d.tags || []).map(function (t) { return '<i class="cai-tag">' + esc(t) + '</i>'; }).join(' ') + '</div></div>' +
      (d.category_suggestion ? '<div class="cai-field"><span>Category (sujhav)</span><div>' + esc(d.category_suggestion) + '</div><small>Save ke baad Categories tab me jod dein.</small></div>' : '') +
      (price ? '<div class="cai-field"><span>Daam (sirf sujhav)</span><div>&#8377;' + esc(price.min) + ' se &#8377;' + esc(price.max) + '</div><small>' + esc(price.note) + '</small></div>' : '') +
      ((d.hsn_guess || d.gst_rate_guess != null) ? '<div class="cai-field"><span>HSN / GST (andaaza)</span><div>' + (d.hsn_guess ? 'HSN ' + esc(d.hsn_guess) : '') + (d.gst_rate_guess != null ? ' &middot; GST ' + esc(d.gst_rate_guess) + '%' : '') + '</div><small>' + esc(d.tax_note) + '</small></div>' : '') +
      '</div>' +
      '<div class="cai-cost">' + esc(d.credits_charged) + ' credits lage &middot; Bacha: ' + esc(d.balance) + ' credits</div>' +
      '<button type="button" class="btn btn-primary cai-wide cai-fill">Form me bharo</button>';
    var b = setBody(html);
    b.querySelector('.cai-fill').addEventListener('click', function () {
      var n = fillForm(d, r.hindiLanguageId);
      setBody('<p class="cai-ok">&#10003; ' + n + ' cheezein form me bhar di.</p><p>Ab ek baar check karein aur <b>Save</b> dabayein. Photo ko <b>Pictures</b> tab me lagana na bhoolein.</p>' +
        '<button type="button" class="btn btn-primary cai-wide cai-done">Theek hai</button>');
      body().querySelector('.cai-done').addEventListener('click', close);
    });
  }

  function setVal(id, v) {
    var e = document.getElementById(id);
    if (!e || v == null || v === '') return false;
    e.value = v;
    e.dispatchEvent(new Event('input', { bubbles: true }));
    e.dispatchEvent(new Event('change', { bubbles: true }));
    return true;
  }
  function setHtml(id, html) {
    var e = document.getElementById(id);
    if (!e || !html) return false;
    var $e = $(e);
    if ($e.data('summernote')) { $e.summernote('code', html); }
    e.value = html;
    var prev = document.querySelector('.note-editor-preview[data-target="#' + id + '"]');
    if (prev) { prev.innerHTML = html; prev.classList.remove('empty'); }
    e.dispatchEvent(new Event('change', { bubbles: true }));
    return true;
  }
  function fillForm(d, hiId) {
    var n = 0;
    if (setVal('Name', d.title_en)) n++;
    if (setVal('ShortDescription', d.short_desc_en)) n++;
    if (setHtml('FullDescription', d.long_desc_en)) n++;
    if (setVal('MetaTitle', d.meta_title_en)) n++;
    if (setVal('MetaDescription', d.meta_desc_en)) n++;
    // Hindi as a localized value, when the shop has Hindi.
    if (hiId) {
      document.querySelectorAll('input[id^="Locales_"][id$="__LanguageId"]').forEach(function (inp) {
        if (String(inp.value) !== String(hiId)) return;
        var i = inp.id.replace('Locales_', '').replace('__LanguageId', '');
        if (setVal('Locales_' + i + '__Name', d.title_hi)) n++;
        if (setVal('Locales_' + i + '__ShortDescription', d.short_desc_hi)) n++;
        if (setHtml('Locales_' + i + '__FullDescription', d.long_desc_hi)) n++;
      });
    }
    // Tags: the tag box is a select2 with free tags.
    var sel = document.getElementById('ProductTagNames');
    if (sel && d.tags && d.tags.length) {
      d.tags.forEach(function (t) {
        var exists = Array.prototype.some.call(sel.options, function (o) { return o.value === t; });
        if (!exists) sel.appendChild(new Option(t, t, true, true));
        else Array.prototype.forEach.call(sel.options, function (o) { if (o.value === t) o.selected = true; });
      });
      $(sel).trigger('change'); n++;
    }
    return n;
  }

  // ---------------------------------------------------------------- ✍️ Description likho (EN + HI, free)
  function textDialog() {
    var nameEl = document.getElementById('Name');
    var b = open('✍️ Description likho',
      '<p>Product ke baare me 2-4 baatein likhein. Hum English aur Hindi me naam, chhota aur poora description likh denge. Aap check karke <b>Save</b> dabayein.</p>' +
      '<label class="cai-label">Product ka naam</label>' +
      '<input type="text" class="form-control cai-name" maxlength="160">' +
      '<label class="cai-label">Khaas baatein (optional)</label>' +
      '<textarea class="form-control cai-notes" rows="3" maxlength="600" placeholder="jaise: desi ghee me bani, 500 g dabba, 10 din tak taaza"></textarea>' +
      '<div class="cai-cost">Iska koi kharcha nahi.</div>' +
      '<button type="button" class="btn btn-primary cai-wide cai-go">Likho</button>');
    var nm = b.querySelector('.cai-name');
    nm.value = nameEl && nameEl.value ? nameEl.value : '';
    b.querySelector('.cai-go').addEventListener('click', function () {
      var name = nm.value.trim();
      if (!name) { nm.focus(); return; }
      var notes = b.querySelector('.cai-notes').value || '';
      setBody('<div class="cai-spin"></div><p class="cai-center">Likh rahe hain... 10-20 second</p>');
      $.ajax({ url: cfg.urls.text, type: 'POST', data: { productId: cfg.productId || 0, name: name, notes: notes } })
        .done(function (r) { showText(r); })
        .fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p><button type="button" class="btn btn-secondary cai-wide cai-again">Dobara try karein</button>'); body().querySelector('.cai-again').addEventListener('click', textDialog); });
    });
  }

  function showText(r) {
    var d = r.draft || {};
    var b = setBody(
      '<div class="cai-draft">' +
      '<div class="cai-field"><span>Naam</span><b>' + esc(d.title_en) + '</b>' + (d.title_hi ? '<em>' + esc(d.title_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Chhota description</span><div>' + esc(d.short_desc_en) + '</div>' + (d.short_desc_hi ? '<em>' + esc(d.short_desc_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Poora description</span><div class="cai-html">' + (d.long_desc_en || '') + '</div>' + (d.long_desc_hi ? '<div class="cai-html cai-hi">' + d.long_desc_hi + '</div>' : '') + '</div>' +
      '<div class="cai-field"><span>Tags</span><div>' + (d.tags || []).map(function (t) { return '<i class="cai-tag">' + esc(t) + '</i>'; }).join(' ') + '</div></div>' +
      '</div>' +
      '<label class="cai-check"><input type="checkbox" class="cai-keepname" checked> Naam bhi badlein</label>' +
      '<button type="button" class="btn btn-primary cai-wide cai-fill">Form me bharo</button>');
    b.querySelector('.cai-fill').addEventListener('click', function () {
      if (!b.querySelector('.cai-keepname').checked) { d = Object.assign({}, d, { title_en: null, title_hi: null }); }
      d = Object.assign({}, d, { long_desc_en: safeHtml(d.long_desc_en), long_desc_hi: safeHtml(d.long_desc_hi) });
      var n = fillForm(d, r.hindiLanguageId);
      setBody('<p class="cai-ok">&#10003; ' + n + ' cheezein form me bhar di.</p><p>Ab ek baar padh lein aur <b>Save</b> dabayein.</p>' +
        '<button type="button" class="btn btn-primary cai-wide cai-done">Theek hai</button>');
      body().querySelector('.cai-done').addEventListener('click', close);
    });
  }

  // ---------------------------------------------------------------- 🎬 Video banao
  var pollTimer = null;
  function videoDialog() {
    if (!cfg.productId) return;
    open('🎬 Video banao', '<p class="cai-muted">Ek second...</p>');
    $.ajax({ url: cfg.urls.status, data: { productId: cfg.productId }, cache: false })
      .done(function (s) {
        if (s.status === 'processing') return progress(s.progressPct || 0);
        if (s.status === 'done' && s.video) return finished(s.video, true);
        askVideo(s.lastVideo);
      })
      .fail(function (x) { askVideo(null, errOf(x, null)); });
  }

  function askVideo(lastVideo, warn) {
    loadInfo(function () {
      var b = setBody(
        (warn ? '<p class="cai-err">' + esc(warn) + '</p>' : '') +
        '<p>Product ki pehli photo se ek chhota video (Reels / Shorts ke liye, 9:16) banega: awaaz, captions aur movement ke saath. Ban jaane par product page par apne aap lag jayega.</p>' +
        '<label class="cai-label">Lambai</label><div class="cai-seg">' +
        '<label><input type="radio" name="cai-len" value="15"' + (cfg.lengthSec <= 15 ? ' checked' : '') + '> 15 sec</label>' +
        '<label><input type="radio" name="cai-len" value="30"' + (cfg.lengthSec > 15 ? ' checked' : '') + '> 30 sec</label></div>' +
        '<label class="cai-label">Bhasha</label><select class="form-control cai-lang">' +
        '<option value="hi">Hindi</option><option value="hinglish">Hinglish</option><option value="en">English</option></select>' +
        '<div class="cai-cost cai-quote">Kharcha nikal rahe hain...</div>' +
        '<button type="button" class="btn btn-primary cai-wide cai-go" disabled>Video banao</button>' +
        (lastVideo ? '<p class="cai-muted">Pichhla video: <a href="' + esc(lastVideo.url) + '" target="_blank" rel="noopener">dekhein</a></p>' : ''));
      b.querySelector('.cai-lang').value = cfg.language;
      var current = null;
      function quote() {
        var len = b.querySelector('input[name="cai-len"]:checked').value, lang = b.querySelector('.cai-lang').value;
        var go = b.querySelector('.cai-go'), q = b.querySelector('.cai-quote');
        go.disabled = true; q.textContent = 'Kharcha nikal rahe hain...';
        $.ajax({ url: cfg.urls.quote, type: 'POST', data: { productId: cfg.productId, lengthSec: len, language: lang } })
          .done(function (r) {
            current = { len: len, lang: lang, credits: r.credits };
            q.innerHTML = 'Kharcha: <b>' + esc(r.credits) + ' credits</b> &middot; Aapke paas: <b>' + esc(r.balance) + ' credits</b>' +
              (r.covered_by_pass ? '<br>Aapka pass is video ko cover karta hai.' : '');
            if (r.enough) { go.disabled = false; go.textContent = 'Haan, video banao (' + (r.covered_by_pass ? 'pass' : r.credits + ' credits') + ')'; }
            else { go.textContent = 'Credits kam hain'; q.insertAdjacentHTML('beforeend', '<br><span class="cai-err">Chitrio app me credits add karein.</span>'); }
          })
          .fail(function (x) { q.innerHTML = '<span class="cai-err">' + esc(errOf(x)) + '</span>'; });
      }
      b.querySelectorAll('input[name="cai-len"]').forEach(function (r) { r.addEventListener('change', quote); });
      b.querySelector('.cai-lang').addEventListener('change', quote);
      b.querySelector('.cai-go').addEventListener('click', function () {
        if (!current) return;
        var go = b.querySelector('.cai-go'); go.disabled = true; go.textContent = 'Shuru kar rahe hain...';
        $.ajax({ url: cfg.urls.start, type: 'POST', data: { productId: cfg.productId, lengthSec: current.len, language: current.lang, confirmCredits: current.credits } })
          .done(function (r) {
            if (r.ok) return progress(2);
            if (r.credits != null) { // the price changed (409) or the balance is short (402): show the new numbers, ask again
              b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(r.error) + '</span><br>Naya kharcha: <b>' + esc(r.credits) + ' credits</b> &middot; Aapke paas: <b>' + esc(r.balance) + '</b>';
              current.credits = r.credits;
              go.disabled = r.balance < r.credits; go.textContent = 'Haan, video banao (' + r.credits + ' credits)';
              return;
            }
            b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(r.error) + '</span>'; go.disabled = false; go.textContent = 'Dobara try karein';
          })
          .fail(function (x) { b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(errOf(x)) + '</span>'; go.disabled = false; go.textContent = 'Dobara try karein'; });
      });
      quote();
    });
  }

  function progress(pct) {
    setBody('<p>Video ban raha hai. Isme 3 se 10 minute lagte hain. Aap ye window band kar sakte hain, video ban kar product me apne aap lag jayega.</p>' +
      '<div class="cai-bar"><div style="width:' + Math.max(3, pct) + '%"></div></div><p class="cai-center cai-pct">' + pct + '%</p>');
    pollTimer = setTimeout(poll, 6000);
  }
  function poll() {
    if (!overlay) return;
    $.ajax({ url: cfg.urls.status, data: { productId: cfg.productId }, cache: false })
      .done(function (s) {
        if (s.status === 'done' && s.video) return finished(s.video, false);
        if (s.status === 'failed' || s.status === 'cancelled') return setBody('<p class="cai-err">' + esc(s.error || 'Video nahi ban paya.') + '</p>');
        var pct = s.progressPct || 0, bar = overlay && overlay.querySelector('.cai-bar div');
        if (bar) { bar.style.width = Math.max(3, pct) + '%'; overlay.querySelector('.cai-pct').textContent = pct + '%'; }
        pollTimer = setTimeout(poll, 6000);
      })
      .fail(function () { pollTimer = setTimeout(poll, 10000); });
  }
  function finished(v, old) {
    setBody('<p class="cai-ok">&#10003; Video taiyaar hai' + (old ? '' : ' aur product me lag gaya') + '.</p>' +
      '<video class="cai-video" src="' + esc(v.url) + '" controls playsinline></video>' +
      '<a class="btn btn-primary cai-wide" href="' + esc(v.url) + '" download="' + esc(v.name) + '">&#11015; Download (Reels / Shorts ke liye)</a>' +
      '<button type="button" class="btn btn-secondary cai-wide cai-new">Naya video banao</button>');
    body().querySelector('.cai-new').addEventListener('click', function () { askVideo(v); });
  }

  // ---------------------------------------------------------------- wiring
  document.addEventListener('click', function (e) {
    var t = e.target.closest && e.target.closest('[data-chitrio-ai]');
    if (!t) return;
    e.preventDefault();
    var what = t.getAttribute('data-chitrio-ai');
    if (what === 'new') window.location.href = cfg.urls.create;
    else if (what === 'photo') photoDialog();
    else if (what === 'video') videoDialog();
    else if (what === 'text') textDialog();
  });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') close(); });
  if (cfg.page === 'create' && /[?&]chitrioai=photo\b/.test(window.location.search)) photoDialog();
})();
