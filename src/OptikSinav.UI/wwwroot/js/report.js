// Rapordaki "Geçme notu" kutusu: değişince geçen ve kalan öğrenci sayısını yeniden hesaplar.
// Geçme notu sınavda saklanmaz; bu tarayıcıda, toplam puana göre hatırlanır (100 üzerinden ve 50 üzerinden sınavlar karışmaz).
(function () {
    "use strict";

    var input = document.getElementById("passMark");
    if (!input) return;

    var scores = JSON.parse(input.dataset.scores);
    var max = Number(input.max);
    var key = "gecmeNotu:" + max;

    function percent(count) {
        return scores.length ? "%" + Math.round(100 * count / scores.length) : "–";
    }

    function update() {
        var mark = input.valueAsNumber;
        if (!(mark >= 0 && mark <= max)) return false; // boş veya aralık dışı: son geçerli sonuç kalır
        var passed = scores.filter(function (s) { return s >= mark; }).length;
        document.getElementById("passedCount").textContent = passed;
        document.getElementById("passedShare").textContent = percent(passed);
        document.getElementById("failedCount").textContent = scores.length - passed;
        document.getElementById("failedShare").textContent = percent(scores.length - passed);
        return true;
    }

    var saved = null;
    try { saved = localStorage.getItem(key); } catch (e) { /* depolama kapalıysa varsayılan kullanılır */ }
    if (saved !== null) input.value = saved;
    if (!update()) { input.value = input.defaultValue; update(); }

    input.addEventListener("input", function () {
        if (!update()) return;
        try { localStorage.setItem(key, input.value); } catch (e) { /* hatırlanmaz, hesap yine doğru */ }
    });
})();
