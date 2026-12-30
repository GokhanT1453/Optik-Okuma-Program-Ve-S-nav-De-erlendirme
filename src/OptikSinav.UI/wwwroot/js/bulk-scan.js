// Toplu okutma: dosyalar sırayla yüklenir, sayfalar sırayla okunup kaydedilir. Bir kâğıdın hatası diğerlerini durdurmaz.
(function () {
    "use strict";
    var root = document.getElementById("bulk");
    if (!root) return;

    // Çok sayfalı kâğıtta sayfaların kime ait olduğu: "code" = QR koddan, "sequence" = seçilme sırasından; boşsa her sayfa bir kâğıttır.
    var grouping = root.dataset.grouping, pageCount = Number(root.dataset.pages), booklets = root.dataset.booklets.split("");
    var token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    var input = document.getElementById("bulkFiles"), drop = document.getElementById("bulkDrop");
    var list = document.getElementById("bulkList"), state = document.getElementById("bulkState"), stopButton = document.getElementById("bulkStop");
    var bar = document.getElementById("bulkProgress"), filter = document.getElementById("bulkFilter"), done = document.getElementById("bulkDone");
    var jobs = [], working = false, stopped = false, uploading = "";
    var LABELS = { wait: "Sırada", busy: "Okunuyor", ok: "Puanlandı", review: "Bilgi bekliyor", failed: "Okunamadı", skipped: "Atlandı", stopped: "Durduruldu" };

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) node.className = className;
        if (text) node.textContent = text;
        return node;
    }

    function link(text, url) {
        var a = el("a", "small", text);
        a.href = url;
        a.target = "_blank";
        return a;
    }

    function send(url, fields) {
        var data = new FormData();
        Object.keys(fields).forEach(function (name) {
            [].concat(fields[name]).forEach(function (value) { if (value !== undefined && value !== null) data.append(name, value); });
        });
        return fetch(url, { method: "POST", body: data, headers: { "RequestVerificationToken": token } }).then(function (r) {
            // Oturum bittiyse giriş sayfasına yönlendirilir: yanıt JSON değildir.
            if (r.redirected) throw new Error("Oturumunuz kapanmış. Sayfayı yenileyip yeniden giriş yapın.");
            return r.json().catch(function () { return {}; }).then(function (body) {
                if (!r.ok) throw new Error(body.error || (r.status === 413 ? "Dosya çok büyük." : "Sunucu isteği kabul etmedi (" + r.status + ")."));
                return body;
            });
        }, function () { throw new Error("Sunucuya ulaşılamadı."); });
    }

    // ---------------------------------------------------------------- Satırlar

    function addJob(name, tokens) {
        var job = { name: name, tokens: tokens, status: "wait", data: {}, row: el("li", "bulk-row") };
        jobs.push(job);
        list.appendChild(job.row);
        draw(job);
        return job;
    }

    function set(job, status, data) {
        job.status = status;
        job.data = data || {};
        draw(job);
        refresh();
    }

    function draw(job) {
        var d = job.data, row = job.row;
        row.textContent = "";
        row.className = "bulk-row is-" + job.status;
        var head = el("div", "bulk-head");
        head.appendChild(el("span", "bulk-badge", LABELS[job.status]));
        var who = [d.studentNumber, d.studentName].filter(Boolean).join(" · ");
        head.appendChild(el("span", "fw-semibold", who || job.name));
        if (d.booklet) head.appendChild(el("span", "text-muted", d.booklet + " kitapçığı"));
        if (d.result) head.appendChild(el("span", "bulk-score", d.result + " · " + d.score + " puan"));
        row.appendChild(head);
        if (d.message) row.appendChild(el("div", "bulk-message", d.message));
        if (d.needsNumber || d.needsName || d.needsBooklet) row.appendChild(fixForm(job));

        var foot = el("div", "bulk-foot");
        if (who) foot.appendChild(el("span", "small text-muted", job.name));
        if (d.imageUrl) foot.appendChild(viewer(row, d.imageUrl));
        if (d.editUrl && job.status !== "ok") foot.appendChild(link("Kâğıdı aç", d.editUrl));
        if (job.status === "failed") {
            if (d.retry) {
                var again = el("button", "btn btn-sm btn-outline-primary", "Yeniden dene");
                again.type = "button";
                again.disabled = working;
                again.addEventListener("click", function () { set(job, "wait"); run(function () { return readAll([job]); }); });
                foot.appendChild(again);
            }
            foot.appendChild(link("Elle gir", root.dataset.manual));
        }
        if (foot.childNodes.length) row.appendChild(foot);
    }

    // Kâğıt aynı satırda açılır: telefon uygulamasında yeni sekme yoktur, sayfadan çıkmak listeyi kapatırdı.
    function viewer(row, url) {
        var button = el("button", "btn btn-link btn-sm p-0", "Kâğıdı gör"), image = null;
        button.type = "button";
        button.setAttribute("aria-expanded", "false");
        button.addEventListener("click", function () {
            if (image) { image.remove(); image = null; }
            else {
                image = el("img", "bulk-paper");
                image.src = url;
                image.alt = "Okutulan kâğıt";
                row.appendChild(image);
            }
            button.textContent = image ? "Kâğıdı gizle" : "Kâğıdı gör";
            button.setAttribute("aria-expanded", String(!!image));
        });
        return button;
    }

    // Okunamayan numara, ad veya kitapçık: kâğıttaki el yazısının yanında yazılır.
    function fixForm(job) {
        var d = job.data, form = el("form", "bulk-fix"), id = "fix" + jobs.indexOf(job);
        function field(name, label, value, image, optional) {
            var box = el("div", "bulk-field");
            if (image) {
                var img = el("img", "crop-img");
                img.src = image;
                img.alt = "Kâğıttaki alan: " + label;
                box.appendChild(img);
            }
            var caption = el("label", "form-label", label), control;
            caption.htmlFor = id + name;
            if (name === "booklet") {
                control = el("select", "form-select");
                control.appendChild(new Option("Seçin", ""));
                booklets.forEach(function (b) { control.appendChild(new Option(b, b)); });
            } else {
                control = el("input", "form-control");
                control.value = value || "";
                control.autocomplete = "off";
                if (name === "studentNumber") control.inputMode = "numeric";
            }
            control.id = id + name;
            control.name = name;
            control.required = !optional;
            if (optional) control.placeholder = "Kayıtlı öğrencide boş bırakın";
            box.appendChild(caption);
            box.appendChild(control);
            form.appendChild(box);
        }
        // Numara için ayrı görüntü yoksa ad alanının (kâğıdın üst kısmının) görüntüsü numaranın yanında durur.
        var shared = d.needsNumber && !d.numberImageUrl;
        if (d.needsNumber) field("studentNumber", "Öğrenci numarası", d.studentNumber, d.numberImageUrl || d.nameImageUrl);
        if (d.needsName) field("studentName", "Ad soyad", d.studentName, shared ? null : d.nameImageUrl, d.needsNumber);
        if (d.needsBooklet) field("booklet", "Kitapçık türü", "", null);
        var save = el("button", "btn btn-primary", "Kaydet"), error = el("div", "text-danger small");
        form.appendChild(save);
        form.appendChild(error);

        form.addEventListener("submit", function (e) {
            e.preventDefault();
            var fields = { paperId: d.paperId };
            form.querySelectorAll("input, select").forEach(function (c) { fields[c.name] = c.value; });
            save.disabled = true;
            send(root.dataset.fix, fields).then(function (row) {
                set(job, row.status, row);
                var next = list.querySelector(".bulk-fix input, .bulk-fix select"); // sıradaki eksik
                if (next) next.focus();
            }).catch(function (ex) { error.textContent = ex.message; save.disabled = false; });
        });
        return form;
    }

    // ---------------------------------------------------------------- İlerleme

    function count(status) { return jobs.filter(function (j) { return j.status === status; }).length; }

    function refresh() {
        var total = jobs.filter(function (j) { return !j.earlier; }).length;
        var finished = total - count("wait") - count("busy"), waiting = count("review");
        document.getElementById("countOk").textContent = count("ok");
        document.getElementById("countReview").textContent = waiting;
        document.getElementById("countFailed").textContent = count("failed");
        document.getElementById("countSkipped").textContent = count("skipped");
        var percent = total ? Math.round(100 * finished / total) : 0;
        bar.classList.toggle("d-none", !total && !working);
        bar.setAttribute("aria-valuenow", percent);
        bar.firstElementChild.style.width = percent + "%";
        state.textContent = working ? (uploading || finished + " / " + total + (grouping ? " kâğıt işlendi" : " sayfa işlendi"))
            : (stopped ? "Durduruldu; okunan kâğıtlar kaydedildi." : total ? total + (grouping ? " kâğıdın hepsi işlendi." : " sayfanın hepsi işlendi.") : "")
                + (waiting ? " " + waiting + " kâğıt bilgi bekliyor, eksikleri aşağıda tamamlayın." : "");
        list.classList.toggle("only-open", filter.checked);
    }

    function run(work) {
        working = true;
        stopped = false;
        uploading = "";
        input.disabled = true;
        stopButton.classList.remove("d-none");
        done.classList.add("d-none");
        document.getElementById("bulkWork").classList.remove("d-none");
        refresh();
        work().finally(function () {
            working = false;
            uploading = "";
            input.disabled = false;
            input.value = "";
            stopButton.classList.add("d-none");
            done.classList.remove("d-none");
            jobs.forEach(function (j) { if (j.status === "wait") set(j, "stopped"); else if (j.data.retry) draw(j); });
            refresh();
        });
    }

    // ---------------------------------------------------------------- Yükleme ve okuma

    function each(items, action) {
        return items.reduce(function (chain, item) {
            return chain.then(function () { return stopped ? undefined : action(item); });
        }, Promise.resolve());
    }

    function read(job) {
        set(job, "busy");
        return send(root.dataset.read, { tokens: job.tokens })
            .then(function (row) { set(job, row.status, row); })
            .catch(function (ex) { set(job, "failed", { message: ex.message, retry: true }); });
    }

    function readAll(items) { return each(items, read); }

    function start(files) {
        if (working || !files.length) return;
        var reading = Promise.resolve(), pages = [];
        // Dosya penceresi seçilenleri sırasız verebilir; kameranın verdiği adlar çekim sırasındadır.
        if (grouping === "sequence") files.sort(function (a, b) { return a.name.localeCompare(b.name, "tr", { numeric: true }); });
        run(function () {
            return each(files, function (file) {
                uploading = grouping || !jobs.some(function (j) { return j.status === "wait" || j.status === "busy"; }) ? "Yükleniyor: " + file.name : "";
                refresh();
                return send(root.dataset.upload, { file: file }).then(function (body) {
                    uploading = "";
                    body.pages.forEach(function (p) {
                        if (!p.token) set(addJob(p.name, []), p.blank ? "skipped" : "failed", { message: p.error });
                        else if (grouping) pages.push(p);
                        else {
                            var job = addJob(p.name, [p.token]);
                            reading = reading.then(function () { return stopped ? undefined : read(job); }); // yükleme sürerken okuma da ilerler
                        }
                    });
                    refresh();
                }).catch(function (ex) { set(addJob(file.name, []), "failed", { message: ex.message }); });
            }).then(function () { return grouping === "code" ? readCopies(pages) : grouping ? readSequence(pages) : reading; });
        });
    }

    // Karekodsuz kâğıt: her fotoğrafın kaçıncı sayfa olduğu baskıdan bulunur, sayfalar sıraya göre kâğıtlara ayrılır.
    // Sırası bozuk veya eksik kâğıt okunmaz; bir öğrencinin cevabı başkasına yazılmaz.
    function readSequence(pages) {
        var names = {}, numbers = [], reversed = document.getElementById("bulkReversed").checked;
        return each(pages, function (p) {
            uploading = "Sayfalar tanınıyor: " + (numbers.length + 1) + " / " + pages.length;
            refresh();
            names[p.token] = p.name;
            var likely = numbers.length % pageCount;
            return send(root.dataset.identify, { token: p.token, likely: reversed ? pageCount - 1 - likely : likely })
                .then(function (r) { numbers.push(r.page); }, function () { numbers.push(0); });
        }).then(function () {
            uploading = "";
            if (stopped || !pages.length) return undefined;
            return send(root.dataset.arrange, { tokens: pages.map(function (p) { return p.token; }), pages: numbers, reversed: reversed }).then(function (body) {
                var ready = [];
                body.papers.forEach(function (paper) {
                    var first = names[paper.tokens[0]], last = names[paper.tokens[paper.tokens.length - 1]];
                    var job = addJob(first === last ? first : first + " → " + last, paper.tokens);
                    if (paper.error) set(job, "failed", { message: paper.error, imageUrl: paper.imageUrl }); else ready.push(job);
                });
                if (body.looksReversed) set(addJob("Sayfa sırası", []), "failed", { message: "Sayfalar ters sırada görünüyor. Öyleyse yukarıdaki \"ters sırada\" kutusunu işaretleyip dosyaları yeniden seçin; şimdi okunan kâğıtların doğru öğrenciye ait olduğunu denetleyin." });
                return readAll(ready);
            });
        }).catch(function (ex) { set(addJob("Sayfalar", []), "failed", { message: ex.message }); });
    }

    // Serbest sınav kâğıdı: önce her sayfanın hangi kâğıda ait olduğu QR koddan bulunur, sonra kâğıt kâğıt okunur.
    function readCopies(pages) {
        var copies = {}, order = [], checked = 0;
        return each(pages, function (p) {
            uploading = "Sayfalar kâğıtlara ayrılıyor: " + (++checked) + " / " + pages.length;
            refresh();
            return send(root.dataset.identify, { token: p.token }).then(function (r) {
                if (!copies[r.copyNo]) { copies[r.copyNo] = []; order.push(r.copyNo); }
                copies[r.copyNo].push(p.token);
            }).catch(function (ex) { set(addJob(p.name, [p.token]), "failed", { message: ex.message }); });
        }).then(function () {
            uploading = "";
            return readAll(order.map(function (no) { return addJob("Kopya " + no + " (" + copies[no].length + " sayfa)", copies[no]); }));
        });
    }

    // Önceki okutmadan eksik bilgisi kalmış kâğıtlar
    JSON.parse(root.dataset.pending).forEach(function (row) {
        var job = addJob("Daha önce okutuldu", []);
        job.earlier = true;
        set(job, row.status, row);
        document.getElementById("bulkWork").classList.remove("d-none");
        stopButton.classList.add("d-none");
    });

    input.addEventListener("change", function () { start(Array.prototype.slice.call(input.files)); });
    stopButton.addEventListener("click", function () { stopped = true; state.textContent = "Durduruluyor…"; });
    filter.addEventListener("change", refresh);

    ["dragenter", "dragover"].forEach(function (type) {
        drop.addEventListener(type, function (e) { e.preventDefault(); drop.classList.add("is-over"); });
    });
    ["dragleave", "drop"].forEach(function (type) {
        drop.addEventListener(type, function (e) { e.preventDefault(); drop.classList.remove("is-over"); });
    });
    drop.addEventListener("drop", function (e) { start(Array.prototype.slice.call(e.dataTransfer.files)); });
    window.addEventListener("beforeunload", function (e) { if (working) e.preventDefault(); });
})();