// Bakım Hub – hava kaçak QR etiketleri (/hk/etiket). QR'lar tarayıcıda çizilir (js/lib/qrcode.js, MIT).
(function () {
    'use strict';
    if (typeof qrcode !== 'function') return;

    document.querySelectorAll('[data-qr-url]').forEach(function (kutu) {
        var qr = qrcode(0, 'M'); // sürüm otomatik, %15 hata düzeltme; 4 modül sessiz alan
        qr.addData(kutu.getAttribute('data-qr-url'));
        qr.make();
        kutu.innerHTML = qr.createSvgTag({ cellSize: 4, margin: 16, scalable: true });
    });

    var yazdir = document.getElementById('hk-yazdir');
    if (yazdir) yazdir.addEventListener('click', function () { window.print(); });
})();
