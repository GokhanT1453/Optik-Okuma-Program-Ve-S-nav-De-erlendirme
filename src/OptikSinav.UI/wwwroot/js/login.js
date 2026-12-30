// Giriş ve şifre yenileme sayfaları: şifre göster/gizle, kullanıcı adını hatırlama, gönderim sırasında düğmenin durumu.
(function () {
    "use strict";

    // Şifre göster/gizle
    document.querySelectorAll(".toggle-password").forEach(function (btn) {
        btn.addEventListener("click", function () {
            var input = document.getElementById(btn.dataset.target);
            var show = input.type === "password";
            input.type = show ? "text" : "password";
            btn.classList.toggle("is-visible", show);
            btn.setAttribute("aria-label", show ? "Şifreyi gizle" : "Şifreyi göster");
            input.focus();
        });
    });

    // Form geçerliyse butonu kilitle (çift gönderimi önler) ve yükleniyor göstergesini aç.
    var form = document.querySelector("form"), button = form && form.querySelector(".submit");
    if (!form) return;
    form.addEventListener("submit", function () {
        if (window.jQuery && jQuery.fn.valid && !jQuery(form).valid()) return;
        rememberName();
        button.disabled = true;
        button.querySelector(".btn-label").textContent = form.dataset.busy || "Giriş yapılıyor...";
        button.querySelector(".spinner-border").classList.remove("d-none");
    });

    // Kullanıcı adı (şifre değil) istenirse bu tarayıcıda saklanır. Tarayıcı saklamaya izin vermiyorsa kutu işe yaramaz, giriş yine çalışır.
    var KEY = "optik.kullanici", box = document.getElementById("rememberName"), name = document.getElementById("UserNameOrEmail");
    function rememberName() {
        if (!box) return;
        try { if (box.checked) localStorage.setItem(KEY, name.value.trim()); else localStorage.removeItem(KEY); } catch (e) { }
    }
    if (!box) return;
    var saved = null;
    try { saved = localStorage.getItem(KEY); } catch (e) { }
    if (!saved) return;
    box.checked = true;
    if (!name.value) { name.value = saved; document.getElementById("Password").focus(); }
})();
