// Hesabım sayfası: şimdiki şifre yalnızca giriş bilgileri (kullanıcı adı, e-posta) değişirken sorulur.
// Kural sunucudadır; burada yalnızca gereksiz kutu gizlenir.
(function () {
    "use strict";
    var form = document.getElementById("profileForm");
    if (!form) return;
    var box = document.getElementById("profilePassword"), password = box.querySelector("input");
    var logins = Array.prototype.slice.call(form.querySelectorAll("[data-login]"));
    // Sunucudan hata ile dönen sayfada kutulardaki yazılar zaten değiştirilmiştir; kutu açık kalır.
    var returned = !!form.querySelector(".input-validation-error");

    function update() {
        var changed = returned || logins.some(function (i) { return i.value.trim() !== i.defaultValue.trim(); });
        box.hidden = !changed;
        password.required = changed;
        if (!changed) password.value = "";
    }
    logins.forEach(function (i) { i.addEventListener("input", update); });
    form.addEventListener("reset", function () { setTimeout(update); });
    update();

    // Hata varsa doğrudan o kutuya gidilir (telefonda şifre bölümü ekranın altında kalıyor).
    var wrong = document.querySelector(".input-validation-error");
    if (wrong) wrong.focus();
})();
