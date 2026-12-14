// Bakım Hub – küçük tarayıcı yardımcıları
window.hub = {
    enterFullscreen: async function () {
        if (!document.fullscreenElement && document.documentElement.requestFullscreen) {
            await document.documentElement.requestFullscreen();
        }
    },
    exitFullscreen: async function () {
        if (document.fullscreenElement && document.exitFullscreen) {
            await document.exitFullscreen();
        }
    },
    // Tema seçimi: "acik" | "koyu" | "sistem" (tarayıcıda saklanır)
    getTheme: function () {
        try { return localStorage.getItem('hub.tema') || 'sistem'; } catch (e) { return 'sistem'; }
    },
    setTheme: function (tema, koyu) {
        try { localStorage.setItem('hub.tema', tema); } catch (e) { /* gizli mod vb. */ }
        document.documentElement.setAttribute('data-hub-koyu', koyu ? '1' : '0');
    },
    watchFullscreen: function (dotnetRef) {
        document.addEventListener('fullscreenchange', function () {
            dotnetRef.invokeMethodAsync('OnFullscreenChanged', !!document.fullscreenElement)
                .catch(function () { /* devre kapanmış olabilir */ });
        });
    }
};
