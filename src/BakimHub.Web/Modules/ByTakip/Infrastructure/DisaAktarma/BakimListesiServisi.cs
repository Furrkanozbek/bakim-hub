using BYTakip.Core.Metinler;
using BYTakip.Core.Varliklar;
using BYTakip.Infrastructure.IceAktarma;
using BYTakip.Infrastructure.Veri;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BYTakip.Infrastructure.DisaAktarma;

/// <summary>Bakım listesine eklenebilecek bir olumsuzluk.</summary>
public sealed record BakimListesiAdayi(
    Olumsuzluk Kayit,
    string? BeyazYaka,
    string? Oncelik,
    bool Varsayilan, // ekranda varsayılan olarak seçili mi? ("olası tekrar" olanlar seçili gelmez)
    string? Uyari);

public sealed record BakimListesiSonucu(bool Basarili, string Mesaj, int Yazilan = 0, bool Kilitli = false);

/// <summary>
/// Sistemdeki (OpenWork'ten gelen ya da elle açılan) açık olumsuzlukları "BY - BAKIM TAKİP LİSTESİ.xlsx"
/// dosyasının "Bakım" sayfasının sonuna ekler.
///
/// Akış: (1) Excel okunur ve sisteme aktarılır; Excel'e elle yazılmış aynı arıza varsa OpenWork kaydı onunla
/// birleşir, yani tekrar yazılmaz. (2) Dosya Excel'de açık mı denetlenir, yedeği alınır. (3) Seçilen kayıtlar
/// yazılır. (4) Yazılan kayıt sistemde "Bakım No n" olarak işaretlenir; bir daha yazılmaz, sonraki Excel
/// aktarımlarında aynı satırla eşleşir.
///
/// Sorumlu (Beyaz Yaka) disipline göre ayarlardaki <see cref="BYTakipAyarlari.DisiplinSorumlulari"/> listesinden gelir;
/// Sorumlu Mavi Yaka, kişi sayısı, süre, termin, not vb. boş bırakılır.
/// </summary>
public sealed class BakimListesiServisi
{
    private static readonly Dictionary<string, string> VarsayilanSorumlular = new()
    {
        ["Mekanik"] = "Uğur Akyıldız",
        ["Elektrik"] = "Muhammet Polat",
        ["Elektronik"] = "Muhammet Polat",
        ["Otomasyon"] = "Muhammet Polat",
    };

    private readonly IDbContextFactory<AppDbContext> _dbf;
    private readonly IceAktarmaServisi _iceAktarma;
    private readonly VeriYollari _yollar;
    private readonly BYTakipAyarlari _ayar;
    private readonly ILogger<BakimListesiServisi> _log;
    private readonly SemaphoreSlim _kilit = new(1, 1);

    public BakimListesiServisi(IDbContextFactory<AppDbContext> dbf, IceAktarmaServisi iceAktarma, VeriYollari yollar,
        IOptions<BYTakipAyarlari> ayar, ILogger<BakimListesiServisi> log)
    {
        _dbf = dbf;
        _iceAktarma = iceAktarma;
        _yollar = yollar;
        _ayar = ayar.Value;
        _log = log;
    }

    public string? DosyaYolu => _yollar.BakimTakipDosyasi;
    public bool DosyaVar => DosyaYolu is not null && File.Exists(DosyaYolu);

    public IReadOnlyDictionary<string, string> Sorumlular =>
        _ayar.DisiplinSorumlulari is { Count: > 0 } d ? d : VarsayilanSorumlular;

    /// <summary>Disipline (Excel'deki "Tip") göre beyaz yaka sorumlu; tanımlı değilse null.</summary>
    public static string? BeyazYakaBul(string? disiplin, IReadOnlyDictionary<string, string> sorumlular)
    {
        var n = TurkceMetin.Normallestir(disiplin);
        if (n.Length == 0) return null;
        foreach (var (anahtar, kisi) in sorumlular)
            if (TurkceMetin.Normallestir(anahtar) == n) return kisi;
        foreach (var (anahtar, kisi) in sorumlular)
        {
            var k = TurkceMetin.Normallestir(anahtar);
            if (k.Length > 0 && n.Contains(k)) return kisi;
        }
        return null;
    }

    /// <summary>Bakım listesinde henüz bulunmayan açık olumsuzluklar (OpenWork'ten ya da elle açılmış).</summary>
    public async Task<List<BakimListesiAdayi>> AdaylarAsync(CancellationToken ct = default)
    {
        await using var db = await _dbf.CreateDbContextAsync(ct);
        var kayitlar = await db.Olumsuzluklar.AsNoTracking()
            .Include(o => o.IsEmirleri)
            .Where(o => (o.Kaynak == KayitKaynagi.OpenWork || o.Kaynak == KayitKaynagi.Manuel)
                        && o.Durum != OlumsuzlukDurumu.Tamamlandi && o.Durum != OlumsuzlukDurumu.Iptal)
            .ToListAsync(ct);

        // Excel satırlarının "olası tekrar" işaretleri OpenWork kaydını gösterir; o kayıt da şüpheli sayılmalı
        var bakanlar = (await db.Olumsuzluklar.AsNoTracking()
                .Where(o => o.OlasiTekrarId != null && o.Durum != OlumsuzlukDurumu.Tamamlandi && o.Durum != OlumsuzlukDurumu.Iptal)
                .Select(o => new { o.Id, o.Kaynak, o.KaynakNo, Hedef = o.OlasiTekrarId!.Value, o.OlasiTekrarSkoru })
                .ToListAsync(ct))
            .GroupBy(x => x.Hedef)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.OlasiTekrarSkoru).First());

        var sorumlular = Sorumlular;
        return kayitlar
            .OrderBy(o => o.Makina).ThenBy(o => o.TespitTarihi ?? DateTime.MaxValue).ThenBy(o => o.Id)
            .Select(o =>
            {
                var beyaz = BeyazYakaBul(o.Disiplin, sorumlular) ?? o.SorumluBeyazYaka;
                var oncelik = (o.Oncelik ?? o.YzOncelik)?.Metin();
                var uyarilar = new List<string>();
                var supheli = false;
                if (o.OlasiTekrarId is { } tid)
                {
                    supheli = true;
                    uyarilar.Add($"Olası tekrar: #{tid} ile benzer (%{Math.Round((o.OlasiTekrarSkoru ?? 0) * 100)}) — Excel'de zaten olabilir");
                }
                if (bakanlar.TryGetValue(o.Id, out var b))
                {
                    supheli = true;
                    var yer = (b.Kaynak is KayitKaynagi.Bakim or KayitKaynagi.Imalat) && b.KaynakNo.HasValue
                        ? $"Excel {b.Kaynak.Metin()} No {b.KaynakNo}" : $"#{b.Id}";
                    uyarilar.Add($"Olası tekrar: {yer} ile benzer (%{Math.Round((b.OlasiTekrarSkoru ?? 0) * 100)}) — Excel'de zaten olabilir");
                }
                if (o.IsEmirleri.Count > 0 && o.IsEmirleri.All(i => i.ArizaBitisi is not null || !i.OpenWorkAcik))
                {
                    supheli = true;
                    uyarilar.Add("OpenWork'te kapanmış görünüyor (arıza bitişi var): eklemeye gerek olmayabilir");
                }
                if (beyaz is null)
                    uyarilar.Add(string.IsNullOrWhiteSpace(o.Disiplin)
                        ? "Disiplin (Tip) boş: beyaz yaka sorumlu boş kalacak"
                        : $"'{o.Disiplin}' için sorumlu tanımlı değil: beyaz yaka boş kalacak");
                return new BakimListesiAdayi(o, beyaz, oncelik, !supheli,
                    uyarilar.Count == 0 ? null : string.Join(" · ", uyarilar));
            })
            .ToList();
    }

    /// <summary>Bakım Takip Excel'ini okuyup sisteme aktarır (yeni satırlar eklenir, OpenWork kayıtlarıyla eşleştirilir).</summary>
    public async Task<BakimListesiSonucu> ExcelIleEslestirAsync(CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        try { return await EslestirAsync(ct); }
        finally { _kilit.Release(); }
    }

    private async Task<BakimListesiSonucu> EslestirAsync(CancellationToken ct)
    {
        if (DosyaYolu is null) return new(false, "Ayarlarda Bakım Takip dosyası (BakimTakipDosyasi) tanımlı değil.");
        if (!File.Exists(DosyaYolu)) return new(false, $"Bakım Takip dosyası bulunamadı: {DosyaYolu}");

        byte[] icerik;
        try
        {
            // Excel'de açıkken de okunabilsin
            await using var fs = new FileStream(DosyaYolu, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            await fs.CopyToAsync(ms, ct);
            icerik = ms.ToArray();
        }
        catch (IOException ex)
        {
            return new(false, $"Bakım Takip dosyası okunamadı: {ex.Message}");
        }

        var sonuc = await _iceAktarma.BakimTakipIceAktarAsync(icerik, Path.GetFileName(DosyaYolu), mevcutlariGuncelle: false, ct);
        return sonuc.Basarili
            ? new(true, "Excel okundu: " + sonuc.Ozet)
            : new(false, "Excel okunamadı: " + (sonuc.Hata ?? sonuc.Ozet));
    }

    /// <summary>Seçilen olumsuzlukları Bakım sayfasının sonuna ekler.</summary>
    /// <param name="yalnizKesinler">
    /// true ise Excel okunduktan sonra "olası tekrar" ya da "kapanmış" uyarısı alan kayıtlar yazılmaz (otomatik eklemede kullanılır).
    /// </param>
    public async Task<BakimListesiSonucu> YazAsync(IReadOnlyCollection<int> secilenler, CancellationToken ct = default,
        bool yalnizKesinler = false)
    {
        if (secilenler.Count == 0) return new(false, "Eklenecek kayıt seçilmedi.");
        await _kilit.WaitAsync(ct);
        try
        {
            // 1) Önce Excel'deki güncel satırları al: elle yazılmış aynı arızalar birleşir, ikinci kez yazılmaz
            var eslestirme = await EslestirAsync(ct);
            if (!eslestirme.Basarili) return eslestirme;

            var secim = secilenler.ToHashSet();
            var adaylar = (await AdaylarAsync(ct)).Where(a => secim.Contains(a.Kayit.Id) && (!yalnizKesinler || a.Varsayilan)).ToList();
            if (adaylar.Count == 0)
                return new(true, eslestirme.Mesaj + " · Seçilen kayıtlar Excel'deki satırlarla birleşti, eklenecek yeni satır kalmadı.");
            var birlesen = secim.Count - adaylar.Count;

            // 2) Dosya Excel'de açıksa yazma (Excel kaydederken eklenen satırları silerdi)
            var dosya = DosyaYolu!;
            if (KilitliMi(dosya))
                return new(false, "Bakım Takip dosyası şu an açık (Excel ya da başka bir program kullanıyor). " +
                                  "Dosyayı kapatıp tekrar deneyin. Hiçbir şey yazılmadı.", 0, Kilitli: true);

            var yedek = Yedekle(dosya);
            if (yedek is null)
                return new(false, "Bakım Takip dosyasının yedeği alınamadı; güvenlik için hiçbir şey yazılmadı.");

            // 3) Yaz
            var satirlar = adaylar.Select(a => new BakimListesiSatiri(
                a.Kayit.Id,
                a.Kayit.Makina,
                a.Kayit.TespitTarihi,
                a.Kayit.Disiplin,
                a.Kayit.Ekipman,
                string.IsNullOrWhiteSpace(a.Kayit.IsAdi) ? IsAdiYoksa(a.Kayit.Aciklama) : a.Kayit.IsAdi,
                a.Kayit.Aciklama,
                a.Kayit.IsTipi,
                a.Oncelik,
                a.BeyazYaka)).ToList();

            List<YazilanSatir> yazilan;
            try
            {
                yazilan = BakimListesiYazici.SonunaEkle(dosya, satirlar);
            }
            catch (IOException ex)
            {
                GeriYukle(yedek, dosya);
                return new(false, $"Dosyaya yazılamadı (açık olabilir): {ex.Message}. Dosya yedekten geri yüklendi, hiçbir şey değişmedi.");
            }

            // Güvence: eklemeden önce var olan hiçbir hücre değişmemiş olmalı (tüm sayfalar; Bakım'da son dolu satıra kadar)
            var sonDolu = yazilan.Min(y => y.ExcelSatiri) - 1;
            string once, sonra;
            try
            {
                once = BakimListesiYazici.Parmakizi(yedek, sonDolu);
                sonra = BakimListesiYazici.Parmakizi(dosya, sonDolu);
            }
            catch (Exception ex)
            {
                GeriYukle(yedek, dosya);
                _log.LogError(ex, "Yazma sonrası denetim yapılamadı, dosya yedekten geri yüklendi");
                return new(false, "Yazma sonrası denetim yapılamadı; dosya yedekten geri yüklendi, hiçbir şey değişmedi. " + ex.Message);
            }
            if (once != sonra)
            {
                GeriYukle(yedek, dosya);
                _log.LogError("Eski satırlarda fark bulundu ({Once} ≠ {Sonra}); dosya yedekten geri yüklendi", once, sonra);
                return new(false, "Güvenlik denetimi: eklemeden önceki satırlarda fark bulundu. Dosya yedekten geri yüklendi, hiçbir şey değişmedi.");
            }

            // 4) Sistemde "Bakım No n" olarak işaretle
            await using (var db = await _dbf.CreateDbContextAsync(ct))
            {
                var idler = yazilan.Select(y => y.OlumsuzlukId).ToList();
                var kayitlar = await db.Olumsuzluklar.Where(o => idler.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
                var simdi = DateTime.Now;
                foreach (var y in yazilan)
                {
                    if (!kayitlar.TryGetValue(y.OlumsuzlukId, out var o)) continue;
                    var aday = adaylar.First(a => a.Kayit.Id == y.OlumsuzlukId);
                    o.Kaynak = KayitKaynagi.Bakim;
                    o.KaynakNo = y.No;
                    if (aday.BeyazYaka is not null) o.SorumluBeyazYaka = aday.BeyazYaka;
                    o.GuncellemeZamani = simdi;
                }
                await db.SaveChangesAsync(ct);
            }

            var ilk = yazilan.Min(y => y.ExcelSatiri);
            var son = yazilan.Max(y => y.ExcelSatiri);
            _log.LogInformation("Bakım listesine {Adet} satır eklendi ({Ilk}–{Son}). Yedek: {Yedek}", yazilan.Count, ilk, son, yedek);

            var mesaj = $"{yazilan.Count} olumsuzluk Bakım sayfasına eklendi (satır {ilk}–{son}, No {yazilan.Min(y => y.No)}–{yazilan.Max(y => y.No)}).";
            if (birlesen > 0) mesaj += $" Seçilenlerden {birlesen} tanesi Excel'deki mevcut satırlarla birleştiği için eklenmedi.";
            mesaj += $" Denetim: 1.–{sonDolu}. satırlar ve diğer sayfalar hücre hücre aynı. Önceki hâlin yedeği: {yedek}";
            return new(true, mesaj, yazilan.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Bakım listesine yazılamadı");
            return new(false, "Bakım listesine yazılamadı: " + ex.Message);
        }
        finally
        {
            _kilit.Release();
        }
    }

    // ------------------------------------------------------------------ otomatik ekleme (günlük rapor)

    private volatile bool _otomatikBekliyor = true; // açılışta bir kez: kapalıyken gelen raporlar da işlensin
    private int _ardisikHata;
    private DateTime _sonrakiDeneme = DateTime.MinValue;

    public bool OtomatikAcik => _ayar.OtomatikExcelEkleme;
    public bool OtomatikBekliyor => _otomatikBekliyor;
    public DateTime? OtomatikSonZaman { get; private set; }
    public string? OtomatikSonMesaj { get; private set; }

    /// <summary>Yeni rapor içe aktarıldı: bir sonraki taramada Excel'e otomatik ekleme yapılsın.</summary>
    public void OtomatikEklemeIste() => _otomatikBekliyor = true;

    /// <summary>
    /// Klasör izleyici her taramadan sonra çağırır. Bekleyen iş varsa ve ayarlanan saat geldiyse, "olası tekrar"
    /// ya da "kapanmış" uyarısı olmayan kesin yeni olumsuzlukları Bakım sayfasının sonuna ekler. Şüpheli olanlar
    /// "Bakım listesine ekle" sayfasında onay bekler. Dosya açıksa ya da hata olursa sonraki taramalarda yeniden dener.
    /// </summary>
    /// <returns>Bir deneme yapıldıysa true (ekranın yenilenmesi için).</returns>
    public async Task<bool> OtomatikEkleAsync(CancellationToken ct = default)
    {
        if (!_ayar.OtomatikExcelEkleme || !_otomatikBekliyor || !DosyaVar) return false;
        var simdi = DateTime.Now;
        if (simdi < _sonrakiDeneme) return false;
        if (TimeSpan.TryParse(_ayar.OtomatikEklemeSaati, out var saat) && simdi.TimeOfDay < saat) return false;

        var adaylar = (await AdaylarAsync(ct)).Where(a => a.Varsayilan).Select(a => a.Kayit.Id).ToList();
        if (adaylar.Count == 0)
        {
            _otomatikBekliyor = false;
            _ardisikHata = 0;
            return false;
        }

        var sonuc = await YazAsync(adaylar, ct, yalnizKesinler: true);
        OtomatikSonZaman = DateTime.Now;
        OtomatikSonMesaj = (sonuc.Basarili ? "" : "HATA: ") + sonuc.Mesaj;
        if (sonuc.Basarili || _ardisikHata == 0) await KayitDusAsync(sonuc, ct); // art arda aynı hata geçmişi doldurmasın

        if (sonuc.Basarili)
        {
            _otomatikBekliyor = false;
            _ardisikHata = 0;
            _log.LogInformation("Otomatik Bakım listesi ekleme: {Mesaj}", sonuc.Mesaj);
        }
        else
        {
            // Dosya açıksa 10 dakikada bir, başka hatada giderek seyrekleşerek (en fazla saatte bir) yeniden dene
            _ardisikHata++;
            var bekle = TimeSpan.FromMinutes(sonuc.Kilitli ? 10 : Math.Min(60, 5 * _ardisikHata));
            _sonrakiDeneme = DateTime.Now + bekle;
            _log.LogWarning("Otomatik Bakım listesi ekleme yapılamadı ({Deneme}. deneme): {Mesaj}", _ardisikHata, sonuc.Mesaj);
        }
        return true;
    }

    private async Task KayitDusAsync(BakimListesiSonucu sonuc, CancellationToken ct)
    {
        try
        {
            await using var db = await _dbf.CreateDbContextAsync(ct);
            db.IceAktarmaKayitlari.Add(new IceAktarmaKaydi
            {
                Zaman = DateTime.Now,
                Tur = "Bakım listesine otomatik ekleme",
                DosyaAdi = Path.GetFileName(DosyaYolu ?? ""),
                Basarili = sonuc.Basarili,
                Ozet = sonuc.Basarili ? sonuc.Mesaj : null,
                Hata = sonuc.Basarili ? null : sonuc.Mesaj,
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Otomatik ekleme kaydı yazılamadı");
        }
    }

    // "No" formülü İş Adı boşsa numara vermez; bu yüzden İş Adı hiçbir zaman boş yazılmaz
    private static string IsAdiYoksa(string? aciklama) =>
        OlumsuzlukFabrikasi.Kisalt(aciklama, 120) is { Length: > 0 } k ? k : "-";

    private void GeriYukle(string yedek, string dosya)
    {
        try { File.Copy(yedek, dosya, overwrite: true); }
        catch (Exception ex) { _log.LogError(ex, "Yedek geri yüklenemedi! Yedek: {Yedek}", yedek); }
    }

    private static bool KilitliMi(string yol)
    {
        try
        {
            using var fs = new FileStream(yol, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private string? Yedekle(string dosya)
    {
        try
        {
            Directory.CreateDirectory(_yollar.ExcelYedekKlasoru);
            var hedef = Path.Combine(_yollar.ExcelYedekKlasoru,
                $"{Path.GetFileNameWithoutExtension(dosya)} {DateTime.Now:yyyy-MM-dd HHmmss}{Path.GetExtension(dosya)}");
            File.Copy(dosya, hedef, overwrite: false);

            var eskiler = new DirectoryInfo(_yollar.ExcelYedekKlasoru).GetFiles("*" + Path.GetExtension(dosya))
                .OrderByDescending(f => f.CreationTimeUtc).Skip(Math.Max(1, _ayar.ExcelYedekSayisi));
            foreach (var f in eskiler)
            {
                try { f.Delete(); } catch (IOException) { /* bir sonraki sefere */ }
            }
            return hedef;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Bakım Takip dosyasının yedeği alınamadı");
            return null;
        }
    }
}
