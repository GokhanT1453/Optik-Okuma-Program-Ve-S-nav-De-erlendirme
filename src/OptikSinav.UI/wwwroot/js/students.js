// Öğrenci listesi: numara, ad ve şubeye göre süzme. Betik çalışmazsa süzme kutusu görünmez, liste tam kalır.
(function () {
    "use strict";
    var box = document.getElementById("studentFilter");
    if (!box) return;
    var search = document.getElementById("studentSearch"), section = document.getElementById("studentSection");
    var rows = Array.prototype.slice.call(document.querySelectorAll("#studentRows tr"));
    var none = document.getElementById("studentNone");

    // "isil cag" yazınca "Işıl Çağ" bulunsun: harf büyüklüğüne ve Türkçe harflere bakılmaz.
    var plain = { "ı": "i", "ş": "s", "ğ": "g", "ö": "o", "ü": "u", "ç": "c" };
    function fold(text) { return text.toLocaleLowerCase("tr").replace(/[ışğöüç]/g, function (c) { return plain[c]; }); }
    var texts = rows.map(function (r) { return fold(r.cells[0].textContent + " " + r.querySelector(".student-name").textContent); });

    function update() {
        var words = fold(search.value).split(/\s+/).filter(Boolean), wanted = section ? section.value : "", shown = 0;
        rows.forEach(function (row, i) {
            var visible = (!wanted || row.dataset.section === wanted) && words.every(function (w) { return texts[i].indexOf(w) >= 0; });
            row.hidden = !visible;
            if (visible) shown++;
        });
        none.hidden = shown > 0;
    }
    search.addEventListener("input", update);
    if (section) section.addEventListener("change", update);
    box.hidden = false;
    update(); // geri dönülen sayfada kutular dolu gelebilir
})();
