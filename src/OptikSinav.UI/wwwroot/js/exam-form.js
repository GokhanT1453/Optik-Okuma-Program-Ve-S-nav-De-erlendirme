// Yeni sınav formu: seçimlerden oluşacak sınav adını canlı gösterir. Ad tek yerde (sunucuda) oluşturulur; burada yalnızca
// gösterilir. Bölümü girilmemiş ders seçilince uyarı çıkar.
(function () {
    "use strict";

    var title = document.getElementById("titlePreview"), course = document.getElementById("CourseId");
    if (!title || !course) return;
    var form = title.closest("form"), hint = document.getElementById("courseHint"), pending = 0;

    function preview() {
        var ticket = ++pending, selected = course.selectedOptions[0];
        hint.classList.toggle("d-none", !(selected && selected.dataset.noDepartment));
        if (!course.value) { title.textContent = "Ders seçince oluşur"; title.classList.add("text-muted"); return; }
        var query = new URLSearchParams({
            courseId: course.value, examType: form.querySelector("#ExamType").value,
            sequence: form.querySelector("#Sequence").value, titleNote: form.querySelector("#TitleNote").value
        });
        fetch(title.dataset.url + "?" + query, { headers: { "X-Requested-With": "fetch" } })
            .then(function (r) { return r.ok ? r.text() : ""; })
            .then(function (text) {
                if (ticket !== pending || !text) return;
                title.textContent = text;
                title.classList.remove("text-muted");
            })
            .catch(function () { });
    }

    form.addEventListener("change", preview);
    var timer;
    form.querySelector("#TitleNote").addEventListener("input", function () { clearTimeout(timer); timer = setTimeout(preview, 250); });
    preview();
})();
