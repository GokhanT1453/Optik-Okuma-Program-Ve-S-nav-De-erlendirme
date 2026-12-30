// Soru kâğıdını kamerayla kaydetme ekranı: sayfa ekleme, bulunan soruları denetleme, doğru şıklara dokunma.
// Konumlar mm'dir (SVG viewBox sayfanın mm boyutudur). Her değişiklik kendiliğinden kaydedilir; sayfa işlemlerinde
// sunucu ekranın yeni halini döner. Sunucuya giden işler tek sıradadır: biri bitmeden diğeri başlamaz.
(function () {
    "use strict";

    const root = document.getElementById("paper");
    if (!root) return;

    const at = id => document.getElementById(id);
    const editable = !!root.dataset.editable, optionCount = Number(root.dataset.options);
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const LETTERS = "ABCDE", NS = "http://www.w3.org/2000/svg", ZOOMS = [1, 1.5, 2, 2.8, 4];
    const small = matchMedia("(max-width: 991.98px)");
    const HINT = editable ? "Doğru şıkkın harfine dokunun. Yeniden dokununca seçim kalkar." : "Yeşil çerçeve doğru cevaptır.";

    let state = JSON.parse(at("paperState").textContent);
    let selected = -1, opened = -1;     // vurgulanan soru, düzenleme satırı açık olan soru
    let mode = null;                    // { type: "options", index, options } | { type: "area", field }
    let zoom = 1, busy = false;
    let numbers = [];                   // soruların ekranda görünen numaraları (labels)
    let queue = Promise.resolve(), timer = 0, dirty = false;

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined) node.textContent = text;
        return node;
    }

    function shape(name, attributes, parent) {
        const node = document.createElementNS(NS, name);
        for (const key in attributes) node.setAttribute(key, attributes[key]);
        parent.append(node);
        return node;
    }

    function button(text, className, action, label) {
        const node = el("button", className, text);
        node.type = "button";
        if (label) { node.title = label; node.setAttribute("aria-label", label); }
        node.addEventListener("click", action);
        return node;
    }

    /* ---------------- Sunucu ---------------- */

    async function send(url, body, json) {
        let response;
        try {
            response = await fetch(url, {
                method: body === undefined ? "GET" : "POST", body: json ? JSON.stringify(body) : body,
                headers: { RequestVerificationToken: token, ...(json ? { "Content-Type": "application/json" } : {}) }
            });
        } catch { throw new Error("Sunucuya ulaşılamadı. Bağlantınızı kontrol edin."); }
        if (response.redirected) throw new Error("Oturumunuz kapanmış. Sayfayı yenileyip yeniden giriş yapın.");
        const reply = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(reply.error || (response.status === 413 ? "Fotoğraf çok büyük." : `Sunucu isteği kabul etmedi (${response.status}).`));
        return reply;
    }

    function enqueue(work) {
        const result = queue.then(work);
        queue = result.catch(() => { });
        return result;
    }

    function form(fields) {
        const data = new FormData();
        for (const name in fields) data.append(name, fields[name]);
        return data;
    }

    function changed() {
        dirty = true;
        at("paperSaved").textContent = "Kaydediliyor…";
        clearTimeout(timer);
        timer = setTimeout(save, 500);
        render();
    }

    function save() {
        clearTimeout(timer);
        return enqueue(async () => {
            if (!dirty) return;
            dirty = false;
            try {
                await send(root.dataset.save, { questions: state.questions, nameArea: state.nameArea, numberArea: state.numberArea }, true);
                if (!dirty) at("paperSaved").textContent = "Değişiklikler kaydedildi";
            } catch (error) {
                dirty = true;
                at("paperSaved").textContent = "Kaydedilemedi";
                say("danger", error.message);
                throw error;
            }
        });
    }

    /* ---------------- İletiler ---------------- */

    function say(kind, text, busyText) {
        const box = at("paperStatus");
        box.hidden = !text;
        box.textContent = "";
        if (!text) return;
        const alert = el("div", `alert alert-${kind} mb-0 py-2 small`);
        if (busyText) alert.append(el("span", "spinner-border spinner-border-sm me-2"));
        alert.append(text);
        box.append(alert);
    }

    function setBusy(on) {
        busy = on;
        root.classList.toggle("is-busy", on);
        root.querySelectorAll("#paperFiles, #addQuestion, #paperStart, .qp-page-tools button").forEach(b => { b.disabled = on; });
    }

    /** Sayfa işlemi: önce bekleyen değişiklikler kaydedilir, sonra ekran sunucunun döndüğü hale getirilir. */
    async function pageAction(work) {
        if (busy) return;
        endMode();
        setBusy(true);
        try {
            if (dirty) await save();
            await enqueue(work);
        } catch (error) { say("danger", error.message); }
        finally { setBusy(false); render(); }
    }

    function accept(reply) {
        state = reply.state;
        selected = opened = -1;
    }

    /* ---------------- Sayfa ekleme ---------------- */

    async function addFiles(files) {
        await pageAction(async () => {
            const notes = [];
            let warning = false;
            for (const [i, file] of files.entries()) {
                say("info", `Sayfa inceleniyor${files.length > 1 ? ` (${i + 1} / ${files.length})` : ""}… Şıklar aranıyor.`, true);
                try {
                    const reply = await send(root.dataset.add, form({ photo: file }));
                    accept(reply);
                    render();
                    notes.push(reply.message);
                    warning = warning || reply.warning;
                } catch (error) {
                    notes.push(`${file.name}: ${error.message}`);
                    warning = true;
                }
            }
            say(warning ? "warning" : "success", notes.join(" ")
                + (state.questions.length ? ` Toplam ${state.questions.length} soru. Numaraları kâğıtla karşılaştırın; eksik soru varsa "Soru ekle" ile gösterin.` : ""));
        });
    }

    /* ---------------- Soru numaraları ---------------- */

    /**
     * Soruların numaraları: kâğıtta basılı olanlar. Okunamayan veya yinelenen numaranın yerine bir öncekinin devamı yazılır.
     * Numaralar listede artarak gitmiyorsa sorular listedeki sıraya göre numaralanır. Onaydan sonra raporlardaki sıra gösterilir.
     */
    function labels() {
        const printed = state.questions.map(q => q.printed || 0);
        const own = printed.map(p => p && printed.indexOf(p) === printed.lastIndexOf(p) ? p : 0);
        const first = own.findIndex(p => p);
        const list = [];
        own.forEach((p, n) => list.push(p || (n ? list[n - 1] + 1 : first > 0 ? Math.max(1, own[first] - first) : 1)));
        return editable && list.every((p, n) => !n || p > list[n - 1]) ? list : own.map((_, n) => n + 1);
    }

    /** Kâğıtta olup listede olmayan numaralar: "5, 10–12". */
    function missing() {
        const parts = [];
        numbers.forEach((p, n) => {
            const from = n ? numbers[n - 1] + 1 : 1;
            if (p > from) parts.push(p - from === 1 ? `${from}` : `${from}–${p - 1}`);
        });
        return parts.join(", ");
    }

    function renderNumbers() {
        numbers = labels();
        const box = at("paperNumbers"), gaps = missing();
        if (!box) return;
        const moved = !gaps && state.questions.some((q, n) => q.printed && q.printed !== n + 1 && state.questions.filter(o => o.printed === q.printed).length === 1);
        box.hidden = !gaps && !moved;
        box.textContent = gaps ? `Kâğıttaki numaralara göre bulunamayan soru: ${gaps}. Kâğıtta varsa "Soru ekle" ile gösterin; numara yanlış okunduysa sorunun "Düzenle" kutusundan düzeltin.`
            : moved ? 'Listedeki sıra kâğıttaki numaralarla tutmuyor; sorular listedeki sıraya göre numaralandı. Yeri yanlış olanı "Düzenle" kutusundan düzeltin.' : "";
    }

    /* ---------------- Çizim ---------------- */

    function render() {
        const any = state.pages.length > 0;
        renderNumbers();
        at("paperWork").hidden = !any;
        if (editable) {
            at("paperIntro").hidden = any;
            at("paperFilesLabel").textContent = any ? "Sayfa ekle" : "Sayfaların fotoğrafı";
            if (any && at("paperPdf")) at("paperPdf").hidden = true;
        }
        if (!any) { at("paperPages").textContent = ""; return; }
        renderPages();
        renderList();
        renderMode();
        if (editable) renderBar();
    }

    function renderPages() {
        const host = at("paperPages");
        // Görüntü yalnızca sayfalar değişince yeniden kurulur; soru değişince üstündeki katman yenilenir.
        const key = state.pages.map(p => p.url).join("|");
        if (host.dataset.key !== key) {
            host.dataset.key = key;
            host.replaceChildren(...state.pages.map(buildPage));
        }
        state.pages.forEach((page, i) => {
            const section = host.children[i], svg = section.querySelector("svg"), count = state.questions.filter(q => q.options[0].page === i + 1).length;
            section.querySelector(".qp-count").textContent = count ? `${count} soru` : "soru yok";
            section.querySelector(".qp-canvas").style.width = zoom * 100 + "%";
            svg.classList.toggle("is-drawing", mode !== null && mode.type === "area");
            svg.replaceChildren();
            for (const [field, title] of [["nameArea", "Ad soyad"], ["numberArea", "Numara"]]) {
                const area = state[field];
                if (!area || area.page !== i + 1) continue;
                shape("rect", { x: area.x, y: area.y, width: area.w, height: area.h, class: "qp-area" }, svg);
                shape("text", { x: area.x + 1, y: area.y - 1, class: "qp-area-label" }, svg).textContent = title;
            }
            state.questions.forEach((q, n) => drawQuestion(svg, q, n, i + 1));
            if (mode && mode.type === "options") mode.options.filter(o => o.page === i + 1).forEach((o, n) => drawOption(svg, o, "is-new", LETTERS[mode.options.indexOf(o)]));
        });
    }

    function buildPage(page, i) {
        const section = el("section", "qp-page"), head = el("div", "qp-page-head"), tools = el("div", "qp-page-tools");
        head.append(el("strong", "", `${i + 1}. sayfa`), el("span", "small text-muted qp-count"));
        if (editable) {
            const act = (url, text) => pageAction(async () => {
                say("info", "Sayfa düzenleniyor…", true);
                const reply = await send(url, form({ page: i + 1 }));
                accept(reply);
                say(reply.warning ? "warning" : "success", text || reply.message);
            });
            if (i > 0) tools.append(button("Öne al", "btn btn-sm btn-link", () => act(root.dataset.up), `${i + 1}. sayfayı bir öne al`));
            tools.append(button("Döndür", "btn btn-sm btn-link", () => {
                if (!state.questions.some(q => q.options[0].page === i + 1) || confirm(`${i + 1}. sayfa çeyrek tur döndürülsün mü? Bu sayfadaki sorular ve seçtiğiniz cevaplar yeniden aranır.`)) act(root.dataset.rotate);
            }, `${i + 1}. sayfayı döndür`));
            tools.append(button("Yeniden bul", "btn btn-sm btn-link", () => {
                if (confirm(`${i + 1}. sayfadaki sorular kayıtlı fotoğrafta yeniden aransın mı? Yeri değişmeyen soruların cevapları korunur.`)) act(root.dataset.find);
            }, `${i + 1}. sayfadaki soruları yeniden bul`));
            tools.append(button("Sil", "btn btn-sm btn-link text-danger", () => {
                if (confirm(`${i + 1}. sayfa ve üzerindeki sorular silinsin mi?`)) act(root.dataset.remove);
            }, `${i + 1}. sayfayı sil`));
        }
        head.append(tools);

        const stage = el("div", "qp-stage"), canvas = el("div", "qp-canvas"), image = el("img");
        image.src = page.url;
        image.alt = `Soru kâğıdının ${i + 1}. sayfası`;
        image.draggable = false;
        image.style.aspectRatio = `${page.width} / ${page.height}`;
        canvas.append(image);
        const svg = shape("svg", { viewBox: `0 0 ${page.width} ${page.height}` }, canvas);
        listen(svg, i + 1, page);
        stage.append(canvas);
        section.append(head, stage);
        return section;
    }

    function drawQuestion(svg, q, n, page) {
        const own = q.options.map((o, i) => ({ ...o, letter: LETTERS[i] })).filter(o => o.page === page);
        if (!own.length || mode && mode.type === "options" && mode.index === n) return;
        const group = shape("g", { class: "qp-question" + (n === selected ? " is-selected" : "") + (q.answer ? "" : " is-open") }, svg);
        own.forEach(o => drawOption(group, o, o.letter === q.answer ? "is-answer" : ""));
        if (q.options[0].page !== page) return;
        const first = q.options[0], text = String(numbers[n]), width = 3.4 + text.length * 2.4, x = Math.max(0.5, first.x - width - 1.6), y = first.y + first.h / 2 - 2.6;
        shape("rect", { x, y, width, height: 5.2, rx: 2.6, class: "qp-number" }, group);
        shape("text", { x: x + width / 2, y: y + 3.9, class: "qp-number-text" }, group).textContent = text;
    }

    function drawOption(parent, o, className, letter) {
        shape("rect", { x: o.x - 0.8, y: o.y - 0.8, width: o.w + 1.6, height: o.h + 1.6, rx: 1, class: "qp-option " + className }, parent);
        if (letter) shape("text", { x: Math.max(2, o.x - 3), y: o.y + o.h / 2 + 1.3, class: "qp-new-letter" }, parent).textContent = letter;
    }

    function renderList() {
        const list = at("paperQuestions");
        list.replaceChildren(...state.questions.map((q, n) => {
            const row = el("li", "qp-row" + (n === selected ? " is-selected" : "") + (q.answer ? "" : " is-open")), no = numbers[n];
            row.append(button(String(no), "qp-no", () => { select(n); show(n); }, `${no}. soruyu sayfada göster`));
            const letters = el("div", "qp-letters");
            letters.setAttribute("role", "group");
            letters.setAttribute("aria-label", `${no}. sorunun doğru cevabı`);
            q.options.forEach((_, i) => {
                const letter = LETTERS[i], pick = button(letter, "qp-letter" + (q.answer === letter ? " is-on" : ""), () => answer(n, letter), `${no}. soru, ${letter}`);
                pick.setAttribute("aria-pressed", q.answer === letter);
                pick.disabled = !editable;
                letters.append(pick);
            });
            row.append(letters);
            if (q.options.length < optionCount) row.append(el("span", "qp-note", `${q.options.length} şık`));
            if (editable) {
                const more = button("Düzenle", "btn btn-sm btn-link qp-more", () => { opened = opened === n ? -1 : n; select(n); }, `${no}. soruyu düzenle`);
                more.setAttribute("aria-expanded", opened === n);
                row.append(more);
                if (opened === n) row.append(editRow(n));
            }
            return row;
        }));
        // Sayfada seçilen soru yanındaki listede de görünsün (liste kendi içinde kayar)
        const row = list.children[selected];
        if (row && row.offsetParent) {
            const top = row.getBoundingClientRect().top - list.getBoundingClientRect().top;
            if (top < 0 || top + row.offsetHeight > list.clientHeight) list.scrollTop += top - list.clientHeight / 3;
        }
        if (!state.questions.length) list.append(el("li", "p-3 small text-muted", editable ? "Henüz soru yok. \"Soru ekle\"ye dokunup kâğıtta A, B, C… harflerini sırayla gösterin." : "Soru yok."));
        if (!editable) return;
        root.querySelectorAll("[data-area]").forEach(b => {
            const name = b.dataset.area === "nameArea" ? "Ad soyad" : "Numara";
            b.textContent = state[b.dataset.area] ? `${name} yeri çizildi, kaldır` : `${name} yerini çiz`;
        });
    }

    function editRow(n) {
        const box = el("div", "qp-edit"), label = el("label", "small", "Soru no"), order = el("input", "form-control form-control-sm");
        order.type = "number";
        order.min = 1;
        order.max = 300;
        order.value = numbers[n];
        order.addEventListener("change", () => {
            const no = Math.max(1, Math.min(Number(order.max), Math.round(Number(order.value)) || numbers[n]));
            order.value = no;
            if (no === numbers[n]) return;
            // Bu numara başka sorudaysa onun yerine geçer (aradakiler kayar); boştaysa araya girer.
            const taken = numbers.indexOf(no), to = taken >= 0 ? taken : numbers.filter((p, i) => i !== n && p < no).length;
            const [moved] = state.questions.splice(n, 1);
            moved.printed = no;
            state.questions.splice(to, 0, moved);
            selected = opened = to;
            changed();
        });
        label.append(order);
        box.append(label,
            button("Şıkları yeniden göster", "btn btn-sm btn-outline-secondary", () => beginOptions(n)),
            button("Soruyu sil", "btn btn-sm btn-outline-danger", () => {
                if (!confirm(`${numbers[n]}. soru silinsin mi?`)) return;
                state.questions.splice(n, 1);
                selected = opened = -1;
                changed();
            }));
        return box;
    }

    function renderBar() {
        const total = state.questions.length, answered = state.questions.filter(q => q.answer).length;
        at("paperProgress").textContent = total ? `${answered} / ${total} sorunun cevabı seçildi` : "Soru yok";
        at("paperStart").disabled = busy || !total || answered < total;
    }

    function setZoom(value) {
        // Bakılan yer yakınlaştırınca ekranda kalsın
        const stages = [...root.querySelectorAll(".qp-stage")].map(s => [s, (s.scrollLeft + s.clientWidth / 2) / s.scrollWidth]);
        zoom = value;
        renderPages();
        stages.forEach(([s, share]) => { s.scrollLeft = share * s.scrollWidth - s.clientWidth / 2; });
    }

    /* ---------------- Soru seçme ve cevaplama ---------------- */

    function select(n) {
        selected = n;
        renderPages();
        renderList();
    }

    function show(n) {
        setView("pages");
        const o = state.questions[n].options[0], section = at("paperPages").children[o.page - 1], stage = section.querySelector(".qp-stage");
        const box = section.querySelector(".qp-canvas").getBoundingClientRect(), page = state.pages[o.page - 1];
        scrollTo({ top: scrollY + box.top + box.height * o.y / page.height - innerHeight / 3, behavior: "smooth" });
        stage.scrollLeft = box.width * o.x / page.width - 40;
    }

    function answer(n, letter) {
        if (!editable) return;
        const q = state.questions[n];
        q.answer = q.answer === letter ? null : letter;
        selected = n;
        changed();
    }

    /** Dokunulan yere en yakın şık. Harfin solundan çok sağı (şıkkın metni) o şıkka sayılır. */
    function nearest(page, p) {
        let best = null;
        state.questions.forEach((q, n) => q.options.forEach((o, i) => {
            if (o.page !== page) return;
            const dy = Math.max(0, o.y - p.y, p.y - o.y - o.h);
            const dx = p.x < o.x ? (o.x - p.x) * 1.5 : Math.max(0, p.x - o.x - o.w) * 0.15;
            const distance = dy * 2 + dx;
            if (dy < 4 && distance < 12 && (!best || distance < best.distance)) best = { n, letter: LETTERS[i], distance };
        }));
        return best;
    }

    /* ---------------- Soru ekleme ve alan çizme ---------------- */

    function beginOptions(index) {
        if (busy) return;
        mode = { type: "options", index, options: [] };
        setView("pages");
        if (small.matches && zoom < 2) zoom = ZOOMS[2]; // telefonda harfler parmak için küçük kalır
        render();
        if (index >= 0) show(index);
    }

    function beginArea(field) {
        if (state[field]) { state[field] = null; changed(); return; }
        mode = { type: "area", field };
        setView("pages");
        zoom = 1;
        render();
        at("paperPages").firstElementChild.scrollIntoView({ behavior: "smooth", block: "start" });
    }

    function endMode() {
        mode = null;
        if (small.matches) zoom = 1;
    }

    function renderMode() {
        at("paperHint").textContent = mode ? "" : HINT;
        const box = at("paperMode");
        if (!box) return;
        box.hidden = !mode;
        if (!mode) return;
        const picking = mode.type === "options", count = picking ? mode.options.length : 0;
        at("paperModeText").textContent = mode.note || (picking
            ? `${mode.index < 0 ? (mode.number ? `Yeni soru (${mode.number})` : "Yeni soru") : `${numbers[mode.index]}. soru`}: ${LETTERS[count]} şıkkının harfine dokunun`
            : `${mode.field === "nameArea" ? "Ad soyadın" : "Numaranın"} yazıldığı yerin üzerine sürükleyerek dikdörtgen çizin`);
        at("modeUndo").hidden = !picking || !count;
        at("modeDone").hidden = !picking || count < 2;
    }

    async function pick(page, p) {
        if (busy || mode.waiting) return;
        const mine = mode;
        mine.waiting = true;
        mine.note = null;
        try {
            const first = mine.index < 0 && !mine.options.length;
            const reply = await send(`${root.dataset.snap}?page=${page}&x=${p.x.toFixed(2)}&y=${p.y.toFixed(2)}${first ? "&first=true" : ""}`);
            if (mode !== mine) return;
            const box = reply.box, letter = LETTERS[mine.options.length];
            if (first) mine.number = state.questions.some(q => q.printed === reply.number) ? null : reply.number;
            if (!box) mine.note = `Orada harf bulunamadı. ${letter} harfinin tam üstüne dokunun`;
            else if (mine.options.some(o => o.page === box.page && Math.abs(o.x - box.x) < 1 && Math.abs(o.y - box.y) < 1)) mine.note = `Bu harf zaten seçili. Sıradaki ${letter} harfine dokunun`;
            else mine.options.push(box);
            if (mine.options.length === optionCount) finishOptions();
        } catch (error) { mine.note = error.message; }
        finally {
            mine.waiting = false;
            renderPages();
            renderMode();
        }
    }

    function finishOptions() {
        const { index, options, number } = mode;
        endMode();
        if (index >= 0) {
            const q = state.questions[index];
            q.options = options;
            if (q.answer && LETTERS.indexOf(q.answer) >= options.length) q.answer = null;
            selected = index;
        } else {
            // Kâğıtta basılı numarası okunduysa ona göre, okunamadıysa sayfadaki yerine göre
            selected = number ? numbers.filter(p => p < number).length : placeOf(options[0]);
            state.questions.splice(selected, 0, { answer: null, options, printed: number || null });
        }
        opened = -1;
        changed();
    }

    /** Eklenen sorunun okuma sırasındaki yeri: aynı sütunda altındaki veya sağ sütundaki ilk sorunun önü. */
    function placeOf(first) {
        const n = state.questions.findIndex(q => {
            const o = q.options[0];
            if (o.page !== first.page) return o.page > first.page;
            return Math.abs(o.x - first.x) < 50 ? o.y > first.y : o.x > first.x;
        });
        return n < 0 ? state.questions.length : n;
    }

    function listen(svg, number, page) {
        const point = e => {
            const p = new DOMPoint(e.clientX, e.clientY).matrixTransform(svg.getScreenCTM().inverse());
            return { x: Math.max(0, Math.min(page.width, p.x)), y: Math.max(0, Math.min(page.height, p.y)) };
        };
        svg.addEventListener("click", e => {
            const p = point(e);
            if (mode && mode.type === "options") { pick(number, p); return; }
            if (mode || busy) return;
            const hit = nearest(number, p);
            if (!hit) return;
            if (editable) answer(hit.n, hit.letter); else select(hit.n);
        });
        if (!editable) return;

        let start = null, draft = null;
        svg.addEventListener("pointerdown", e => {
            if (!mode || mode.type !== "area" || e.button !== 0) return;
            e.preventDefault();
            svg.setPointerCapture(e.pointerId);
            start = point(e);
            draft = shape("rect", { x: start.x, y: start.y, width: 0, height: 0, class: "qp-area" }, svg);
        });
        svg.addEventListener("pointermove", e => {
            if (!start) return;
            const p = point(e);
            for (const [name, value] of Object.entries({ x: Math.min(p.x, start.x), y: Math.min(p.y, start.y), width: Math.abs(p.x - start.x), height: Math.abs(p.y - start.y) })) draft.setAttribute(name, value);
        });
        const end = e => {
            if (!start) return;
            const p = point(e), area = { page: number, x: Math.min(p.x, start.x), y: Math.min(p.y, start.y), w: Math.abs(p.x - start.x), h: Math.abs(p.y - start.y) };
            start = null;
            draft.remove();
            if (e.type === "pointercancel" || !mode) return;
            if (area.w < 8 || area.h < 3) { mode.note = "Alan çok küçük kaldı; yazının tamamını içine alacak şekilde yeniden çizin"; renderMode(); return; }
            state[mode.field] = area;
            endMode();
            changed();
        };
        svg.addEventListener("pointerup", end);
        svg.addEventListener("pointercancel", end);
    }

    /* ---------------- Düğmeler ---------------- */

    function setView(view) {
        root.dataset.view = view;
        root.querySelectorAll("button[data-view]").forEach(b => {
            b.classList.toggle("active", b.dataset.view === view);
            b.setAttribute("aria-pressed", b.dataset.view === view);
        });
    }

    root.querySelectorAll("button[data-view]").forEach(b => b.addEventListener("click", () => setView(b.dataset.view)));
    root.querySelectorAll("[data-zoom]").forEach(b => b.addEventListener("click", () => {
        const step = Number(b.dataset.zoom), i = ZOOMS.findIndex(z => z >= zoom);
        setZoom(step === 0 ? 1 : ZOOMS[Math.max(0, Math.min(ZOOMS.length - 1, i + step))]);
    }));

    if (editable) {
        const input = at("paperFiles");
        input.addEventListener("change", () => {
            const files = [...input.files];
            input.value = "";
            if (files.length) addFiles(files);
        });
        at("addQuestion").addEventListener("click", () => beginOptions(-1));
        root.querySelectorAll("[data-area]").forEach(b => b.addEventListener("click", () => { if (!busy) beginArea(b.dataset.area); }));
        at("modeUndo").addEventListener("click", () => { mode.options.pop(); mode.note = null; render(); });
        at("modeDone").addEventListener("click", finishOptions);
        at("modeCancel").addEventListener("click", () => { endMode(); render(); });
        document.addEventListener("keydown", e => { if (e.key === "Escape" && mode) { endMode(); render(); } });
        at("paperStart").addEventListener("click", async () => {
            const gaps = missing(), total = state.questions.length;
            const note = gaps ? `Dikkat: kâğıttaki ${gaps} numaralı soru listede yok. Böyle devam ederseniz sorular sınavda 1'den ${total}'e kadar sırayla numaralanır.\n\n` : "";
            if (busy || !confirm(`Kâğıtta ${total} soru var ve hepsinin doğru cevabı işaretli.\n\n${note}Cevap anahtarı onaylansın mı? Öğrenci kâğıtları bu anahtara göre puanlanacak.`)) return;
            setBusy(true);
            try {
                if (dirty) await save();
                const reply = await enqueue(() => send(root.dataset.start, form({})));
                location.href = reply.url;
            } catch (error) {
                say("danger", error.message);
                at("paperStatus").scrollIntoView({ block: "center" });
                setBusy(false);
                render();
            }
        });
        addEventListener("beforeunload", e => { if (dirty) e.preventDefault(); });
    }

    render();
})();
