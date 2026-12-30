// Kullanıcı formu: öğrenci numarası yalnızca Öğrenci rolünde, dersler yalnızca derse atanabilen rollerde sorulur. Kurallar
// sunucudadır; burada gereksiz kutular gizlenir ve seçilen rolün ne yapabildiği yazılır.
(function () {
    "use strict";
    var role = document.querySelector("#userForm select[name=Role]");
    if (!role) return;
    var box = document.getElementById("studentNumberBox"), optional = document.getElementById("emailOptional");
    var courses = document.getElementById("courseBox"), count = document.getElementById("courseCount"), note = document.getElementById("roleNote");

    function update() {
        var student = role.value === "Ogrenci", option = role.selectedOptions[0];
        box.hidden = !student;
        optional.hidden = !student;
        optional.textContent = " (isteğe bağlı)";
        courses.hidden = !option || !option.dataset.courses;
        note.textContent = option && option.dataset.note || "";
    }

    function showCount() {
        var picked = courses.querySelectorAll("input:checked").length;
        count.textContent = picked ? "(" + picked + " seçili)" : "";
    }
    role.addEventListener("change", update);
    courses.addEventListener("change", showCount);
    update();
    showCount();
})();
