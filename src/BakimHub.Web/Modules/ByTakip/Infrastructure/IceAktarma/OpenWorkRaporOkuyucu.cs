namespace BYTakip.Infrastructure.IceAktarma;

public sealed class OpenWorkGorevi
{
    public string? Aciklama { get; set; }
    public string? AtananKisi { get; set; }
    public string? Varlik { get; set; }
    public string? TamamlayanKisi { get; set; }
    public DateTime? TamamlanmaTarihi { get; set; }
}

public sealed class OpenWorkSatiri
{
    /// <summary>OpenWork "WO Code"; Düzeltici Bakım raporunda yoktur.</summary>
    public int? WoKodu { get; set; }
    public string Aciklama { get; set; } = "";
    public string? Durum { get; set; }
    public string? Oncelik { get; set; }
    public string? Tip { get; set; }
    public DateTime? OlusturmaTarihi { get; set; }
    public DateTime? TerminTarihi { get; set; }
    public int? GecikmeGun { get; set; }
    public DateTime? ArizaBitisi { get; set; }
    public string? Bakimci { get; set; }
    public string? TamamlamaNotu { get; set; }
    /// <summary>Raporda doğrudan verilen makina / varlık (Düzeltici Bakım: "BANBURY 4 (BY04)").</summary>
    public string? VarlikAlani { get; set; }
    public List<OpenWorkGorevi> Gorevler { get; } = new();

    public string? Varlik => VarlikAlani
        ?? Gorevler.Select(g => g.Varlik).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}

public enum RaporTuru
{
    /// <summary>"Open Work Order Details with Tasks": WO numaralı, yalnızca açık iş emirleri.</summary>
    OpenWorkIsEmri,
    /// <summary>"Banbury Düzeltici Bakım Raporu": WO numarasız, arıza başlangıç/bitiş, bakımcı ve tamamlama notu.</summary>
    DuzelticiBakim,
    /// <summary>Bakım Hub: Fiix CMMS API'den doğrudan çekilen iş emirleri (açık + bilinenlerin kapanışları).</summary>
    FiixApi
}

public sealed class OpenWorkRaporu
{
    public RaporTuru Tur { get; set; } = RaporTuru.OpenWorkIsEmri;
    public DateTime? RaporZamani { get; set; }
    public DateTime? BaslangicTarihi { get; set; }
    public DateTime? BitisTarihi { get; set; }
    public string? BakimTipiFiltresi { get; set; }
    public List<OpenWorkSatiri> IsEmirleri { get; } = new();
    public List<string> Uyarilar { get; } = new();

    public string TurMetni => Tur switch
    {
        RaporTuru.DuzelticiBakim => "Düzeltici Bakım",
        RaporTuru.FiixApi => "Fiix",
        _ => "OpenWork"
    };
}

/// <summary>
/// OpenWork "Open Work Order Details with Tasks" raporunu (JasperReports .xls) okur.
/// Rapor, her iş emri için bir "WO Code" başlık satırı + değer satırı ve bir "Task Description" başlık satırı + görev satırları içerir.
/// Sütun yerleri başlık metinlerinden bulunur; sayfa sonu satırları ("Page 4 of") atlanır ve
/// sayfa sonunda ikiye bölünen açıklamalar birleştirilir.
/// </summary>
public static class OpenWorkRaporOkuyucu
{
    private const string WoKoduBaslik = "WO Code";
    private const string GorevBaslik = "Task Description";

    private enum Mod { Yok, WoDegeriBekleniyor, WoAciklamasi, Gorev }

    public static OpenWorkRaporu Oku(Stream akis) => Oku(ExcelYardimci.Oku(akis));

    /// <summary>Bu sayfalarda "WO Code" başlığı var mı? (rapor türü tanıma)</summary>
    public static bool Tanir(IEnumerable<ExcelSayfasi> sayfalar) =>
        sayfalar.Any(s => s.Satirlar.Take(400).Any(r => r.Any(h => ExcelYardimci.Metin(h) == WoKoduBaslik)));

    public static OpenWorkRaporu Oku(List<ExcelSayfasi> sayfalar)
    {
        var rapor = new OpenWorkRaporu { Tur = RaporTuru.OpenWorkIsEmri };
        var basliklarBulundu = false;

        foreach (var sayfa in sayfalar)
        {
            Dictionary<string, int> woKol = new();
            Dictionary<string, int> gorevKol = new();
            var mod = Mod.Yok;
            OpenWorkSatiri? wo = null;
            OpenWorkGorevi? gorev = null;

            foreach (var satir in sayfa.Satirlar)
            {
                var hucreler = satir.Select(ExcelYardimci.Metin).ToArray();
                if (hucreler.All(h => h is null)) continue;
                if (RaporParametreleri.SayfaAltligiMi(hucreler)) continue;

                if (Array.IndexOf(hucreler, WoKoduBaslik) >= 0)
                {
                    woKol = BaslikHaritasi(hucreler);
                    mod = Mod.WoDegeriBekleniyor;
                    basliklarBulundu = true;
                    continue;
                }
                if (Array.IndexOf(hucreler, GorevBaslik) >= 0)
                {
                    gorevKol = BaslikHaritasi(hucreler);
                    mod = Mod.Gorev;
                    gorev = null;
                    continue;
                }
                if (RaporParametreleri.Oku(hucreler, satir, rapor)) continue;

                switch (mod)
                {
                    case Mod.WoDegeriBekleniyor:
                    {
                        var kod = ExcelYardimci.Tamsayi(Al(satir, woKol, "WO Code"));
                        if (kod is null) continue;
                        wo = new OpenWorkSatiri
                        {
                            WoKodu = kod.Value,
                            Aciklama = ExcelYardimci.Metin(Al(satir, woKol, "Work Order Description")) ?? "",
                            Durum = ExcelYardimci.Metin(Al(satir, woKol, "Status")),
                            Oncelik = ExcelYardimci.Metin(Al(satir, woKol, "Priority")),
                            Tip = ExcelYardimci.Metin(Al(satir, woKol, "Type")),
                            OlusturmaTarihi = ExcelYardimci.Tarih(Al(satir, woKol, "Date Created")),
                            TerminTarihi = ExcelYardimci.Tarih(Al(satir, woKol, "Due Date")),
                            GecikmeGun = ExcelYardimci.Tamsayi(Al(satir, woKol, "Days Late")),
                        };
                        rapor.IsEmirleri.Add(wo);
                        mod = Mod.WoAciklamasi;
                        break;
                    }
                    case Mod.WoAciklamasi when wo is not null:
                    {
                        // Sayfa sonunda bölünen açıklamanın devamı
                        var devam = ExcelYardimci.Metin(Al(satir, woKol, "Work Order Description"));
                        if (devam is not null)
                            wo.Aciklama = BirlesikMetin(wo.Aciklama, devam);
                        break;
                    }
                    case Mod.Gorev when wo is not null:
                    {
                        var aciklama = ExcelYardimci.Metin(Al(satir, gorevKol, "Task Description"));
                        var atanan = ExcelYardimci.Metin(Al(satir, gorevKol, "Assigned To"));
                        var varlik = ExcelYardimci.Metin(Al(satir, gorevKol, "Asset"));
                        var tamamlayan = ExcelYardimci.Metin(Al(satir, gorevKol, "Completed By User"));
                        var tamamlanma = ExcelYardimci.Tarih(Al(satir, gorevKol, "Task Date Completed"));
                        if (aciklama is null && atanan is null && varlik is null && tamamlayan is null && tamamlanma is null)
                            continue;

                        if (gorev is null || aciklama is not null && gorev.Aciklama is not null)
                        {
                            gorev = new OpenWorkGorevi();
                            wo.Gorevler.Add(gorev);
                        }
                        gorev.Aciklama ??= aciklama;
                        gorev.AtananKisi ??= atanan;
                        gorev.Varlik ??= varlik;
                        gorev.TamamlayanKisi ??= tamamlayan;
                        gorev.TamamlanmaTarihi ??= tamamlanma;
                        break;
                    }
                }
            }
        }

        if (!basliklarBulundu)
            throw new InvalidDataException(
                "Dosya bir OpenWork 'Open Work Order Details with Tasks' raporu gibi görünmüyor (\"WO Code\" başlığı bulunamadı).");

        if (rapor.BaslangicTarihi is null || rapor.BitisTarihi is null)
            rapor.Uyarilar.Add("Rapor tarih aralığı okunamadı; OpenWork'te kapanan iş emirleri bu raporla tespit edilmeyecek.");

        return rapor;
    }

    private static Dictionary<string, int> BaslikHaritasi(string?[] hucreler)
    {
        var harita = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < hucreler.Length; i++)
            if (hucreler[i] is { } h && !harita.ContainsKey(h))
                harita[h] = i;
        return harita;
    }

    private static object? Al(object?[] satir, Dictionary<string, int> harita, string baslik) =>
        harita.TryGetValue(baslik, out var k) ? ExcelYardimci.Hucre(satir, k) : null;

    internal static string BirlesikMetin(string onceki, string devam)
    {
        if (string.IsNullOrEmpty(onceki)) return devam;
        return onceki.EndsWith(' ') || onceki.EndsWith('\n') ? onceki + devam : onceki + " " + devam;
    }
}
