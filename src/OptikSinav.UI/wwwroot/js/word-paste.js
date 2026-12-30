// Word'den (veya başka bir programdan) kopyalanan içeriği sade bir yapıya çevirir: paragraflar, tablolar, resimler.
// Biçimden yalnızca sınav kâğıdında gerekenler kalır: kalın, italik, altı çizili, üst/alt simge. Renk, basılmak için değil,
// doğru şıkkın renkle belirtildiğini anlamak için tutulur. Kopyalanan HTML hiçbir zaman olduğu gibi sayfaya konmaz.
// Aynı kod kutunun kendi içeriğini de okur (word-paper.js).
window.WordPaste = (() => {
    "use strict";

    const SKIP = new Set(["script", "style", "title", "meta", "link", "xml", "head", "noscript", "template", "object", "iframe", "input", "select", "button"]);
    const BLOCK = new Set(["p", "div", "li", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "dl", "dt", "dd", "blockquote", "section", "article",
        "header", "footer", "main", "pre", "figure", "figcaption", "address", "hr", "form", "fieldset", "center", "body"]);
    const MM = 25.4 / 96;

    // "Symbol" yazı tipinde harfler başka işaretlerdir (a → α). Word bunları harf olarak kopyalar.
    const SYMBOLS = (() => {
        const map = {};
        const add = (from, to) => [...from].forEach((c, i) => { map[c] = [...to][i]; });
        add("abgdezhqiklmnxoprstufcywVJjv", "αβγδεζηθικλμνξοπρστυφχψως\u03D1\u03D5\u03D6");
        add("ABGDEZHQIKLMNXOPRSTUFCYW", "ΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩ");
        add("\"$'@\\^`-*", "∀∃∋≅∴⊥‾−∗");
        add("\u00A2\u00A3\u00A4\u00A5\u00A6\u00AB\u00AC\u00AD\u00AE\u00AF\u00B0\u00B1\u00B2\u00B3\u00B4\u00B5\u00B6\u00B7\u00B8\u00B9\u00BA\u00BB\u00BC", "′≤⁄∞ƒ↔←↑→↓°±″≥×∝∂•÷≠≡≈…");
        add("\u00C5\u00C6\u00C7\u00C8\u00C9\u00CA\u00CB\u00CC\u00CD\u00CE\u00CF\u00D0\u00D1\u00D5\u00D6\u00D7\u00D8\u00D9\u00DA\u00DB\u00DC\u00DD\u00DE\u00DF\u00E1\u00E5\u00F1\u00F2",
            "⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇∏√⋅¬∧∨⇔⇐⇑⇒⇓〈∑〉∫");
        return map;
    })();
    // Aynı işaretler bazen özel kullanım alanındaki karşılıklarıyla gelir (U+F061 = "a").
    const symbols = text => [...text].map(c => {
        const code = c.charCodeAt(0), plain = code >= 0xF020 && code <= 0xF0FF ? String.fromCharCode(code - 0xF000) : c;
        return SYMBOLS[plain] || plain;
    }).join("");

    const probe = document.createElement("span");
    /** Siyah, gri ve beyaz dışındaki renk: "rgb(...)" veya ad. */
    function colorful(value) {
        const text = (value || "").trim().toLowerCase();
        if (!text || /^(windowtext|auto|inherit|initial|transparent|none|currentcolor|black|white|var\()/.test(text)) return false;
        probe.style.color = "";
        probe.style.color = text;
        if (!probe.style.color) return false;
        const named = { yellow: 1, red: 1, green: 1, blue: 1, lime: 1, aqua: 1, cyan: 1, fuchsia: 1, magenta: 1, orange: 1, purple: 1, navy: 1, teal: 1, maroon: 1, olive: 1 };
        const rgb = probe.style.color.match(/[\d.]+/g);
        if (!rgb) return named[probe.style.color] === 1;
        const [r, g, b, a] = rgb.map(Number);
        return a !== 0 && Math.max(r, g, b) - Math.min(r, g, b) > 60;
    }

    const rule = (css, name) => (css.match(new RegExp(`(?:^|;)\\s*${name}\\s*:\\s*([^;]+)`)) || [])[1]?.trim();

    function styleOf(el, tag, css, parent) {
        const s = { ...parent };
        if (tag === "b" || tag === "strong") s.b = true;
        if (tag === "i" || tag === "em") s.i = true;
        if (tag === "u" || tag === "ins") s.u = true;
        if (tag === "sup" || tag === "sub") s.s = tag;
        if (tag === "pre") s.pre = true;
        if (tag === "mark" || el.classList.contains("wp-mark") || tag === "font" && colorful(el.getAttribute("color"))) s.m = true;
        if (tag === "font" && /symbol/i.test(el.getAttribute("face") || "")) s.symbol = true;
        if (!css) return s;

        const weight = rule(css, "font-weight");
        if (weight) s.b = /^(bold|bolder|[6-9]00)/.test(weight);
        const italic = rule(css, "font-style");
        if (italic) s.i = /^(italic|oblique)/.test(italic);
        if (/underline/.test(rule(css, "text-decoration(?:-line)?") || "")) s.u = true;
        const raise = rule(css, "vertical-align");
        if (raise === "super" || raise === "sub") s.s = raise === "super" ? "sup" : "sub";
        const color = rule(css, "color");
        if (color) s.m = colorful(color);
        if (colorful((rule(css, "background-color") || rule(css, "background") || "").split(" ")[0]) || colorful(rule(css, "mso-highlight"))) s.m = true;
        const font = rule(css, "font-family");
        if (font) s.symbol = /^["']?symbol\b/.test(font);
        if (/^pre/.test(rule(css, "white-space") || "")) s.pre = true;
        return s;
    }

    function roman(n) {
        return [[1000, "M"], [900, "CM"], [500, "D"], [400, "CD"], [100, "C"], [90, "XC"], [50, "L"], [40, "XL"], [10, "X"], [9, "IX"], [5, "V"], [4, "IV"], [1, "I"]]
            .reduce((text, [value, sign]) => { while (n >= value) { text += sign; n -= value; } return text; }, "");
    }

    /** Listelerde numara yazının içinde değildir (<ol><li>); basılı görünen numara yeniden yazılır. */
    function labelOf(li) {
        const list = li.parentElement;
        if (!list || list.localName !== "ol") return "• ";
        let n = (parseInt(list.getAttribute("start"), 10) || 1) - 1;
        for (const item of list.children) {
            if (item.localName !== "li") continue;
            n = parseInt(item.getAttribute("value"), 10) || n + 1;
            if (item === li) break;
        }
        const css = `${list.getAttribute("style") || ""};${li.getAttribute("style") || ""}`.toLowerCase();
        const type = rule(css, "list-style-type") || { a: "lower-alpha", A: "upper-alpha", i: "lower-roman", I: "upper-roman" }[li.getAttribute("type") || list.getAttribute("type")] || "decimal";
        const letters = /alpha|latin/.test(type), text = letters ? String.fromCharCode(64 + ((n - 1) % 26) + 1) : /roman/.test(type) ? roman(n) : String(n);
        const shown = /^lower/.test(type) ? text.toLowerCase() : text;
        const pattern = li.getAttribute("data-leveltext"); // Word'ün web sürümü: "%1)"
        return (pattern && /%\d/.test(pattern) ? pattern.replace(/%\d/g, shown) : shown + (letters ? ")" : ".")) + " ";
    }

    const pixels = (el, name) => {
        const css = rule((el.getAttribute("style") || "").toLowerCase(), name), value = parseFloat(css);
        if (value > 0) return /pt$/.test(css) ? value * 96 / 72 : /cm$/.test(css) ? value / MM * 10 : /mm$/.test(css) ? value / MM : /in$/.test(css) ? value * 96 : /px$/.test(css) ? value : 0;
        return parseFloat(el.getAttribute(name)) || 0;
    };

    /**
     * Bir düğümün içeriğini bloklara çevirir. Dosyası henüz sunucuda olmayan resimler `pictures` listesine eklenir ve metinde
     * { pic } parçası olarak durur (yüklenince img dolar).
     */
    function toBlocks(top, pictures = [], ownImage = () => null) {
        const blocks = [];
        let runs = null, label = null;

        const flush = () => { if (runs) blocks.push({ runs }); runs = null; };
        function open() {
            if (runs) return;
            runs = [];
            if (label) { runs.push({ t: label }); label = null; }
        }
        function put(text, style) {
            open();
            const run = { t: text };
            for (const key of ["b", "i", "u", "m"]) if (style[key]) run[key] = true;
            if (style.s) run.s = style.s;
            const last = runs[runs.length - 1];
            if (last && !last.img && !last.pic && ["b", "i", "u", "m", "s"].every(k => last[k] === run[k])) last.t += text; else runs.push(run);
        }
        function addText(data, style) {
            let text = style.symbol ? symbols(data) : data;
            if (style.pre) {
                text.split(/\r?\n/).forEach((line, i) => { if (i) { open(); flush(); } if (line) put(line, style); });
                return;
            }
            text = text.replace(/[ \t\r\n\f]+/g, " ");
            const last = runs && runs[runs.length - 1];
            if (text[0] === " " && (!last || / $/.test(last.t || ""))) text = text.slice(1);
            if (text) put(text.replace(/\u00A0/g, " "), style);
        }

        function walk(node, style) {
            for (const child of node.childNodes)
                if (child.nodeType === 3) addText(child.data, style);
                else if (child.nodeType === 1) element(child, style);
        }

        function element(el, parent) {
            const tag = el.localName, css = (el.getAttribute("style") || "").toLowerCase();
            if (SKIP.has(tag) || /display\s*:\s*none|mso-hide\s*:\s*all|mso-element\s*:\s*(comment|footnote|endnote)-list|mso-special-character\s*:\s*(comment|footnote)/.test(css)) return;
            if (tag === "br") { if (runs) flush(); else blocks.push({ runs: [] }); return; }
            if (tag === "img") { addImage(el); return; }
            if (/mso-tab-count/.test(css)) { put("\t", parent); return; }
            const style = styleOf(el, tag, css, parent);
            if (/mso-list\s*:\s*ignore/.test(css)) { // Word'ün otomatik numarası: "3.     "
                const text = el.textContent.replace(/[\s\u00A0]+/g, " ").trim();
                put((/^\(?[\p{L}\d]/u.test(text) && !/^o$/.test(text) && !/wingdings|symbol/i.test(el.innerHTML) ? text : "•") + " ", style);
                return;
            }
            if (tag === "table") { addTable(el, style); return; }
            if (!BLOCK.has(tag)) { walk(el, style); return; }

            flush();
            const before = blocks.length;
            if (tag === "li") label = labelOf(el);
            walk(el, style);
            if (tag === "li") label = null;
            if (!runs && blocks.length === before && !/^(ul|ol|dl|body|hr)$/.test(tag)) blocks.push({ runs: [] }); // boş satır
            flush();
        }

        function addImage(el) {
            const own = ownImage(el);
            if (own) { open(); runs.push(own); return; }
            const src = el.getAttribute("src") || "";
            if (!src) return;
            const pic = { src, width: pixels(el, "width"), height: pixels(el, "height") };
            if (pic.width === 1 && pic.height === 1) return;
            pictures.push(pic);
            open();
            runs.push({ pic });
        }

        function addTable(table, style) {
            flush();
            const grid = [];
            [...table.rows].slice(0, 60).forEach((row, r) => {
                grid[r] = grid[r] || [];
                let c = 0;
                for (const cell of row.cells) {
                    while (grid[r][c]) c++;
                    const content = toBlocks(cell, pictures, ownImage, style).filter((b, i, all) => all.length === 1 || b.rows || b.runs.length);
                    for (let dr = 0; dr < Math.min(cell.rowSpan || 1, table.rows.length - r); dr++)
                        for (let dc = 0; dc < Math.min(cell.colSpan || 1, 12); dc++)
                            (grid[r + dr] = grid[r + dr] || [])[c + dc] = dr || dc ? [] : content;
                    c += Math.min(cell.colSpan || 1, 12);
                }
            });
            const rows = grid.map(row => Array.from(row, cell => cell || [])).filter(row => row.length);
            if (rows.length === 1 && rows[0].length === 1) blocks.push(...rows[0][0]); // yalnızca çerçeve
            else if (rows.length) blocks.push({ rows });
        }

        walk(top, arguments[3] || {});
        flush();
        return blocks;
    }

    const fromHtml = html => {
        const pictures = [], page = new DOMParser().parseFromString(html, "text/html"); // betik çalışmaz, resim indirilmez
        return { page, pictures };
    };

    const fromText = text => text.replace(/\r\n?/g, "\n").split("\n").map(line => ({ runs: line.trim() ? [{ t: line }] : [] }));

    /**
     * Word'ün panoya koyduğu RTF'teki resimler. HTML'de resmin yalnızca bilgisayardaki dosya yolu vardır ve tarayıcı o dosyayı
     * açamaz; resmin kendisi aynı sırayla RTF'tedir.
     */
    function rtfPictures(rtf) {
        const list = [], brace = /[{}]/g;
        for (let at = rtf.indexOf("{\\pict"); at >= 0; at = rtf.indexOf("{\\pict", at + 6)) {
            if (/\{\\nonshppict\s*$/.test(rtf.slice(Math.max(0, at - 24), at))) continue; // aynı resmin eski programlar için kopyası
            let depth = 0, from = at + 1, body = "";
            brace.lastIndex = at;
            for (let m; (m = brace.exec(rtf));) {
                if (m[0] === "{") { if (depth === 1) body += rtf.slice(from, m.index); depth++; }
                else { if (depth === 1) body += rtf.slice(from, m.index); depth--; }
                if (depth === 0) break;
                if (depth === 1) from = m.index + 1;
            }
            const number = name => parseInt((body.match(new RegExp(`\\\\${name}(-?\\d+)`)) || [])[1], 10) || 0;
            const type = /\\pngblip/.test(body) ? "image/png" : /\\jpegblip/.test(body) ? "image/jpeg" : null;
            list.push({
                type, width: number("picwgoal") / 15 * (number("picscalex") || 100) / 100, height: number("pichgoal") / 15 * (number("picscaley") || 100) / 100,
                hex: type ? body.replace(/\\[a-z]+-?\d* ?/gi, "").replace(/[^0-9a-f]/gi, "") : ""
            });
        }
        return list;
    }

    function blobOf(picture) {
        if (!picture.type || !picture.hex) return null;
        const bytes = new Uint8Array(picture.hex.length >> 1);
        for (let i = 0; i < bytes.length; i++) bytes[i] = parseInt(picture.hex.substr(i * 2, 2), 16);
        return new Blob([bytes], { type: picture.type });
    }

    /** HTML'deki resimleri RTF'tekilerle eşler: önce sıra ve boyut, sayıları eşitse yalnızca sıra. */
    function matchPictures(pictures, rtf) {
        const found = rtf ? rtfPictures(rtf) : [];
        let next = 0;
        return pictures.map((p, i) => {
            const near = (a, b) => Math.abs(a - b) <= Math.max(2.5, b * 0.03);
            const at = found.findIndex((f, j) => j >= next && p.width && near(f.width, p.width) && near(f.height, p.height));
            const match = at >= 0 ? found[at] : found.length === pictures.length ? found[i] : !p.width ? found[next] : null;
            if (at >= 0) next = at + 1; else if (match) next = found.indexOf(match) + 1;
            return match ? blobOf(match) : null;
        });
    }

    function dataUrlBlob(url) {
        const m = url.match(/^data:(image\/[a-z+.-]+)?(;base64)?,(.*)$/is);
        if (!m || !m[2]) return null;
        try {
            const text = atob(m[3].replace(/\s/g, "")), bytes = new Uint8Array(text.length);
            for (let i = 0; i < text.length; i++) bytes[i] = text.charCodeAt(i);
            return new Blob([bytes], { type: m[1] || "image/png" });
        } catch { return null; }
    }

    return { MM, toBlocks, fromHtml, fromText, matchPictures, dataUrlBlob, rtfPictures };
})();
