// Aranabilir seçim kutusu: <select data-combo> öğesini, yazdıkça süzülen bir listeye çevirir.
// data-allow-new varsa listede olmayan bir ad da eklenebilir. Betik çalışmazsa sıradan <select> kullanılmaya devam eder.
(function () {
    "use strict";

    var folds = { "ı": "i", "ş": "s", "ğ": "g", "ü": "u", "ö": "o", "ç": "c", "â": "a", "î": "i", "û": "u" };

    // "İSTANBUL", "istanbul" ve "ıstanbul" aynı sayılır; Türkçe harf bilmeyen klavyeyle de aranabilir.
    function fold(text) {
        return text.toLocaleLowerCase("tr").replace(/[ışğüöçâîû]/g, function (c) { return folds[c]; }).replace(/\s+/g, " ").trim();
    }

    function Combo(select) {
        var self = this;
        this.select = select;
        this.allowNew = select.hasAttribute("data-allow-new");
        this.items = [];
        this.active = -1;

        var box = document.createElement("div");
        box.className = "combo";
        this.input = document.createElement("input");
        this.input.type = "text";
        this.input.id = select.id + "_combo";
        this.input.className = "form-select combo-input";
        this.input.autocomplete = "off";
        this.input.setAttribute("role", "combobox");
        this.input.setAttribute("aria-expanded", "false");
        this.input.setAttribute("aria-autocomplete", "list");
        this.input.placeholder = select.dataset.placeholder || "Seçin…";
        this.list = document.createElement("div");
        this.list.className = "combo-list d-none";
        this.list.id = select.id + "_list";
        this.list.setAttribute("role", "listbox");
        this.input.setAttribute("aria-controls", this.list.id);

        select.parentNode.insertBefore(box, select);
        box.append(this.input, this.list, select);
        select.classList.add("d-none");
        var label = document.querySelector('label[for="' + select.id + '"]');
        if (label) label.htmlFor = this.input.id;

        this.input.addEventListener("focus", function () { self.input.select(); self.open(""); });
        this.input.addEventListener("click", function () { if (!self.isOpen()) self.open(""); });
        this.input.addEventListener("input", function () { self.open(self.input.value); });
        this.input.addEventListener("keydown", function (e) { self.key(e); });
        this.input.addEventListener("blur", function () { self.commitTyped(); });
        // mousedown engellenir ki seçimden önce kutu odağını kaybedip liste kapanmasın.
        this.list.addEventListener("mousedown", function (e) { e.preventDefault(); });
        this.list.addEventListener("click", function (e) {
            var item = e.target.closest("[data-index]");
            if (item) { self.choose(self.items[+item.dataset.index]); self.input.blur(); }
        });
        this.refresh();
    }

    Combo.prototype.isOpen = function () { return !this.list.classList.contains("d-none"); };

    // Seçim başka bir betikle değiştirildiğinde kutudaki yazı ve etkinlik durumu yenilenir.
    Combo.prototype.refresh = function () {
        var option = this.select.selectedOptions[0];
        this.input.value = option && option.value ? option.textContent.trim() : "";
        this.input.disabled = this.select.disabled;
    };

    Combo.prototype.matches = function (query) {
        var words = fold(query).split(" ").filter(Boolean);
        return Array.from(this.select.options).filter(function (o) {
            if (!o.value || o.hidden) return false;
            var text = fold(o.textContent);
            return words.every(function (w) { return text.indexOf(w) >= 0; });
        });
    };

    Combo.prototype.open = function (query) {
        if (this.select.disabled) return;
        var self = this, found = this.matches(query), typed = query.replace(/\s+/g, " ").trim();
        this.items = found.map(function (o) { return { option: o }; });
        var exact = found.some(function (o) { return fold(o.textContent) === fold(typed); });
        if (this.allowNew && typed && !exact) this.items.push({ create: typed });

        this.list.textContent = "";
        var group = null;
        this.items.forEach(function (item, i) {
            var parent = item.option && item.option.parentNode;
            var name = parent && parent.tagName === "OPTGROUP" ? parent.label : null;
            if (name && name !== group) {
                var head = document.createElement("div");
                head.className = "combo-group";
                head.textContent = name;
                self.list.append(head);
            }
            group = name;
            var row = document.createElement("div");
            row.className = "combo-item" + (item.create ? " combo-new" : "");
            row.dataset.index = i;
            row.id = self.list.id + "_" + i;
            row.setAttribute("role", "option");
            row.textContent = item.create ? "+ “" + item.create + "” ekle" : item.option.textContent.trim();
            if (item.option && item.option.selected) row.classList.add("selected");
            self.list.append(row);
        });
        if (!this.items.length) {
            var empty = document.createElement("div");
            empty.className = "combo-group";
            empty.textContent = "Eşleşen kayıt yok";
            this.list.append(empty);
        }
        this.list.classList.remove("d-none");
        this.input.setAttribute("aria-expanded", "true");
        var selected = this.items.findIndex(function (it) { return it.option && it.option.selected; });
        this.highlight(typed || this.items.length === 1 ? 0 : selected);
    };

    Combo.prototype.close = function () {
        this.list.classList.add("d-none");
        this.input.setAttribute("aria-expanded", "false");
        this.input.removeAttribute("aria-activedescendant");
    };

    Combo.prototype.highlight = function (index) {
        var rows = this.list.querySelectorAll(".combo-item");
        this.active = index;
        rows.forEach(function (r, i) { r.classList.toggle("active", i === index); });
        if (rows[index]) {
            rows[index].scrollIntoView({ block: "nearest" });
            this.input.setAttribute("aria-activedescendant", rows[index].id);
        }
    };

    Combo.prototype.key = function (e) {
        if (e.key === "ArrowDown" || e.key === "ArrowUp") {
            e.preventDefault();
            if (!this.isOpen()) { this.open(""); return; }
            var next = this.active + (e.key === "ArrowDown" ? 1 : -1);
            this.highlight(Math.max(0, Math.min(this.items.length - 1, next)));
        } else if (e.key === "Enter" && this.isOpen()) {
            e.preventDefault();
            if (this.items[this.active]) this.choose(this.items[this.active]);
        } else if (e.key === "Escape") {
            this.close();
            this.refresh();
        }
    };

    Combo.prototype.choose = function (item) {
        var option = item.option;
        if (item.create) {
            option = new Option(item.create, item.create);
            this.select.append(option);
        }
        var changed = !option.selected;
        option.selected = true;
        this.close();
        this.refresh();
        if (changed) this.select.dispatchEvent(new Event("change", { bubbles: true }));
    };

    // Listeden seçmeden kutudan çıkıldıysa: tek eşleşme varsa o, hiç yoksa yeni ad; belirsizse önceki seçim kalır.
    Combo.prototype.commitTyped = function () {
        if (!this.isOpen()) return;
        var typed = this.input.value.replace(/\s+/g, " ").trim();
        var found = typed ? this.matches(typed) : [];
        var exact = found.find(function (o) { return fold(o.textContent) === fold(typed); });
        if (!typed) {
            var blank = Array.from(this.select.options).find(function (o) { return !o.value; });
            if (blank && !blank.selected) this.choose({ option: blank });
        } else if (exact || found.length === 1) this.choose({ option: exact || found[0] });
        else if (!found.length && this.allowNew) this.choose({ create: typed });
        this.close();
        this.refresh();
    };

    window.initCombos = function (root) {
        (root || document).querySelectorAll("select[data-combo]").forEach(function (s) {
            if (!s.combo) s.combo = new Combo(s);
        });
    };
    window.initCombos();
})();
