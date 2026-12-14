using BakimHub.Web.Data;

namespace BakimHub.Web.Services.HavaKacak;

/// <summary>Hava kaçak formundaki seçeneklerin Türkçe metinleri (form, liste ve Fiix iş emri açıklamasında ortak).</summary>
public static class HavaKacakMetinleri
{
    public static string Kisa(KacakSiddeti s) => s switch
    {
        KacakSiddeti.Kucuk => "Küçük",
        KacakSiddeti.Orta => "Orta",
        KacakSiddeti.Buyuk => "Büyük",
        _ => s.ToString()
    };

    public static string Uzun(KacakSiddeti s) => s switch
    {
        KacakSiddeti.Kucuk => "Küçük – yakından / köpükle fark ediliyor",
        KacakSiddeti.Orta => "Orta – yakından duyuluyor",
        KacakSiddeti.Buyuk => "Büyük – uzaktan duyuluyor, hava akışı hissediliyor",
        _ => s.ToString()
    };

    public static string Of(KacakNoktasi n) => n switch
    {
        KacakNoktasi.Hortum => "Hortum",
        KacakNoktasi.RakorBaglanti => "Rakor / bağlantı",
        KacakNoktasi.Valf => "Valf",
        KacakNoktasi.Silindir => "Silindir",
        KacakNoktasi.Sartlandirici => "Şartlandırıcı (filtre-regülatör)",
        KacakNoktasi.BoruHatti => "Boru hattı",
        KacakNoktasi.Diger => "Diğer",
        _ => n.ToString()
    };

    public static string Of(HavaKacakDurumu d) => d switch
    {
        HavaKacakDurumu.Bekliyor => "Gönderilmeyi bekliyor",
        HavaKacakDurumu.Gonderildi => "Fiix'te açıldı",
        HavaKacakDurumu.KismenGonderildi => "Kısmen gönderildi",
        HavaKacakDurumu.Hata => "Gönderilemedi",
        _ => d.ToString()
    };

    public static string Of(VarlikTuru t, bool ustuEkipman = false) => t switch
    {
        VarlikTuru.Tesis => "Tesis",
        VarlikTuru.Lokasyon => "Departman / lokasyon",
        VarlikTuru.Ekipman => ustuEkipman ? "Alt ekipman" : "Makine / ekipman",
        _ => t.ToString()
    };
}
