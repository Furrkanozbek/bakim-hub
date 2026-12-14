using System.Security.Cryptography;
using BYTakip.Core.Metinler;
using BYTakip.Core.OpenWork;
using BYTakip.Core.Varliklar;
using BYTakip.Infrastructure.Veri;
using BYTakip.Infrastructure.YapayZeka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BYTakip.Infrastructure.IceAktarma;

public sealed record IceAktarmaSonucu(bool Basarili, string DosyaAdi, string Ozet, string? Hata = null, bool Atlandi = false);

/// <summary>
/// OpenWork raporlarını ("Open Work Order Details with Tasks" ve "Banbury Düzeltici Bakım Raporu") ve
/// Bakım Takip Excel'ini veritabanına aktarır. Tüm içe aktarmalar sıraya alınır.
///
/// Tekrar önleme (aynı arıza üst üste eklenmez):
///  1. Bildirim düzeyi: WO numarası, yoksa arıza anahtarı (makina + tetikleyen kontrol WO'su + kontrol maddesi)
///     ile eşleşen kayıt güncellenir. Aynı dosya ya da kesişen tarih aralıklı raporlar yeni satır üretmez.
///  2. Olumsuzluk düzeyi: aynı makinada aynı kontrol maddesi için açık olumsuzluk varsa bildirim ona bağlanır;
///     yoksa metin benzerliği ≥ OtomatikBirlestirmeEsigi olan açık kayda (Excel'den elle yazılmışlar dahil) bağlanır;
///     yoksa yeni kayıt açılır, benzerlik ≥ OlasiTekrarEsigi ise "olası tekrar" olarak işaretlenir.
/// </summary>
public sealed class IceAktarmaServisi
{
    public const string TurOpenWork = "OpenWork";
    public const string TurDuzeltici = "Düzeltici Bakım";
    public const string TurBakimTakip = "BakimTakip";
    public const string TurTaninmayan = "Tanınmayan";
    public const string TurFiix = "Fiix API";

    private readonly IDbContextFactory<AppDbContext> _dbf;
    private readonly OncelikServisi _oncelik;
    private readonly BYTakipAyarlari _ayar;
    private readonly ILogger<IceAktarmaServisi> _log;
    private readonly SemaphoreSlim _kilit = new(1, 1);

    public IceAktarmaServisi(IDbContextFactory<AppDbContext> dbf, OncelikServisi oncelik,
        IOptions<BYTakipAyarlari> ayar, ILogger<IceAktarmaServisi> log)
    {
        _dbf = dbf;
        _oncelik = oncelik;
        _ayar = ayar.Value;
        _log = log;
    }

    public static string Hash(byte[] icerik) => Convert.ToHexString(SHA256.HashData(icerik));

    /// <summary>Bu içerik daha önce başarıyla işlendi mi (ya da rapor olmadığı anlaşıldı mı)?</summary>
    public async Task<bool> DahaOnceIslendiMiAsync(string hash, CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        return await db.IceAktarmaKayitlari.AnyAsync(k => k.DosyaHash == hash && (k.Basarili || k.Tur == TurTaninmayan), ct);
    }

    // ------------------------------------------------------------------ OpenWork raporları

    /// <summary>OpenWork raporunu içe aktarır; rapor türü (iş emri listesi / düzeltici bakım) içerikten anlaşılır.</summary>
    public async Task<IceAktarmaSonucu> RaporIceAktarAsync(byte[] icerik, string dosyaAdi, CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        var hash = Hash(icerik);
        try
        {
            OpenWorkRaporu rapor;
            using (var ms = new MemoryStream(icerik))
                rapor = RaporOkuyucu.Oku(ms);

            var ozet = await RaporUygulaAsync(rapor, ct);
            var tur = rapor.Tur == RaporTuru.DuzelticiBakim ? TurDuzeltici : TurOpenWork;
            await KayitEkleAsync(tur, dosyaAdi, hash, rapor.RaporZamani, true, ozet, null, ct);
            _log.LogInformation("{Tur} raporu içe aktarıldı: {Dosya} — {Ozet}", tur, dosyaAdi, ozet);
            return new IceAktarmaSonucu(true, dosyaAdi, $"{rapor.TurMetni} raporu: {ozet}");
        }
        catch (RaporOkuyucu.TaninmayanRaporException ex)
        {
            await KayitEkleAsync(TurTaninmayan, dosyaAdi, hash, null, false, null, ex.Message, ct);
            return new IceAktarmaSonucu(false, dosyaAdi, "Rapor değil, atlandı", ex.Message, Atlandi: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Rapor içe aktarma hatası: {Dosya}", dosyaAdi);
            await KayitEkleAsync(TurOpenWork, dosyaAdi, hash, null, false, null, ex.Message, ct);
            return new IceAktarmaSonucu(false, dosyaAdi, "İçe aktarılamadı", ex.Message);
        }
        finally
        {
            _kilit.Release();
        }
    }

    /// <summary>
    /// Bakım Hub: Fiix API'den oluşturulmuş raporu, dosya raporlarıyla aynı kurallarla (eşleştirme, tekrar,
    /// olumsuzluk açma, kapanış uyarısı, öncelik) içe aktarır. Durumu açıkça bildirildiği için "listede yoksa
    /// kapanmış say" çıkarımı yapılmaz.
    /// </summary>
    public async Task<IceAktarmaSonucu> FiixIceAktarAsync(OpenWorkRaporu rapor, string kaynakAdi, CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        try
        {
            var ozet = await RaporUygulaAsync(rapor, ct);
            await KayitEkleAsync(TurFiix, kaynakAdi, null, rapor.RaporZamani, true, ozet, null, ct);
            _log.LogInformation("Fiix iş emirleri içe aktarıldı: {Kaynak} — {Ozet}", kaynakAdi, ozet);
            return new IceAktarmaSonucu(true, kaynakAdi, $"Fiix: {ozet}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Fiix içe aktarma hatası");
            await KayitEkleAsync(TurFiix, kaynakAdi, null, null, false, null, ex.Message, ct);
            return new IceAktarmaSonucu(false, kaynakAdi, "Fiix içe aktarılamadı", ex.Message);
        }
        finally
        {
            _kilit.Release();
        }
    }

    private async Task<string> RaporUygulaAsync(OpenWorkRaporu rapor, CancellationToken ct)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var simdi = DateTime.Now;
        var raporZamani = rapor.RaporZamani ?? simdi;

        var tumu = await db.IsEmirleri.ToListAsync(ct);
        foreach (var w in tumu.Where(w => string.IsNullOrEmpty(w.ArizaAnahtari)))
            w.ArizaAnahtari = ArizaAnahtari.Olustur(w.Makina, w.UstWoKodu, w.KontrolSorusu, w.OlusturmaTarihi, w.Aciklama);

        var koduyla = tumu.Where(w => w.WoKodu.HasValue).GroupBy(w => w.WoKodu!.Value).ToDictionary(g => g.Key, g => g.First());
        var anahtarla = tumu.GroupBy(w => w.ArizaAnahtari).ToDictionary(g => g.Key, g => g.First());
        var gorulen = new HashSet<IsEmri>();
        int yeni = 0, guncellenen = 0, yenidenAcilan = 0, atlanan = 0, kapanan = 0, ayniSatir = 0, eski = 0;

        foreach (var s in rapor.IsEmirleri)
        {
            var bilgi = OpenWorkAciklamaAyristirici.Ayristir(s.Aciklama);
            var varlik = s.Varlik;
            var makina = MakinaKodu.Normallestir(varlik)
                         ?? bilgi.Makina
                         ?? (TurkceMetin.Normallestir(s.Aciklama + " " + varlik).Contains("banbury") ? MakinaKodu.GenelBanbury : null)
                         ?? TurkceMetin.Temizle(varlik)
                         ?? "Bilinmiyor";

            if (_ayar.SadeceBanbury && !MakinaKodu.BanburyMi(makina))
            {
                atlanan++;
                continue;
            }

            var anahtar = ArizaAnahtari.Olustur(makina, bilgi.UstWoKodu, bilgi.KontrolSorusu, s.OlusturmaTarihi, s.Aciklama);

            // 1) WO numarası  2) arıza anahtarı  3) aynı makina + aynı kontrol maddesi + ±3 dk
            IsEmri? wo = null;
            if (s.WoKodu is int kod) koduyla.TryGetValue(kod, out wo);
            if (wo is null && anahtarla.TryGetValue(anahtar, out var aday) && WoKoduUyumlu(aday, s.WoKodu)) wo = aday;
            wo ??= YakinEslesme(tumu, makina, bilgi.KontrolSorusu, s.OlusturmaTarihi, s.WoKodu);

            var yeniMi = wo is null;
            if (wo is null)
            {
                wo = new IsEmri { IlkGorulme = simdi, Makina = makina };
                db.IsEmirleri.Add(wo);
                tumu.Add(wo);
                yeni++;
            }
            else if (gorulen.Contains(wo))
            {
                ayniSatir++; // aynı arıza raporda iki kez geçiyor
                continue;
            }
            else if (wo.SonRaporZamani.HasValue && wo.SonRaporZamani.Value > raporZamani)
            {
                gorulen.Add(wo);
                eski++; // daha yeni bir rapor zaten işlenmiş; eski rapor veriyi ezmesin
                continue;
            }
            else
            {
                guncellenen++;
            }
            gorulen.Add(wo);

            if (s.WoKodu is int k2)
            {
                wo.WoKodu = k2;
                koduyla[k2] = wo;
            }

            // Sayfa sonunda kesilmiş açıklama yerine eksiksiz olanı tut
            if (s.Aciklama.Length >= wo.Aciklama.Length) wo.Aciklama = s.Aciklama;
            else bilgi = OpenWorkAciklamaAyristirici.Ayristir(wo.Aciklama);

            wo.ArizaAnahtari = anahtar;
            anahtarla[anahtar] = wo;
            wo.RaporTuru = RaporTuruEkle(wo.RaporTuru, rapor.TurMetni);
            wo.Makina = makina;
            wo.Varlik = varlik ?? wo.Varlik;
            wo.Durum = s.Durum ?? wo.Durum;
            wo.Oncelik = s.Oncelik ?? wo.Oncelik;
            wo.Tip = s.Tip ?? wo.Tip;
            wo.OlusturmaTarihi ??= s.OlusturmaTarihi;
            wo.TerminTarihi = s.TerminTarihi ?? wo.TerminTarihi;
            wo.GecikmeGun = s.GecikmeGun ?? wo.GecikmeGun;
            if (s.Gorevler.Count > 0)
            {
                wo.GorevAciklamasi = Birlestir(s.Gorevler.Select(g => g.Aciklama));
                wo.AtananKisi = Birlestir(s.Gorevler.Select(g => g.AtananKisi));
                wo.TamamlayanKisi = Birlestir(s.Gorevler.Select(g => g.TamamlayanKisi));
                wo.GorevTamamlanmaTarihi = s.Gorevler.Select(g => g.TamamlanmaTarihi).Where(t => t.HasValue).Max();
            }
            wo.ArizaBitisi = s.ArizaBitisi ?? wo.ArizaBitisi;
            wo.Bakimci = s.Bakimci ?? wo.Bakimci;
            wo.TamamlamaNotu = s.TamamlamaNotu ?? wo.TamamlamaNotu;
            wo.Sonuc = bilgi.Sonuc ?? wo.Sonuc;
            wo.Kategori = bilgi.Kategori ?? wo.Kategori;
            wo.KontrolSorusu = bilgi.KontrolSorusu ?? wo.KontrolSorusu;
            wo.UstWoKodu = bilgi.UstWoKodu ?? wo.UstWoKodu;
            wo.Tetikleyen = bilgi.Tetikleyen ?? wo.Tetikleyen;
            wo.Sicil = bilgi.Sicil ?? wo.Sicil;
            wo.TeknisyenNotu = bilgi.TeknisyenNotu ?? wo.TeknisyenNotu;

            var oncekiAcik = wo.OpenWorkAcik;
            var kapali = KapaliDurumMu(s.Durum) || s.ArizaBitisi.HasValue;
            wo.OpenWorkAcik = !kapali;
            wo.KapanmaTespitZamani = wo.OpenWorkAcik ? null : (wo.KapanmaTespitZamani ?? s.ArizaBitisi ?? simdi);
            if (!yeniMi && !oncekiAcik && wo.OpenWorkAcik) yenidenAcilan++;
            if (!yeniMi && oncekiAcik && !wo.OpenWorkAcik) kapanan++;
            wo.SonGorulme = simdi;
            wo.SonRaporZamani = raporZamani;
        }

        // "Open Work Order" raporu yalnızca açık iş emirlerini listeler: rapor aralığında oluşturulmuş ama artık
        // listede olmayan WO numaralı iş emirleri OpenWork'te kapanmıştır. (Düzeltici Bakım raporunda kapanış
        // "Arıza Bitişi" sütunundan okunur, yokluktan çıkarım yapılmaz.)
        if (rapor.Tur == RaporTuru.OpenWorkIsEmri && rapor.BaslangicTarihi.HasValue && rapor.BitisTarihi.HasValue)
        {
            var tipFiltresi = string.IsNullOrWhiteSpace(rapor.BakimTipiFiltresi) ||
                              rapor.BakimTipiFiltresi.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? null
                : rapor.BakimTipiFiltresi;

            foreach (var wo in tumu)
            {
                if (!wo.OpenWorkAcik || wo.WoKodu is null || gorulen.Contains(wo)) continue;
                if (wo.OlusturmaTarihi is not { } olusturma) continue;
                if (olusturma < rapor.BaslangicTarihi.Value || olusturma > rapor.BitisTarihi.Value) continue;
                if (tipFiltresi is not null && !string.Equals(wo.Tip, tipFiltresi, StringComparison.OrdinalIgnoreCase)) continue;
                if (wo.SonRaporZamani.HasValue && wo.SonRaporZamani.Value >= raporZamani) continue;

                wo.OpenWorkAcik = false;
                wo.KapanmaTespitZamani = simdi;
                kapanan++;
            }
        }

        await db.SaveChangesAsync(ct);

        var bag = new BaglamaSonucu();
        if (_ayar.OtomatikOlumsuzlukOlustur)
            bag = await OlumsuzluklaraBaglaAsync(db, ct);

        await KapanisUyarilariniGuncelleAsync(db, ct);
        await db.SaveChangesAsync(ct);

        await _oncelik.TumunuYenidenHesaplaAsync(ct);

        var parcalar = new List<string>
        {
            $"{rapor.IsEmirleri.Count} satır okundu",
            $"{yeni} yeni bildirim",
            $"{guncellenen} zaten kayıtlıydı (güncellendi)",
        };
        if (ayniSatir > 0) parcalar.Add($"{ayniSatir} satır raporda tekrarlıydı");
        if (eski > 0) parcalar.Add($"{eski} satır daha yeni bir raporla zaten güncel");
        if (yenidenAcilan > 0) parcalar.Add($"{yenidenAcilan} yeniden açıldı");
        if (kapanan > 0) parcalar.Add($"{kapanan} OpenWork'te kapanmış");
        if (atlanan > 0) parcalar.Add($"{atlanan} Banbury dışı atlandı");
        if (bag.Olusturulan > 0) parcalar.Add($"{bag.Olusturulan} yeni olumsuzluk");
        if (bag.AyniMadde > 0) parcalar.Add($"{bag.AyniMadde} aynı kontrol maddesindeki açık kayda eklendi");
        if (bag.BenzerMetin > 0) parcalar.Add($"{bag.BenzerMetin} benzer açık kayda eklendi");
        if (bag.Oneri > 0) parcalar.Add($"{bag.Oneri} kayıt 'olası tekrar' olarak işaretlendi");
        parcalar.AddRange(rapor.Uyarilar);
        return string.Join(", ", parcalar);
    }

    private static bool WoKoduUyumlu(IsEmri mevcut, int? gelen) =>
        mevcut.WoKodu is null || gelen is null || mevcut.WoKodu == gelen;

    /// <summary>Kesik açıklama yüzünden anahtar tutmazsa: aynı makina + aynı kontrol maddesi + başlangıç ±3 dakika.</summary>
    private static IsEmri? YakinEslesme(List<IsEmri> tumu, string makina, string? soru, DateTime? baslangic, int? woKodu)
    {
        if (soru is null || baslangic is null) return null;
        var ns = TurkceMetin.Normallestir(soru);
        return tumu.FirstOrDefault(w =>
            w.Makina == makina
            && w.OlusturmaTarihi.HasValue
            && Math.Abs((w.OlusturmaTarihi.Value - baslangic.Value).TotalMinutes) <= 3
            && TurkceMetin.Normallestir(w.KontrolSorusu) == ns
            && WoKoduUyumlu(w, woKodu));
    }

    private static string RaporTuruEkle(string? mevcut, string tur)
    {
        if (string.IsNullOrEmpty(mevcut)) return tur;
        return mevcut.Contains(tur, StringComparison.Ordinal) ? mevcut : mevcut + " + " + tur;
    }

    private sealed class BaglamaSonucu
    {
        public int Olusturulan;
        public int AyniMadde;
        public int BenzerMetin;
        public int Oneri;
    }

    /// <summary>Bağlantısız bildirimleri olumsuzluklara bağlar (bkz. sınıf açıklaması, madde 2).</summary>
    private async Task<BaglamaSonucu> OlumsuzluklaraBaglaAsync(AppDbContext db, CancellationToken ct)
    {
        var sonuc = new BaglamaSonucu();
        var baglantisiz = await db.IsEmirleri
            .Where(w => w.OlumsuzlukId == null)
            .ToListAsync(ct);
        if (baglantisiz.Count == 0) return sonuc;
        baglantisiz = baglantisiz.OrderBy(w => w.OlusturmaTarihi ?? DateTime.MaxValue).ThenBy(w => w.Id).ToList();

        var acik = await db.Olumsuzluklar
            .Include(o => o.IsEmirleri)
            .Where(o => o.Durum != OlumsuzlukDurumu.Tamamlandi && o.Durum != OlumsuzlukDurumu.Iptal)
            .ToListAsync(ct);

        var maddeler = new Dictionary<string, Olumsuzluk>();
        foreach (var o in acik)
            foreach (var w in o.IsEmirleri)
                maddeler.TryAdd(ArizaAnahtari.KontrolMaddesi(w.Makina, w.KontrolSorusu, w.Aciklama), o);

        var sorumlular = await DisiplinSorumlulariAsync(db, ct);
        var mevcutListe = await VeriTohumlayici.MevcutListeAsync(db, ct);
        var oneriler = new List<(Olumsuzluk Yeni, Olumsuzluk Hedef, double Skor)>();

        foreach (var wo in baglantisiz)
        {
            var madde = ArizaAnahtari.KontrolMaddesi(wo.Makina, wo.KontrolSorusu, wo.Aciklama);
            if (maddeler.TryGetValue(madde, out var hedef))
            {
                Bagla(wo, hedef);
                sonuc.AyniMadde++;
                continue;
            }

            var (ekipman, disiplin) = OlumsuzlukFabrikasi.Ekipman(wo);
            var aday = TekrarDenetleyici.EnBenzer(wo.BulguMetni(), wo.Makina, ekipman, acik);
            if (aday is not null && aday.Skor >= _ayar.OtomatikBirlestirmeEsigi)
            {
                Bagla(wo, aday.Kayit);
                maddeler[madde] = aday.Kayit;
                sonuc.BenzerMetin++;
                continue;
            }

            var yeni = OlumsuzlukFabrikasi.IsEmrinden(wo, ekipman, disiplin, sorumlular);
            db.Olumsuzluklar.Add(yeni);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.Ekipman, ekipman);
            sonuc.Olusturulan++;

            if (!yeni.Kapali)
            {
                acik.Add(yeni);
                maddeler[madde] = yeni;
                if (aday is not null && aday.Skor >= _ayar.OlasiTekrarEsigi)
                    oneriler.Add((yeni, aday.Kayit, aday.Skor));
            }
        }

        await db.SaveChangesAsync(ct);

        foreach (var (yeni, hedef, skor) in oneriler)
        {
            yeni.OlasiTekrarId = hedef.Id;
            yeni.OlasiTekrarSkoru = Math.Round(skor, 2);
        }
        sonuc.Oneri = oneriler.Count;
        await db.SaveChangesAsync(ct);
        return sonuc;
    }

    private static void Bagla(IsEmri wo, Olumsuzluk hedef)
    {
        wo.Olumsuzluk = hedef;
        hedef.IsEmirleri.Add(wo);
        hedef.GuncellemeZamani = DateTime.Now;
    }

    private static async Task KapanisUyarilariniGuncelleAsync(AppDbContext db, CancellationToken ct)
    {
        var bagli = await db.Olumsuzluklar.Include(o => o.IsEmirleri).Where(o => o.IsEmirleri.Any()).ToListAsync(ct);
        foreach (var o in bagli)
            o.OpenWorkKapandiUyarisi = !o.Durum.KapaliMi() && o.IsEmirleri.All(w => !w.OpenWorkAcik);
    }

    /// <summary>Mevcut kayıtlardan her disiplin için en sık atanan beyaz yaka sorumluyu bulur.</summary>
    private static async Task<Dictionary<string, string>> DisiplinSorumlulariAsync(AppDbContext db, CancellationToken ct)
    {
        var kayitlar = await db.Olumsuzluklar.AsNoTracking()
            .Where(o => o.Disiplin != null && o.SorumluBeyazYaka != null)
            .Select(o => new { o.Disiplin, o.SorumluBeyazYaka })
            .ToListAsync(ct);
        return kayitlar
            .GroupBy(k => k.Disiplin!)
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.SorumluBeyazYaka!).OrderByDescending(x => x.Count()).First().Key);
    }

    private static bool KapaliDurumMu(string? durum)
    {
        var d = TurkceMetin.Normallestir(durum);
        return d.StartsWith("clos") || d.StartsWith("complet") || d.StartsWith("cancel") || d.StartsWith("kapa") || d.StartsWith("tamam");
    }

    private static string? Birlestir(IEnumerable<string?> degerler)
    {
        var liste = degerler.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!.Trim()).Distinct().ToList();
        return liste.Count == 0 ? null : string.Join(" | ", liste);
    }

    private static string Kisalt(string? s, int uzunluk) => OlumsuzlukFabrikasi.Kisalt(s, uzunluk);

    // ------------------------------------------------------------------ Bakım Takip Excel

    public async Task<IceAktarmaSonucu> BakimTakipIceAktarAsync(byte[] icerik, string dosyaAdi, bool mevcutlariGuncelle,
        CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        var hash = Hash(icerik);
        try
        {
            BakimTakipDosyasi dosya;
            using (var ms = new MemoryStream(icerik))
                dosya = BakimTakipOkuyucu.Oku(ms);

            var ozet = await BakimTakipUygulaAsync(dosya, mevcutlariGuncelle, ct);
            await KayitEkleAsync(TurBakimTakip, dosyaAdi, hash, null, true, ozet, null, ct);
            return new IceAktarmaSonucu(true, dosyaAdi, ozet);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Bakım Takip içe aktarma hatası: {Dosya}", dosyaAdi);
            await KayitEkleAsync(TurBakimTakip, dosyaAdi, hash, null, false, null, ex.Message, ct);
            return new IceAktarmaSonucu(false, dosyaAdi, "İçe aktarılamadı", ex.Message);
        }
        finally
        {
            _kilit.Release();
        }
    }

    private async Task<string> BakimTakipUygulaAsync(BakimTakipDosyasi dosya, bool guncelle, CancellationToken ct)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var mevcutListe = await VeriTohumlayici.MevcutListeAsync(db, ct);

        // Listeler sayfası
        foreach (var (liste, degerler) in dosya.Listeler)
            foreach (var d in degerler)
                VeriTohumlayici.ListeyeEkle(db, mevcutListe, liste, d);

        var makinalar = await db.Makinalar.ToDictionaryAsync(m => m.Kod, ct);
        void MakinaEkle(string kod)
        {
            if (makinalar.ContainsKey(kod)) return;
            var m = new Makina { Kod = kod, Ad = kod.StartsWith("BY") ? $"Banbury {kod[2..]}" : kod };
            db.Makinalar.Add(m);
            makinalar[kod] = m;
        }
        foreach (var m in dosya.Makinalar)
            MakinaEkle(MakinaKodu.Normallestir(m) ?? m.Trim());

        var mevcut = (await db.Olumsuzluklar
                .Where(o => o.Kaynak == KayitKaynagi.Bakim || o.Kaynak == KayitKaynagi.Imalat)
                .ToListAsync(ct))
            .Where(o => o.KaynakNo.HasValue)
            .GroupBy(o => (o.Kaynak, o.KaynakNo!.Value))
            .ToDictionary(g => g.Key, g => g.First());

        int eklenen = 0, guncellenen = 0, atlanan = 0, oncelikli = 0;
        var simdi = DateTime.Now;
        var eklenenler = new List<Olumsuzluk>();

        foreach (var s in dosya.Satirlar)
        {
            Olumsuzluk? o = null;
            if (s.No.HasValue && mevcut.TryGetValue((s.Kaynak, s.No.Value), out var bulunan))
            {
                if (!guncelle) { atlanan++; continue; }
                o = bulunan;
                guncellenen++;
            }
            else
            {
                o = new Olumsuzluk { Kaynak = s.Kaynak, KaynakNo = s.No, OlusturmaZamani = simdi };
                db.Olumsuzluklar.Add(o);
                if (s.No.HasValue) mevcut[(s.Kaynak, s.No.Value)] = o;
                eklenenler.Add(o);
                eklenen++;
            }

            var makina = MakinaKodu.Normallestir(s.Makina) ?? s.Makina!.Trim();
            MakinaEkle(makina);

            o.Makina = makina;
            o.TespitTarihi = s.TespitTarihi?.Date;
            o.Disiplin = s.Tip;
            o.Ekipman = s.Ekipman;
            o.IsAdi = s.IsAdi ?? Kisalt(s.Aciklama, 120);
            o.Aciklama = s.Aciklama;
            o.IsTipi = s.IsTipi;
            o.SorumluBeyazYaka = s.BeyazYaka;
            o.SorumluMaviYaka = s.MaviYaka;
            o.KisiSayisi = s.KisiSayisi;
            o.TahminiSureSaat = s.TahminiSure;
            o.YedekParcaDurumu = s.YedekParca;
            o.DurusGereksinimi = s.Durus;
            o.Termin = s.Termin?.Date;
            o.TamamlanmaTarihi = s.TamamlanmaTarihi?.Date;
            o.Not = s.Not;
            o.GuncellemeZamani = simdi;

            var oncelik = EnumMetinleri.OncelikCoz(s.Oncelik);
            o.Oncelik = oncelik;
            o.OncelikKaynagi = oncelik.HasValue ? OncelikKaynagi.ExcelGecmisi : OncelikKaynagi.Yok;
            if (oncelik.HasValue) oncelikli++;

            var tamamlandi = TurkceMetin.Normallestir(s.Tamamlandi).StartsWith("tamamlan")
                             || TurkceMetin.Normallestir(s.TerminDurumu).StartsWith("tamamlan");
            o.Durum = tamamlandi ? OlumsuzlukDurumu.Tamamlandi : OlumsuzlukDurumu.Acik;

            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.Ekipman, s.Ekipman);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.Disiplin, s.Tip);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.IsTipi, s.IsTipi);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.BeyazYaka, s.BeyazYaka);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.MaviYaka, s.MaviYaka);
            VeriTohumlayici.ListeyeEkle(db, mevcutListe, ListeAdlari.YedekParca, s.YedekParca);
        }

        await db.SaveChangesAsync(ct);

        // Excel'e elle yazılmış bir olumsuzluk, OpenWork'ten daha önce otomatik açılmış bir kayıtla aynıysa birleştir
        var (birlestirilen, oneri) = await ExcelleOpenWorkuEslestirAsync(db, eklenenler, ct);
        await KapanisUyarilariniGuncelleAsync(db, ct);
        await db.SaveChangesAsync(ct);

        // Geçmiş öncelikler geldiyse modeli eğit, ardından tüm skorları hesapla
        await _oncelik.GerekirseEgitAsync(ct);
        await _oncelik.TumunuYenidenHesaplaAsync(ct);

        var parcalar = new List<string>
        {
            $"{dosya.Satirlar.Count} satır okundu",
            $"{eklenen} eklendi",
        };
        if (guncellenen > 0) parcalar.Add($"{guncellenen} güncellendi");
        if (atlanan > 0) parcalar.Add($"{atlanan} zaten vardı (atlandı)");
        if (birlestirilen > 0) parcalar.Add($"{birlestirilen} satır OpenWork'ten açılmış aynı kayıtla birleştirildi");
        if (oneri > 0) parcalar.Add($"{oneri} satır 'olası tekrar' olarak işaretlendi");
        parcalar.Add($"{oncelikli} satırda öncelik var (model eğitimi için etiket)");
        parcalar.AddRange(dosya.Uyarilar);
        return string.Join(", ", parcalar);
    }

    /// <summary>
    /// Yeni eklenen Excel satırlarını, OpenWork'ten otomatik açılmış ve henüz kimsenin dokunmadığı açık kayıtlarla
    /// karşılaştırır. Yeterince benzerse OpenWork bildirimleri Excel kaydına taşınır ve otomatik kayıt
    /// "İptal (birleştirildi)" olur; daha az benzerse Excel kaydı "olası tekrar" olarak işaretlenir.
    /// </summary>
    private async Task<(int Birlestirilen, int Oneri)> ExcelleOpenWorkuEslestirAsync(AppDbContext db, List<Olumsuzluk> eklenenler,
        CancellationToken ct)
    {
        var excel = eklenenler.Where(e => !e.Kapali).ToList();
        if (excel.Count == 0) return (0, 0);

        var otomatikler = await db.Olumsuzluklar
            .Include(o => o.IsEmirleri)
            .Where(o => o.Kaynak == KayitKaynagi.OpenWork && o.Durum == OlumsuzlukDurumu.Acik && o.OncelikKaynagi == OncelikKaynagi.Yok)
            .ToListAsync(ct);
        if (otomatikler.Count == 0) return (0, 0);

        var kullanilan = new HashSet<Olumsuzluk>();
        int birlestirilen = 0, oneri = 0;
        foreach (var e in excel)
        {
            var aday = TekrarDenetleyici.EnBenzer(TekrarDenetleyici.OlumsuzlukMetni(e), e.Makina, e.Ekipman,
                otomatikler.Where(o => !kullanilan.Contains(o)), aciklamayiAyricaKarsilastir: true);
            if (aday is null) continue;

            if (aday.Skor >= _ayar.OtomatikBirlestirmeEsigi)
            {
                var hedefKayit = aday.Kayit;
                foreach (var w in hedefKayit.IsEmirleri.ToList())
                {
                    w.Olumsuzluk = e;
                    e.IsEmirleri.Add(w);
                }
                hedefKayit.IsEmirleri.Clear();
                hedefKayit.Durum = OlumsuzlukDurumu.Iptal;
                hedefKayit.OlasiTekrarId = null;
                hedefKayit.Not = $"#{e.Id} ({e.Kaynak.Metin()} No {e.KaynakNo}) ile birleştirildi. " + hedefKayit.Not;
                hedefKayit.GuncellemeZamani = e.GuncellemeZamani = DateTime.Now;
                kullanilan.Add(hedefKayit);
                birlestirilen++;

                // Birleştirilen kayda işaret eden "olası tekrar" önerilerini Excel kaydına yönlendir
                var hedefId = hedefKayit.Id;
                foreach (var d in await db.Olumsuzluklar.Where(o => o.OlasiTekrarId == hedefId).ToListAsync(ct))
                    d.OlasiTekrarId = d.Id == e.Id ? null : e.Id;
            }
            else if (aday.Skor >= _ayar.OlasiTekrarEsigi)
            {
                e.OlasiTekrarId = aday.Kayit.Id;
                e.OlasiTekrarSkoru = Math.Round(aday.Skor, 2);
                oneri++;
            }
        }
        return (birlestirilen, oneri);
    }

    private async Task KayitEkleAsync(string tur, string dosya, string? hash, DateTime? raporZamani, bool basarili,
        string? ozet, string? hata, CancellationToken ct)
    {
        try
        {
            await using var db = await _dbf.CreateDbContextAsync(ct);
            db.IceAktarmaKayitlari.Add(new IceAktarmaKaydi
            {
                Tur = tur, DosyaAdi = dosya, DosyaHash = hash, RaporZamani = raporZamani,
                Basarili = basarili, Ozet = ozet, Hata = hata, Zaman = DateTime.Now
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İçe aktarma kaydı yazılamadı");
        }
    }
}
