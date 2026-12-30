// Kitapçık soru sırası: yazarken eksik, fazla ve yinelenen numaraları gösterir. Aynı denetim kayıtta sunucuda da yapılır.
(function () {
    "use strict";
    var form = document.getElementById("orderForm");
    if (!form) return;
    var count = Number(form.dataset.count);

    function check(area) {
        var info = area.closest(".card-body").querySelector("[data-order-info]");
        var numbers = area.value.split(/[\s,;-]+/).filter(Boolean);
        var seen = {}, repeated = null, invalid = null;
        numbers.forEach(function (n) {
            if (!/^\d+$/.test(n) || Number(n) < 1 || Number(n) > count) invalid = invalid || n;
            else if (seen[Number(n)]) repeated = repeated || n;
            seen[Number(n)] = true;
        });
        var ok = numbers.length === count && !invalid && !repeated;
        info.textContent = !numbers.length ? "" : invalid ? '"' + invalid + '" geçerli bir soru numarası değil'
            : repeated ? repeated + " iki kez yazılmış" : numbers.length + " / " + count + " numara";
        info.className = "small " + (!numbers.length ? "" : ok ? "text-success" : "text-danger");
    }

    form.querySelectorAll("[data-order]").forEach(function (area) {
        area.addEventListener("input", function () { check(area); });
        check(area);
    });
    form.querySelectorAll("[data-same]").forEach(function (button) {
        button.addEventListener("click", function () {
            var area = document.getElementById(button.dataset.same);
            area.value = Array.from({ length: count }, function (_, i) { return i + 1; }).join(" ");
            check(area);
        });
    });
})();