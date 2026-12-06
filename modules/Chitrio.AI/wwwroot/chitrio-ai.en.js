/* English owner texts for shops outside India. GENERATED from chitrio-ai.js by build/gate_src/gen_ai_en.py: do not edit by hand. */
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
    return fallback || 'Something went wrong. Please try again.';
  }

  // ---------------------------------------------------------------- dialog shell (works on a phone-width screen)
  var overlay = null;
  function open(title, bodyHtml) {
    close();
    overlay = el('<div class="cai-overlay" role="dialog" aria-modal="true"><div class="cai-box">' +
      '<div class="cai-head"><strong>' + esc(title) + '</strong><button type="button" class="cai-x" aria-label="Close">&times;</button></div>' +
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
    setBody('<p>Chitrio AI is not set up yet.</p><p>Make a key in the Chitrio app under <b>Settings &gt; API keys</b> and paste it here.</p>' +
      '<a class="btn btn-primary cai-wide" href="' + esc(info.configureUrl || cfg.urls.configure) + '">Open settings</a>');
  }

  function loadInfo(done) {
    $.ajax({ url: cfg.urls.info, cache: false }).done(function (info) {
      if (!info.configured) return notConfigured(info);
      if (!info.ok) return setBody('<p class="cai-err">' + esc(info.error) + '</p>');
      done(info);
    }).fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p>'); });
  }

  // ---------------------------------------------------------------- 📷 Product from photo
  function photoDialog() {
    open('📷 Product from photo', '<p class="cai-muted">One moment...</p>');
    loadInfo(function (info) {
      var b = setBody(
        '<p>Take a clear photo of the product or pick one from your gallery. We fill in the name, description, tags and category. You check them and press <b>Save</b>.</p>' +
        '<label class="cai-file"><input type="file" accept="image/jpeg,image/png,image/webp" capture="environment" class="cai-photo"><span>📷 Choose a photo</span></label>' +
        '<img class="cai-preview" alt="" hidden>' +
        '<label class="cai-label">Anything to add? (optional)</label>' +
        '<input type="text" class="form-control cai-hint" maxlength="300" placeholder="e.g. pure cotton, size M, handmade">' +
        '<div class="cai-cost">Cost: <b>' + info.photoCredits + ' credits</b> &middot; You have: <b>' + info.balance + ' credits</b></div>' +
        '<button type="button" class="btn btn-primary cai-wide cai-go" disabled>Make it (' + info.photoCredits + ' credits)</button>');
      var file = b.querySelector('.cai-photo'), go = b.querySelector('.cai-go'), prev = b.querySelector('.cai-preview');
      if (info.balance < info.photoCredits) {
        go.insertAdjacentHTML('beforebegin', '<p class="cai-err">Not enough credits. Add credits in the Chitrio app.</p>');
      }
      file.addEventListener('change', function () {
        var f = file.files && file.files[0];
        go.disabled = !f || info.balance < info.photoCredits;
        if (f) { prev.src = URL.createObjectURL(f); prev.hidden = false; b.querySelector('.cai-file span').textContent = '📷 Change photo'; }
      });
      go.addEventListener('click', function () {
        var f = file.files && file.files[0];
        if (!f) return;
        var fd = new FormData();
        fd.append('photo', f);
        fd.append('hint', b.querySelector('.cai-hint').value || '');
        setBody('<div class="cai-spin"></div><p class="cai-center">Looking at the photo... 10-20 seconds</p>');
        $.ajax({ url: cfg.urls.photo, type: 'POST', data: fd, processData: false, contentType: false })
          .done(function (r) { showDraft(r); })
          .fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p><button type="button" class="btn btn-secondary cai-wide cai-again">Try again</button>'); body().querySelector('.cai-again').addEventListener('click', photoDialog); });
      });
    });
  }

  function showDraft(r) {
    var d = r.draft || {};
    var price = d.price_suggestion_inr;
    var html =
      '<div class="cai-draft">' +
      '<div class="cai-field"><span>Name</span><b>' + esc(d.title_en) + '</b>' + (d.title_hi ? '<em>' + esc(d.title_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Short description</span><div>' + esc(d.short_desc_en) + '</div>' + (d.short_desc_hi ? '<em>' + esc(d.short_desc_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Tags</span><div>' + (d.tags || []).map(function (t) { return '<i class="cai-tag">' + esc(t) + '</i>'; }).join(' ') + '</div></div>' +
      (d.category_suggestion ? '<div class="cai-field"><span>Category (suggestion)</span><div>' + esc(d.category_suggestion) + '</div><small>Add it in the Categories tab after you save.</small></div>' : '') +
      (price ? '<div class="cai-field"><span>Price (suggestion only)</span><div>' + esc(cfg.cur || '') + esc(price.min) + ' to ' + esc(cfg.cur || '') + esc(price.max) + '</div><small>' + esc(price.note) + '</small></div>' : '') +
      (false ? '<div class="cai-field"><span>HSN / GST (andaaza)</span><div>' + (d.hsn_guess ? 'HSN ' + esc(d.hsn_guess) : '') + (d.gst_rate_guess != null ? ' &middot; GST ' + esc(d.gst_rate_guess) + '%' : '') + '</div><small>' + esc(d.tax_note) + '</small></div>' : '') +
      '</div>' +
      '<div class="cai-cost">' + esc(d.credits_charged) + ' credits used &middot; Left: ' + esc(d.balance) + ' credits</div>' +
      '<button type="button" class="btn btn-primary cai-wide cai-fill">Fill the form</button>';
    var b = setBody(html);
    b.querySelector('.cai-fill').addEventListener('click', function () {
      var n = fillForm(d, r.hindiLanguageId);
      setBody('<p class="cai-ok">&#10003; ' + n + ' fields filled in.</p><p>Please check them and press <b>Save</b>. Remember to add the photo in the <b>Pictures</b> tab.</p>' +
        '<button type="button" class="btn btn-primary cai-wide cai-done">OK</button>');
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

  // ---------------------------------------------------------------- ✍️ Write description (EN + HI, free)
  function textDialog() {
    var nameEl = document.getElementById('Name');
    var b = open('✍️ Write description',
      '<p>Write 2 to 4 points about the product. We write the name, a short and a full description. You check them and press <b>Save</b>.</p>' +
      '<label class="cai-label">Product name</label>' +
      '<input type="text" class="form-control cai-name" maxlength="160">' +
      '<label class="cai-label">Key points (optional)</label>' +
      '<textarea class="form-control cai-notes" rows="3" maxlength="600" placeholder="e.g. hand embroidered, pure silk, dry clean only"></textarea>' +
      '<div class="cai-cost">This is free.</div>' +
      '<button type="button" class="btn btn-primary cai-wide cai-go">Write</button>');
    var nm = b.querySelector('.cai-name');
    nm.value = nameEl && nameEl.value ? nameEl.value : '';
    b.querySelector('.cai-go').addEventListener('click', function () {
      var name = nm.value.trim();
      if (!name) { nm.focus(); return; }
      var notes = b.querySelector('.cai-notes').value || '';
      setBody('<div class="cai-spin"></div><p class="cai-center">Writing... 10-20 seconds</p>');
      $.ajax({ url: cfg.urls.text, type: 'POST', data: { productId: cfg.productId || 0, name: name, notes: notes } })
        .done(function (r) { showText(r); })
        .fail(function (x) { setBody('<p class="cai-err">' + esc(errOf(x)) + '</p><button type="button" class="btn btn-secondary cai-wide cai-again">Try again</button>'); body().querySelector('.cai-again').addEventListener('click', textDialog); });
    });
  }

  function showText(r) {
    var d = r.draft || {};
    var b = setBody(
      '<div class="cai-draft">' +
      '<div class="cai-field"><span>Name</span><b>' + esc(d.title_en) + '</b>' + (d.title_hi ? '<em>' + esc(d.title_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Short description</span><div>' + esc(d.short_desc_en) + '</div>' + (d.short_desc_hi ? '<em>' + esc(d.short_desc_hi) + '</em>' : '') + '</div>' +
      '<div class="cai-field"><span>Full description</span><div class="cai-html">' + (d.long_desc_en || '') + '</div>' + (d.long_desc_hi ? '<div class="cai-html cai-hi">' + d.long_desc_hi + '</div>' : '') + '</div>' +
      '<div class="cai-field"><span>Tags</span><div>' + (d.tags || []).map(function (t) { return '<i class="cai-tag">' + esc(t) + '</i>'; }).join(' ') + '</div></div>' +
      '</div>' +
      '<label class="cai-check"><input type="checkbox" class="cai-keepname" checked> Change the name too</label>' +
      '<button type="button" class="btn btn-primary cai-wide cai-fill">Fill the form</button>');
    b.querySelector('.cai-fill').addEventListener('click', function () {
      if (!b.querySelector('.cai-keepname').checked) { d = Object.assign({}, d, { title_en: null, title_hi: null }); }
      d = Object.assign({}, d, { long_desc_en: safeHtml(d.long_desc_en), long_desc_hi: safeHtml(d.long_desc_hi) });
      var n = fillForm(d, r.hindiLanguageId);
      setBody('<p class="cai-ok">&#10003; ' + n + ' fields filled in.</p><p>Please read them once and press <b>Save</b>.</p>' +
        '<button type="button" class="btn btn-primary cai-wide cai-done">OK</button>');
      body().querySelector('.cai-done').addEventListener('click', close);
    });
  }

  // ---------------------------------------------------------------- 🎬 Make video
  var pollTimer = null;
  function videoDialog() {
    if (!cfg.productId) return;
    open('🎬 Make video', '<p class="cai-muted">One moment...</p>');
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
        '<p>We make a short video (9:16, for Reels / Shorts) from the product's first photo, with voice, captions and movement. When it is ready it is added to the product page by itself.</p>' +
        '<label class="cai-label">Length</label><div class="cai-seg">' +
        '<label><input type="radio" name="cai-len" value="15"' + (cfg.lengthSec <= 15 ? ' checked' : '') + '> 15 sec</label>' +
        '<label><input type="radio" name="cai-len" value="30"' + (cfg.lengthSec > 15 ? ' checked' : '') + '> 30 sec</label></div>' +
        '<label class="cai-label">Language</label><select class="form-control cai-lang">' +
        '<option value="en">English</option></select>' +
        '<div class="cai-cost cai-quote">Working out the cost...</div>' +
        '<button type="button" class="btn btn-primary cai-wide cai-go" disabled>Make video</button>' +
        (lastVideo ? '<p class="cai-muted">Last video: <a href="' + esc(lastVideo.url) + '" target="_blank" rel="noopener">watch</a></p>' : ''));
      b.querySelector('.cai-lang').value = cfg.language;
      var current = null;
      function quote() {
        var len = b.querySelector('input[name="cai-len"]:checked').value, lang = b.querySelector('.cai-lang').value;
        var go = b.querySelector('.cai-go'), q = b.querySelector('.cai-quote');
        go.disabled = true; q.textContent = 'Working out the cost...';
        $.ajax({ url: cfg.urls.quote, type: 'POST', data: { productId: cfg.productId, lengthSec: len, language: lang } })
          .done(function (r) {
            current = { len: len, lang: lang, credits: r.credits };
            q.innerHTML = 'Cost: <b>' + esc(r.credits) + ' credits</b> &middot; You have: <b>' + esc(r.balance) + ' credits</b>' +
              (r.covered_by_pass ? '<br>Your pass covers this video.' : '');
            if (r.enough) { go.disabled = false; go.textContent = 'Yes, make the video (' + (r.covered_by_pass ? 'pass' : r.credits + ' credits') + ')'; }
            else { go.textContent = 'Not enough credits'; q.insertAdjacentHTML('beforeend', '<br><span class="cai-err">Add credits in the Chitrio app.</span>'); }
          })
          .fail(function (x) { q.innerHTML = '<span class="cai-err">' + esc(errOf(x)) + '</span>'; });
      }
      b.querySelectorAll('input[name="cai-len"]').forEach(function (r) { r.addEventListener('change', quote); });
      b.querySelector('.cai-lang').addEventListener('change', quote);
      b.querySelector('.cai-go').addEventListener('click', function () {
        if (!current) return;
        var go = b.querySelector('.cai-go'); go.disabled = true; go.textContent = 'Starting...';
        $.ajax({ url: cfg.urls.start, type: 'POST', data: { productId: cfg.productId, lengthSec: current.len, language: current.lang, confirmCredits: current.credits } })
          .done(function (r) {
            if (r.ok) return progress(2);
            if (r.credits != null) { // the price changed (409) or the balance is short (402): show the new numbers, ask again
              b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(r.error) + '</span><br>New cost: <b>' + esc(r.credits) + ' credits</b> &middot; You have: <b>' + esc(r.balance) + '</b>';
              current.credits = r.credits;
              go.disabled = r.balance < r.credits; go.textContent = 'Yes, make the video (' + r.credits + ' credits)';
              return;
            }
            b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(r.error) + '</span>'; go.disabled = false; go.textContent = 'Try again';
          })
          .fail(function (x) { b.querySelector('.cai-quote').innerHTML = '<span class="cai-err">' + esc(errOf(x)) + '</span>'; go.disabled = false; go.textContent = 'Try again'; });
      });
      quote();
    });
  }

  function progress(pct) {
    setBody('<p>The video is being made. This takes 3 to 10 minutes. You can close this window; the video is added to the product by itself.</p>' +
      '<div class="cai-bar"><div style="width:' + Math.max(3, pct) + '%"></div></div><p class="cai-center cai-pct">' + pct + '%</p>');
    pollTimer = setTimeout(poll, 6000);
  }
  function poll() {
    if (!overlay) return;
    $.ajax({ url: cfg.urls.status, data: { productId: cfg.productId }, cache: false })
      .done(function (s) {
        if (s.status === 'done' && s.video) return finished(s.video, false);
        if (s.status === 'failed' || s.status === 'cancelled') return setBody('<p class="cai-err">' + esc(s.error || 'The video could not be made.') + '</p>');
        var pct = s.progressPct || 0, bar = overlay && overlay.querySelector('.cai-bar div');
        if (bar) { bar.style.width = Math.max(3, pct) + '%'; overlay.querySelector('.cai-pct').textContent = pct + '%'; }
        pollTimer = setTimeout(poll, 6000);
      })
      .fail(function () { pollTimer = setTimeout(poll, 10000); });
  }
  function finished(v, old) {
    setBody('<p class="cai-ok">&#10003; The video is ready' + (old ? '' : ' and added to the product') + '.</p>' +
      '<video class="cai-video" src="' + esc(v.url) + '" controls playsinline></video>' +
      '<a class="btn btn-primary cai-wide" href="' + esc(v.url) + '" download="' + esc(v.name) + '">&#11015; Download (for Reels / Shorts)</a>' +
      '<button type="button" class="btn btn-secondary cai-wide cai-new">Make a new video</button>');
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
