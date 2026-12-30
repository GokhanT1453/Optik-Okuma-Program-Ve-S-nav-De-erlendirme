// Anahtar düzeltme: değişen kutuları işaretler, sayar; kitapçıkların soru sırası biliniyorsa A'daki iptali diğerlerine yansıtır.
(function () {
    "use strict";
    var form = document.getElementById("correctForm");
    if (!form) return;
    var info = document.getElementById("changeInfo");
    var save = document.getElementById("correctSave");
    var sections = Array.prototype.slice.call(form.querySelectorAll("[data-booklet]"));
    var others = sections.filter(function (s) { return s.dataset.booklet !== "A"; });

    function cells(section) { return Array.prototype.slice.call(section.querySelectorAll(".correct-cell")); }

    // A kitapçığındaki değişikliği aynı sorunun diğer kitapçıklardaki yerine taşır.
    function follow(cell) {
        var number = cell.dataset.number, cancel = cell.querySelector("input").checked, option = cell.querySelector("select").value;
        others.forEach(function (section) {
            var twin = section.querySelector('.correct-cell[data-first="' + number + '"]');
            if (!twin) return;
            var box = twin.querySelector("input");
            if (box.disabled) box.checked = cancel;
            // Şıkların yeri hiçbir soruda değişmemişse düzeltilen şık diğer kitapçıkta da aynıdır.
            if (section.dataset.sameOptions) twin.querySelector("select").value = option;
        });
    }

    function refresh() {
        var changed = 0;
        sections.forEach(function (section) {
            cells(section).forEach(function (cell) {
                var select = cell.querySelector("select"), box = cell.querySelector("input");
                var different = select.value !== select.dataset.original || box.checked !== !!box.dataset.original;
                cell.classList.toggle("is-changed", different);
                cell.classList.toggle("is-cancelled", box.checked);
                if (different) changed++;
            });
        });
        var rule = form.querySelector('input[name="rule"]:checked');
        var ruleChanged = rule && !rule.defaultChecked;
        info.textContent = changed ? changed + " soruda değişiklik var" : ruleChanged ? "İptal kuralı değişti" : "Değişiklik yok";
        save.disabled = !changed && !ruleChanged;
    }

    form.addEventListener("change", function (e) {
        var cell = e.target.closest(".correct-cell");
        if (cell && cell.closest("[data-booklet]").dataset.booklet === "A") follow(cell);
        refresh();
    });

    form.addEventListener("submit", function (e) {
        var papers = Number(form.dataset.papers);
        if (papers && !confirm(papers + " kâğıt yeni anahtara göre yeniden puanlanacak. Devam edilsin mi?")) e.preventDefault();
    });

    refresh();
})();