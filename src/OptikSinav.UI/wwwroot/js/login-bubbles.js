// Giriş sayfasının hareketli baloncukları ve sayfa yenilenmeden giriş.
// 150 baloncuk sırayla optik form → sütun grafik → onay işareti → "100" şeklini alır.
// Bu betik çalışmazsa (ya da kullanıcı hareketi azaltmışsa) form normal yoldan gönderilir.
(function () {
    "use strict";

    const COUNT = 150, HOLD = 4.8;                 // baloncuk sayısı, bir şeklin ekranda kalma süresi (sn)
    const SLOW = { total: 2.1, spread: .8 };       // olağan şekil değiştirme
    const QUICK = { total: .9, spread: .3 };       // giriş başarılı olunca
    const COLORS = ["#12245a", "#1d3a8a", "#257de0", "#6fa5ee"];
    const CAPTIONS = ["Kâğıdı okutun", "Dağılımı görün", "Sonuçları kesinleştirin", "Başarıyı izleyin"];
    const TICK = 2;                                // onay işaretinin şekil sırası

    const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
    const find = selector => document.querySelector(selector);
    const stage = find(".stage"), canvas = find(".bubbles"), pen = canvas.getContext("2d");
    const shapeBox = find(".shape"), caption = find(".caption");
    const clamp = value => Math.min(1, Math.max(0, value));
    const now = () => performance.now() / 1000;

    const dots = Array.from({ length: COUNT }, (_, i) => ({
        delay: Math.random(), bend: Math.random() - .5, color: COLORS[i * 7 % 4], pushX: 0, pushY: 0, from: null, at: null
    }));
    // Arkada süzülen harfli baloncuklar: kartın camından bulanık görünür
    const drifting = Array.from({ length: 34 }, (_, i) => ({
        x: Math.random(), y: (i * .618) % 1, r: 13 + i * 7 % 24, speed: .006 + Math.random() * .012, letter: "ABCDE"[i % 5], filled: i % 3 === 0
    }));

    let width = 0, height = 0, shapes = [], quiet = [];
    let current = still ? 1 : 0, since = 0, pace = SLOW, busy = false, captionTimer = 0;
    let mouse = { x: -999, y: -999 };

    /* ---------------- Şekiller (−0,5 … 0,5 birim kare içinde) ---------------- */

    // Çizilen şeklin içini eşit aralıklı noktalarla doldurur.
    function sample(draw) {
        const paper = document.createElement("canvas");
        paper.width = paper.height = 200;
        const c = paper.getContext("2d", { willReadFrequently: true });
        c.lineCap = c.lineJoin = "round";
        draw(c);
        const pixels = c.getImageData(0, 0, 200, 200).data;
        let best = [];
        for (let gap = 14; gap > 5; gap -= .1) { // sığan en sık aralık aranır
            const points = [];
            for (let y = 4, row = 0; y < 200; y += gap * .87, row++)
                for (let x = 4 + (row % 2) * gap / 2; x < 200; x += gap)
                    if (pixels[(Math.round(y) * 200 + Math.round(x)) * 4 + 3] > 128)
                        points.push({ x: x / 200 - .5, y: y / 200 - .5, r: gap * .38 / 200, fill: 1 });
            if (points.length > COUNT) break;
            best = points;
        }
        while (best.length < COUNT) best.push({ ...best[Math.floor(Math.random() * best.length)] });
        return best;
    }

    // Üç sütunlu, 30 soruluk optik form
    function formShape() {
        const unit = 1 / 17.4;
        return Array.from({ length: COUNT }, (_, i) => {
            const block = Math.floor(i / 50), row = Math.floor(i % 50 / 5), option = i % 5;
            return { x: (block * 6.2 + option + .5) * unit - .5, y: (row - 4.5) * unit * 1.55, r: unit * .38, fill: (row * 3 + block * 2 + row * row) % 5 === option ? 1 : 0 };
        });
    }

    // Beş sütunlu dağılım grafiği: (3+9+17+14+7) × 3 = 150 baloncuk
    function barShape() {
        const unit = 1 / 21.4, points = [];
        [3, 9, 17, 14, 7].forEach((rows, bar) => {
            for (let row = 0; row < rows; row++)
                for (let c = 0; c < 3; c++) points.push({ x: (bar * 4.6 + c + .5) * unit - .5, y: .42 - row * unit, r: unit * .4, fill: 1 });
        });
        return points;
    }

    const tickShape = c => { c.lineWidth = 32; c.beginPath(); c.moveTo(28, 108); c.lineTo(80, 156); c.lineTo(174, 46); c.stroke(); };
    const hundredShape = c => {
        c.lineWidth = 21;
        c.beginPath(); c.moveTo(14, 78); c.lineTo(36, 58); c.lineTo(36, 142); c.stroke();
        for (const x of [88, 158]) { c.beginPath(); c.ellipse(x, 100, 21, 42, 0, 0, 7); c.stroke(); }
    };

    // Baloncuklar soldan sağa eşlenir; böylece dönüşürken birbirinin içinden karmaşık geçmezler.
    const leftToRight = points => points.map((p, i) => [p, i]).sort((a, b) => a[0].x - b[0].x || a[0].y - b[0].y);
    const form0 = formShape(), order = leftToRight(form0).map(entry => entry[1]);
    const unitShapes = [form0, ...[barShape(), sample(tickShape), sample(hundredShape)].map(points => {
        const sorted = [];
        leftToRight(points).forEach(([p], i) => sorted[order[i]] = p);
        return sorted;
    })];

    /* ---------------- Yerleşim ---------------- */

    function layout() {
        const ratio = Math.min(devicePixelRatio || 1, 2), origin = stage.getBoundingClientRect();
        width = stage.clientWidth; height = stage.clientHeight;
        canvas.width = width * ratio; canvas.height = height * ratio;
        pen.setTransform(ratio, 0, 0, ratio, 0, 0);

        const box = shapeBox.getBoundingClientRect(), size = box.width;
        const x = box.left - origin.left + size / 2, y = box.top - origin.top + box.height / 2;
        shapes = unitShapes.map(points => points.map(p => ({ x: x + p.x * size, y: y + p.y * size, r: p.r * size, fill: p.fill })));
        dots.forEach((dot, i) => dot.from = dot.at ? shapes[current][i] : { x: dot.delay * width * .7, y: height * (1.1 + dot.bend * .3), r: shapes[0][i].r, fill: 0 });

        // Harfli baloncuklar ana şeklin, yazının ve logonun üstüne gelmez
        quiet = [[".scene-inner", 1.25], [".brand", 1.3]].map(([selector, margin]) => {
            const r = find(selector).getBoundingClientRect();
            return { x: r.left - origin.left + r.width / 2, y: r.top - origin.top + r.height / 2, rx: r.width / 2 * margin, ry: r.height / 2 * margin + 10 };
        });
        if (still) draw();
    }

    function say(text) {
        caption.classList.add("is-changing");
        clearTimeout(captionTimer);
        captionTimer = setTimeout(() => { caption.textContent = text; caption.classList.remove("is-changing"); }, still || pace === QUICK ? 0 : 400);
    }

    function change(next, speed, text) {
        dots.forEach(dot => dot.from = { ...dot.at });
        current = next; pace = speed; since = now();
        say(text);
    }

    /* ---------------- Çizim ---------------- */

    function circle(x, y, r) { pen.beginPath(); pen.arc(x, y, r, 0, Math.PI * 2); }

    function draw() {
        const t = still ? 0 : now();
        if (!still && !busy && t - since > HOLD) { const next = (current + 1) % shapes.length; change(next, SLOW, CAPTIONS[next]); }
        pen.clearRect(0, 0, width, height);

        pen.textAlign = "center"; pen.textBaseline = "middle"; pen.lineWidth = 1.5;
        pen.fillStyle = pen.strokeStyle = "#4a86dd";
        for (const b of drifting) {
            const x = b.x * width + Math.sin(t * .3 + b.y * 9) * 22, y = ((b.y - t * b.speed) % 1 + 1) % 1 * (height + 100) - 50;
            const visible = Math.min(...quiet.map(q => clamp((Math.hypot((x - q.x) / (q.rx + b.r), (y - q.y) / (q.ry + b.r)) - .92) * 4)));
            if (!visible) continue;
            circle(x, y, b.r);
            if (b.filled) { pen.globalAlpha = visible * .34; pen.fill(); } else { pen.globalAlpha = visible * .5; pen.stroke(); }
            pen.globalAlpha = visible * .6;
            pen.font = `600 ${b.r * .85}px "Segoe UI", system-ui, sans-serif`;
            pen.fillText(b.letter, x, y + 1);
        }

        pen.lineWidth = 1.6;
        dots.forEach((dot, i) => {
            const a = dot.from, b = shapes[current][i];
            let p = still ? 1 : clamp((t - since - dot.delay * pace.spread) / (pace.total - pace.spread));
            p = p < .5 ? 4 * p ** 3 : 1 - (-2 * p + 2) ** 3 / 2;
            const dx = b.x - a.x, dy = b.y - a.y, length = Math.hypot(dx, dy) || 1;
            const arc = Math.sin(Math.PI * p) * dot.bend * Math.min(height * .42, length); // düz değil, yay çizerek uçar
            dot.at = { x: a.x + dx * p - dy / length * arc, y: a.y + dy * p + dx / length * arc, r: a.r + (b.r - a.r) * p, fill: a.fill + (b.fill - a.fill) * p };

            let { x, y } = dot.at;
            if (!still) { x += Math.sin(t * 1.1 + i) * 1.3; y += Math.cos(t * .9 + i * 2) * 1.3; }
            const mx = x - mouse.x, my = y - mouse.y, distance = Math.hypot(mx, my) || 1, push = distance < 95 ? (95 - distance) * .55 : 0;
            dot.pushX += (mx / distance * push - dot.pushX) * .12;
            dot.pushY += (my / distance * push - dot.pushY) * .12;
            x += dot.pushX; y += dot.pushY;

            pen.fillStyle = pen.strokeStyle = dot.color;
            pen.globalAlpha = dot.at.fill * .1; circle(x, y, dot.at.r * 1.8); pen.fill();
            pen.globalAlpha = dot.at.fill; circle(x, y, dot.at.r); pen.fill();
            pen.globalAlpha = .75 * (1 - dot.at.fill); pen.stroke();
        });
        pen.globalAlpha = 1;
    }

    stage.addEventListener("pointermove", e => { const r = stage.getBoundingClientRect(); mouse = { x: e.clientX - r.left, y: e.clientY - r.top }; });
    stage.addEventListener("pointerleave", () => mouse = { x: -999, y: -999 });

    caption.textContent = CAPTIONS[current];
    since = now();
    layout();
    const resized = new ResizeObserver(layout);
    resized.observe(stage);
    resized.observe(shapeBox);
    if (still) return; // hareket istenmiyorsa duran bir grafik ve normal form gönderimi yeter

    (function loop() { if (!document.hidden) draw(); requestAnimationFrame(loop); })();

    /* ---------------- Sayfa yenilenmeden giriş ---------------- */

    const form = document.getElementById("loginForm"), button = document.getElementById("loginButton");
    const label = button.querySelector(".btn-label"), spinner = button.querySelector(".spinner-border"), labelText = label.textContent;

    // Sunucu girişi kabul etti: baloncuklar onay işaretinde toplanır, sonra gidilecek sayfa açılır.
    function welcome(url) {
        find(".login-alerts").replaceChildren(); // önceki denemenin uyarısı kalmasın
        change(TICK, QUICK, "Hoş geldiniz");
        label.textContent = "✓ Hoş geldiniz";
        spinner.classList.add("d-none");
        setTimeout(() => location.assign(url), 1100);
    }

    function retry() {
        busy = false; since = now();
        say(CAPTIONS[current]);
        label.textContent = labelText;
        spinner.classList.add("d-none");
        button.disabled = false;
        const password = document.getElementById("Password");
        password.value = "";
        password.focus();
    }

    // Sunucunun döndürdüğü giriş sayfasından yalnızca hata mesajları alınır.
    function showErrors(html) {
        const page = new DOMParser().parseFromString(html, "text/html"), alerts = page.querySelector(".login-alerts");
        if (!alerts) return false;
        find(".login-alerts").replaceWith(alerts);
        document.querySelectorAll("[data-valmsg-for]").forEach(slot => {
            const fresh = page.querySelector(`[data-valmsg-for="${slot.dataset.valmsgFor}"]`);
            if (fresh) slot.textContent = fresh.textContent;
        });
        return true;
    }

    function showMessage(text) {
        const box = document.createElement("div");
        box.className = "alert alert-danger";
        box.setAttribute("role", "alert");
        box.textContent = text;
        find(".login-alerts").replaceChildren(box);
    }

    form.addEventListener("submit", async event => {
        if (window.jQuery && jQuery.fn.valid && !jQuery(form).valid()) return; // eksik alanı jquery-validation gösterir
        event.preventDefault();
        if (busy) return;
        busy = true;
        say("Kontrol ediliyor…");
        try {
            const response = await fetch(form.action, { method: "POST", body: new URLSearchParams(new FormData(form)) });
            if (response.redirected) {
                // Yine giriş sayfasına dönüldüyse (ör. çerez kaydedilemedi) "Hoş geldiniz" denmez
                if (new URL(response.url).pathname === new URL(form.action).pathname) location.assign(response.url);
                else welcome(response.url);
                return;
            }
            if (response.status === 429) { showMessage(await response.text()); retry(); return; } // çok fazla deneme
            if (response.ok && showErrors(await response.text())) { retry(); return; }
        } catch { /* aşağıda normal yoldan gönderilir */ }
        form.submit();
    });

    // Geri tuşuyla dönülünce sayfa kilitli düğmeyle bellekten açılmasın
    addEventListener("pageshow", event => { if (event.persisted) location.reload(); });
})();
