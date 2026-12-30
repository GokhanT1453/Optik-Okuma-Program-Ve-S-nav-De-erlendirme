// Oturum süresi: 15 dakika işlem yapılmayınca oturumu sunucu kapatır. Bu betik son dakikada uyarır, süre bitince giriş
// sayfasını açar. Yazı yazmak gibi sunucuya istek göndermeyen çalışmayı da sunucuya bildirir.
(function () {
    "use strict";
    const box = document.getElementById("sessionWarning");
    if (!box) return;

    const WARN = 60, REPORT = 30, ASK = 10;        // saniye: uyarının süresi, çalışmayı bildirme ve kalan süreyi sorma aralığı
    const seconds = document.getElementById("sessionSeconds"), logout = box.querySelector("form");
    const now = () => Date.now() / 1000;           // bilgisayar uykudayken de ilerler
    let end = now() + Number(box.dataset.left);    // oturumun kapanacağı an
    let reported = now(), asked = -Infinity, worked = false, busy = false;

    function leave() {
        clearInterval(timer);
        // "Kaydedilmemiş değişiklik var" sorusu, ayrılmış kullanıcının sayfasını açıkta bırakmasın
        addEventListener("beforeunload", e => e.stopImmediatePropagation(), true);
        location.replace(box.dataset.login + "?oturum=kapandi&returnUrl=" + encodeURIComponent(location.pathname + location.search));
    }

    // Kalan süreyi sunucu bilir: kullanıcı başka bir sekmede çalışıyor olabilir.
    async function ask(extend) {
        if (busy) return;
        busy = true;
        asked = now();
        if (extend) { reported = now(); worked = false; }
        try {
            const response = await fetch(extend ? box.dataset.extend : box.dataset.status, extend ? { method: "POST", body: new URLSearchParams(new FormData(logout)) } : { cache: "no-store" });
            if (response.redirected) { leave(); return; } // oturum kapanmış
            if (response.ok) end = now() + (await response.json()).left;
        } catch { /* bağlantı yok: birazdan yeniden sorulur */ }
        busy = false;
        show();
    }

    function show() {
        const left = Math.ceil(end - now());
        seconds.textContent = Math.max(0, left);
        if (left > WARN) { if (box.open) box.close(); }
        else if (!box.open && end - now() > 0) box.showModal();
    }

    function tick() {
        const left = end - now();
        if (left <= WARN && !box.open || box.open) {
            if (now() - asked >= (left <= 0 ? 2 : ASK)) ask(false);
            else if (box.open) show();
        } else if (worked && now() - reported >= REPORT) ask(true);
    }

    for (const type of ["pointerdown", "keydown", "wheel", "touchmove", "input"])
        addEventListener(type, () => { if (!box.open) worked = true; }, { capture: true, passive: true });
    document.getElementById("sessionExtend").addEventListener("click", () => ask(true));
    box.addEventListener("cancel", e => { e.preventDefault(); ask(true); }); // Esc
    const timer = setInterval(tick, 1000);
})();
