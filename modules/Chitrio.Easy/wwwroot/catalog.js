/* Chitrio Easy: catalog power pack (sizes/colours, many photos, sheet import, bulk edit, scan, drafts).
   Plain JS, no CDN. Pages still work without it (forms post normally). */
(function () {
  'use strict';
  var $ = function (s, r) { return (r || document).querySelector(s); };
  var $$ = function (s, r) { return Array.prototype.slice.call((r || document).querySelectorAll(s)); };
  var token = function () { var t = $('input[name="__RequestVerificationToken"]'); return t ? t.value : ''; };
  var fmt = function (t) { var a = arguments; return String(t || '').replace(/\{(\d)\}/g, function (_, i) { var v = a[+i + 1]; return v == null ? '' : v; }); };
  var post = function (url, data) {
    var fd = data instanceof FormData ? data : new FormData();
    if (!(data instanceof FormData)) Object.keys(data || {}).forEach(function (k) { if (data[k] != null) fd.append(k, data[k]); });
    fd.append('__RequestVerificationToken', token());
    return fetch(url, { method: 'POST', body: fd, credentials: 'same-origin', headers: { Accept: 'application/json' } }).then(function (r) { if (!r.ok) throw r; return r.json(); });
  };
  var getJson = function (url) { return fetch(url, { credentials: 'same-origin', headers: { Accept: 'application/json' } }).then(function (r) { if (!r.ok) throw r; return r.json(); }); };
  var esc = function (s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); };

  // Button-level confirm (form-level is in easy.js).
  $$('button[data-confirm]').forEach(function (b) {
    b.addEventListener('click', function (e) { if (!window.confirm(b.getAttribute('data-confirm'))) e.preventDefault(); });
  });

  // Shrink a photo on the phone before upload (slow 4G): longest side 1600 px, JPEG 0.85.
  function shrink(file, max, cb) {
    if (!window.createImageBitmap || !/^image\/(jpe?g|png|webp|heic|heif)/i.test(file.type)) return cb(file);
    createImageBitmap(file).then(function (bmp) {
      var s = Math.min(1, max / Math.max(bmp.width, bmp.height));
      if (s === 1 && file.size < 1500000) return cb(file);
      var c = document.createElement('canvas');
      c.width = Math.round(bmp.width * s); c.height = Math.round(bmp.height * s);
      c.getContext('2d').drawImage(bmp, 0, 0, c.width, c.height);
      c.toBlob(function (b) {
        cb(b && b.size < file.size ? new File([b], (file.name || 'photo').replace(/\.[^.]+$/, '') + '.jpg', { type: 'image/jpeg' }) : file);
      }, 'image/jpeg', 0.85);
    }).catch(function () { cb(file); });
  }

  // ================================================================== options (sizes / colours / weights)
  var opts = $('#cz-opts');
  if (opts) {
    var blocks = $$('.cz-opt', opts);
    var parse = function (v) { return (v || '').split(/[,;\n]/).map(function (x) { return x.trim(); }).filter(Boolean); };
    var names = { size: 'Size', colour: 'Colour', weight: 'Weight' };
    var count = function () {
      var n = 1, any = false;
      blocks.forEach(function (b) { var v = parse($('.cz-vals', b).value); if (v.length && !$('.cz-opt-body', b).hidden) { n *= v.length; any = true; } });
      var w = $('#cz-will'); if (w) w.textContent = any ? fmt(w.getAttribute('data-t'), n) : '';
    };
    blocks.forEach(function (b) {
      var vals = $('.cz-vals', b), name = $('.cz-optname', b), body = $('.cz-opt-body', b);
      var kind = function () { var r = $('input[type=radio]:checked', b); return r ? r.value : ''; };
      var sync = function () {
        var have = parse(vals.value).map(function (x) { return x.toLowerCase(); });
        $$('.cz-chip', b).forEach(function (c) { c.classList.toggle('on', have.indexOf(c.getAttribute('data-v').toLowerCase()) >= 0); });
        var k = kind();
        $$('.cz-chips', b).forEach(function (c) { c.hidden = c.getAttribute('data-for') !== k; });
        name.hidden = k !== 'other';
        var picked = $('.cz-picked', b); if (picked) picked.textContent = parse(vals.value).join('  ·  ');
        count();
      };
      $$('input[type=radio]', b).forEach(function (r) {
        r.addEventListener('change', function () {
          if (names[r.value]) name.value = names[r.value]; else if (/^(Size|Colour|Weight)$/.test(name.value)) name.value = '';
          if (r.value === 'other') name.focus();
          sync();
        });
      });
      $$('.cz-chip', b).forEach(function (c) {
        c.addEventListener('click', function () {
          var v = c.getAttribute('data-v'), list = parse(vals.value), i = list.map(function (x) { return x.toLowerCase(); }).indexOf(v.toLowerCase());
          if (i >= 0) list.splice(i, 1); else list.push(v);
          vals.value = list.join(', ');
          sync();
        });
      });
      var own = $('.cz-own-in', b), addBtn = $('.cz-own-add', b);
      var addOwn = function () {
        var list = parse(vals.value);
        parse(own.value).forEach(function (v) { if (list.map(function (x) { return x.toLowerCase(); }).indexOf(v.toLowerCase()) < 0) list.push(v); });
        vals.value = list.join(', '); own.value = ''; sync();
      };
      if (addBtn) addBtn.addEventListener('click', addOwn);
      if (own) own.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); addOwn(); } });
      vals.addEventListener('input', sync);
      // the empty "add another option" block opens on tap
      var more = $('.cz-addopt', b);
      if (more) {
        body.hidden = true;
        more.addEventListener('click', function () { body.hidden = false; more.hidden = true; var first = $('input[type=radio]', b); if (first && !kind()) { first.checked = true; first.dispatchEvent(new Event('change')); } });
      }
      if (!kind() && !more) { var r0 = $('input[type=radio]', b); if (r0) r0.checked = true; }
      sync();
    });
  }

  // ================================================================== variant grid
  var grid = $('#grid');
  if (grid) {
    var total = $('#cz-total');
    var recount = function () {
      var n = 0;
      $$('.cz-row', grid).forEach(function (r) {
        var on = $('input[type=checkbox]', r).checked;
        r.classList.toggle('off', !on);
        var v = parseInt($('.cz-stock', r).value, 10);
        if (on && v > 0) n += v;
      });
      if (total) total.textContent = fmt(total.getAttribute('data-t'), n);
    };
    $$('.cz-row', grid).forEach(function (r) {
      var st = $('.cz-stock', r);
      $('.cz-inc', r).addEventListener('click', function () { st.value = Math.max(0, (parseInt(st.value, 10) || 0) + 1); recount(); });
      $('.cz-dec', r).addEventListener('click', function () { st.value = Math.max(0, (parseInt(st.value, 10) || 0) - 1); recount(); });
      st.addEventListener('input', recount);
      $('input[type=checkbox]', r).addEventListener('change', recount);
      var ph = $('.cz-ph-in', r);
      if (ph) ph.addEventListener('change', function () {
        var f = ph.files && ph.files[0]; if (!f) return;
        var box = ph.parentNode, img = $('img', box);
        if (!img) { img = document.createElement('img'); box.insertBefore(img, box.firstChild); var sp = $('span', box); if (sp) sp.remove(); }
        img.src = URL.createObjectURL(f);
        shrink(f, 1200, function (nf) { try { var dt = new DataTransfer(); dt.items.add(nf); ph.files = dt.files; } catch (e) { } });
      });
    });
    $$('[data-fill]', grid).forEach(function (b) {
      b.addEventListener('click', function () {
        var k = b.getAttribute('data-fill'), v = $('#cz-fill-' + k).value;
        if (v === '') return;
        $$('.cz-' + k, grid).forEach(function (i) { i.value = v; });
        recount();
      });
    });
    recount();
  }

  // ================================================================== scanner (camera -> code)
  var Scanner = function (videoBox, onCode, opts) {
    this.box = videoBox; this.video = $('video', videoBox); this.onCode = onCode; this.opts = opts || {};
    this.stream = null; this.timer = null; this.zx = null; this.last = ''; this.lastAt = 0;
  };
  Scanner.prototype.msg = function (t) { if (this.opts.msg) this.opts.msg(t); };
  Scanner.prototype.hit = function (code) {
    code = String(code || '').trim();
    if (!code) return;
    var now = Date.now();
    if (code === this.last && now - this.lastAt < (this.opts.repeatMs || 1800)) return; // same item still in front of the camera
    this.last = code; this.lastAt = now;
    if (navigator.vibrate) navigator.vibrate(60);
    this.onCode(code);
    if (!this.opts.continuous) this.stop();
  };
  Scanner.prototype.start = function () {
    var self = this;
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { self.msg('nocam'); return; }
    self.msg('loading');
    var useNative = 'BarcodeDetector' in window;
    var go = function (formats) {
      if (useNative && formats && formats.length) {
        var det = new window.BarcodeDetector({ formats: formats });
        navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment' }, audio: false }).then(function (s) {
          self.stream = s; self.video.srcObject = s; self.video.play().catch(function () { });
          self.box.classList.add('live'); self.msg('point');
          self.timer = setInterval(function () {
            if (self.video.readyState < 2) return;
            det.detect(self.video).then(function (r) { if (r && r.length) self.hit(r[0].rawValue); }).catch(function () { });
          }, 220);
        }).catch(function () { self.msg('nocam'); });
      } else {
        // No native detector (iPhone Safari, older Android): the bundled reader, loaded only when needed.
        var load = window.ZXing ? Promise.resolve() : new Promise(function (ok, bad) {
          var sc = document.createElement('script'); sc.src = '/Modules/Chitrio.Easy/vendor/zxing.min.js'; sc.onload = ok; sc.onerror = bad; document.head.appendChild(sc);
        });
        load.then(function () {
          self.zx = new window.ZXing.BrowserMultiFormatReader();
          self.box.classList.add('live'); self.msg('point');
          return self.zx.decodeFromConstraints({ video: { facingMode: 'environment' } }, self.video, function (res) { if (res) self.hit(res.getText()); });
        }).catch(function () { self.msg('nocam'); });
      }
    };
    if (useNative && window.BarcodeDetector.getSupportedFormats) {
      window.BarcodeDetector.getSupportedFormats().then(function (f) {
        var want = ['ean_13', 'ean_8', 'upc_a', 'upc_e', 'code_128', 'code_39', 'code_93', 'itf', 'codabar', 'qr_code', 'data_matrix'];
        go(want.filter(function (x) { return f.indexOf(x) >= 0; }));
      }).catch(function () { useNative = false; go(null); });
    } else { useNative = false; go(null); }
  };
  Scanner.prototype.stop = function () {
    if (this.timer) clearInterval(this.timer);
    if (this.stream) this.stream.getTracks().forEach(function (t) { t.stop(); });
    if (this.zx) { try { this.zx.reset(); } catch (e) { } }
    this.timer = this.stream = this.zx = null;
    this.box.classList.remove('live');
  };

  // Bottom sheet: [data-scan-into="FieldName"] fills that field.
  var sheet = $('#cz-scan');
  if (sheet) {
    var sMsg = $('.cz-scan-msg', sheet), cur = null, target = null;
    var say = function (k) { sMsg.textContent = sheet.getAttribute('data-t-' + k) || ''; };
    var close = function () { if (cur) cur.stop(); sheet.hidden = true; document.body.classList.remove('cz-noscroll'); };
    var done = function (code) {
      if (target) { target.value = code; target.dispatchEvent(new Event('input', { bubbles: true })); target.dispatchEvent(new Event('change', { bubbles: true })); }
      close();
    };
    $$('[data-scan-into]').forEach(function (b) {
      b.addEventListener('click', function () {
        var n = b.getAttribute('data-scan-into');
        target = document.getElementById(n) || $('[name="' + n + '"]');
        sheet.hidden = false; document.body.classList.add('cz-noscroll');
        cur = new Scanner($('.cz-cam', sheet), done, { msg: say });
        cur.start();
      });
    });
    $$('[data-scan-close]', sheet).forEach(function (b) { b.addEventListener('click', close); });
    var mf = $('.cz-manual', sheet);
    mf.addEventListener('submit', function () { var i = $('input', mf); if (i.value.trim()) done(i.value.trim()); i.value = ''; });
  }

  // Scan page: find a product, or count stock (+1 per scan).
  var sp = $('#cz-scanpage');
  if (sp) {
    var T = function (k) { return sp.getAttribute('data-t-' + k) || ''; };
    var mode = sp.getAttribute('data-mode');
    var out = $('#cz-result'), counted = $('#cz-counted'), smsg = $('.cz-scan-msg', sp);
    var stockText = function (r) { return r.tracked && r.stock != null ? fmt(T('stock'), r.stock) : T('always'); };
    var card = function (r, withCount) {
      return '<div class="ez-card cz-hit" data-id="' + r.id + '" data-combo="' + (r.comboId || 0) + '">' +
        (r.thumb ? '<img src="' + esc(r.thumb) + '" alt="" class="ez-thumb" />' : '<span class="ez-thumb"></span>') +
        '<span class="cz-hit-n"><b>' + esc(r.name) + '</b>' + (r.variant ? '<small>' + esc(r.variant) + '</small>' : '') +
        '<span class="ez-pill ' + (r.tracked && r.stock <= 0 ? 'warn' : 'ok') + ' cz-hit-s">' + esc(stockText(r)) + '</span></span>' +
        '<span class="cz-hit-b">' + (withCount ? '' : '<a class="ez-btn sm ghost" href="/easy/products/' + r.id + (r.hasVariants ? '/variants#grid' : '') + '">' + esc(T('open')) + '</a>') +
        '<span class="cz-pm"><button type="button" class="cz-dec" data-d="-1">&minus;</button><button type="button" class="cz-inc" data-d="1">+</button></span></span></div>';
    };
    var bindPm = function (el) {
      $$('[data-d]', el).forEach(function (b) {
        b.addEventListener('click', function () {
          post('/easy/catalog/count', { productId: el.getAttribute('data-id'), comboId: el.getAttribute('data-combo'), delta: b.getAttribute('data-d') }).then(function (r) {
            if (r.found) { var s = $('.cz-hit-s', el); s.textContent = stockText(r); s.className = 'ez-pill ' + (r.tracked && r.stock <= 0 ? 'warn' : 'ok') + ' cz-hit-s'; }
          });
        });
      });
    };
    var pickVariant = function (r, code) {
      out.innerHTML = '<div class="ez-card ez-pad"><b>' + esc(r.name) + '</b><div class="ez-muted">' + esc(T('pickvar')) + '</div><div class="cz-varpick">' +
        r.variants.map(function (v) { return '<button type="button" class="ez-btn soft sm" data-c="' + v.comboId + '">' + esc(v.label) + ' (' + v.stock + ')</button>'; }).join('') + '</div></div>';
      $$('[data-c]', out).forEach(function (b) {
        b.addEventListener('click', function () {
          // remember the code on that variant, so next time the scan finds it directly
          post('/easy/catalog/setcode', { code: code, productId: r.id, comboId: b.getAttribute('data-c') }).catch(function () { });
          post('/easy/catalog/count', { comboId: b.getAttribute('data-c'), delta: mode === 'count' ? 1 : 0 }).then(show);
        });
      });
    };
    var addCounted = function (r) {
      if (!counted) return;
      var empty = $('.ez-empty', counted); if (empty) empty.remove();
      var key = r.id + ':' + (r.comboId || 0), old = $('[data-key="' + key + '"]', counted);
      if (old) old.remove();
      var wrap = document.createElement('div'); wrap.setAttribute('data-key', key); wrap.innerHTML = card(r, true);
      counted.insertBefore(wrap, counted.firstChild);
      bindPm(wrap.firstChild);
    };
    var show = function (r) {
      if (!r.found) return;
      if (mode === 'count') { out.innerHTML = ''; addCounted(r); return; }
      out.innerHTML = card(r, false); bindPm(out.firstChild);
    };
    var notFound = function (code) {
      out.innerHTML = '<div class="ez-card ez-pad"><b>' + esc(fmt(T('notfound'), code)) + '</b>' +
        '<a class="ez-btn pri block" style="margin-top:10px" href="/easy/products/new?barcode=' + encodeURIComponent(code) + '">' + esc(T('new')) + '</a>' +
        '<div class="ez-muted" style="margin:12px 0 6px">' + esc(T('attach')) + '</div>' +
        '<input type="search" class="cz-attach-q" placeholder="' + esc(T('search')) + '" /><div class="cz-attach-list"></div></div>';
      var q = $('.cz-attach-q', out), list = $('.cz-attach-list', out), tm = null;
      q.addEventListener('input', function () {
        clearTimeout(tm);
        tm = setTimeout(function () {
          getJson('/easy/catalog/search.json?q=' + encodeURIComponent(q.value)).then(function (rows) {
            list.innerHTML = rows.map(function (x) { return '<button type="button" class="cz-attach-row" data-id="' + x.id + '" data-c="' + x.comboId + '">' + esc(x.name) + (x.variant ? ' · ' + esc(x.variant) : '') + '</button>'; }).join('');
            $$('.cz-attach-row', list).forEach(function (b) {
              b.addEventListener('click', function () {
                post('/easy/catalog/setcode', { code: code, productId: b.getAttribute('data-id'), comboId: b.getAttribute('data-c') }).then(function (r) {
                  if (r.ok) { smsg.textContent = T('attached'); handle(code); } else if (r.taken) { smsg.textContent = fmt(T('taken'), r.taken); }
                });
              });
            });
          });
        }, 250);
      });
    };
    var handle = function (code) {
      smsg.textContent = code;
      var p = mode === 'count' ? post('/easy/catalog/count', { code: code, delta: 1 }) : getJson('/easy/catalog/find.json?code=' + encodeURIComponent(code));
      p.then(function (r) {
        if (!r.found) return notFound(code);
        if (r.needVariant) return pickVariant(r, code);
        if (mode !== 'count' && r.hasVariants && !r.comboId) {
          // a product-level code on a product with sizes: show its sizes to pick from
          return post('/easy/catalog/count', { productId: r.id, delta: 0 }).then(function (x) { if (x.needVariant) pickVariant(x, code); else show(r); });
        }
        show(r);
      }).catch(function () { smsg.textContent = T('nocam'); });
    };
    var sc = new Scanner($('.cz-cam', sp), handle, { continuous: true, repeatMs: mode === 'count' ? 1500 : 4000, msg: function (k) { smsg.textContent = T(k); } });
    var startBtn = $('.cz-cam-start', sp);
    startBtn.addEventListener('click', function () { startBtn.hidden = true; sc.start(); });
    var mf2 = $('.cz-manual', sp);
    mf2.addEventListener('submit', function () { var i = $('input', mf2); if (i.value.trim()) handle(i.value.trim()); i.value = ''; });
    window.addEventListener('pagehide', function () { sc.stop(); });
  }

  // ================================================================== many photos -> drafts
  var up = $('#cz-up');
  if (up) {
    var prog = $('.cz-prog', up), bar = $('.cz-prog i', up), umsg = $('.cz-up-msg', up);
    var run = function (files) {
      files = Array.prototype.slice.call(files || []).filter(function (f) { return /^image\//.test(f.type); });
      if (!files.length) return;
      var one = ($('input[name=ph_mode]:checked', up) || {}).value === 'one';
      var draftId = 0, i = 0, ok = 0;
      prog.hidden = false;
      var next = function () {
        if (i >= files.length) {
          umsg.textContent = fmt(up.getAttribute('data-t-done'), ok);
          setTimeout(function () { location.href = '/easy/photos'; }, 400);
          return;
        }
        var f = files[i++];
        umsg.textContent = fmt(up.getAttribute('data-t-up'), i, files.length);
        bar.style.width = Math.round((i - 1) / files.length * 100) + '%';
        shrink(f, 1600, function (sf) {
          var fd = new FormData(); fd.append('photo', sf, sf.name || 'photo.jpg'); fd.append('name', f.name || '');
          if (one && draftId) fd.append('draftId', draftId);
          post('/easy/photos/add', fd).then(function (r) { if (r.ok) { ok++; if (one) draftId = r.id; } next(); })
            .catch(function () { umsg.textContent = up.getAttribute('data-t-fail'); next(); });
        });
      };
      next();
    };
    $('#cz-up-files').addEventListener('change', function (e) { run(e.target.files); });
    $('#cz-up-cam').addEventListener('change', function (e) { run(e.target.files); });
  }

  // Drafts: "already in the shop?" check when the name changes, and AI fill from the photo.
  var drafts = $('#cz-drafts');
  var matchCheck = function (input, except, box) {
    var tm = null;
    input.addEventListener('input', function () {
      clearTimeout(tm);
      tm = setTimeout(function () {
        if (input.value.trim().length < 3) { box.hidden = true; return; }
        getJson('/easy/catalog/match.json?name=' + encodeURIComponent(input.value) + '&except=' + except).then(function (r) {
          box.hidden = !r.found;
          if (!r.found) return;
          var cb = $('input[type=checkbox]', box), sp2 = $('span', box) || box;
          if (cb) { cb.value = r.id; cb.checked = true; }
          sp2.innerHTML = fmt(sp2.getAttribute('data-t') || box.getAttribute('data-t'), esc(r.name), r.stock == null ? '-' : r.stock) +
            (cb ? '' : ' <a href="/easy/products/' + r.id + '">&#8250;</a>');
        }).catch(function () { });
      }, 400);
    });
  };
  if (drafts) {
    $$('.cz-draft', drafts).forEach(function (d) {
      matchCheck($('.cz-name', d), d.getAttribute('data-id'), $('.cz-merge', d));
    });
  }
  var aiAll = $('#cz-ai-all');
  if (aiAll) {
    var amsg = $('.ez-ai-msg', aiAll), info = null;
    getJson(aiAll.getAttribute('data-info')).then(function (r) {
      info = r;
      if (!r.configured || !r.ok) { aiAll.remove(); $$('.cz-ai1').forEach(function (b) { b.remove(); }); return; }
      var n = $$('.cz-draft').length;
      amsg.textContent = fmt(aiAll.getAttribute('data-t-cost'), r.photoCredits * n, r.balance);
      if (r.balance < r.photoCredits) { $('button', aiAll).disabled = true; amsg.textContent = aiAll.getAttribute('data-t-low'); }
    }).catch(function () { aiAll.remove(); $$('.cz-ai1').forEach(function (b) { b.remove(); }); });
    var fillOne = function (d) {
      var src = d.getAttribute('data-photo');
      if (!src) return Promise.resolve(false);
      var name = $('.cz-name', d);
      return fetch(src, { credentials: 'same-origin' }).then(function (r) { return r.blob(); }).then(function (blob) {
        var fd = new FormData(); fd.append('photo', blob, 'photo.jpg'); fd.append('hint', name.value || '');
        return fetch(aiAll.getAttribute('data-photo'), { method: 'POST', body: fd, credentials: 'same-origin' });
      }).then(function (r) { if (!r.ok) throw r; return r.json(); }).then(function (r) {
        var x = r.draft || {};
        if (x.title_en) { name.value = x.title_en; name.dispatchEvent(new Event('input')); }
        if (x.short_desc_en) { $('.cz-desc', d).value = x.short_desc_en; $('.cz-desc-show', d).textContent = x.short_desc_en; }
        if (x.title_hi) $('.cz-namehi', d).value = x.title_hi;
        if (x.short_desc_hi) $('.cz-deschi', d).value = x.short_desc_hi;
        if (x.tags && x.tags.join) $('.cz-tags', d).value = x.tags.join(',');
        var price = $('input[name^="price_"]', d);
        if (x.price_suggestion_inr && price && !price.value) price.placeholder = '~ ' + x.price_suggestion_inr.min + ' - ' + x.price_suggestion_inr.max;
        var sel = $('select', d);
        if (x.category_suggestion && sel) {
          var want = x.category_suggestion.split('>').pop().trim().toLowerCase();
          $$('option', sel).forEach(function (o) { if (o.textContent.trim().toLowerCase() === want) sel.value = o.value; });
        }
        d.classList.add('cz-ai-done');
        return true;
      });
    };
    $('button', aiAll).addEventListener('click', function () {
      var list = $$('.cz-draft').filter(function (d) { return !d.classList.contains('cz-ai-done'); }), i = 0, b = this;
      b.disabled = true;
      var next = function () {
        if (i >= list.length) { amsg.textContent = aiAll.getAttribute('data-t-done'); return; }
        amsg.textContent = fmt(aiAll.getAttribute('data-t-working'), i + 1, list.length);
        fillOne(list[i++]).then(next).catch(function () { amsg.textContent = aiAll.getAttribute('data-t-failed'); next(); });
      };
      next();
    });
    $$('.cz-ai1').forEach(function (b) {
      b.addEventListener('click', function () {
        var d = b.closest('.cz-draft'); b.disabled = true;
        amsg.textContent = fmt(aiAll.getAttribute('data-t-working'), 1, 1);
        fillOne(d).then(function () { amsg.textContent = aiAll.getAttribute('data-t-done'); }).catch(function () { amsg.textContent = aiAll.getAttribute('data-t-failed'); b.disabled = false; });
      });
    });
  }

  // ================================================================== import
  var impFile = $('#cz-imp-file');
  if (impFile) {
    var fi = $('input[type=file]', impFile);
    fi.addEventListener('change', function () {
      var lbl = $('.ez-photo-cta span', impFile);
      if (fi.files[0] && lbl) lbl.textContent = fi.files[0].name;
      impFile.querySelector('.ez-photo').classList.add('has');
    });
  }
  var apply = $('#cz-apply');
  if (apply) {
    $$('input[name=stockMode]', apply).forEach(function (r) {
      r.addEventListener('change', function () {
        $$('.cz-stockchg', apply).forEach(function (s) { s.textContent = s.getAttribute('data-' + r.value); });
      });
    });
  }

  // ================================================================== products: select many
  var selbar = $('#cz-selbar');
  if (selbar) {
    var boxes = $$('input[name=ids][form=cz-sel]'), all = $('#cz-selall');
    var upd = function () {
      var n = boxes.filter(function (b) { return b.checked; }).length;
      $('span', selbar).textContent = fmt(selbar.getAttribute('data-t'), n);
      $('button', selbar).disabled = n === 0;
    };
    boxes.forEach(function (b) { b.addEventListener('change', upd); });
    if (all) all.addEventListener('change', function () { boxes.forEach(function (b) { b.checked = all.checked; }); upd(); });
    upd();
  }

  // ================================================================== bulk edit
  var bulk = $('#cz-bulk');
  if (bulk) {
    var showWhat = function () {
      var w = ($('input[name=what]:checked', bulk) || {}).value;
      $$('.cz-what', bulk).forEach(function (s) { s.hidden = s.getAttribute('data-what') !== w; });
      bulk.setAttribute('data-confirm', w === 'delete' ? (($('.cz-what[data-what=delete]', bulk) || {}).textContent || '').trim() : '');
      if (w !== 'delete') bulk.removeAttribute('data-confirm');
    };
    $$('input[name=what]', bulk).forEach(function (r) { r.addEventListener('change', showWhat); });
    showWhat();
  }

  // ================================================================== product form: draft kept on the phone, duplicate hint, AI extras
  var pf = $('#ez-product');
  if (pf) {
    var key = pf.getAttribute('data-draft'), fields = $$('input[type=text], input[type=number], textarea, select, input[type=radio]', pf)
      .filter(function (f) { return f.name && f.name !== '__RequestVerificationToken' && f.name !== 'Id'; });
    var read = function () { var o = {}; fields.forEach(function (f) { if (f.type === 'radio') { if (f.checked) o[f.name] = f.value; } else o[f.name] = f.value; }); return o; };
    var write = function (o) {
      fields.forEach(function (f) {
        if (!(f.name in o)) return;
        if (f.type === 'radio') f.checked = f.value === o[f.name]; else f.value = o[f.name];
        f.dispatchEvent(new Event('change', { bubbles: true }));
      });
    };
    var initial = JSON.stringify(read()), saved = null;
    try { saved = JSON.parse(localStorage.getItem(key) || 'null'); } catch (e) { }
    var hasErrors = !!$('.ez-errors') || !!$('.cz-dup');
    var justSaved = !!$('.ez-flash.ok');
    if (justSaved || hasErrors) { try { localStorage.removeItem(key); } catch (e) { } saved = null; }
    if (saved && saved.at && Date.now() - saved.at < 3 * 864e5 && JSON.stringify(saved.v) !== initial) {
      var bar2 = document.createElement('div');
      bar2.className = 'ez-flash info cz-restore';
      bar2.innerHTML = '<span>' + esc(pf.getAttribute('data-t-restore')) + '</span> <button type="button" class="ez-btn sm soft">' + esc(pf.getAttribute('data-t-restore-btn')) + '</button>';
      pf.parentNode.insertBefore(bar2, pf);
      $('button', bar2).addEventListener('click', function () { write(saved.v); bar2.remove(); });
    }
    var tm2 = null;
    var store = function () {
      clearTimeout(tm2);
      tm2 = setTimeout(function () {
        var v = read();
        try { if (JSON.stringify(v) !== initial) localStorage.setItem(key, JSON.stringify({ at: Date.now(), v: v })); } catch (e) { }
      }, 500);
    };
    pf.addEventListener('input', store);
    pf.addEventListener('change', store);
    pf.addEventListener('submit', function () { try { localStorage.removeItem(key); } catch (e) { } });

    // "Already in your shop?" while typing the name of a NEW product.
    var nameIn = $('#Name', pf), mbox = $('.cz-match', pf);
    if (nameIn && mbox && pf.getAttribute('data-id') === '0') {
      mbox.setAttribute('data-t', pf.getAttribute('data-t-match'));
      matchCheck(nameIn, 0, mbox);
    }

    // Extras from the AI photo fill (easy.js fires the event): category, tags, HSN, GST slab.
    document.addEventListener('ez-ai-draft', function (e) {
      var d = e.detail || {};
      var cat = $('#CategoryId', pf);
      if (d.category_suggestion && cat && cat.value === '0') {
        var want = d.category_suggestion.split('>').pop().trim();
        var hit = $$('option', cat).filter(function (o) { return o.textContent.trim().toLowerCase() === want.toLowerCase(); })[0];
        if (hit) cat.value = hit.value; else { var nc = $('input[name=NewCategory]', pf); if (nc && !nc.value) nc.value = want; }
      }
      var tags = $('#Tags', pf); if (tags && d.tags && d.tags.join && !tags.value) tags.value = d.tags.join(', ');
      var hsn = $('#Hsn', pf); if (hsn && d.hsn_guess && !hsn.value) hsn.value = d.hsn_guess;
      var gst = $('#TaxCategoryId', pf);
      if (gst && d.gst_rate_guess != null) {
        var rate = String(d.gst_rate_guess).replace(/\.0+$/, '');
        var o2 = $$('option', gst).filter(function (o) { return new RegExp('(^|[^\\d.])' + rate.replace('.', '\\.') + '\\s*%').test(o.textContent); })[0];
        if (o2) gst.value = o2.value;
      }
      var det = $('details.ez-more', pf); if (det) det.open = true;
    });
  }
})();
