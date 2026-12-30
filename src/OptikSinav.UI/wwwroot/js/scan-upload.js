// Görüntüden OMR okuma: dosyayı sunucuya gönderir, dönen sonuçla form alanlarını doldurur.
// Kayıt yapılmaz; kullanıcı değerleri kontrol edip formu kendisi gönderir.
(function () {
    "use strict";

    var panel = document.querySelector(".upload-panel");
    if (!panel) return;

    var fileInput = document.getElementById("scanFile");
    var button = document.getElementById("scanReadBtn");
    var status = document.getElementById("scanStatus");
    var crops = document.getElementById("scanCrops");

    function setStatus(kind, html) {
        status.innerHTML = '<div class="alert alert-' + kind + ' mb-0 py-2 small">' + html + "</div>";
    }

    function escapeHtml(s) {
        var d = document.createElement("div");
        d.textContent = s;
        return d.innerHTML;
    }

    function setField(id, value) {
        var el = document.getElementById(id);
        if (!el || value === null || value === undefined) return;
        el.value = value;
        el.dispatchEvent(new Event("input", { bubbles: true }));
    }

    // Dosya seçilince otomatik oku (telefonda fotoğraf çekildiği anda)
    fileInput.addEventListener("change", function () { if (fileInput.files.length) button.click(); });

    button.addEventListener("click", function () {
        if (!fileInput.files.length) { setStatus("warning", "Önce bir fotoğraf seçin veya çekin."); return; }

        // Serbest sınav kâğıdında bir öğrencinin tüm sayfaları birlikte gönderilir (sayfalar QR koddan veya baskıdan tanınır).
        var data = new FormData();
        for (var i = 0; i < fileInput.files.length; i++) data.append("images", fileInput.files[i]);
        var token = document.querySelector('input[name="__RequestVerificationToken"]');

        button.disabled = true;
        setStatus("info", '<span class="spinner-border spinner-border-sm me-2"></span>Görüntü okunuyor…');

        fetch(panel.dataset.readUrl, {
            method: "POST",
            body: data,
            headers: token ? { "RequestVerificationToken": token.value } : {}
        })
            .then(function (r) { return r.json().then(function (j) { return { ok: r.ok, body: j }; }); })
            .then(function (res) {
                var b = res.body;
                if (!res.ok) { setStatus("danger", escapeHtml(b.error || "Görüntü okunamadı.")); return; }

                setField("Answers", b.answers);
                setField("StudentNumber", b.studentNumber);
                if (b.studentName) setField("StudentName", b.studentName);
                setField("ImageId", b.imageId);
                // Kitapçık okunamadıysa seçim temizlenir: önceki kâğıdınki yanlışlıkla kalmasın.
                if (document.getElementById("Booklet")) setField("Booklet", b.booklet || "");

                // Kayıtlı şablonda ad / numara alanı tanımlanmamış olabilir: o kırpıntı gösterilmez.
                var nameImg = document.getElementById("scanNameImg");
                var numberImg = document.getElementById("scanNumberImg");
                nameImg.classList.toggle("d-none", !b.nameImageUrl);
                numberImg.classList.toggle("d-none", !b.numberImageUrl);
                if (nameImg.previousElementSibling) nameImg.previousElementSibling.classList.toggle("d-none", !b.nameImageUrl);
                if (numberImg.previousElementSibling) numberImg.previousElementSibling.classList.toggle("d-none", !b.numberImageUrl);
                if (b.nameImageUrl) nameImg.src = b.nameImageUrl;
                if (b.numberImageUrl) numberImg.src = b.numberImageUrl;
                // Öğrenci listesiyle basılmış serbest kâğıtta kimlik QR'dan gelir; el yazısı kırpıntısına gerek yok.
                // Kamerayla kaydedilmiş kâğıtta karekod ve kopya numarası yoktur; kimlik görüntüye bakılarak yazılır.
                var isFreeform = b.copyNo !== undefined && b.copyNo !== null;
                var fromQr = isFreeform && b.nameFromRecord;
                crops.classList.toggle("d-none", !document.getElementById("StudentNumber") || fromQr || (!b.nameImageUrl && !b.numberImageUrl));

                var html = "<strong>Okundu</strong> · " + b.questionCount + " soru · güven %" + Math.round(b.confidence * 100);
                if (b.booklet) html += " · " + b.booklet + " kitapçığı";
                if (isFreeform) html += " · kopya " + b.copyNo;
                if (b.nameFromRecord) html += isFreeform ? " · öğrenci QR koddan tanındı" : " · ad-soyad öğrenci kaydından alındı";
                if (b.warnings && b.warnings.length) {
                    html += "<ul class='mb-0 mt-1'>" + b.warnings.map(function (w) { return "<li>" + escapeHtml(w) + "</li>"; }).join("") + "</ul>";
                    setStatus("warning", html);
                } else {
                    setStatus("success", html + ". Değerleri kontrol edip kaydedin.");
                }
            })
            .catch(function () { setStatus("danger", "Sunucuya ulaşılamadı."); })
            .finally(function () { button.disabled = false; });
    });
})();
