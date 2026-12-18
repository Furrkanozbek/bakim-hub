using System.Globalization;
using System.Text.Json;
using BakimHub.Web.Data;
using BakimHub.Web.Services.Fiix;
using BYTakip.Core.Metinler;
using Microsoft.EntityFrameworkCore;

namespace BakimHub.Web.Services.HavaKacak;

public enum VarlikTuru
{
    Tesis = 0,
    Lokasyon = 1,
    Ekipman = 2
}

/// <summary>Fiix varlığı (Asset): tesis, departman/lokasyon, makine ya da alt ekipman.</summary>
public sealed record VarlikDugumu(long Id, long? UstId, string Ad, string? Kod, VarlikTuru Tur, long? SiteId);

/// <summary>
/// Kısım (Banbury, Konfeksiyon, Pişirme …): makineleri doğrudan içeren Fiix düğümü ya da Hub'da tek kısım olarak
/// birleştirilen birkaç düğüm (ör. Soğuk YM = Semi Finishing - Textile + Bead Machines + Cutting).
/// <see cref="Ad"/> Hub'daki adıdır (<see cref="KisimAdlari"/>); Fiix'teki adlar <see cref="Dugumler"/> içinde durur.
/// <see cref="Id"/> grubun en küçük Fiix id'sidir (sabit kalır).
/// </summary>
public sealed record VarlikKisim(long Id, string Ad, IReadOnlyList<VarlikDugumu> Dugumler, string? Alan, int Sira)
{
    public VarlikDugumu Dugum => Dugumler[0];
    /// <summary>Hub'da gösterilen ad (eski kullanım için).</summary>
    public string Etiket => Ad;
    /// <summary>Fiix'teki ad(lar): "Semi Finishing - Textile, Semi Finishing - Cutting".</summary>
    public string FiixAdlari => string.Join(", ", Dugumler.Select(d => d.Ad));
}

/// <summary>Kısım → makine → alt ekipman konumu (seçim kutularını doldurmak için).</summary>
public sealed record VarlikKonumu(VarlikKisim? Kisim, VarlikDugumu? Makine, VarlikDugumu? AltEkipman);

/// <summary>Ayarlar ekranı için Fiix varlık kategorisi.</summary>
public sealed record VarlikKategorisi(long Id, string Ad, long? UstId, string KokAd, bool VarsayilanSecili);

public sealed record VarlikAgaciDurumu(int Sayi, DateTime? Zaman, string? Hata, bool Yenileniyor);

/// <summary>
/// Formda seçilecek Fiix varlık ağacı (tesis → departman/lokasyon → makine → alt ekipman), bellekte ve
/// App_Data\hava-kacak\varliklar.json dosyasında önbelleklenir. Fiix API kotasını korumak için varsayılan olarak
/// 12 saatte bir yenilenir (sayfa başına 1 çağrı); Fiix'e ulaşılamazsa son kopya kullanılır.
///
/// Ağaç kuralı: üst = "Part of" (intAssetParentID), yoksa "Location" (intAssetLocationID), yoksa tesis (intSiteID).
/// </summary>
public sealed class HavaKacakVarlikServisi(
    FiixService fiix,
    IDbContextFactory<HubDbContext> dbFactory,
    IWebHostEnvironment env,
    ILogger<HavaKacakVarlikServisi> logger)
{
    public static readonly TimeSpan YenilemeAraligi = TimeSpan.FromHours(12);

    private static readonly string[] LokasyonKelimeleri = { "locat", "lokasyon", "konum", "facilit", "tesis", "bina", "building", "alan", "area", "departman", "department", "bolum" };
    private static readonly string[] EkipmanKelimeleri = { "equip", "ekipman", "makin", "machine", "techizat" };

    private readonly SemaphoreSlim _kilit = new(1, 1);
    private Agac? _agac;
    private string? _sonHata;
    private bool _yenileniyor;

    private string DosyaYolu => Path.Combine(env.ContentRootPath, "App_Data", "hava-kacak", "varliklar.json");

    // ---------------- Okuma ----------------

    public VarlikAgaciDurumu Durum => new(_agac?.Dugumler.Count ?? 0, _agac?.Zaman, _sonHata, _yenileniyor);

    /// <summary>Ağacı döndürür; hiç yoksa yükler, eskimişse arka planda yeniler.</summary>
    public async Task<Agac> AgacAsync(CancellationToken ct = default)
    {
        if (_agac is null)
        {
            await _kilit.WaitAsync(ct);
            try
            {
                _agac ??= await DosyadanOkuAsync();
                if (_agac is null || DateTime.UtcNow - _agac.Zaman > YenilemeAraligi)
                {
                    try { _agac = await FiixtenOkuAsync(ct); }
                    catch (Exception ex) when (_agac is not null && ex is FiixApiException or HttpRequestException or TaskCanceledException)
                    {
                        _sonHata = ex.Message;
                        logger.LogWarning(ex, "Hava kaçak: Fiix varlıkları yenilenemedi, son kopya kullanılıyor.");
                    }
                }
            }
            finally { _kilit.Release(); }
        }
        else if (DateTime.UtcNow - _agac.Zaman > YenilemeAraligi && !_yenileniyor)
        {
            _ = Task.Run(() => YenileAsync());
        }
        return _agac ?? Agac.Bos;
    }

    /// <summary>Fiix'ten hemen yeniden okur (ayarlar ekranındaki "Şimdi yenile").</summary>
    public async Task<VarlikAgaciDurumu> YenileAsync(CancellationToken ct = default)
    {
        await _kilit.WaitAsync(ct);
        _yenileniyor = true;
        try
        {
            _agac = await FiixtenOkuAsync(ct);
        }
        catch (Exception ex) when (ex is FiixApiException or HttpRequestException or TaskCanceledException or JsonException)
        {
            _sonHata = ex.Message;
            logger.LogWarning(ex, "Hava kaçak: Fiix varlıkları yenilenemedi.");
        }
        finally
        {
            _yenileniyor = false;
            _kilit.Release();
        }
        return Durum;
    }

    // ---------------- Fiix ----------------

    /// <summary>Fiix'teki varlık kategorileri; ayar boşsa hangilerinin otomatik seçildiği işaretli.</summary>
    public async Task<List<VarlikKategorisi>> KategorilerAsync(CancellationToken ct = default)
    {
        var ayar = await FiixAyariAsync();
        var ham = await KategorileriOkuAsync(ayar, ct);
        var otomatik = OtomatikKategoriler(ham);
        return ham.Values
            .Select(k => new VarlikKategorisi(k.Id, k.Ad, k.UstId, KokAdi(ham, k.Id), otomatik.Contains(k.Id)))
            .OrderBy(k => k.KokAd, StringComparer.Create(new CultureInfo("tr-TR"), true))
            .ThenBy(k => k.UstId is null ? 0 : 1)
            .ThenBy(k => k.Ad, StringComparer.Create(new CultureInfo("tr-TR"), true))
            .ToList();
    }

    private async Task<Agac> FiixtenOkuAsync(CancellationToken ct)
    {
        var ayar = await FiixAyariAsync();
        var kategoriler = await KategorileriOkuAsync(ayar, ct);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var hkAyar = await db.HavaKacakAyarlari.AsNoTracking().OrderBy(a => a.Id).FirstOrDefaultAsync(ct);
        var secili = SeciliKategoriler(kategoriler, hkAyar?.KategoriIdleri);
        if (secili.Count == 0)
            throw new FiixApiException("Formda gösterilecek Fiix varlık kategorisi bulunamadı (Hava kaçak → Ayarlar → Varlık kategorileri).");

        var filtre = new object[]
        {
            new { ql = $"intCategoryID IN ({string.Join(",", secili.Select(_ => "?"))})", parameters = secili.Cast<object>().ToArray() }
        };
        var (liste, _, eksik) = await fiix.FindAllWithFallbackAsync(ayar, "Asset",
            new[] { "id", "strName" },
            new[] { "strCode", "intAssetParentID", "intAssetLocationID", "intSiteID", "bolIsSite", "intCategoryID" },
            filtre, maxTotal: 30000, ct: ct);
        if (eksik.Count > 0)
            logger.LogInformation("Hava kaçak: Fiix Asset alanları okunamadı: {Alanlar}", string.Join(", ", eksik));

        var dugumler = new List<VarlikDugumu>(liste.Count);
        foreach (var a in liste)
        {
            if (FiixJson.Long(a, "id") is not long id) continue;
            var ad = FiixJson.Str(a, "strName") ?? FiixJson.Str(a, "strCode") ?? $"#{id}";
            var site = Sifirsiz(FiixJson.Long(a, "intSiteID"));
            var siteMi = FiixJson.Long(a, "bolIsSite") == 1 || (FiixJson.TryGet(a, "bolIsSite", out var b) && b.ValueKind == JsonValueKind.True);
            var ust = Sifirsiz(FiixJson.Long(a, "intAssetParentID")) ?? Sifirsiz(FiixJson.Long(a, "intAssetLocationID")) ?? (site == id ? null : site);
            var kategori = FiixJson.Long(a, "intCategoryID");
            var tur = siteMi ? VarlikTuru.Tesis
                : kategori is long k && LokasyonMu(KokAdi(kategoriler, k)) ? VarlikTuru.Lokasyon
                : VarlikTuru.Ekipman;
            dugumler.Add(new VarlikDugumu(id, ust == id ? null : ust, ad.Trim(), FiixJson.Str(a, "strCode"), tur, siteMi ? id : site));
        }

        var agac = new Agac(DateTime.UtcNow, dugumler);
        await DosyayaYazAsync(agac);
        _sonHata = null;
        logger.LogInformation("Hava kaçak: Fiix'ten {Sayi} varlık okundu.", dugumler.Count);
        return agac;
    }

    private sealed record KategoriHam(long Id, string Ad, long? UstId);

    private async Task<Dictionary<long, KategoriHam>> KategorileriOkuAsync(FiixConnection ayar, CancellationToken ct)
    {
        var (liste, _, _) = await fiix.FindAllWithFallbackAsync(ayar, "AssetCategory",
            new[] { "id", "strName" }, new[] { "intParentID" }, ct: ct);
        return liste
            .Select(k => new KategoriHam(FiixJson.Long(k, "id") ?? 0, FiixJson.Str(k, "strName") ?? "?", Sifirsiz(FiixJson.Long(k, "intParentID"))))
            .Where(k => k.Id != 0)
            .GroupBy(k => k.Id)
            .ToDictionary(g => g.Key, g => g.First());
    }

    private static HashSet<long> SeciliKategoriler(Dictionary<long, KategoriHam> kategoriler, string? ayar)
    {
        var istenen = (ayar ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => long.TryParse(s, out var n) ? n : 0).Where(n => n != 0).ToHashSet();
        if (istenen.Count == 0) return OtomatikKategoriler(kategoriler);

        // seçilenler + tüm alt kategorileri
        return kategoriler.Keys.Where(id => AtaZinciri(kategoriler, id).Any(istenen.Contains)).ToHashSet();
    }

    /// <summary>Kök adı lokasyon ya da ekipman olan kategoriler; hiçbiri yoksa parça/alet dışındaki tüm kategoriler.</summary>
    private static HashSet<long> OtomatikKategoriler(Dictionary<long, KategoriHam> kategoriler)
    {
        var sonuc = kategoriler.Keys.Where(id =>
        {
            var kok = KokAdi(kategoriler, id);
            return LokasyonMu(kok) || Iceriyor(kok, EkipmanKelimeleri);
        }).ToHashSet();
        if (sonuc.Count > 0) return sonuc;

        string[] haric = { "part", "parca", "supply", "suppl", "malzeme", "stok", "stock", "tool", "alet", "takim" };
        return kategoriler.Keys.Where(id => !Iceriyor(KokAdi(kategoriler, id), haric)).ToHashSet();
    }

    private static IEnumerable<long> AtaZinciri(Dictionary<long, KategoriHam> kategoriler, long id)
    {
        var gorulen = new HashSet<long>();
        long? simdiki = id;
        while (simdiki is long s && gorulen.Add(s))
        {
            yield return s;
            simdiki = kategoriler.TryGetValue(s, out var k) ? k.UstId : null;
        }
    }

    private static string KokAdi(Dictionary<long, KategoriHam> kategoriler, long id)
    {
        var kok = AtaZinciri(kategoriler, id).Last();
        return kategoriler.TryGetValue(kok, out var k) ? k.Ad : "";
    }

    private static bool LokasyonMu(string kategoriAdi) => Iceriyor(kategoriAdi, LokasyonKelimeleri);

    private static bool Iceriyor(string metin, string[] kelimeler)
    {
        var n = TurkceMetin.Normallestir(metin);
        return kelimeler.Any(n.Contains);
    }

    private static long? Sifirsiz(long? n) => n is null or 0 ? null : n;

    private async Task<FiixConnection> FiixAyariAsync()
    {
        var s = await fiix.GetSettingsAsync();
        if (s is null || string.IsNullOrEmpty(s.ProtectedSecret))
            throw new FiixApiException("Fiix bağlantısı tanımlı değil (Yönetim → Fiix bağlantısı).");
        if (!s.IsEnabled)
            throw new FiixApiException("Fiix entegrasyonu kapalı (Yönetim → Fiix bağlantısı).");
        return s;
    }

    // ---------------- Dosya önbelleği ----------------

    private sealed record Dosya(DateTime Zaman, List<VarlikDugumu> Dugumler);

    private async Task<Agac?> DosyadanOkuAsync()
    {
        try
        {
            if (!File.Exists(DosyaYolu)) return null;
            await using var s = File.OpenRead(DosyaYolu);
            var d = await JsonSerializer.DeserializeAsync<Dosya>(s);
            return d is null ? null : new Agac(d.Zaman, d.Dugumler);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Hava kaçak: varlık önbellek dosyası okunamadı.");
            return null;
        }
    }

    private async Task DosyayaYazAsync(Agac agac)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DosyaYolu)!);
            var gecici = DosyaYolu + ".tmp";
            await using (var s = File.Create(gecici))
                await JsonSerializer.SerializeAsync(s, new Dosya(agac.Zaman, agac.Dugumler.ToList()));
            File.Move(gecici, DosyaYolu, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Hava kaçak: varlık önbellek dosyası yazılamadı.");
        }
    }

    // ---------------- Ağaç ----------------

    /// <summary>Değişmez varlık ağacı: id → düğüm, üst → çocuklar, arama.</summary>
    public sealed class Agac
    {
        public static readonly Agac Bos = new(DateTime.MinValue, new List<VarlikDugumu>());
        private static readonly StringComparer TrSira = StringComparer.Create(new CultureInfo("tr-TR"), true);

        private readonly Dictionary<long, VarlikDugumu> _idIle;
        private readonly Dictionary<long, List<VarlikDugumu>> _cocuklar = new();
        private readonly List<VarlikDugumu> _koklar;
        private readonly Dictionary<long, string> _aramaMetni = new();

        public DateTime Zaman { get; }
        public IReadOnlyCollection<VarlikDugumu> Dugumler => _idIle.Values;

        public Agac(DateTime zaman, IEnumerable<VarlikDugumu> dugumler)
        {
            Zaman = zaman;
            _idIle = dugumler.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var d in _idIle.Values)
            {
                // Üstü listede yoksa (ör. kategori dışı) kök sayılır
                if (d.UstId is long u && _idIle.ContainsKey(u) && !DonguVar(d))
                {
                    if (!_cocuklar.TryGetValue(u, out var l)) _cocuklar[u] = l = new List<VarlikDugumu>();
                    l.Add(d);
                }
                _aramaMetni[d.Id] = TurkceMetin.Normallestir($"{d.Ad} {d.Kod}");
            }
            foreach (var l in _cocuklar.Values) l.Sort(Sirala);
            _koklar = _idIle.Values.Where(d => !(d.UstId is long u && _idIle.ContainsKey(u)) || DonguVar(d)).ToList();
            _koklar.Sort(Sirala);
        }

        private static int Sirala(VarlikDugumu a, VarlikDugumu b)
        {
            var t = ((int)a.Tur).CompareTo((int)b.Tur); // önce lokasyonlar, sonra ekipmanlar
            return t != 0 ? t : TrSira.Compare(a.Ad, b.Ad);
        }

        private bool DonguVar(VarlikDugumu d)
        {
            var gorulen = new HashSet<long> { d.Id };
            var u = d.UstId;
            while (u is long x && _idIle.TryGetValue(x, out var ust))
            {
                if (!gorulen.Add(x)) return true;
                u = ust.UstId;
            }
            return false;
        }

        public VarlikDugumu? Bul(long id) => _idIle.GetValueOrDefault(id);

        public IReadOnlyList<VarlikDugumu> Cocuklar(long? id)
            => id is long i ? _cocuklar.GetValueOrDefault(i) ?? (IReadOnlyList<VarlikDugumu>)Array.Empty<VarlikDugumu>() : _koklar;

        public int CocukSayisi(long id) => _cocuklar.TryGetValue(id, out var l) ? l.Count : 0;

        /// <summary>Kökten düğüme kadar (düğüm dahil).</summary>
        public List<VarlikDugumu> Yol(long id)
        {
            var yol = new List<VarlikDugumu>();
            var gorulen = new HashSet<long>();
            long? s = id;
            while (s is long x && _idIle.TryGetValue(x, out var d) && gorulen.Add(x))
            {
                yol.Add(d);
                s = d.UstId;
            }
            yol.Reverse();
            return yol;
        }

        /// <summary>Fiix adlarıyla yol (Fiix'e giden metinler ve kayıt için).</summary>
        public string YolMetni(long id, bool tesisHaric = true)
            => string.Join(" › ", Yol(id).Where(d => !tesisHaric || d.Tur != VarlikTuru.Tesis || d.Id == id).Select(d => d.Ad));

        /// <summary>
        /// Hub'da gösterilen yol: kısmın Hub adıyla başlar ("Pişirme › VUL-01 › Motor"). Kısım dışındaki düğümlerde Fiix yolu.
        /// </summary>
        public string GorunenYol(long id)
        {
            var yol = Yol(id);
            _ = Kisimlar;
            var i = yol.FindLastIndex(d => _kisimIle!.ContainsKey(d.Id));
            if (i < 0) return YolMetni(id);
            return string.Join(" › ", new[] { _kisimIle![yol[i].Id].Ad }.Concat(yol.Skip(i + 1).Select(d => d.Ad)));
        }

        /// <summary>Düğümün Hub'daki adı: kısım düğümüyse kısmın Hub adı, değilse Fiix adı.</summary>
        public string GorunenAd(VarlikDugumu d)
        {
            _ = Kisimlar;
            return _kisimIle!.TryGetValue(d.Id, out var k) ? k.Ad : d.Ad;
        }

        /// <summary>Üstü ekipman olan ekipman "alt ekipman"dır.</summary>
        public bool AltEkipmanMi(VarlikDugumu d)
            => d.Tur == VarlikTuru.Ekipman && d.UstId is long u && _idIle.TryGetValue(u, out var ust) && ust.Tur == VarlikTuru.Ekipman;

        // ---------------- Kısım → Makine → Alt ekipman ----------------

        private List<VarlikKisim>? _kisimlar;
        private Dictionary<long, VarlikKisim>? _kisimIle;
        private readonly Dictionary<long, int> _yukseklik = new();

        /// <summary>
        /// Kısımlar: makineleri doğrudan içeren düğümler. Başlangıç seviyesinin (tesis) altındaki bölgelerden inilerek bulunur:
        /// çocuklarının alt ağaç yüksekliği medyanı 3 ya da daha azsa (çocukları makine) düğüm kısımdır; değilse ya da tek
        /// çocuğu varsa bir seviye daha inilir. Örnek (Fiix adlarıyla): Main Production → Mixing / Building / Curing, Utilities → THERMAL PLANT,
        /// Semi Finishing → Semi Finishing - Cutting; R&amp;D ve Facilities doğrudan makine / atölye içerdiği için kendisi kısımdır.
        /// </summary>
        public IReadOnlyList<VarlikKisim> Kisimlar
        {
            get
            {
                if (_kisimlar is not null) return _kisimlar;
                lock (_yukseklik)
                {
                    if (_kisimlar is not null) return _kisimlar;
                    var liste = KisimlariBul();
                    // Kısmın her Fiix düğümü kısma götürür (birleşik kısımlar)
                    _kisimIle = liste.SelectMany(k => k.Dugumler.Select(d => (d.Id, k)))
                        .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().k);
                    _kisimlar = liste;
                    return liste;
                }
            }
        }

        /// <summary>Kısım id'si ya da kısma ait herhangi bir Fiix düğümünün id'si ile.</summary>
        public VarlikKisim? KisimBul(long kisimId) => Kisimlar.Count > 0 && _kisimIle!.TryGetValue(kisimId, out var k) ? k : null;

        /// <summary>Kısmın makineleri (kısma ait Fiix düğümlerinin doğrudan çocukları), ada göre.</summary>
        public IReadOnlyList<VarlikDugumu> Makineler(long kisimId)
        {
            var k = KisimBul(kisimId);
            if (k is null || k.Dugumler.Count == 1) return Cocuklar(k?.Dugum.Id ?? kisimId);
            var liste = k.Dugumler.SelectMany(d => Cocuklar(d.Id)).ToList();
            liste.Sort(Sirala);
            return liste;
        }

        /// <summary>Düğüm bu kısmın altında mı (birleşik kısımlarda herhangi bir Fiix düğümünün altında)?</summary>
        public bool KisimAltinda(long id, VarlikKisim kisim)
        {
            var uyeler = kisim.Dugumler.Select(d => d.Id).ToHashSet();
            return Yol(id).Any(y => uyeler.Contains(y.Id) && y.Id != id);
        }

        /// <summary>Makinenin altındaki tüm alt ekipmanlar, makineden itibaren yollarıyla ("Motor", "Gövde › Motor").</summary>
        public List<(VarlikDugumu Dugum, string Yol)> AltEkipmanlar(long makineId)
        {
            var sonuc = new List<(VarlikDugumu, string)>();
            void Gez(long ust, string yol, int derinlik)
            {
                if (derinlik > 10) return;
                foreach (var c in Cocuklar(ust))
                {
                    var y = yol.Length == 0 ? c.Ad : $"{yol} › {c.Ad}";
                    sonuc.Add((c, y));
                    Gez(c.Id, y, derinlik + 1);
                }
            }
            Gez(makineId, "", 0);
            return sonuc;
        }

        /// <summary>Bir düğümün kısım / makine / alt ekipman karşılığı (QR, arama sonucu ya da Excel için).</summary>
        public VarlikKonumu Konum(long id)
        {
            var yol = Yol(id);
            _ = Kisimlar;
            var i = yol.FindLastIndex(d => _kisimIle!.ContainsKey(d.Id));
            if (i < 0) return new VarlikKonumu(null, Bul(id), null);         // kısım dışı: düğümün kendisi makine sayılır
            var kisim = _kisimIle![yol[i].Id];
            if (i == yol.Count - 1) return new VarlikKonumu(kisim, null, null); // düğüm kısmın kendisi
            var makine = yol[i + 1];
            return new VarlikKonumu(kisim, makine, makine.Id == id ? null : Bul(id));
        }

        private int Yukseklik(long id)
        {
            if (_yukseklik.TryGetValue(id, out var h)) return h;
            var cocuklar = Cocuklar(id);
            h = 0;
            foreach (var c in cocuklar) h = Math.Max(h, 1 + Yukseklik(c.Id));
            _yukseklik[id] = h;
            return h;
        }

        private List<VarlikKisim> KisimlariBul()
        {
            var bulunan = new List<(VarlikDugumu Dugum, string? Alan)>();
            void Incele(VarlikDugumu d, string? alan, int derinlik)
            {
                var cocuklar = Cocuklar(d.Id);
                if (cocuklar.Count == 0) return;
                var yukseklikler = cocuklar.Select(c => Yukseklik(c.Id)).OrderBy(x => x).ToList();
                var medyan = yukseklikler[yukseklikler.Count / 2];
                var tekGrup = cocuklar.Count == 1 && yukseklikler[0] > 0;
                if (derinlik < 4 && (tekGrup || medyan > 3))
                {
                    foreach (var c in cocuklar) Incele(c, alan ?? d.Ad, derinlik + 1);
                    return;
                }
                bulunan.Add((d, alan));
            }
            foreach (var bolge in Cocuklar(BaslangicUstu())) Incele(bolge, null, 0);

            // Hub adlarına çevir; aynı Hub adına bağlanan Fiix kısımlarını birleştir (KisimAdlari)
            return bulunan
                .GroupBy(x => KisimAdlari.Bul(x.Dugum.Ad)?.Ad ?? "\u0000" + x.Dugum.Id) // eşleşmeyen tek başına kalır
                .Select(g =>
                {
                    var tanim = KisimAdlari.Bul(g.First().Dugum.Ad);
                    var uyeler = g.Select(x => x.Dugum).OrderBy(d => d.Id).ToList();
                    return new VarlikKisim(uyeler[0].Id, tanim?.Ad ?? uyeler[0].Ad, uyeler, g.First().Alan, tanim?.Sira ?? 1000);
                })
                .OrderBy(k => k.Sira)
                .ThenBy(k => k.Alan ?? k.Ad, TrSira)
                .ThenBy(k => k.Ad, TrSira)
                .ToList();
        }

        /// <summary>Tek bir kökün altına iniyorsa (ör. tek tesis) ilk anlamlı seviye.</summary>
        public long? BaslangicUstu()
        {
            long? ust = null;
            var seviye = Cocuklar(null);
            while (seviye.Count == 1 && CocukSayisi(seviye[0].Id) > 0)
            {
                ust = seviye[0].Id;
                seviye = Cocuklar(ust);
            }
            return ust;
        }

        /// <summary>Ad / kodda geçen (Türkçe karakter duyarsız); önce baştan eşleşenler.</summary>
        public List<VarlikDugumu> Ara(string? sorgu, int enFazla = 30, long? altinda = null)
        {
            var q = TurkceMetin.Normallestir(sorgu);
            if (q.Length < 2) return new();
            var kelimeler = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return _idIle.Values
                .Where(d => kelimeler.All(k => _aramaMetni[d.Id].Contains(k)))
                .Where(d => altinda is null || Yol(d.Id).Any(y => y.Id == altinda))
                .OrderBy(d => _aramaMetni[d.Id].StartsWith(q) ? 0 : 1)
                .ThenBy(d => _aramaMetni[d.Id].Length)
                .ThenBy(d => d.Ad, TrSira)
                .Take(enFazla)
                .ToList();
        }
    }
}
