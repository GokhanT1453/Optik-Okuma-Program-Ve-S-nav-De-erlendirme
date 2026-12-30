// Telefonda çerçeveli kâğıt çekme ekranı: kameranın üstünde dört köşe işareti kâğıdın nereye geleceğini gösterir.
// Çekilen fotoğraf sayfadaki dosya kutusuna konur; kutunun olağan davranışı (otomatik okuma, form gönderimi) sürer.
// Tarayıcılar canlı kamerayı yalnızca https'te açar. Açılamıyorsa aynı çerçeve "böyle tutun" resmi olarak gösterilir ve
// telefonun kendi kamerası kullanılır. Bu betik hiç çalışmazsa dosya kutusu eskisi gibi iş görür.
(function () {
    "use strict";

    const script = document.currentScript;
    const openers = [...document.querySelectorAll("[data-paper-camera]")];
    const inPhoneApp = /OptikSinavApp\//.test(navigator.userAgent);
    if (!openers.length || !inPhoneApp && (!matchMedia("(pointer: coarse)").matches || typeof HTMLDialogElement !== "function")) return;

    const MAX_SIDE = 2400;      // sunucu da görüntüyü bu boyuta indirir
    const MARGIN = .08;         // çerçevenin çevresinden fotoğrafa giren pay: kâğıdın kenarı ve biraz zemin görünmeli
    const ZOOMS = [1, 1.5, 2, 3, 4];
    const HASH = "#kamera";     // https adresine geçince kamera kendiliğinden açılır

    const canUseLive = !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
    const secureUrl = !canUseLive && location.protocol === "http:" && script.dataset.httpsPort
        ? `https://${location.hostname}:${script.dataset.httpsPort}${location.pathname}${location.search}${HASH}` : null;

    let dialog = null, ui = {};
    let options = null, input = null;       // açık olan kâğıt ayarı ve dolduracağı dosya kutusu
    let turnedForm = false;                 // yönü bilinmeyen formda kullanıcı "yatay" seçti
    let stream = null, track = null, attempt = 0;
    let zooms = [], zoomAt = 0;
    let files = [], shot = null, shotUrl = "";
    let frame = null, picture = null;       // çerçevenin ve kamera görüntüsünün ekrandaki yeri

    const icon = path => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${path}"/></svg>`;

    function build() {
        dialog = document.createElement("dialog");
        dialog.className = "pc";
        dialog.setAttribute("aria-label", "Kâğıt çekme ekranı");
        dialog.innerHTML = `
            <div class="pc-view">
                <video playsinline muted></video>
                <img class="pc-shot" alt="Çektiğiniz kâğıt">
                <div class="pc-frame" aria-hidden="true">
                    <div class="pc-paper"></div><div class="pc-marks"></div>
                    <i></i><i></i><i></i><i></i><span class="pc-top">Kâğıdın üstü</span>
                </div>
            </div>
            <div class="pc-bar">
                <button type="button" class="pc-round" data-do="close" aria-label="Kapat">${icon("M6 6l12 12M18 6 6 18")}</button>
                <div class="pc-tools">
                    <button type="button" class="pc-turn" data-do="turn"></button>
                    <button type="button" class="pc-round pc-zoom" data-do="zoomIn" aria-label="Yakınlaştır">${icon("M12 5v14M5 12h14")}</button>
                    <button type="button" class="pc-round pc-zoom" data-do="zoomOut" aria-label="Uzaklaştır">${icon("M5 12h14")}</button>
                    <output class="pc-zoom pc-level">1x</output>
                </div>
            </div>
            <div class="pc-area"></div>
            <div class="pc-foot">
                <div class="pc-hint" role="status">${icon("M4 8.5V6a2 2 0 0 1 2-2h2.5M15.5 4H18a2 2 0 0 1 2 2v2.5M20 15.5V18a2 2 0 0 1-2 2h-2.5M8.5 20H6a2 2 0 0 1-2-2v-2.5M8 9h8M8 12h8M8 15h5")}<span><b></b><small></small></span></div>
                <div class="pc-live">
                    <button type="button" class="pc-side" data-do="native">Telefonun kamerası</button>
                    <button type="button" class="pc-shutter" data-do="shoot" aria-label="Fotoğraf çek"></button>
                    <button type="button" class="pc-side pc-finish" data-do="finish"></button>
                </div>
                <div class="pc-choice">
                    <button type="button" data-do="retake">Yeniden çek</button>
                    <button type="button" class="pc-main" data-do="use">Kullan</button>
                </div>
                <div class="pc-other">
                    <a class="pc-main" data-do="secure">Çerçeveli kamerayı aç</a>
                    <button type="button" class="pc-main" data-do="retry">Yeniden dene</button>
                    <button type="button" data-do="native">Telefonun kamerasıyla çek</button>
                </div>
            </div>`;
        document.body.append(dialog);
        const find = s => dialog.querySelector(s);
        ui = {
            video: find("video"), shot: find(".pc-shot"), frame: find(".pc-frame"), marks: find(".pc-marks"), top: find(".pc-top"),
            area: find(".pc-area"), title: find(".pc-hint b"), text: find(".pc-hint small"), turn: find(".pc-turn"), level: find(".pc-level"),
            finish: find(".pc-finish"), secure: find("[data-do=secure]"), shutter: find(".pc-shutter")
        };
        if (secureUrl) ui.secure.href = secureUrl;
        dialog.addEventListener("click", e => {
            const button = e.target.closest("[data-do]");
            if (button && actions[button.dataset.do]) actions[button.dataset.do]();
        });
        dialog.addEventListener("close", () => { if (!dialog.open) cleanUp(); }); // Esc; olay gecikmeli gelir, ekran yeniden açılmış olabilir
        ui.video.addEventListener("resize", layout);        // telefon çevrilince görüntünün yönü değişir
        ui.video.addEventListener("loadedmetadata", layout);
        new ResizeObserver(layout).observe(ui.area);
        addEventListener("resize", layout);
        // Başka uygulamaya geçince telefon kamerayı keser; dönünce yeniden açılır.
        document.addEventListener("visibilitychange", () => {
            if (!dialog.open || !["opening", "live"].includes(dialog.dataset.state)) return;
            if (document.hidden) stopCamera(); else startCamera();
        });
    }

    function open(button) {
        if (!dialog) build();
        options = JSON.parse(button.dataset.paperCamera);
        input = document.getElementById(options.inputId);
        turnedForm = false;
        files = [];
        document.documentElement.classList.add("pc-lock");
        dialog.showModal();
        if (canUseLive) startCamera();
        else setState("guide");
    }

    function closeDialog() {
        dialog.close();
        cleanUp();
    }

    function cleanUp() {
        stopCamera();
        dropShot();
        document.documentElement.classList.remove("pc-lock");
    }

    /* ---------------- Görünüm ---------------- */

    function setState(state, title, text) {
        dialog.dataset.state = state;
        dialog.classList.toggle("has-secure", !!secureUrl);
        dialog.classList.toggle("has-zoom", state === "live" && zooms.length > 1);
        dialog.classList.toggle("can-turn", options.canTurn && (state === "live" || state === "guide"));
        dialog.classList.toggle("has-pages", files.length > 0);
        ui.shutter.disabled = state !== "live";
        ui.finish.textContent = `Bitir (${files.length} sayfa)`;
        ui.turn.textContent = turnedForm ? "Dikey form" : "Yatay form";
        layout();
        if (title) { ui.title.textContent = title; ui.text.textContent = text || ""; }
        else describe(state);
    }

    function describe(state) {
        const { sideways, wide } = shape();
        const page = options.pages > 1 ? `Sayfa ${files.length + 1} / ${options.pages}: ` : !options.pages ? `Sayfa ${files.length + 1}: ` : "";
        const more = !options.pages && files.length ? " Başka sayfa yoksa “Bitir”e dokunun." : ""; // sayfa sayısı önceden bilinmiyor
        const place = sideways ? (wide ? "Bu form yatay: telefonu yan tutun" : "Bu form dikey: telefonu dik tutun")
            : page ? page + "çerçeveye yerleştirin" : "Kâğıdı çerçeveye yerleştirin";
        if (state === "opening") say("Kamera açılıyor…", "Telefon izin isterse “İzin Ver”e dokunun.");
        else if (state === "live") say(place, more ? more.trim() : options.tip + " Telefonu kâğıda paralel tutun.");
        else if (state === "shot") say("Dört köşe görünüyor, yazılar net mi?", "Eksik veya bulanıksa yeniden çekin.");
        else if (state === "guide" && secureUrl)
            say("Kâğıdı böyle, çerçeveyi dolduracak şekilde çekin", "Çerçeve kamerada da görünsün diye telefon güvenli adrese geçer. İlk seferde “bağlantı gizli değil” uyarısı çıkar; "
                + `sertifikayı kendi bilgisayarınız ürettiği için beklenen bir şeydir. Adres ${location.hostname} ise “Ayrıntılar”dan siteye devam edin.`);
        else if (state === "guide") say("Kâğıdı böyle, çerçeveyi dolduracak şekilde çekin", options.tip + " Telefonu kâğıda paralel tutun.");
    }

    function say(title, text) { ui.title.textContent = title; ui.text.textContent = text; }

    // Yatay form, telefon dikken ekrana ancak yan sığar: çerçeve ekranı doldurur, kullanıcıdan telefonu çevirmesi istenir.
    function shape() {
        let width = options.width, height = options.height;
        if (turnedForm) [width, height] = [height, width];
        const wide = width > height * 1.1, tall = height > width * 1.1, screenWide = innerWidth > innerHeight;
        const sideways = screenWide ? tall : wide;
        return { ratio: sideways ? height / width : width / height, sideways, wide };
    }

    function layout() {
        if (!dialog || !dialog.open || !dialog.dataset.state) return;
        const area = ui.area.getBoundingClientRect(), v = ui.video;
        const full = { left: 0, top: 0, width: dialog.clientWidth, height: dialog.clientHeight };
        if (v.videoWidth && ["live", "shot"].includes(dialog.dataset.state)) {
            const k = Math.min(full.width / v.videoWidth, full.height / v.videoHeight);
            const w = v.videoWidth * k, h = v.videoHeight * k;
            picture = { left: (full.width - w) / 2, top: (full.height - h) / 2, width: w, height: h };
        } else picture = full;

        // Çerçeve hem kamera görüntüsünün hem de düğmelerin dışında kalan alanın içine sığar.
        const padX = picture.width * .04, padY = picture.height * .04;
        const left = Math.max(area.left, picture.left + padX), right = Math.min(area.right, picture.left + picture.width - padX);
        const top = Math.max(area.top, picture.top + padY), bottom = Math.min(area.bottom, picture.top + picture.height - padY);
        const { ratio, sideways } = shape();
        const width = Math.max(0, Math.min(right - left, (bottom - top) * ratio)), height = width / ratio;
        frame = { left: (left + right - width) / 2, top: (top + bottom - height) / 2, width, height };
        place(ui.frame, frame);
        place(ui.shot, { left: area.left, top: area.top, width: area.width, height: area.height });

        ui.top.hidden = sideways;
        ui.marks.replaceChildren(...options.marks.map(m => {
            const mark = document.createElement("b");
            const [x, y, w, h] = sideways ? [1 - m.y - m.h, m.x, m.h, m.w] : [m.x, m.y, m.w, m.h];
            for (const [name, value] of Object.entries({ left: x, top: y, width: w, height: h })) mark.style[name] = value * 100 + "%";
            return mark;
        }));
        if (["live", "guide"].includes(dialog.dataset.state)) describe(dialog.dataset.state);
    }

    function place(element, box) {
        for (const side of ["left", "top", "width", "height"]) element.style[side] = box[side] + "px";
    }

    /* ---------------- Kamera ---------------- */

    async function startCamera() {
        stopCamera();
        const mine = attempt;
        setState("opening");
        try {
            const found = await navigator.mediaDevices.getUserMedia({
                audio: false, video: { facingMode: { ideal: "environment" }, width: { ideal: 3840 }, height: { ideal: 2160 } }
            });
            if (mine !== attempt || !dialog.open) { found.getTracks().forEach(t => t.stop()); return; } // beklerken kapatıldı
            stream = found;
            track = found.getVideoTracks()[0];
            track.addEventListener("ended", () => { if (mine === attempt) setState("problem", "Kamera bağlantısı kesildi", "Yeniden deneyin ya da telefonun kendi kamerasını kullanın."); });
            ui.video.srcObject = found;
            await ui.video.play();
            if (mine !== attempt) return;
            const range = (track.getCapabilities ? track.getCapabilities() : {}).zoom;
            zooms = range ? ZOOMS.filter(z => z >= range.min && z <= range.max) : [];
            zoomAt = 0;
            ui.level.textContent = "1x";
            setState("live");
        } catch (error) {
            if (mine !== attempt || !dialog.open) return;
            stopCamera();
            if (error.name === "NotAllowedError")
                setState("problem", "Kamera izni verilmedi", "Tarayıcının site ayarlarından kameraya izin verip yeniden deneyin ya da telefonun kendi kamerasını kullanın.");
            else if (error.name === "NotReadableError")
                setState("problem", "Kamera şu an kullanılamıyor", "Kamerayı kullanan başka bir uygulama varsa kapatıp yeniden deneyin.");
            else setState("problem", "Kamera açılamadı", "Telefonun kendi kamerasını kullanabilirsiniz.");
        }
    }

    function stopCamera() {
        attempt++;
        if (stream) stream.getTracks().forEach(t => t.stop());
        stream = track = null;
        zooms = [];
        if (ui.video) ui.video.srcObject = null;
    }

    async function zoomBy(step) {
        const next = zoomAt + step;
        if (!track || next < 0 || next >= zooms.length) return;
        try {
            await track.applyConstraints({ advanced: [{ zoom: zooms[next] }] });
            zoomAt = next;
            ui.level.textContent = String(zooms[next]).replace(".", ",") + "x";
        } catch { zooms = []; setState("live"); } // telefon yakınlaştırmayı desteklemiyor
    }

    // Çerçeve ve çevresindeki pay kırpılır: kâğıt, sunucunun sakladığı boyutta olabildiğince ayrıntılı kalır.
    function shoot() {
        const v = ui.video, k = v.videoWidth / picture.width, pad = MARGIN * Math.max(frame.width, frame.height);
        const x = Math.max(0, (frame.left - picture.left - pad) * k), y = Math.max(0, (frame.top - picture.top - pad) * k);
        const w = Math.min(v.videoWidth, (frame.left - picture.left + frame.width + pad) * k) - x;
        const h = Math.min(v.videoHeight, (frame.top - picture.top + frame.height + pad) * k) - y;
        const scale = Math.min(1, MAX_SIDE / Math.max(w, h));
        const canvas = document.createElement("canvas");
        canvas.width = Math.round(w * scale);
        canvas.height = Math.round(h * scale);
        const pen = canvas.getContext("2d");
        pen.imageSmoothingQuality = "high";
        pen.drawImage(v, x, y, w, h, 0, 0, canvas.width, canvas.height);
        ui.shutter.disabled = true;
        canvas.toBlob(blob => {
            if (!dialog.open) return;
            if (!blob) { setState("problem", "Fotoğraf alınamadı", "Yeniden deneyin ya da telefonun kendi kamerasını kullanın."); return; }
            dropShot();
            shot = blob;
            shotUrl = URL.createObjectURL(blob);
            ui.shot.src = shotUrl;
            setState("shot");
        }, "image/jpeg", .92);
    }

    function dropShot() {
        if (shotUrl) URL.revokeObjectURL(shotUrl);
        shot = null;
        shotUrl = "";
        if (ui.shot) ui.shot.removeAttribute("src");
    }

    function backToLive() {
        dropShot();
        if (stream && track.readyState === "live") setState("live"); else startCamera();
    }

    /* ---------------- Fotoğrafı sayfaya verme ---------------- */

    function use() {
        files.push(new File([shot], `kagit-${files.length + 1}.jpg`, { type: "image/jpeg" }));
        if (!options.pages || files.length < options.pages) backToLive(); else finish();
    }

    function finish() {
        const box = new DataTransfer(), target = input;
        files.forEach(f => box.items.add(f));
        closeDialog();
        target.files = box.files;
        target.dispatchEvent(new Event("change", { bubbles: true }));
    }

    function useNative() {
        const target = input, single = options.pages === 1;
        closeDialog();
        if (single) target.setAttribute("capture", "environment"); // çok sayfada galeriden toplu seçim de yapılabilsin
        target.click();
        target.removeAttribute("capture");
    }

    const actions = {
        close: closeDialog,
        turn: () => { turnedForm = !turnedForm; setState(dialog.dataset.state); },
        zoomIn: () => zoomBy(1),
        zoomOut: () => zoomBy(-1),
        shoot, use, finish,
        retake: backToLive,
        retry: startCamera,
        native: useNative
    };

    for (const button of openers) {
        const target = document.getElementById(JSON.parse(button.dataset.paperCamera).inputId);
        if (!target) continue;
        const sync = () => { button.disabled = target.disabled; };
        sync();
        new MutationObserver(sync).observe(target, { attributes: true, attributeFilter: ["disabled"] });
        target.removeAttribute("capture"); // kamera düğmesi ayrı: kutu galeriden seçmeye de izin versin
        button.hidden = false;
        button.addEventListener("click", () => {
            if (!inPhoneApp) { open(button); return; }
            // Android uygulaması aynı çerçeveyi kendi kamera ekranında gösterir ve fotoğrafları bu kutuya koyar
            prompt("optiksinav:camera", button.dataset.paperCamera);
            target.click();
        });
    }
    if (location.hash === HASH) {
        history.replaceState(null, "", location.pathname + location.search);
        const ready = openers.find(b => !b.hidden && !b.disabled);
        if (ready && canUseLive) open(ready);
    }
})();
