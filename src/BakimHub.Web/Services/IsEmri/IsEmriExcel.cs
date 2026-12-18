using System.Globalization;
using BakimHub.Web.Services.HavaKacak;
using BYTakip.Core.Metinler;
using ClosedXML.Excel;

namespace BakimHub.Web.Services.IsEmri;

/// <summary>Excel'deki bir satır (ham metinler).</summary>
public sealed record ExcelSatiri(
    int SatirNo,
    string? IsEmriNo,
    string? Kisim,
    string? Makine,
    string? AltEkipman,
    string? BakimTipi,
    string? Oncelik,
    string? Aciklama,
    string? Atanan,
    string? IsTanimi,
    string? Sure,
    string? GorevTuru,
    string? GorevAtanan);

/// <summary>Excel'den hazırlanmış (aynı "İş Emri No"lu satırlar birleştirilmiş) iş emri.</summary>
public sealed class TopluIsEmriKaydi
{
    public string No { get; init; } = "";
    public List<int> Satirlar { get; } = new();
    public IsEmriGirdisi Girdi { get; } = new();
    public List<string> Hatalar { get; } = new();

    public string? KisimAdi { get; set; }
    public string? MakineYolu { get; set; }
    public string? BakimTipiAdi { get; set; }
    public string? OncelikAdi { get; set; }
    public string? AtananAdi { get; set; }

    public bool Gecerli => Hatalar.Count == 0;
    public bool Gonderiliyor { get; set; }
    public IsEmriSonucu? Sonuc { get; set; }

    public string SatirMetni => Satirlar.Count == 1 ? Satirlar[0].ToString(CultureInfo.InvariantCulture)
        : $"{Satirlar.Min()}–{Satirlar.Max()}";
}

/// <summary>
/// Toplu iş emri Excel şablonu: "İş Emirleri" sayfasında her satır bir iş tanımıdır (Fiix görevi); aynı "İş Emri No"
/// yazılan satırlar tek iş emri olur. İş emri bilgileri (makine, bakım tipi, açıklama …) grubun ilk dolu hücresinden alınır.
/// "İş Emri No" boşsa satır bir üstteki iş emrine eklenir.
/// </summary>
public static class IsEmriExcel
{
    public const string SayfaAdi = "İş Emirleri";

    public static readonly string[] Basliklar =
    {
        "İş Emri No *", "Kısım", "Makine (kod veya ad) *", "Alt Ekipman (kod veya ad)", "Bakım Tipi *", "Öncelik",
        "Sorun Açıklaması *", "Atanan Kullanıcı", "İş Tanımı (Görev)", "Tahmini Süre (dk)", "Görev Türü",
        "Görev Atanan Kullanıcı", "Fiix Saati (otomatik)"
    };

    /// <summary>"Fiix Saati (otomatik)" sütunu (Tahmini Süre J sütununda).</summary>
    private const int SaatKolonu = 13;

    private static string? AltYolu(HavaKacakVarlikServisi.Agac agac, long makineId, long altId)
        => agac.AltEkipmanlar(makineId).Where(x => x.Dugum.Id == altId).Select(x => x.Yol).FirstOrDefault();

    private enum Kolon { Yok, No, Kisim, Makine, Alt, Tip, Oncelik, Aciklama, Atanan, IsTanimi, Sure, Tur, GorevAtanan }

    // =====================================================================
    // Okuma
    // =====================================================================

    public static (List<ExcelSatiri> Satirlar, List<string> Hatalar) Oku(Stream akis)
    {
        var hatalar = new List<string>();
        var satirlar = new List<ExcelSatiri>();

        XLWorkbook wb;
        try { wb = new XLWorkbook(akis); }
        catch (Exception ex)
        {
            hatalar.Add($"Dosya okunamadı ({ex.Message}). Şablondaki gibi .xlsx dosyası yükleyin.");
            return (satirlar, hatalar);
        }

        using (wb)
        {
            var ws = wb.Worksheets.FirstOrDefault(w => TurkceMetin.Normallestir(w.Name).StartsWith("is emir", StringComparison.Ordinal))
                     ?? wb.Worksheets.First();

            // Başlık satırını bul (ilk 10 satırda "Makine" ve "Bakım Tipi" geçen satır)
            int baslikSatiri = 0;
            var kolonlar = new Dictionary<Kolon, int>();
            var sonKolon = Math.Max(ws.LastColumnUsed()?.ColumnNumber() ?? 0, Basliklar.Length);
            for (var r = 1; r <= 10 && baslikSatiri == 0; r++)
            {
                var aday = new Dictionary<Kolon, int>();
                for (var c = 1; c <= sonKolon; c++)
                {
                    var k = KolonBul(ws.Cell(r, c).GetFormattedString());
                    if (k != Kolon.Yok && !aday.ContainsKey(k)) aday[k] = c;
                }
                if (aday.ContainsKey(Kolon.Makine) && aday.ContainsKey(Kolon.Tip))
                {
                    baslikSatiri = r;
                    kolonlar = aday;
                }
            }
            if (baslikSatiri == 0)
            {
                hatalar.Add($"\"{ws.Name}\" sayfasında başlık satırı bulunamadı (\"Makine\" ve \"Bakım Tipi\" sütunları olmalı). Şablonu kullanın.");
                return (satirlar, hatalar);
            }

            var son = ws.LastRowUsed()?.RowNumber() ?? baslikSatiri;
            for (var r = baslikSatiri + 1; r <= son; r++)
            {
                string? Al(Kolon k)
                {
                    if (!kolonlar.TryGetValue(k, out var c)) return null;
                    var s = ws.Cell(r, c).GetFormattedString()?.Trim();
                    return string.IsNullOrEmpty(s) ? null : s;
                }

                var satir = new ExcelSatiri(r, Al(Kolon.No), Al(Kolon.Kisim), Al(Kolon.Makine), Al(Kolon.Alt), Al(Kolon.Tip), Al(Kolon.Oncelik),
                    Al(Kolon.Aciklama), Al(Kolon.Atanan), Al(Kolon.IsTanimi), SureMetni(ws, r, kolonlar), Al(Kolon.Tur), Al(Kolon.GorevAtanan));

                var dolu = new[] { satir.Kisim, satir.Makine, satir.AltEkipman, satir.BakimTipi, satir.Oncelik, satir.Aciklama,
                    satir.Atanan, satir.IsTanimi, satir.Sure, satir.GorevTuru, satir.GorevAtanan }.Any(x => x is not null);
                if (dolu) satirlar.Add(satir);
            }
        }

        if (satirlar.Count == 0) hatalar.Add("Dosyada doldurulmuş satır yok.");
        return (satirlar, hatalar);
    }

    private static string? SureMetni(IXLWorksheet ws, int r, Dictionary<Kolon, int> kolonlar)
    {
        if (!kolonlar.TryGetValue(Kolon.Sure, out var c)) return null;
        var hucre = ws.Cell(r, c);
        if (hucre.Value.IsNumber) return hucre.Value.GetNumber().ToString(CultureInfo.InvariantCulture);
        var s = hucre.GetFormattedString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static Kolon KolonBul(string? baslik)
    {
        var n = TurkceMetin.Normallestir(baslik);
        if (n.Length == 0 || n.StartsWith("fiix saat", StringComparison.Ordinal)) return Kolon.Yok;
        bool B(params string[] s) => s.Any(x => n.StartsWith(x, StringComparison.Ordinal));

        if (B("gorev atanan", "task assigned")) return Kolon.GorevAtanan;
        if (B("gorev tur", "task type")) return Kolon.Tur;
        if (B("is emri no", "is emri", "grup", "wo no")) return Kolon.No;
        if (B("alt ekipman", "sub")) return Kolon.Alt;
        if (B("kisim", "bolum", "section", "area")) return Kolon.Kisim;
        if (B("makine", "ekipman", "asset")) return Kolon.Makine;
        if (B("bakim tip", "maintenance type")) return Kolon.Tip;
        if (B("oncelik", "priority")) return Kolon.Oncelik;
        if (B("sorun", "aciklama", "description")) return Kolon.Aciklama;
        if (B("atanan", "assign")) return Kolon.Atanan;
        if (B("is tanim", "labor", "gorev", "task")) return Kolon.IsTanimi;
        if (B("tahmini", "sure", "dk", "dakika")) return Kolon.Sure;
        return Kolon.Yok;
    }

    // =====================================================================
    // Satırlar → iş emirleri
    // =====================================================================

    public static List<TopluIsEmriKaydi> Hazirla(IEnumerable<ExcelSatiri> satirlar, HavaKacakVarlikServisi.Agac agac, IsEmriListeleri l)
    {
        var gruplar = new List<(string No, List<ExcelSatiri> Satirlar)>();
        string? oncekiNo = null;
        var otomatik = 0;
        foreach (var s in satirlar)
        {
            var no = s.IsEmriNo?.Trim();
            if (string.IsNullOrEmpty(no)) no = oncekiNo ?? $"#{++otomatik}";
            oncekiNo = no;
            var g = gruplar.FirstOrDefault(x => x.No == no);
            if (g.Satirlar is null) gruplar.Add((no, new List<ExcelSatiri> { s }));
            else g.Satirlar.Add(s);
        }

        var sonuc = new List<TopluIsEmriKaydi>();
        foreach (var (no, grup) in gruplar)
        {
            var ie = new TopluIsEmriKaydi { No = no };
            ie.Satirlar.AddRange(grup.Select(x => x.SatirNo));
            var g = ie.Girdi;

            // ---- iş emri alanları: grubun ilk dolu değeri; farklı değer yazılmışsa hata ----
            string? Tek(Func<ExcelSatiri, string?> al, string ad)
            {
                var degerler = grup.Select(x => (x.SatirNo, Deger: al(x))).Where(x => x.Deger is not null).ToList();
                var farkli = degerler.Skip(1).FirstOrDefault(x => TurkceMetin.Normallestir(x.Deger) != TurkceMetin.Normallestir(degerler[0].Deger));
                if (farkli.Deger is not null)
                    ie.Hatalar.Add($"{ad}: {farkli.SatirNo}. satırda farklı değer var (\"{farkli.Deger}\"). Aynı iş emri için tek değer yazın.");
                return degerler.Count > 0 ? degerler[0].Deger : null;
            }

            var kisimMetni = Tek(x => x.Kisim, "Kısım");
            var makine = Tek(x => x.Makine, "Makine");
            var alt = Tek(x => x.AltEkipman, "Alt ekipman");
            var tip = Tek(x => x.BakimTipi, "Bakım tipi");
            var oncelik = Tek(x => x.Oncelik, "Öncelik");
            g.Aciklama = Tek(x => x.Aciklama, "Sorun açıklaması");
            var atanan = Tek(x => x.Atanan, "Atanan kullanıcı");

            VarlikKisim? kisim = null;
            if (kisimMetni is not null)
            {
                var (k, hataK) = FiixIsEmriServisi.KisimBul(agac, kisimMetni);
                if (k is null) ie.Hatalar.Add($"Kısım: {hataK}.");
                else { kisim = k; ie.KisimAdi = k.Etiket; }
            }

            if (makine is null) ie.Hatalar.Add("Makine boş.");
            else if (kisimMetni is null || kisim is not null)
            {
                var (m, hata) = FiixIsEmriServisi.VarlikBul(agac, makine, kisim?.Id);
                if (m is null) ie.Hatalar.Add($"Makine: {hata}{(kisim is null ? "" : $" ({kisim.Ad} kısmında)")}.");
                else
                {
                    g.MakineId = m.Id;
                    ie.KisimAdi ??= agac.Konum(m.Id).Kisim?.Etiket;
                    ie.MakineYolu = m.Ad + (string.IsNullOrEmpty(m.Kod) ? "" : $" ({m.Kod})");
                    if (alt is not null)
                    {
                        var (a, hataAlt) = FiixIsEmriServisi.VarlikBul(agac, alt, m.Id);
                        if (a is null) ie.Hatalar.Add($"Alt ekipman: {hataAlt} ({m.Ad} altında).");
                        else
                        {
                            g.AltEkipmanId = a.Id;
                            ie.MakineYolu += " › " + (AltYolu(agac, m.Id, a.Id) ?? a.Ad);
                        }
                    }
                }
            }

            if (tip is null) ie.Hatalar.Add("Bakım tipi boş.");
            else if (FiixIsEmriServisi.SecenekBul(l.BakimTipleri, tip) is { } t) { g.BakimTipiId = t.Id; ie.BakimTipiAdi = t.Ad; }
            else ie.Hatalar.Add($"Bakım tipi \"{tip}\" Fiix'te yok (Listeler sayfasındaki adlardan birini yazın).");

            if (oncelik is not null)
            {
                if (FiixIsEmriServisi.SecenekBul(l.Oncelikler, oncelik) is { } p) { g.OncelikId = p.Id; ie.OncelikAdi = p.Ad; }
                else ie.Hatalar.Add($"Öncelik \"{oncelik}\" Fiix'te yok.");
            }

            if (atanan is not null)
            {
                if (FiixIsEmriServisi.KullaniciBul(l.Kullanicilar, atanan) is { } u) { g.AtananId = u.Id; ie.AtananAdi = u.Name; }
                else ie.Hatalar.Add($"Atanan kullanıcı \"{atanan}\" Fiix'te bulunamadı ya da birden fazla kişiyle eşleşti.");
            }

            if (string.IsNullOrWhiteSpace(g.Aciklama)) ie.Hatalar.Add("Sorun açıklaması boş.");

            // ---- görevler: her satır bir iş tanımı ----
            foreach (var s in grup)
            {
                if (s.IsTanimi is null && s.Sure is null && s.GorevTuru is null && s.GorevAtanan is null) continue;
                var gorev = new GorevGirdisi { Aciklama = s.IsTanimi };
                if (s.IsTanimi is null) ie.Hatalar.Add($"{s.SatirNo}. satır: iş tanımı boş (süre/tür yazılmış).");

                if (s.Sure is not null)
                {
                    if (double.TryParse(s.Sure.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dk) && dk >= 0 && dk <= 100_000)
                        gorev.SureDk = (int)Math.Round(dk, MidpointRounding.AwayFromZero);
                    else ie.Hatalar.Add($"{s.SatirNo}. satır: tahmini süre \"{s.Sure}\" sayı değil (dakika yazın).");
                }

                if (s.GorevTuru is not null)
                {
                    if (FiixIsEmriServisi.GorevTuruBul(l.GorevTurleri, s.GorevTuru) is { } tur) gorev.Tur = tur.Deger;
                    else ie.Hatalar.Add($"{s.SatirNo}. satır: görev türü \"{s.GorevTuru}\" tanımlı değil ({string.Join(", ", l.GorevTurleri.Select(x => x.Ad))}).");
                }

                if (s.GorevAtanan is not null)
                {
                    if (FiixIsEmriServisi.KullaniciBul(l.Kullanicilar, s.GorevAtanan) is { } gu) gorev.AtananId = gu.Id;
                    else ie.Hatalar.Add($"{s.SatirNo}. satır: görev atanan \"{s.GorevAtanan}\" Fiix'te bulunamadı.");
                }
                g.Gorevler.Add(gorev);
            }

            if (ie.Hatalar.Count == 0) ie.Hatalar.AddRange(FiixIsEmriServisi.Dogrula(g));
            sonuc.Add(ie);
        }
        return sonuc;
    }

    // =====================================================================
    // Şablon
    // =====================================================================

    /// <summary>Boş şablon; Fiix listeleri (bakım tipi, öncelik, kullanıcı, görev türü, makineler) açılır liste olarak eklenir.</summary>
    public static byte[] SablonOlustur(IsEmriListeleri? l, HavaKacakVarlikServisi.Agac? agac, IReadOnlyList<GorevTuru> gorevTurleri)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(SayfaAdi);
        var listeler = wb.AddWorksheet("Listeler");
        var makineler = wb.AddWorksheet("Makineler");
        var yardim = wb.AddWorksheet("Nasıl doldurulur");

        // ---- İş Emirleri ----
        var koyu = XLColor.FromHtml("#7A809B"); // Prometeon mavi %60 (isteğe bağlı sütun)
        for (var i = 0; i < Basliklar.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = Basliklar[i];
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = Basliklar[i].EndsWith('*') ? XLColor.FromHtml("#212B59") : koyu; // zorunlu: Prometeon mavi
            c.Style.Alignment.WrapText = true;
            c.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }
        ws.Cell(1, SaatKolonu).Style.Fill.BackgroundColor = XLColor.FromHtml("#BCBFCD");
        ws.Cell(1, SaatKolonu).Style.Font.FontColor = XLColor.FromHtml("#212B59");
        ws.Row(1).Height = 32;
        double[] genislik = { 11, 22, 26, 24, 22, 14, 46, 24, 46, 13, 13, 24, 13 };
        for (var i = 0; i < genislik.Length; i++) ws.Column(i + 1).Width = genislik[i];
        ws.Column(7).Style.Alignment.WrapText = true;
        ws.Column(9).Style.Alignment.WrapText = true;
        ws.SheetView.FreezeRows(1);

        const int sonSatir = 1000;
        for (var r = 2; r <= sonSatir; r++)
            ws.Cell(r, SaatKolonu).FormulaA1 = $"IF(ISNUMBER(J{r}),ROUND(J{r}/60,2),\"\")";
        ws.Range(2, SaatKolonu, sonSatir, SaatKolonu).Style.NumberFormat.Format = "0.00";
        ws.Range(2, SaatKolonu, sonSatir, SaatKolonu).Style.Font.FontColor = XLColor.FromHtml("#666666");

        var sure = ws.Range(2, 10, sonSatir, 10).CreateDataValidation();
        sure.WholeNumber.Between(0, 100000);
        sure.ErrorTitle = "Tahmini süre";
        sure.ErrorMessage = "Dakika olarak tam sayı yazın (ör. 15). Fiix'e saat olarak çevrilir: 15 dk = 0,25.";

        // ---- Listeler ----
        string[] listeBasliklari = { "Bakım Tipleri", "Öncelikler", "Kullanıcılar", "Görev Türleri", "Kısımlar" };
        for (var i = 0; i < listeBasliklari.Length; i++)
        {
            var c = listeler.Cell(1, i + 1);
            c.Value = listeBasliklari[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#E9EAEE");
            listeler.Column(i + 1).Width = i == 2 ? 32 : 26;
        }
        var tipAdlari = l?.BakimTipleri.Select(x => x.Ad).ToList() ?? new List<string>();
        var oncelikAdlari = l?.Oncelikler.Select(x => x.Ad).ToList() ?? new List<string>();
        var kullaniciAdlari = l?.Kullanicilar.Select(x => x.Name).Distinct().ToList() ?? new List<string>();
        var turAdlari = gorevTurleri.Select(x => x.Ad).ToList();

        var kisimAdlari = agac?.Kisimlar.Select(k => k.Ad).Distinct().ToList() ?? new List<string>();
        ListeYaz(listeler, 1, tipAdlari, ws, 5);
        ListeYaz(listeler, 2, oncelikAdlari, ws, 6);
        ListeYaz(listeler, 3, kullaniciAdlari, ws, 8, 12);
        ListeYaz(listeler, 4, turAdlari, ws, 11);
        ListeYaz(listeler, 5, kisimAdlari, ws, 2);
        listeler.SheetView.FreezeRows(1);
        if (l is null)
            listeler.Cell(1, 7).Value = "Fiix listeleri alınamadı; şablonu Fiix bağlantısı çalışırken Hub'dan tekrar indirin.";
        else
            listeler.Cell(1, 7).Value = $"Fiix'ten alındı: {DateTime.Now:dd.MM.yyyy HH:mm}";

        // ---- Makineler ----
        string[] mBasliklar = { "Kısım", "Makine kodu", "Makine", "Alt ekipman kodu", "Alt ekipman" };
        for (var i = 0; i < mBasliklar.Length; i++)
        {
            var c = makineler.Cell(1, i + 1);
            c.Value = mBasliklar[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#E9EAEE");
        }
        double[] mGenislik = { 26, 16, 36, 20, 56 };
        for (var i = 0; i < mGenislik.Length; i++) makineler.Column(i + 1).Width = mGenislik[i];
        if (agac is not null)
        {
            var satir = 2;
            foreach (var k in agac.Kisimlar)
            {
                foreach (var m in agac.Makineler(k.Id))
                {
                    makineler.Cell(satir, 1).Value = k.Ad;
                    makineler.Cell(satir, 2).Value = m.Kod ?? "";
                    makineler.Cell(satir, 3).Value = m.Ad;
                    makineler.Cell(satir, 3).Style.Font.Bold = true;
                    satir++;
                    foreach (var (a, yol) in agac.AltEkipmanlar(m.Id))
                    {
                        makineler.Cell(satir, 1).Value = k.Ad;
                        makineler.Cell(satir, 2).Value = m.Kod ?? "";
                        makineler.Cell(satir, 3).Value = m.Ad;
                        makineler.Cell(satir, 4).Value = a.Kod ?? "";
                        makineler.Cell(satir, 5).Value = yol;
                        satir++;
                    }
                }
            }
            makineler.RangeUsed()?.SetAutoFilter();
        }
        makineler.SheetView.FreezeRows(1);

        // ---- Nasıl doldurulur ----
        YardimYaz(yardim);

        ws.SetTabActive();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void ListeYaz(IXLWorksheet listeler, int kolon, List<string> degerler, IXLWorksheet hedef, params int[] hedefKolonlar)
    {
        for (var i = 0; i < degerler.Count; i++) listeler.Cell(i + 2, kolon).Value = degerler[i];
        if (degerler.Count == 0) return;
        var kaynak = listeler.Range(2, kolon, degerler.Count + 1, kolon);
        foreach (var hk in hedefKolonlar)
        {
            var dv = hedef.Range(2, hk, 1000, hk).CreateDataValidation();
            dv.List(kaynak, true);
            dv.ErrorStyle = XLErrorStyle.Warning;
            dv.ErrorTitle = "Listede yok";
            dv.ErrorMessage = "Bu değer Fiix listesinde yok; yükleme sırasında hata verebilir.";
        }
    }

    private static void YardimYaz(IXLWorksheet ws)
    {
        string[] satirlar =
        {
            "TOPLU İŞ EMRİ ŞABLONU – NASIL DOLDURULUR",
            "",
            "• \"İş Emirleri\" sayfasında HER SATIR BİR İŞ TANIMIDIR (Fiix'te iş emrinin görevleri).",
            "• Aynı \"İş Emri No\" yazılan satırlar TEK İŞ EMRİ olur. No sadece dosya içinde gruplamak içindir (1, 2, 3 …); Fiix kendi iş emri kodunu verir.",
            "• \"İş Emri No\" boş bırakılan satır bir üstteki iş emrine eklenir.",
            "• Makine, Alt Ekipman, Bakım Tipi, Öncelik, Sorun Açıklaması ve Atanan Kullanıcı iş emrine aittir: grubun ilk satırına yazmanız yeterli.",
            "  Aynı grupta farklı değer yazılırsa o iş emri hata verir.",
            "• Kısım → Makine → Alt Ekipman: Kısım (Banbury, Konfeksiyon, Pişirme …) açılır listeden seçilir; makine o kısımda aranır.",
            "  Makine ve Alt Ekipman için Fiix kodu (önerilir) ya da tam adı yazın; tam liste \"Makineler\" sayfasında. Kısım boşsa makine tüm tesiste aranır.",
            "• Bakım Tipi, Öncelik, Kullanıcı ve Görev Türü: \"Listeler\" sayfasındaki Türkçe adlardan biri (hücrede açılır liste var). Fiix'teki orijinal ad da kabul edilir.",
            "• Tahmini Süre DAKİKA olarak yazılır. Fiix'te tahmini süre SAAT cinsindendir; Hub otomatik çevirir:",
            "     15 dk → 0,25 saat   ·   30 dk → 0,50   ·   45 dk → 0,75   ·   90 dk → 1,50   (L sütununda görebilirsiniz)",
            "• İş emrinin tahmini işçilik süresi görev sürelerinin toplamıdır (toplam dakika / 60).",
            "• Görev Türü \"Muayene\" seçilirse Fiix'te sonuçlar Sağlam / Arızalı olarak açılır (Pass / Fail yerine).",
            "• Fiix'te atama görevler üzerinden yapılır: \"Atanan Kullanıcı\" tüm görevlere yazılır; bir görevi başka birine",
            "  vermek için \"Görev Atanan Kullanıcı\" sütununu doldurun. Hiç görev yazılmazsa açıklamadan tek görev açılıp atanır.",
            "• Görev Türü boşsa \"Genel\" kabul edilir.",
            "• Dosyayı Hub → Fiix İş Emri → Excel ile toplu sekmesinden yükleyin. Önce kontrol tablosu gösterilir; hatalı iş emirleri gönderilmez.",
            "",
            "ÖRNEK",
            "İş Emri No | Kısım | Makine | Alt Ekipman | Bakım Tipi | Öncelik | Sorun Açıklaması | Atanan | İş Tanımı | Süre (dk) | Görev Türü",
            "1 | Banbury | BY09 | (Makineler'den) | Düzeltici Bakım | Yüksek | Rotor yatağında ses var | Ali Veli | Yatak kontrolü | 30 | Genel",
            "1 |  |  |  |  |  |  |  | Yatak değişimi | 90 | Genel",
            "2 | Konfeksiyon | VST1 |  | Mekanik Arıza |  | Hidrolik kaçak | Ayşe Kaya | Hortum değişimi | 45 | Genel",
            "→ 2 iş emri açılır: 1. iş emri 2 görev, toplam 120 dk = 2,00 saat; 2. iş emri 1 görev, 45 dk = 0,75 saat."
        };
        for (var i = 0; i < satirlar.Length; i++) ws.Cell(i + 1, 1).Value = satirlar[i];
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(Array.IndexOf(satirlar, "ÖRNEK") + 1, 1).Style.Font.Bold = true;
        ws.Column(1).Width = 150;
    }
}
