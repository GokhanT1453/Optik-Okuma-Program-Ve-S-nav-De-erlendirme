// Word'den yapıştırılan sorularla sınav kâğıdı ekranı (Views/WordPaper/Index.cshtml).
// Kutudaki her değişiklik kendiliğinden kaydedilir; sorular, doğru şıklar ve sayfalar sunucunun döndüğü halden çizilir.
(() => {
    "use strict";

    const root = document.getElementById("wordPaper");
    if (!root) return;
    const at = id => document.getElementById(id);
    const editable = root.dataset.editable === "1";
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const LETTERS = "ABCDE";
    const box = at("wpBox"), keys = at("wpKeys"), pages = at("wpPages");

    let state = JSON.parse(at("wpState").textContent);
    let filled = false, dirty = false, waiting = 0, timer = 0, downloaded = false;
    let queue = Promise.resolve();

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    /* ---------------- Sunucu ---------------- */

    async function send(url, body, json) {
        let response;
        try {
            response = await fetch(url, {
                method: "POST", body: json ? JSON.stringify(body) : body,
                headers: { RequestVerificationToken: token, ...(json ? { "Content-Type": "application/json" } : {}) }
            });
        } catch { throw new Error("Sunucuya ulaşılamadı. Bağlantınızı kontrol edin; yazdıklarınız kaydedilmedi."); }
        if (response.redirected) throw new Error("Oturumunuz kapanmış. Sayfayı yenileyip yeniden giriş yapın.");
        const reply = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(reply.error || (response.status === 413 ? "Gönderilen içerik çok büyük." : `Sunucu isteği kabul etmedi (${response.status}).`));
        return reply;
    }

    /** İstekler sırayla gider: her biri bir öncekinin döndüğü sürüme göredir. */
    function enqueue(work) {
        waiting++;
        const result = queue.then(work).finally(() => { waiting--; });
        queue = result.catch(() => { });
        return result;
    }

    async function change(fields) {
        state = (await send(root.dataset.save, { version: state.version, ...fields }, true)).state;
        downloaded = false;
        render();
    }

    function saved(text) { at("wpSaved").textContent = text; }

    function edited() {
        dirty = true;
        saved("Kaydediliyor…");
        clearTimeout(timer);
        timer = setTimeout(() => save().catch(() => { }), 700);
        box.classList.toggle("is-empty", isEmpty());
    }

    function save() {
        clearTimeout(timer);
        return enqueue(async () => {
            if (!dirty) return;
            dirty = false;
            try {
                await change({ blocks: contents() });
                if (!dirty) saved("Değişiklikler kaydedildi");
                if (failure) say(null);
            } catch (error) {
                dirty = true;
                saved("Kaydedilemedi");
                say("danger", error.message);
                failure = true;
                throw error;
            }
        });
    }

    let failure = false;
    /** Seçim ve düğme işlemleri: önce kutudaki değişiklikler kaydedilir. */
    async function act(work) {
        try {
            await save();
            await enqueue(work);
            say(null);
        } catch (error) {
            say("danger", error.message);
            render();
        }
    }

    function say(kind, text, busy) {
        const area = at("wpStatus");
        area.textContent = "";
        area.hidden = !text;
        failure = false;
        if (!text) return;
        const alert = el("div", `alert alert-${kind} py-2 mb-0 small`);
        if (busy) alert.append(el("span", "spinner-border spinner-border-sm me-2"));
        alert.append(text);
        area.append(alert);
    }

    /* ---------------- Kutunun içeriği ---------------- */

    const imageUrl = file => `${root.dataset.image}?file=${encodeURIComponent(file)}`;
    const isEmpty = () => !box.textContent.trim() && !box.querySelector("img, table");

    /** Bu sınava yüklenmiş resim. Kutudan kutuya kopyalanırken de tanınır. */
    function ownImage(img) {
        const file = img.getAttribute("data-file");
        if (!file || !(img.getAttribute("src") || "").includes(`${root.dataset.image}?file=${file}`)) return null;
        return { t: "", img: file, w: parseFloat(img.getAttribute("data-w")) || 40, h: parseFloat(img.getAttribute("data-h")) || 30 };
    }

    const contents = () => WordPaste.toBlocks(box, [], ownImage);

    const escape = text => text.replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

    function runHtml(run) {
        if (run.img) return `<img class="wp-img" alt="Sorudaki resim" src="${escape(imageUrl(run.img))}" data-file="${escape(run.img)}" data-w="${+run.w}" data-h="${+run.h}" style="width:${+run.w}mm">`;
        if (run.pic) return "";
        let html = escape(run.t).replace(/\t/g, "&nbsp;&nbsp; ").replace(/ {2}/g, " &nbsp;").replace(/^ | $/g, "&nbsp;");
        if (run.s) html = `<${run.s}>${html}</${run.s}>`;
        if (run.u) html = `<u>${html}</u>`;
        if (run.i) html = `<i>${html}</i>`;
        if (run.b) html = `<b>${html}</b>`;
        return run.m ? `<span class="wp-mark">${html}</span>` : html;
    }

    function blocksHtml(blocks) {
        return blocks.map(b => b.rows
            ? `<table class="wp-table"><tbody>${b.rows.map(r => `<tr>${r.map(c => `<td>${blocksHtml(c) || "<br>"}</td>`).join("")}</tr>`).join("")}</tbody></table>`
            : `<div>${(b.runs || []).map(runHtml).join("") || "<br>"}</div>`).join("");
    }

    /* ---------------- Yapıştırma ---------------- */

    async function pictureBlobs(pictures, data) {
        const pasted = WordPaste.matchPictures(pictures.filter(p => /^file:/i.test(p.src)), data.rtf);
        let next = 0;
        const blobs = [];
        for (const p of pictures) {
            if (/^file:/i.test(p.src)) blobs.push(pasted[next++]);
            else if (/^data:/i.test(p.src)) blobs.push(WordPaste.dataUrlBlob(p.src));
            else blobs.push(await sameSite(p.src)); // başka bir sınavın kutusundan kopyalanmış
        }
        if (pictures.length === 1 && !blobs[0] && data.files.length) blobs[0] = data.files[0];
        return blobs;
    }

    async function sameSite(src) {
        try {
            const url = new URL(src, location.href);
            if (url.origin !== location.origin || !url.pathname.startsWith(root.dataset.image.replace(/\d+$/, ""))) return null; // başka adrese istek gönderilmez
            const response = await fetch(url);
            return response.ok && !response.redirected ? await response.blob() : null;
        } catch { return null; }
    }

    async function upload(blob, width, height) {
        const form = new FormData();
        form.append("image", blob, blob.type === "image/jpeg" ? "resim.jpg" : "resim.png");
        const reply = await send(root.dataset.add, form);
        const w = (width || reply.width) * WordPaste.MM, h = width && height ? height * WordPaste.MM : w * reply.height / reply.width;
        return { t: "", img: reply.file, w: Math.round(w * 100) / 100, h: Math.round(h * 100) / 100 };
    }

    async function paste(data) {
        const range = caret();
        let blocks, pictures = [];
        if (data.html) {
            const source = WordPaste.fromHtml(data.html);
            pictures = source.pictures;
            blocks = WordPaste.toBlocks(source.page.body, pictures, ownImage);
        }
        if (!blocks || !blocks.some(b => b.rows || b.runs.length))
            blocks = data.files.length ? data.files.map(f => { const pic = { src: "file:", file: f }; pictures.push(pic); return { runs: [{ pic }] }; }) : WordPaste.fromText(data.text || "");

        let missing = 0;
        if (pictures.length) {
            box.contentEditable = "false"; // resimler yüklenirken imlecin yeri değişmesin
            try {
                const blobs = pictures[0].file ? pictures.map(p => p.file) : await pictureBlobs(pictures, data);
                const uploaded = new Map();
                for (const [i, pic] of pictures.entries()) {
                    say("info", `Resimler alınıyor (${i + 1} / ${pictures.length})…`, true);
                    try { if (blobs[i]) uploaded.set(pic, await upload(blobs[i], pic.width, pic.height)); }
                    catch (error) { if (/Sunucuya|Oturum|en çok/.test(error.message)) throw error; }
                    if (!uploaded.has(pic)) missing++;
                }
                const fill = list => list.forEach(b => b.rows ? b.rows.forEach(r => r.forEach(fill)) : b.runs = b.runs.map(r => r.pic ? uploaded.get(r.pic) || { t: "[resim]" } : r));
                fill(blocks);
                say(null);
            } catch (error) {
                say("danger", error.message);
                return;
            } finally { box.contentEditable = "true"; }
        }

        insert(blocks, range);
        edited();
        await save().catch(() => { });
        if (missing && !failure)
            say("warning", `${missing} resim alınamadı; yerine “[resim]” yazıldı. O resmi Word'de seçip tek başına kopyalayın veya ekran alıntısını alın, “[resim]” yazısını seçip yapıştırın.`);
    }

    function caret() {
        const selection = getSelection();
        return selection.rangeCount && box.contains(selection.anchorNode) ? selection.getRangeAt(0).cloneRange() : null;
    }

    function insert(blocks, range) {
        while (blocks.length > 1 && !blocks[blocks.length - 1].rows && !blocks[blocks.length - 1].runs.length) blocks.pop();
        const inline = blocks.length === 1 && blocks[0].runs;
        const html = inline ? blocks[0].runs.map(runHtml).join("") : blocksHtml(blocks);
        if (!html) return;
        box.focus();
        const selection = getSelection();
        if (isEmpty()) box.innerHTML = "<div><br></div>";
        if (!range || !box.contains(range.startContainer)) {
            range = document.createRange();
            range.selectNodeContents(box.lastElementChild || box);
            range.collapse(false);
        }
        selection.removeAllRanges();
        selection.addRange(range);
        // execCommand geri almayı (Ctrl+Z) bozmaz.
        if (!document.execCommand("insertHTML", false, html)) box.insertAdjacentHTML("beforeend", html);
    }

    async function read(transfer) {
        return {
            html: transfer.getData("text/html"), rtf: transfer.getData("text/rtf"), text: transfer.getData("text/plain"),
            files: [...transfer.files].filter(f => f.type.startsWith("image/"))
        };
    }

    if (editable) {
        document.execCommand("defaultParagraphSeparator", false, "div");
        box.addEventListener("paste", e => { e.preventDefault(); read(e.clipboardData).then(paste); });
        box.addEventListener("drop", e => {
            e.preventDefault();
            const spot = document.caretRangeFromPoint?.(e.clientX, e.clientY);
            if (spot && box.contains(spot.startContainer)) { getSelection().removeAllRanges(); getSelection().addRange(spot); }
            read(e.dataTransfer).then(paste);
        });
        box.addEventListener("dragstart", e => e.preventDefault());
        box.addEventListener("input", edited);
        addEventListener("beforeunload", e => { if (dirty || waiting) e.preventDefault(); });
    }

    /* ---------------- Doğru şıklar ---------------- */

    let shown = "";
    function renderKeys() {
        const shape = JSON.stringify(state.questions.map(q => [q.sign, q.options]));
        if (shape !== shown) {
            shown = shape;
            keys.textContent = "";
            state.questions.forEach((q, i) => {
                const row = el("div", "wp-q");
                row.setAttribute("role", "group");
                row.setAttribute("aria-label", `${i + 1}. soru`);
                row.append(el("b", null, i + 1));
                for (let o = 0; o < q.options; o++) {
                    const letter = el("button", "wp-letter", LETTERS[o]);
                    letter.type = "button";
                    letter.disabled = !editable;
                    letter.setAttribute("aria-label", `${i + 1}. soru ${LETTERS[o]}`);
                    letter.addEventListener("click", () => pick(i, LETTERS[o]));
                    row.append(letter);
                }
                keys.append(row);
            });
        }
        state.questions.forEach((q, i) => {
            keys.children[i].classList.toggle("is-open", !q.answer);
            keys.children[i].querySelectorAll("button").forEach((b, o) => b.setAttribute("aria-pressed", String(q.answer === LETTERS[o])));
        });
        at("wpKeysTitle").hidden = !state.questions.length;
    }

    function pick(index, answer) {
        const q = state.questions[index];
        if (q.answer === answer) return;
        q.answer = answer; // sunucunun yanıtı beklenmeden görünsün
        renderKeys();
        const count = state.questions.length;
        act(() => {
            const now = state.questions[index]; // bekleyen yazı değişikliği kaydedilince sorunun imzası değişir
            if (state.questions.length !== count || now.options <= LETTERS.indexOf(answer)) throw new Error("Sorular değişti; doğru şıkkı yeniden seçin.");
            return change({ question: index, sign: now.sign, answer });
        });
    }

    /* ---------------- Kâğıt ---------------- */

    function renderPages() {
        const urls = filled ? state.filledPages : state.pages;
        while (pages.children.length > urls.length) pages.lastElementChild.remove();
        urls.forEach((url, i) => {
            let page = pages.children[i];
            if (!page) {
                page = el("div", "wp-page");
                const image = el("img");
                image.alt = `Basılacak kâğıdın ${i + 1}. sayfası`;
                image.width = 1191;
                image.height = 1684;
                page.append(image);
                pages.append(page);
            }
            if (page.dataset.url === url) return;
            page.dataset.url = url;
            page.classList.add("is-loading");
            const image = page.firstElementChild, ready = new Image(); // yenisi gelene kadar eskisi durur
            const done = () => { if (page.dataset.url !== url) return; image.src = url; page.classList.remove("is-loading"); };
            ready.onload = ready.onerror = done;
            ready.src = url;
        });
    }

    function press(id, on) { at(id).setAttribute("aria-pressed", String(on)); }

    function render() {
        renderKeys();
        renderPages();
        const message = at("wpMessage");
        message.textContent = state.summary;
        message.classList.toggle("is-open", state.open && !!state.summary);
        const notes = at("wpNotes");
        notes.textContent = "";
        for (const note of state.notes) notes.append(el("li", note.error ? "is-error" : null, note.text));
        at("wpStale").hidden = !state.stale || downloaded;
        press("wpEmpty", !filled);
        press("wpFilled", filled);
        press("wpTwo", state.columns === 2);
        press("wpOne", state.columns === 1);
        at("wpPaper").hidden = !state.pages.length;
        for (const link of [at("wpPdf"), at("wpWord")]) {
            link.classList.toggle("disabled", !state.canPrint);
            link.setAttribute("aria-disabled", String(!state.canPrint));
        }
        const start = at("wpStart");
        if (start) start.disabled = state.open || !state.canPrint;
    }

    at("wpEmpty").addEventListener("click", () => { filled = false; render(); });
    at("wpFilled").addEventListener("click", () => { filled = true; render(); });
    if (editable) {
        at("wpTwo").addEventListener("click", () => { if (state.columns !== 2) act(() => change({ columns: 2 })); });
        at("wpOne").addEventListener("click", () => { if (state.columns !== 1) act(() => change({ columns: 1 })); });
        at("wpStart").addEventListener("click", () => act(async () => {
            const reply = await send(root.dataset.start, new FormData());
            waiting = 0;
            dirty = false;
            location.href = reply.url;
        }));
    }
    for (const link of [at("wpPdf"), at("wpWord")])
        link.addEventListener("click", async e => {
            if (!state.canPrint) { e.preventDefault(); return; }
            if (dirty || waiting) {
                e.preventDefault();
                try { await save(); } catch { return; }
                if (state.canPrint) location.href = link.href;
            }
            downloaded = true;
            render();
        });

    const start = JSON.parse(at("wpBlocks").textContent);
    if (start.length) box.innerHTML = blocksHtml(start);
    box.classList.toggle("is-empty", isEmpty());
    render();
})();
