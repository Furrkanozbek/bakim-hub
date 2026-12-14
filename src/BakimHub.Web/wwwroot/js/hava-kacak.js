// Bakım Hub – QR hava kaçak bildirim formu (/hk)
// Sade JS: telefonda Blazor/SignalR bağlantısı gerektirmez. Uç noktalar: Endpoints/HavaKacakEndpoints.cs
(function () {
    'use strict';

    var form = document.getElementById('hk-form');
    if (!form) return;

    var EN_FAZLA_FOTO = 4;
    var EN_BUYUK_BAYT = 7 * 1024 * 1024;
    var KUCULTME_PIKSEL = 1600;

    var $ = function (id) { return document.getElementById(id); };
    var el = {
        kisim: $('hk-kisim'), makine: $('hk-makine'), alt: $('hk-alt'),
        tekrarUyari: $('hk-tekrar-uyari'), ara: $('hk-ara'), liste: $('hk-liste'),
        kamera: $('hk-kamera'), galeri: $('hk-galeri'), fotolar: $('hk-fotolar'),
        aciklama: $('hk-aciklama'), ad: $('hk-ad'), telefon: $('hk-telefon'),
        hata: $('hk-hata'), gonder: $('hk-gonder'), ilerleme: $('hk-ilerleme-cubuk'),
        sonuc: $('hk-sonuc'), sonucBaslik: $('hk-sonuc-baslik'), sonucMesaj: $('hk-sonuc-mesaj'),
        sonucIsEmri: $('hk-sonuc-isemri'), sonucKod: $('hk-sonuc-kod'), sonucKayit: $('hk-sonuc-kayit')
    };

    var durum = {
        varlik: null,          // { id } — alt ekipman, yoksa makine, yoksa kısım
        fotolar: [],           // { blob, url, ad }
        anahtar: yeniAnahtar(),
        gonderiliyor: false
    };

    // ---------------------------------------------------------------- yardımcılar

    function yeniAnahtar() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return 'hk-' + Date.now().toString(36) + '-' + Math.random().toString(36).slice(2);
    }

    function yaz(elm, metin) { if (elm) elm.textContent = metin == null ? '' : String(metin); }
    function goster(elm, acik) { if (elm) elm.hidden = !acik; }

    function yeniEleman(etiket, sinif, metin) {
        var e = document.createElement(etiket);
        if (sinif) e.className = sinif;
        if (metin != null) e.textContent = metin;
        return e;
    }

    function hataGoster(mesaj) {
        yaz(el.hata, mesaj);
        goster(el.hata, !!mesaj);
        if (mesaj) el.hata.scrollIntoView({ behavior: 'smooth', block: 'center' });
    }

    function hafiza(anahtar, deger) {
        try {
            if (deger === undefined) return localStorage.getItem(anahtar);
            if (deger) localStorage.setItem(anahtar, deger); else localStorage.removeItem(anahtar);
        } catch (e) { /* gizli sekme vb. */ }
        return null;
    }

    function api(url) {
        return fetch(url, { credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
            .then(function (r) {
                if (r.status === 401) throw new Error('Bu formu kullanmak için Bakım Hub hesabınızla giriş yapın.');
                if (!r.ok) throw new Error('Sunucu yanıt vermedi (' + r.status + ').');
                return r.json();
            });
    }

    // ---------------------------------------------------------------- 1. Nerede? Kısım → Makine → Alt ekipman

    function secenekler(sel, liste, bosMetin, metinFn) {
        sel.innerHTML = '';
        var bos = yeniEleman('option', null, bosMetin);
        bos.value = '';
        sel.appendChild(bos);
        (liste || []).forEach(function (x) {
            var o = yeniEleman('option', null, metinFn(x));
            o.value = x.id;
            sel.appendChild(o);
        });
        sel.disabled = !liste || !liste.length;
    }

    function kisimlariYukle() {
        return api('hk/api/kisimlar').then(function (v) {
            if (!v.hazir) { secenekler(el.kisim, [], v.hata || 'Ekipman listesi alınamadı', null); hataGoster(v.hata); return; }
            secenekler(el.kisim, v.kisimlar, 'Kısım seçin', function (k) {
                return k.ad + (k.alan ? ' · ' + k.alan : '') + ' (' + k.makineSayisi + ')';
            });
        }).catch(function (e) { secenekler(el.kisim, [], e.message, null); hataGoster(e.message); });
    }

    function makineleriYukle(kisimId) {
        secenekler(el.alt, [], 'Önce makine seçin', null);
        if (!kisimId) { secenekler(el.makine, [], 'Önce kısım seçin', null); return Promise.resolve(); }
        secenekler(el.makine, [], 'Yükleniyor…', null);
        return api('hk/api/makineler?kisim=' + encodeURIComponent(kisimId)).then(function (l) {
            secenekler(el.makine, l, l.length ? 'Makine seçin' : 'Bu kısımda makine yok', function (m) {
                return m.ad + (m.kod ? ' · ' + m.kod : '');
            });
        }).catch(function (e) { hataGoster(e.message); });
    }

    function altlariYukle(makineId) {
        if (!makineId) { secenekler(el.alt, [], 'Önce makine seçin', null); return Promise.resolve(); }
        secenekler(el.alt, [], 'Yükleniyor…', null);
        return api('hk/api/alt?makine=' + encodeURIComponent(makineId)).then(function (l) {
            secenekler(el.alt, l, l.length ? 'Makinenin kendisi (alt ekipman yok)' : 'Alt ekipman yok', function (a) {
                return a.yol + (a.kod ? ' · ' + a.kod : '');
            });
            el.alt.disabled = !l.length;
        }).catch(function (e) { hataGoster(e.message); });
    }

    // Seçilen yer: alt ekipman, yoksa makine, yoksa kısım
    function varlikGuncelle() {
        var id = el.alt.value || el.makine.value || el.kisim.value;
        durum.varlik = id ? { id: id } : null;
        goster(el.tekrarUyari, false);
        if (!id) return;
        hataGoster('');
        api('hk/api/agac?ust=' + encodeURIComponent(id)).then(function (v) {
            if (!v.hazir || !v.dugum || !durum.varlik || String(durum.varlik.id) !== String(v.dugum.id)) return;
            if (v.dugum.sonBildirim > 0) {
                yaz(el.tekrarUyari, 'Bu yer için son 7 günde ' + v.dugum.sonBildirim +
                    ' hava kaçağı bildirimi yapılmış. Aynı kaçaksa tekrar bildirmenize gerek yok.');
                goster(el.tekrarUyari, true);
            }
        }).catch(function () { /* uyarı isteğe bağlı */ });
    }

    el.kisim.addEventListener('change', function () { makineleriYukle(el.kisim.value).then(varlikGuncelle); });
    el.makine.addEventListener('change', function () { altlariYukle(el.makine.value).then(varlikGuncelle); });
    el.alt.addEventListener('change', varlikGuncelle);

    // QR ya da aramadan gelen kaydı kutulara dağıt
    function konumaGit(id) {
        return api('hk/api/konum?id=' + encodeURIComponent(id)).then(function (k) {
            if (!k.bulundu) { hataGoster('Bu ekipman Fiix listesinde bulunamadı; yeri listeden seçin.'); return; }
            if (k.kisimId) {
                el.kisim.value = k.kisimId;
                return makineleriYukle(k.kisimId).then(function () {
                    if (!k.makineId) return;
                    el.makine.value = k.makineId;
                    return altlariYukle(k.makineId).then(function () { if (k.altId) el.alt.value = k.altId; });
                }).then(varlikGuncelle);
            }
            // Kısım dışı kayıt: makineyi tek seçenek olarak göster
            el.kisim.value = '';
            secenekler(el.makine, [k.makine], 'Makine seçin', function (m) { return m.ad + (m.kod ? ' · ' + m.kod : ''); });
            el.makine.value = k.makineId;
            return altlariYukle(k.makineId).then(function () { if (k.altId) el.alt.value = k.altId; }).then(varlikGuncelle);
        }).catch(function (e) { hataGoster(e.message); });
    }

    function aramaListesi(satirlar, mesaj) {
        el.liste.innerHTML = '';
        if (mesaj) el.liste.appendChild(yeniEleman('li', 'hk-liste-bos', mesaj));
        (satirlar || []).forEach(function (s) {
            var li = yeniEleman('li', 'hk-satir');
            var b = yeniEleman('button', 'hk-satir-ana');
            b.type = 'button';
            var metin = yeniEleman('span', 'hk-satir-metin');
            metin.appendChild(yeniEleman('span', 'hk-satir-ad', s.ad));
            var alt = yeniEleman('span', 'hk-satir-alt');
            if (s.kod) alt.appendChild(yeniEleman('span', 'hk-kod', s.kod));
            metin.appendChild(alt);
            if (s.yol) metin.appendChild(yeniEleman('span', 'hk-yol', s.yol));
            b.appendChild(metin);
            b.appendChild(yeniEleman('span', 'hk-satir-sec', 'Seç'));
            b.addEventListener('click', function () {
                el.ara.value = '';
                goster(el.liste, false);
                konumaGit(s.id);
            });
            li.appendChild(b);
            el.liste.appendChild(li);
        });
        goster(el.liste, !!mesaj || (satirlar && satirlar.length > 0));
    }

    var aramaZamanlayici = null;
    el.ara.addEventListener('input', function () {
        clearTimeout(aramaZamanlayici);
        var q = el.ara.value.trim();
        aramaZamanlayici = setTimeout(function () {
            if (q.length < 2) { aramaListesi([], null); return; }
            aramaListesi([], 'Aranıyor…');
            api('hk/api/ara?q=' + encodeURIComponent(q))
                .then(function (r) { aramaListesi(r, r.length ? null : 'Eşleşen ekipman yok. Farklı bir ad ya da kod deneyin.'); })
                .catch(function (e) { aramaListesi([], e.message); });
        }, 250);
    });
    el.ara.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });

    // ---------------------------------------------------------------- 4. Fotoğraflar

    function kucult(dosya) {
        return new Promise(function (resolve) {
            var url = URL.createObjectURL(dosya);
            var img = new Image();
            img.onload = function () {
                try {
                    var w = img.naturalWidth, h = img.naturalHeight;
                    var oran = Math.min(1, KUCULTME_PIKSEL / Math.max(w, h));
                    var c = document.createElement('canvas');
                    c.width = Math.round(w * oran);
                    c.height = Math.round(h * oran);
                    c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
                    URL.revokeObjectURL(url);
                    c.toBlob(function (b) { resolve(b && b.size < dosya.size ? b : dosya); }, 'image/jpeg', 0.82);
                } catch (e) {
                    URL.revokeObjectURL(url);
                    resolve(dosya);
                }
            };
            // Tarayıcı açamıyorsa (ör. bazı HEIC) olduğu gibi gönder; sunucu türünü kontrol eder
            img.onerror = function () { URL.revokeObjectURL(url); resolve(dosya); };
            img.src = url;
        });
    }

    function fotoEkle(dosyalar) {
        var liste = Array.prototype.slice.call(dosyalar || []);
        var yer = EN_FAZLA_FOTO - durum.fotolar.length;
        if (liste.length > yer) hataGoster('En fazla ' + EN_FAZLA_FOTO + ' fotoğraf eklenebilir.');
        liste.slice(0, Math.max(0, yer)).reduce(function (zincir, dosya) {
            return zincir.then(function () {
                return kucult(dosya).then(function (blob) {
                    if (blob.size > EN_BUYUK_BAYT) {
                        hataGoster('"' + dosya.name + '" çok büyük ve küçültülemedi (en fazla 7 MB).');
                        return;
                    }
                    durum.fotolar.push({ blob: blob, url: URL.createObjectURL(blob), ad: dosya.name });
                    fotolariCiz();
                });
            });
        }, Promise.resolve());
    }

    function fotolariCiz() {
        el.fotolar.innerHTML = '';
        durum.fotolar.forEach(function (f, i) {
            var kutu = yeniEleman('div', 'hk-foto');
            var img = yeniEleman('img');
            img.src = f.url;
            img.alt = 'Fotoğraf ' + (i + 1);
            var sil = yeniEleman('button', 'hk-foto-sil', '×');
            sil.type = 'button';
            sil.setAttribute('aria-label', 'Fotoğrafı kaldır');
            sil.addEventListener('click', function () {
                URL.revokeObjectURL(f.url);
                durum.fotolar.splice(i, 1);
                fotolariCiz();
            });
            kutu.appendChild(img);
            kutu.appendChild(sil);
            el.fotolar.appendChild(kutu);
        });
    }

    [el.kamera, el.galeri].forEach(function (inp) {
        inp.addEventListener('change', function () { fotoEkle(inp.files); inp.value = ''; });
    });

    // ---------------------------------------------------------------- Gönder

    if (el.ad) el.ad.value = hafiza('hk.ad') || '';
    if (el.telefon) el.telefon.value = hafiza('hk.telefon') || '';

    // Seçili şiddet/nokta kartını vurgula (CSS :has() desteklemeyen eski telefon tarayıcıları için)
    form.addEventListener('change', function (e) {
        var t = e.target;
        if (!t || t.type !== 'radio') return;
        form.querySelectorAll('input[name="' + t.name + '"]').forEach(function (r) {
            if (r.parentElement) r.parentElement.classList.toggle('secili', r.checked);
        });
    });

    function secilen(ad) {
        var r = form.querySelector('input[name="' + ad + '"]:checked');
        return r ? r.value : null;
    }

    function ilerleme(yuzde) {
        if (el.ilerleme) el.ilerleme.style.width = (yuzde == null ? 0 : yuzde) + '%';
    }

    function gonderiliyor(acik, metin) {
        durum.gonderiliyor = acik;
        el.gonder.disabled = acik;
        el.gonder.classList.toggle('yukleniyor', acik);
        yaz(el.gonder.querySelector('.hk-gonder-metin'), metin || 'Bildirimi gönder');
        if (!acik) ilerleme(0);
    }

    form.addEventListener('submit', function (e) {
        e.preventDefault();
        if (durum.gonderiliyor) return;

        var siddet = secilen('siddet');
        var nokta = secilen('nokta');
        if (!durum.varlik) { hataGoster('Kaçağın olduğu kısmı ve makineyi seçin (1. adım).'); return; }
        if (!siddet) { hataGoster('Kaçağın ne kadar büyük olduğunu seçin (2. adım).'); return; }
        if (!nokta) { hataGoster('Kaçağın nereden geldiğini seçin (3. adım).'); return; }
        if (el.ad && el.ad.value.trim().length < 3) { hataGoster('Adınızı ve soyadınızı yazın.'); el.ad.focus(); return; }
        hataGoster('');

        var veri = new FormData();
        veri.append('varlikId', durum.varlik.id);
        veri.append('siddet', siddet);
        veri.append('nokta', nokta);
        veri.append('aciklama', el.aciklama.value.trim());
        veri.append('qr', form.dataset.qr === '1' ? '1' : '0');
        veri.append('anahtar', durum.anahtar);
        if (el.ad) { veri.append('ad', el.ad.value.trim()); hafiza('hk.ad', el.ad.value.trim()); }
        if (el.telefon) { veri.append('telefon', el.telefon.value.trim()); hafiza('hk.telefon', el.telefon.value.trim()); }
        durum.fotolar.forEach(function (f, i) { veri.append('foto', f.blob, 'foto-' + (i + 1) + '.jpg'); });
        var token = form.querySelector('input[name="__RequestVerificationToken"]');
        if (token) veri.append('__RequestVerificationToken', token.value);

        gonderiliyor(true, durum.fotolar.length ? 'Fotoğraflar yükleniyor…' : 'Gönderiliyor…');

        var xhr = new XMLHttpRequest();
        xhr.open('POST', 'hk/api/bildirim');
        xhr.setRequestHeader('Accept', 'application/json');
        if (token) xhr.setRequestHeader('RequestVerificationToken', token.value);
        xhr.upload.addEventListener('progress', function (ev) {
            if (ev.lengthComputable) ilerleme(Math.round(ev.loaded / ev.total * 90));
            if (ev.loaded === ev.total) yaz(el.gonder.querySelector('.hk-gonder-metin'), 'Fiix\'te iş emri açılıyor…');
        });
        xhr.addEventListener('load', function () {
            var yanit = null;
            try { yanit = JSON.parse(xhr.responseText); } catch (x) { /* JSON değil */ }
            if (xhr.status >= 200 && xhr.status < 300 && yanit && yanit.ok) {
                ilerleme(100);
                basarili(yanit);
            } else {
                gonderiliyor(false);
                hataGoster((yanit && yanit.mesaj) || 'Bildirim gönderilemedi (' + xhr.status + '). Tekrar deneyin.');
            }
        });
        xhr.addEventListener('error', function () {
            gonderiliyor(false);
            hataGoster('Sunucuya bağlanılamadı. Fabrika Wi-Fi ağına bağlı olduğunuzdan emin olup tekrar deneyin; bilgileriniz korunuyor.');
        });
        xhr.addEventListener('timeout', function () {
            gonderiliyor(false);
            hataGoster('Sunucu zamanında yanıt vermedi. Tekrar gönderebilirsiniz; aynı bildirim iki kez açılmaz.');
        });
        xhr.timeout = 120000;
        xhr.send(veri);
    });

    function basarili(y) {
        goster(form, false);
        yaz(el.sonucMesaj, y.mesaj);
        if (y.isEmri) {
            yaz(el.sonucKod, y.isEmri);
            goster(el.sonucIsEmri, true);
        }
        yaz(el.sonucKayit, y.kayitNo ? 'Kayıt no: ' + y.kayitNo : '');
        goster(el.sonuc, true);
        window.scrollTo({ top: 0, behavior: 'smooth' });
    }

    // ---------------------------------------------------------------- Başlangıç

    var qrVarlik = form.dataset.varlik;
    kisimlariYukle().then(function () {
        if (qrVarlik) return konumaGit(qrVarlik);
    });
})();
