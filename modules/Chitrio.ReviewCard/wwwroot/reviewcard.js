/* Chitrio Store - Google review card renderer (AGPL-3.0, part of Chitrio Store).
   Draws the counter card (A6/A5), the table tent (A5, folds into two panels) and the WhatsApp image (1080x1080)
   on a canvas, from the data the server puts on the page. The QR is the server's QR path (Smartstore barcode encoder).
   Runs only in the shop owner's browser; nothing is uploaded or sent anywhere. */
(function () {
    "use strict";

    var C = { ink: "#3a1d10", ink2: "#5a2a14", primary: "#d4600a", cream: "#fff6ec", border: "#f1e2d2", muted: "#76695f", white: "#ffffff" };
    var FONT = "Mukta, 'Noto Sans Devanagari', 'DM Sans', system-ui, 'Segoe UI', Roboto, Arial, sans-serif";

    // 300 dpi paper sizes
    var SIZES = {
        a6: { w: 1240, h: 1748 },
        a5: { w: 1748, h: 2480 },
        tent: { w: 1748, h: 2480 },
        wa: { w: 1080, h: 1080 },
        preview: { w: 620, h: 874 }
    };

    function deva(s) { return /[ऀ-ॿ]/.test(s || ""); }

    function texts(d) {
        var hasHi = !!(d.hi && d.hi.trim()), hasEn = !!(d.en && d.en.trim()) || !hasHi;
        var dv = deva(d.hi);
        return {
            hasHi: hasHi, hasEn: hasEn,
            scanHi: dv ? "फ़ोन कैमरा से स्कैन करें" : "Phone camera se scan karein",
            scanEn: "Scan with your phone camera",
            pill: "Review us on Google",
            noteHi: dv ? "अच्छा हो या ख़राब, हर सच्चा रिव्यू हमारी मदद करता है।" : "Achha ho ya kharab, har sachcha review hamari madad karta hai.",
            noteEn: "Good or bad, every honest review helps us.",
            tapHi: dv ? "या मैसेज में दिए लिंक पर टैप करें" : "Ya message mein diye link par tap karein",
            tapEn: "Or tap the link in the message"
        };
    }

    function font(px, weight) { return (weight || 400) + " " + Math.round(px) + "px " + FONT; }

    function wrap(ctx, text, maxW) {
        var words = String(text || "").split(/\s+/).filter(Boolean), lines = [], cur = "";
        for (var i = 0; i < words.length; i++) {
            var t = cur ? cur + " " + words[i] : words[i];
            if (ctx.measureText(t).width <= maxW || !cur) { cur = t; } else { lines.push(cur); cur = words[i]; }
        }
        if (cur) lines.push(cur);
        return lines;
    }

    // Largest size (max..min) at which the text fits in maxLines lines of maxW.
    function fit(ctx, text, maxW, maxLines, max, min, weight) {
        for (var px = max; px >= min; px -= Math.max(1, max / 40)) {
            ctx.font = font(px, weight);
            var lines = wrap(ctx, text, maxW);
            var widest = Math.max.apply(null, lines.map(function (l) { return ctx.measureText(l).width; }).concat([0]));
            if (lines.length <= maxLines && widest <= maxW) return { px: px, lines: lines, weight: weight };
        }
        ctx.font = font(min, weight);
        var ls = wrap(ctx, text, maxW).slice(0, maxLines);
        return { px: min, lines: ls, weight: weight };
    }

    function blockHeight(b, lh) { return b ? b.lines.length * b.px * (lh || 1.25) : 0; }

    function drawBlock(ctx, b, x, y, color, align, lh) {
        if (!b) return y;
        ctx.font = font(b.px, b.weight);
        ctx.fillStyle = color;
        ctx.textAlign = align || "center";
        ctx.textBaseline = "top";
        for (var i = 0; i < b.lines.length; i++) {
            ctx.fillText(b.lines[i], x, y + i * b.px * (lh || 1.25));
        }
        return y + blockHeight(b, lh);
    }

    function rrect(ctx, x, y, w, h, r) {
        ctx.beginPath();
        ctx.moveTo(x + r, y);
        ctx.arcTo(x + w, y, x + w, y + h, r);
        ctx.arcTo(x + w, y + h, x, y + h, r);
        ctx.arcTo(x, y + h, x, y, r);
        ctx.arcTo(x, y, x + w, y, r);
        ctx.closePath();
    }

    // White box with the QR and a 4-module quiet zone. size = outer box size.
    function drawQr(ctx, d, x, y, size) {
        ctx.save();
        rrect(ctx, x, y, size, size, size * 0.06);
        ctx.fillStyle = C.white; ctx.fill();
        ctx.lineWidth = Math.max(2, size * 0.012); ctx.strokeStyle = C.primary; ctx.stroke();
        if (d.qrPath && d.qrSize > 0 && window.Path2D) {
            var n = d.qrSize + 8, m = size / n;
            ctx.translate(x + 4 * m, y + 4 * m);
            ctx.scale(m, m);
            ctx.fillStyle = "#000";
            ctx.fill(new Path2D(d.qrPath));
        }
        ctx.restore();
    }

    function drawPill(ctx, text, cx, y, px, maxW) {
        ctx.font = font(px, 700);
        var w = Math.min(maxW, ctx.measureText(text).width + px * 1.6), h = px * 1.8;
        rrect(ctx, cx - w / 2, y, w, h, h / 2);
        ctx.fillStyle = C.primary; ctx.fill();
        ctx.fillStyle = C.white; ctx.textAlign = "center"; ctx.textBaseline = "middle";
        ctx.fillText(text, cx, y + h / 2 + px * 0.05);
        return y + h;
    }

    // Portrait card (A6, A5) and the square WhatsApp image.
    function portrait(ctx, d, W, H, opts) {
        var u = Math.min(W, H * 0.72) / 100, t = texts(d), pad = 7 * u, maxW = W - 2 * pad;
        ctx.fillStyle = C.cream; ctx.fillRect(0, 0, W, H);

        // top band with the shop name
        var shop = fit(ctx, d.shop || "", maxW, 2, 8.5 * u, 4.2 * u, 700);
        var bandH = Math.max(H * (opts.square ? 0.2 : 0.16), blockHeight(shop, 1.15) + 7 * u);
        ctx.fillStyle = C.ink; ctx.fillRect(0, 0, W, bandH);
        ctx.fillStyle = C.primary; ctx.fillRect(0, bandH, W, 1.1 * u);
        drawBlock(ctx, shop, W / 2, (bandH - blockHeight(shop, 1.15)) / 2 + shop.px * 0.08, C.white, "center", 1.15);

        // wording
        var hi = t.hasHi ? fit(ctx, d.hi, maxW, 2, 6.6 * u, 3.6 * u, 700) : null;
        var en = t.hasEn ? fit(ctx, d.en || "How was our service? Please review us on Google", maxW, 2, (t.hasHi ? 4.4 : 6) * u, 3 * u, t.hasHi ? 500 : 700) : null;
        var noteHi = t.hasHi ? fit(ctx, t.noteHi, maxW, 2, 3.3 * u, 2.2 * u, 400) : null;
        var noteEn = t.hasEn ? fit(ctx, t.noteEn, maxW, 2, 3.1 * u, 2.1 * u, 400) : null;
        var scan = fit(ctx, t.hasHi ? t.scanHi + "  |  " + t.scanEn : t.scanEn, maxW, 2, 3.2 * u, 2.2 * u, 500);
        var tap = opts.square ? fit(ctx, t.hasHi ? t.tapHi + "  |  " + t.tapEn : t.tapEn, maxW, 2, 3 * u, 2 * u, 500) : null;
        var pillPx = 4.2 * u, credit = 1.9 * u;

        var gap = 3.2 * u;
        var top = bandH + 1.1 * u + 5.5 * u;
        var textH = blockHeight(hi) + (hi && en ? 1.2 * u : 0) + blockHeight(en);
        var below = gap + pillPx * 1.8 + 1.8 * u + blockHeight(scan) + (tap ? 0.8 * u + blockHeight(tap) : 0);
        var foot = blockHeight(noteHi) + blockHeight(noteEn) + credit * 1.4 + 4 * u;
        var avail = H - top - textH - gap - below - foot - 3 * u;
        var q = Math.max(18 * u, Math.min(avail, W * (opts.square ? 0.36 : 0.62)));

        var y = top;
        y = drawBlock(ctx, hi, W / 2, y, C.ink);
        if (hi && en) y += 1.2 * u;
        y = drawBlock(ctx, en, W / 2, y, C.ink2);
        // centre the QR group in the space that is left
        var spare = Math.max(0, avail - q);
        y += gap + spare * 0.45;
        drawQr(ctx, d, (W - q) / 2, y, q);
        y += q + gap;
        y = drawPill(ctx, t.pill, W / 2, y, pillPx, maxW) + 1.8 * u;
        y = drawBlock(ctx, scan, W / 2, y, C.ink2);
        if (tap) y = drawBlock(ctx, tap, W / 2, y + 0.8 * u, C.ink2);

        // honest-review note + small credit at the bottom
        var fy = H - 3 * u - credit * 1.4 - blockHeight(noteEn) - blockHeight(noteHi);
        fy = drawBlock(ctx, noteHi, W / 2, fy, C.muted);
        fy = drawBlock(ctx, noteEn, W / 2, fy, C.muted);
        ctx.font = font(credit, 400); ctx.fillStyle = "#b9a898"; ctx.textAlign = "center"; ctx.textBaseline = "top";
        ctx.fillText("Card made with Chitrio Store", W / 2, H - 2.6 * u - credit);
    }

    // Landscape panel (one face of the table tent): QR left, words right.
    function landscape(ctx, d, W, H) {
        var u = H / 100, t = texts(d), pad = 7 * u;
        ctx.fillStyle = C.cream; ctx.fillRect(0, 0, W, H);
        ctx.fillStyle = C.ink; ctx.fillRect(0, 0, W, 4 * u);
        ctx.fillStyle = C.primary; ctx.fillRect(0, 4 * u, W, 1.2 * u);

        var q = Math.min(H - 2 * pad - 8 * u, W * 0.42);
        var qx = pad, qy = 5.2 * u + (H - 5.2 * u - q) / 2;
        drawQr(ctx, d, qx, qy, q);

        var x0 = qx + q + pad, maxW = W - x0 - pad, cx = x0 + maxW / 2;
        var shop = fit(ctx, d.shop || "", maxW, 2, 11 * u, 5.5 * u, 700);
        var hi = t.hasHi ? fit(ctx, d.hi, maxW, 2, 8 * u, 4.5 * u, 700) : null;
        var en = t.hasEn ? fit(ctx, d.en || "How was our service? Please review us on Google", maxW, 2, (t.hasHi ? 5.4 : 7.5) * u, 3.8 * u, t.hasHi ? 500 : 700) : null;
        var scan = fit(ctx, t.hasHi ? t.scanHi : t.scanEn, maxW, 1, 4.2 * u, 3 * u, 500);
        var note = fit(ctx, t.hasHi ? t.noteHi : t.noteEn, maxW, 2, 3.8 * u, 2.8 * u, 400);
        var pillPx = 5 * u;
        var total = blockHeight(shop, 1.15) + 3 * u + blockHeight(hi) + (hi && en ? 1.5 * u : 0) + blockHeight(en) + 4 * u + pillPx * 1.8 + 2 * u + blockHeight(scan) + 3 * u + blockHeight(note);
        var y = 5.2 * u + Math.max(2 * u, (H - 5.2 * u - total) / 2);
        y = drawBlock(ctx, shop, cx, y, C.ink, "center", 1.15) + 3 * u;
        y = drawBlock(ctx, hi, cx, y, C.ink);
        if (hi && en) y += 1.5 * u;
        y = drawBlock(ctx, en, cx, y, C.ink2) + 4 * u;
        y = drawPill(ctx, t.pill, cx, y, pillPx, maxW) + 2 * u;
        y = drawBlock(ctx, scan, cx, y, C.ink2) + 3 * u;
        drawBlock(ctx, note, cx, y, C.muted);
    }

    // A5 sheet = two landscape panels; the top one upside down so the sheet folds into a standing tent.
    function tent(ctx, d, W, H) {
        var half = H / 2;
        ctx.fillStyle = C.white; ctx.fillRect(0, 0, W, H);
        ctx.save();
        ctx.translate(W, half); ctx.rotate(Math.PI);
        landscape(ctx, d, W, half);
        ctx.restore();
        ctx.save();
        ctx.translate(0, half);
        landscape(ctx, d, W, half);
        ctx.restore();
        ctx.save();
        ctx.setLineDash([18, 14]); ctx.lineWidth = 3; ctx.strokeStyle = "#b9a898";
        ctx.beginPath(); ctx.moveTo(0, half); ctx.lineTo(W, half); ctx.stroke();
        ctx.restore();
    }

    function draw(canvas, d, kind) {
        var s = SIZES[kind] || SIZES.a6;
        canvas.width = s.w; canvas.height = s.h;
        var ctx = canvas.getContext("2d");
        if (kind === "tent") tent(ctx, d, s.w, s.h);
        else portrait(ctx, d, s.w, s.h, { square: kind === "wa" });
        return canvas;
    }

    var fontsReady = null;
    function ready() {
        if (fontsReady) return fontsReady;
        var p = Promise.resolve();
        try {
            if (document.fonts && document.fonts.load) {
                p = Promise.all([
                    document.fonts.load("700 40px Mukta", "Shop आपको"),
                    document.fonts.load("500 40px Mukta", "Shop आपको"),
                    document.fonts.load("400 40px Mukta", "Shop आपको")
                ]).catch(function () { });
            }
        } catch (e) { }
        // never wait more than 3 s for fonts: the system font is fine too
        fontsReady = Promise.race([p, new Promise(function (r) { setTimeout(r, 3000); })]);
        return fontsReady;
    }

    function render(d, kind) {
        return ready().then(function () { return draw(document.createElement("canvas"), d, kind); });
    }

    function safeName(s) { return String(s || "shop").replace(/[^A-Za-z0-9]+/g, "-").replace(/^-+|-+$/g, "").toLowerCase() || "shop"; }

    function download(d, kind) {
        return render(d, kind).then(function (canvas) {
            return new Promise(function (resolve) {
                var name = safeName(d.shop) + "-google-review-" + (kind === "wa" ? "whatsapp" : kind) + ".png";
                var done = function (href, revoke) {
                    var a = document.createElement("a");
                    a.href = href; a.download = name; document.body.appendChild(a); a.click();
                    setTimeout(function () { a.remove(); if (revoke) URL.revokeObjectURL(href); resolve(name); }, 1500);
                };
                if (canvas.toBlob) canvas.toBlob(function (b) { done(URL.createObjectURL(b), true); }, "image/png");
                else done(canvas.toDataURL("image/png"), false);
            });
        });
    }

    function copy(text, btn) {
        var ok = function () {
            if (!btn) return;
            var old = btn.getAttribute("data-label") || btn.textContent;
            btn.setAttribute("data-label", old);
            btn.textContent = btn.getAttribute("data-done") || "Copied";
            setTimeout(function () { btn.textContent = old; }, 1800);
        };
        if (navigator.clipboard && window.isSecureContext) {
            navigator.clipboard.writeText(text).then(ok, function () { legacy(); });
        } else legacy();
        function legacy() {
            var ta = document.createElement("textarea");
            ta.value = text; ta.style.position = "fixed"; ta.style.opacity = "0";
            document.body.appendChild(ta); ta.select();
            try { document.execCommand("copy"); ok(); } catch (e) { }
            ta.remove();
        }
    }

    window.ChitrioReviewCard = { draw: draw, render: render, download: download, copy: copy, ready: ready, sizes: SIZES };
})();
