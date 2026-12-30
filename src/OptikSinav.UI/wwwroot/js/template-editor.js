// Optik şablon düzenleyici: şablon görüntüsü üzerinde alan çizme, taşıma, boyutlandırma; kaydetme ve test okuması.
// Koordinatlar şablon görüntüsünün pikselleridir (SVG viewBox ile birebir).
(function () {
    "use strict";

    var dataEl = document.getElementById("templateData");
    if (!dataEl) return;
    var data = JSON.parse(dataEl.textContent);
    var tpl = data.template;
    var editable = data.editable;

    var svg = document.getElementById("overlay");
    var canvas = document.getElementById("canvas");
    var listEl = document.getElementById("regionList");
    var formEl = document.getElementById("regionForm");
    var token = document.querySelector('input[name="__RequestVerificationToken"]');
    var NS = "http://www.w3.org/2000/svg";

    var regions = (tpl.regions || []).map(function (r) { r.stale = false; return r; });
    var selectedId = null;
    var dirty = false;
    var testBubbles = null;
    var zoom = 1;

    var TYPE_NAMES = { Answers: "Cevap bloğu", StudentNumber: "Öğrenci numarası", Booklet: "Kitapçık türü", Name: "Ad-soyad" };
    var INK_NAMES = { Luma: "siyah baskı", Red: "pembe/kırmızı baskı", Green: "yeşil baskı", Blue: "mavi baskı" };

    // ------------------------------------------------------------------ yardımcılar

    function el(name, attrs, parent) {
        var e = document.createElementNS(NS, name);
        for (var k in attrs) e.setAttribute(k, attrs[k]);
        if (parent) parent.appendChild(e);
        return e;
    }

    function escapeHtml(s) {
        var d = document.createElement("div");
        d.textContent = s == null ? "" : String(s);
        return d.innerHTML;
    }

    function toSvg(evt) {
        var pt = svg.createSVGPoint();
        pt.x = evt.clientX; pt.y = evt.clientY;
        var p = pt.matrixTransform(svg.getScreenCTM().inverse());
        return { x: Math.max(0, Math.min(tpl.width, p.x)), y: Math.max(0, Math.min(tpl.height, p.y)) };
    }

    function byId(id) { return regions.filter(function (r) { return r.id === id; })[0] || null; }

    function newId() { return Math.random().toString(16).slice(2, 10); }

    function items(r) { return r.choicesAcross ? r.rows : r.columns; }
    function choices(r) { return r.choicesAcross ? r.columns : r.rows; }

    function setGrid(r, itemCount, choiceCount) {
        if (r.choicesAcross) { r.rows = itemCount; r.columns = choiceCount; }
        else { r.rows = choiceCount; r.columns = itemCount; }
    }

    function regionTitle(r) {
        if (r.type === "Answers") {
            var n = items(r);
            return (r.label ? r.label + " · " : "") + r.firstQuestion + "-" + (r.firstQuestion + n - 1) + " (" + "ABCDE".slice(0, choices(r)) + ")";
        }
        if (r.type === "StudentNumber") return "Numara · " + items(r) + " hane";
        if (r.type === "Booklet") return "Kitapçık (" + "ABCDE".slice(0, choices(r)) + ")";
        return r.label || "Ad-soyad";
    }

    function markDirty(r) {
        if (r) r.stale = true;
        dirty = true;
        testBubbles = null;
    }

    function nextQuestion() {
        var max = 0;
        regions.forEach(function (r) { if (r.type === "Answers") max = Math.max(max, r.firstQuestion + items(r) - 1); });
        return max + 1;
    }

    // ------------------------------------------------------------------ çizim

    function render() {
        while (svg.firstChild) svg.removeChild(svg.firstChild);
        var unit = tpl.width / 1000; // çizgi kalınlıkları şablon boyutuna göre

        regions.forEach(function (r) {
            var selected = r.id === selectedId;
            var g = el("g", { "class": "region region-" + r.type + (selected ? " selected" : "") + (r.stale ? " stale" : ""), "data-id": r.id }, svg);
            el("rect", { x: r.x, y: r.y, width: r.w, height: r.h, "class": "region-box", "stroke-width": 2 * unit }, g);

            if (r.type !== "Name") {
                if (!r.stale && r.bubbles && r.bubbles.length) {
                    r.bubbles.forEach(function (b) {
                        el("ellipse", { cx: b.x, cy: b.y, rx: r.bubbleRx, ry: r.bubbleRy, "class": "bubble", "stroke-width": 1.2 * unit }, g);
                    });
                } else {
                    // Kaydedilmemiş: hücre ortalarında tahmini yuvarlaklar
                    var cw = r.w / r.columns, ch = r.h / r.rows, rad = 0.3 * Math.min(cw, ch);
                    if (r.rows * r.columns <= 1500) {
                        for (var i = 0; i < r.rows; i++)
                            for (var j = 0; j < r.columns; j++)
                                el("circle", { cx: r.x + (j + 0.5) * cw, cy: r.y + (i + 0.5) * ch, r: rad, "class": "bubble-guess", "stroke-width": unit }, g);
                    }
                }
            }

            var label = el("text", { x: r.x + 3 * unit, y: r.y - 5 * unit, "class": "region-label", "font-size": 15 * unit }, g);
            label.textContent = regionTitle(r);

            if (selected && editable) {
                var s = 14 * unit;
                el("rect", { x: r.x + r.w - s / 2, y: r.y + r.h - s / 2, width: s, height: s, "class": "handle", "data-handle": "1" }, g);
            }
        });

        if (testBubbles) {
            var tg = el("g", { "class": "test-layer" }, svg);
            testBubbles.forEach(function (b) {
                var cls = b.fill >= 0.5 ? "test-filled" : b.fill >= 0.2 ? "test-faint" : null;
                if (cls) el("ellipse", { cx: b.x, cy: b.y, rx: b.rx * 1.15, ry: b.ry * 1.15, "class": cls }, tg);
            });
        }

        if (drawing) el("rect", { x: drawing.x, y: drawing.y, width: drawing.w, height: drawing.h, "class": "draft", "stroke-width": 2 * unit }, svg);

        renderList();
    }

    function renderList() {
        document.getElementById("regionCount").textContent = regions.length ? regions.length + " alan" : "";
        listEl.innerHTML = "";
        if (!regions.length) {
            listEl.innerHTML = '<li class="list-group-item small text-muted">' +
                (editable ? "Henüz alan yok. Görüntü üzerinde sürükleyerek ilk cevap bloğunu çizin." : "Tanımlı alan yok.") + "</li>";
        }
        regions.forEach(function (r) {
            var li = document.createElement("li");
            li.className = "list-group-item list-group-item-action small d-flex justify-content-between align-items-center" + (r.id === selectedId ? " active" : "");
            li.style.cursor = "pointer";
            li.innerHTML = "<span><span class='region-dot region-dot-" + r.type + "'></span>" + escapeHtml(TYPE_NAMES[r.type]) +
                "<br><span class='" + (r.id === selectedId ? "" : "text-muted") + "'>" + escapeHtml(regionTitle(r)) + "</span></span>" +
                (r.stale ? "<span class='badge text-bg-warning'>kaydedilmedi</span>" : "");
            li.addEventListener("click", function () { select(r.id); });
            listEl.appendChild(li);
        });
        syncForm();
    }

    // ------------------------------------------------------------------ özellik formu

    var f = {
        type: document.getElementById("rType"),
        items: document.getElementById("rItems"),
        choices: document.getElementById("rChoices"),
        acrossYes: document.getElementById("rAcrossYes"),
        acrossNo: document.getElementById("rAcrossNo"),
        first: document.getElementById("rFirst"),
        label: document.getElementById("rLabel"),
        del: document.getElementById("rDelete")
    };

    function syncForm() {
        var r = byId(selectedId);
        formEl.hidden = !r;
        if (!r) return;
        f.type.value = r.type;
        f.items.value = r.type === "Name" ? "" : items(r);
        f.choices.value = r.type === "Answers" || r.type === "Booklet" ? choices(r) : 5;
        f.acrossYes.checked = !!r.choicesAcross;
        f.acrossNo.checked = !r.choicesAcross;
        f.first.value = r.firstQuestion;
        f.label.value = r.label || "";

        formEl.querySelectorAll("[data-for]").forEach(function (block) {
            block.hidden = block.getAttribute("data-for").split(" ").indexOf(r.type) < 0;
        });
        var isNumber = r.type === "StudentNumber", isBooklet = r.type === "Booklet";
        document.getElementById("rItemsLabel").textContent = isNumber ? "Hane sayısı" : "Soru sayısı";
        document.getElementById("rChoicesLabel").textContent = isBooklet ? "Tür sayısı" : "Şık sayısı";
        document.getElementById("rAcrossYesLabel").textContent = isBooklet ? "Harfler yan yana" : isNumber ? "Rakamlar yan yana (her satır bir hane)" : "Şıklar yan yana (her satır bir soru)";
        document.getElementById("rAcrossNoLabel").textContent = isBooklet ? "Harfler alt alta" : isNumber ? "Rakamlar alt alta (her sütun bir hane)" : "Şıklar alt alta (her sütun bir soru)";

        [f.type, f.items, f.choices, f.acrossYes, f.acrossNo, f.first, f.label].forEach(function (x) { x.disabled = !editable; });
    }

    function readForm() {
        var r = byId(selectedId);
        if (!r || !editable) return;
        var oldItems = r.type === "Name" ? 0 : items(r);
        var toBooklet = r.type !== "Booklet" && f.type.value === "Booklet";
        if (r.type === "Booklet" && f.type.value !== "Booklet") oldItems = 0; // tek sıraydı; soru / hane sayısı yeniden yazılır
        r.type = f.type.value;
        r.choicesAcross = toBooklet ? r.w >= r.h : f.acrossYes.checked;
        var n = Math.max(1, Math.min(100, parseInt(f.items.value, 10) || oldItems || 10));
        if (r.type === "Answers") setGrid(r, n, parseInt(f.choices.value, 10) || 5);
        else if (r.type === "StudentNumber") setGrid(r, Math.min(n, 20), 10);
        else if (r.type === "Booklet") setGrid(r, 1, toBooklet ? 4 : parseInt(f.choices.value, 10) || 4);
        else { r.rows = 1; r.columns = 1; }
        r.firstQuestion = Math.max(1, parseInt(f.first.value, 10) || 1);
        r.label = f.label.value.trim() || null;
        markDirty(r);
        render();
    }

    [f.type, f.items, f.choices, f.acrossYes, f.acrossNo, f.first, f.label].forEach(function (x) {
        x.addEventListener("change", readForm);
    });

    if (f.del) f.del.addEventListener("click", function () {
        regions = regions.filter(function (r) { return r.id !== selectedId; });
        selectedId = null;
        markDirty(null);
        render();
    });

    function select(id) {
        selectedId = id;
        render();
    }

    // ------------------------------------------------------------------ fare / dokunma

    var drawing = null;   // yeni alan taslağı
    var drag = null;      // taşıma / boyutlandırma
    var touchDraws = false; // parmakla: false = sayfa kayar, true = alan çizilir. Fareyi etkilemez.

    if (editable) {
        // Görüntü telefonun ekranını doldurur; her parmak hareketi çizim sayılsaydı sayfanın altına inilemezdi.
        var touchMode = document.getElementById("touchMode");
        touchMode.hidden = !(matchMedia("(any-pointer: coarse)").matches || /OptikSinavApp\//.test(navigator.userAgent));
        touchMode.addEventListener("click", function (evt) {
            var chosen = evt.target.closest("[data-touch]");
            if (!chosen) return;
            touchDraws = chosen.getAttribute("data-touch") === "draw";
            svg.classList.toggle("touch-draw", touchDraws);
            touchMode.querySelectorAll("[data-touch]").forEach(function (b) {
                b.classList.toggle("active", b === chosen);
                b.setAttribute("aria-pressed", b === chosen);
            });
        });

        svg.addEventListener("pointerdown", function (evt) {
            if (evt.button !== 0) return;
            if (evt.pointerType === "touch" && !touchDraws) {
                var touched = evt.target.closest && evt.target.closest("g.region");
                if (touched) select(touched.getAttribute("data-id"));
                return;
            }
            var p = toSvg(evt);
            var handle = evt.target.getAttribute && evt.target.getAttribute("data-handle");
            var group = evt.target.closest && evt.target.closest("g.region");
            svg.setPointerCapture(evt.pointerId);

            if (handle && selectedId) {
                drag = { mode: "resize", r: byId(selectedId), start: p };
            } else if (group) {
                var r = byId(group.getAttribute("data-id"));
                selectedId = r.id;
                drag = { mode: "move", r: r, dx: p.x - r.x, dy: p.y - r.y, moved: false };
                render();
            } else {
                drawing = { x0: p.x, y0: p.y, x: p.x, y: p.y, w: 0, h: 0 };
            }
            evt.preventDefault();
        });

        svg.addEventListener("pointermove", function (evt) {
            if (!drawing && !drag) return;
            var p = toSvg(evt);
            if (drawing) {
                drawing.x = Math.min(drawing.x0, p.x); drawing.y = Math.min(drawing.y0, p.y);
                drawing.w = Math.abs(p.x - drawing.x0); drawing.h = Math.abs(p.y - drawing.y0);
            } else if (drag.mode === "move") {
                var r = drag.r;
                r.x = Math.max(0, Math.min(tpl.width - r.w, p.x - drag.dx));
                r.y = Math.max(0, Math.min(tpl.height - r.h, p.y - drag.dy));
                drag.moved = true;
                markDirty(r);
            } else {
                var q = drag.r;
                q.w = Math.max(8, Math.min(tpl.width - q.x, p.x - q.x));
                q.h = Math.max(8, Math.min(tpl.height - q.y, p.y - q.y));
                markDirty(q);
            }
            render();
        });

        var finish = function () {
            if (drawing) {
                var d = drawing;
                drawing = null;
                if (d.w > 10 && d.h > 10) addRegion(d);
                render();
            }
            drag = null;
        };
        svg.addEventListener("pointerup", finish);
        svg.addEventListener("pointercancel", finish);

        document.addEventListener("keydown", function (evt) {
            if (!selectedId || /INPUT|SELECT|TEXTAREA/.test(document.activeElement.tagName)) return;
            var r = byId(selectedId);
            var step = evt.shiftKey ? 5 : 1;
            if (evt.key === "Delete" || evt.key === "Backspace") { f.del.click(); evt.preventDefault(); return; }
            var moves = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] };
            if (!moves[evt.key]) return;
            r.x = Math.max(0, Math.min(tpl.width - r.w, r.x + moves[evt.key][0]));
            r.y = Math.max(0, Math.min(tpl.height - r.h, r.y + moves[evt.key][1]));
            markDirty(r);
            render();
            evt.preventDefault();
        });
    }

    function addRegion(d) {
        // Bir önceki cevap bloğunun ayarları varsayılan alınır (çoğu formda bloklar aynıdır).
        var last = regions.filter(function (r) { return r.type === "Answers"; }).slice(-1)[0];
        var across = last ? last.choicesAcross : d.h >= d.w * 0.8;
        var r = {
            id: newId(), type: "Answers", label: null,
            x: d.x, y: d.y, w: d.w, h: d.h,
            choicesAcross: across, firstQuestion: nextQuestion(),
            rows: 1, columns: 1, bubbles: [], stale: true
        };
        var choiceCount = last ? choices(last) : 5;
        var itemCount = last ? items(last) : Math.max(1, Math.round((across ? d.h / d.w : d.w / d.h) * choiceCount));
        setGrid(r, Math.min(100, itemCount), choiceCount);
        regions.push(r);
        selectedId = r.id;
        markDirty(r);
    }

    // ------------------------------------------------------------------ yakınlaştırma

    document.querySelectorAll("[data-zoom]").forEach(function (b) {
        b.addEventListener("click", function () {
            var z = parseInt(b.getAttribute("data-zoom"), 10);
            zoom = z === 0 ? 1 : Math.max(1, Math.min(4, zoom * (z > 0 ? 1.5 : 1 / 1.5)));
            canvas.style.width = (zoom * 100) + "%";
        });
    });

    // ------------------------------------------------------------------ kaydetme

    var saveBtn = document.getElementById("saveBtn");
    var saveStatus = document.getElementById("saveStatus");

    function alertBox(target, kind, html) {
        target.innerHTML = '<div class="alert alert-' + kind + ' mb-0 py-2 small">' + html + "</div>";
    }

    if (saveBtn) saveBtn.addEventListener("click", function () {
        var payload = regions.map(function (r) {
            return {
                id: r.id, type: r.type, label: r.label,
                x: r.x, y: r.y, w: r.w, h: r.h,
                rows: r.rows, columns: r.columns, choicesAcross: r.choicesAcross, firstQuestion: r.firstQuestion
            };
        });
        saveBtn.disabled = true;
        alertBox(saveStatus, "info", '<span class="spinner-border spinner-border-sm me-2"></span>Yuvarlaklar yerleştiriliyor…');

        fetch(data.saveUrl, {
            method: "POST",
            headers: { "Content-Type": "application/json", "RequestVerificationToken": token ? token.value : "" },
            body: JSON.stringify(payload)
        })
            .then(function (r) { return r.json().then(function (j) { return { ok: r.ok, body: j }; }); })
            .then(function (res) {
                var b = res.body;
                if (!res.ok || !b.ok) { alertBox(saveStatus, "danger", escapeHtml(b.message || b.error || "Kaydedilemedi.")); return; }
                tpl = b.template;
                regions = (tpl.regions || []).map(function (r) { r.stale = false; return r; });
                if (!byId(selectedId)) selectedId = null;
                dirty = false;
                testBubbles = null;
                document.getElementById("inkInfo").textContent = INK_NAMES[tpl.ink] || "";
                document.getElementById("countInfo").textContent = b.questionCount > 0 ? b.questionCount + " soru, " + b.optionCount + " şık" : "alan tanımlanmadı";
                var testFile = document.getElementById("testFile");
                testFile.disabled = b.questionCount === 0;
                document.getElementById("testStatus").textContent = b.questionCount === 0 ? "Önce bir cevap alanı tanımlayın." : "";
                alertBox(saveStatus, b.kind === "Warning" ? "warning" : "success",
                    escapeHtml(b.message) + "<br><span class='text-muted'>Yuvarlakların basılı yerlerine oturduğunu görüntüde kontrol edin.</span>");
                render();
            })
            .catch(function () { alertBox(saveStatus, "danger", "Sunucuya ulaşılamadı."); })
            .finally(function () { saveBtn.disabled = false; });
    });

    window.addEventListener("beforeunload", function (evt) {
        if (dirty && editable) { evt.preventDefault(); evt.returnValue = ""; }
    });

    // ------------------------------------------------------------------ test okuması

    var testFile = document.getElementById("testFile");
    var testStatus = document.getElementById("testStatus");

    testFile.addEventListener("change", function () {
        if (!testFile.files.length) return;
        if (dirty) { alertBox(testStatus, "warning", "Önce değişiklikleri kaydedin; test kayıtlı şablonla yapılır."); return; }
        var fd = new FormData();
        fd.append("photo", testFile.files[0]);
        alertBox(testStatus, "info", '<span class="spinner-border spinner-border-sm me-2"></span>Okunuyor…');
        document.getElementById("testResult").hidden = true;

        fetch(data.testUrl, { method: "POST", body: fd, headers: { "RequestVerificationToken": token ? token.value : "" } })
            .then(function (r) { return r.json().then(function (j) { return { ok: r.ok, body: j }; }); })
            .then(function (res) {
                var b = res.body;
                if (!res.ok) { alertBox(testStatus, "danger", escapeHtml(b.error || "Okunamadı.")); testBubbles = null; render(); return; }
                testBubbles = b.bubbles;
                var html = "<strong>Okundu</strong> · " + b.answered + " soru işaretli · güven %" + Math.round(b.confidence * 100);
                if (b.warnings && b.warnings.length)
                    html += "<ul class='mb-0 mt-1'>" + b.warnings.map(function (w) { return "<li>" + escapeHtml(w) + "</li>"; }).join("") + "</ul>";
                alertBox(testStatus, b.warnings && b.warnings.length ? "warning" : "success", html);

                var chunks = [];
                for (var i = 0; i < b.answers.length; i += 5) chunks.push("<span class='answer-chunk' title='" + (i + 1) + "-" + Math.min(i + 5, b.answers.length) + "'><small>" + (i + 1) + "</small>" + escapeHtml(b.answers.slice(i, i + 5)) + "</span>");
                document.getElementById("testAnswers").innerHTML = chunks.join(" ");
                document.getElementById("testNumber").textContent = b.studentNumber || "—";
                document.getElementById("testBookletRow").hidden = !b.booklet;
                document.getElementById("testBooklet").textContent =
                    { "-": "işaretlenmemiş", "*": "birden fazla işaret", "?": "belirsiz" }[b.booklet] || b.booklet || "";
                var img = document.getElementById("testName");
                img.hidden = !b.nameImage;
                if (b.nameImage) img.src = b.nameImage;
                document.getElementById("testResult").hidden = false;
                render();
            })
            .catch(function () { alertBox(testStatus, "danger", "Sunucuya ulaşılamadı."); })
            .finally(function () { testFile.value = ""; });
    });

    render();
})();
