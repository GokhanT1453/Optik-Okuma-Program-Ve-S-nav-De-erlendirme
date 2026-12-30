// Android uygulamasının içinde yazdırmayı telefonun yazdırma ekranı yapar ("PDF olarak kaydet" de oradadır).
// Uygulama, "optiksinav:" ile başlayan prompt çağrılarını kendisi karşılar.
if (/OptikSinavApp\//.test(navigator.userAgent)) window.print = function () { window.prompt("optiksinav:print"); };

// Cevap giriş alanları için canlı sayaç: boşluklar hariç karakter sayısını (= soru sayısı)
// beklenen soru sayısıyla karşılaştırır. Kesin doğrulama sunucu tarafında yapılır.
(function () {
    "use strict";

    document.querySelectorAll("textarea[data-answer-counter]").forEach(function (input) {
        var counter = document.querySelector(input.dataset.answerCounter);
        var expected = parseInt(input.dataset.expected || "0", 10);
        if (!counter) return;

        function update() {
            var value = input.value.replace(/\s+/g, "");
            var count = value.length;
            var unclear = (value.match(/\?/g) || []).length;

            if (expected > 0) {
                counter.textContent = count + " / " + expected + (unclear ? " · " + unclear + " belirsiz" : "");
                counter.className = "small fw-semibold " + (count === expected ? (unclear ? "text-warning" : "text-success") : "text-danger");
            } else {
                counter.textContent = count + " soru";
            }
        }

        input.addEventListener("input", update);
        update();
    });
})();
