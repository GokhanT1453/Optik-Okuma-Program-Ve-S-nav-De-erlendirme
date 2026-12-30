// Soru grupları ekranı: sorular seçilir, konuya basılınca seçilenler o konuya bağlanır.
// Değişiklikler gizli alanda tutulur ("soru:konu,..."), "Kaydet" ile sunucuya gider.
(function () {
    "use strict";

    var form = document.getElementById("groupForm");
    if (!form) return;
    var field = document.getElementById("assignments");
    var chips = Array.from(document.querySelectorAll(".question-chip"));
    var rows = Array.from(document.querySelectorAll(".topic-row"));
    var topicOf = {}, selected = new Set(), last = null, saved = field.value;

    field.value.split(",").filter(Boolean).forEach(function (p) {
        var pair = p.split(":");
        topicOf[+pair[0]] = pair[1];
    });

    function compact(numbers) {
        var parts = [];
        for (var i = 0; i < numbers.length; i++) {
            var start = numbers[i];
            while (i + 1 < numbers.length && numbers[i + 1] === numbers[i] + 1) i++;
            parts.push(start === numbers[i] ? String(start) : start + "-" + numbers[i]);
        }
        return parts.join(", ");
    }

    function render() {
        chips.forEach(function (chip) {
            var q = +chip.dataset.question;
            var row = rows.find(function (r) { return r.dataset.topic && r.dataset.topic === topicOf[q]; });
            var tag = chip.querySelector(".question-topic");
            var name = row ? row.querySelector(".topic-name").textContent : "";
            tag.textContent = row ? "K" + row.dataset.no : "";
            tag.dataset.slot = row ? row.querySelector(".topic-tag").dataset.slot : "none";
            chip.title = row ? q + ". soru: " + name : q + ". soru: konu yok";
            chip.setAttribute("aria-label", chip.title);
            chip.classList.toggle("selected", selected.has(q));
            chip.setAttribute("aria-pressed", selected.has(q));
        });
        rows.forEach(function (row) {
            var info = row.querySelector(".topic-questions");
            if (!info) return;
            var numbers = Object.keys(topicOf).filter(function (q) { return topicOf[q] === row.dataset.topic; }).map(Number)
                .sort(function (a, b) { return a - b; });
            info.textContent = numbers.length ? numbers.length + " soru: " + compact(numbers) : "soru yok";
        });

        var grouped = chips.filter(function (c) { return topicOf[+c.dataset.question]; }).length;
        document.getElementById("selectionInfo").textContent =
            selected.size ? selected.size + " soru seçili" : grouped + " / " + chips.length + " soru gruplandı";
        field.value = chips.map(function (c) { return +c.dataset.question; })
            .filter(function (q) { return topicOf[q]; })
            .map(function (q) { return q + ":" + topicOf[q]; }).join(",");
        document.getElementById("saveState").textContent = field.value === saved ? "" : "Kaydedilmemiş değişiklik var";
    }

    function select(numbers) {
        selected = new Set(numbers);
        render();
    }

    chips.forEach(function (chip) {
        chip.addEventListener("click", function (e) {
            var q = +chip.dataset.question;
            if (e.shiftKey && last !== null) {
                for (var i = Math.min(last, q); i <= Math.max(last, q); i++) selected.add(i);
            } else if (selected.has(q)) selected.delete(q);
            else selected.add(q);
            last = q;
            render();
        });
    });

    rows.forEach(function (row) {
        row.addEventListener("click", function () {
            if (!selected.size) {
                // Seçim yokken konuya basmak o konunun sorularını seçer; düzeltmek kolaylaşır.
                if (row.dataset.topic) select(Object.keys(topicOf).filter(function (q) { return topicOf[q] === row.dataset.topic; }).map(Number));
                return;
            }
            selected.forEach(function (q) {
                if (row.dataset.topic) topicOf[q] = row.dataset.topic;
                else delete topicOf[q];
            });
            select([]);
        });
    });

    function on(id, action) { document.getElementById(id).addEventListener("click", action); }
    var all = chips.map(function (c) { return +c.dataset.question; });
    on("selectAll", function () { select(all); });
    on("selectNone", function () { select([]); });
    on("selectUngrouped", function () { select(all.filter(function (q) { return !topicOf[q]; })); });

    var range = document.getElementById("rangeText");
    function selectRange() {
        var numbers = [];
        (range.value.match(/\d+(?:\s*[-–]\s*\d+)?/g) || []).forEach(function (part) {
            var ends = part.split(/[-–]/).map(Number), a = ends[0], b = ends.length > 1 ? ends[1] : a;
            for (var q = Math.min(a, b); q <= Math.min(Math.max(a, b), chips.length); q++) if (q > 0) numbers.push(q);
        });
        numbers.forEach(function (q) { selected.add(q); });
        range.value = "";
        render();
    }
    on("selectRange", selectRange);
    range.addEventListener("keydown", function (e) {
        if (e.key === "Enter") { e.preventDefault(); selectRange(); }
    });

    var submitting = false;
    form.addEventListener("submit", function () { submitting = true; });
    window.addEventListener("beforeunload", function (e) {
        if (!submitting && field.value !== saved) e.preventDefault();
    });

    render();
    saved = field.value;
    document.getElementById("saveState").textContent = "";
})();
