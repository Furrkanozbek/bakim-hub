using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BYTakip.Core.Metinler;
using BYTakip.Infrastructure.IceAktarma;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace BYTakip.Infrastructure.DisaAktarma;

/// <summary>"Bakım" sayfasına eklenecek bir satırın değerleri. Boş bırakılan alanlar Excel'de boş kalır.</summary>
public sealed record BakimListesiSatiri(
    int OlumsuzlukId,
    string Makina,
    DateTime? TespitTarihi,
    string? Tip,
    string? Ekipman,
    string IsAdi,
    string? Aciklama,
    string? IsTipi,
    string? Oncelik,
    string? BeyazYaka);

/// <summary>Yazılan satır: Excel satır numarası ve "No" sütununun değeri.</summary>
public sealed record YazilanSatir(int OlumsuzlukId, int ExcelSatiri, int No);

/// <summary>
/// "BY - BAKIM TAKİP LİSTESİ.xlsx" dosyasının "Bakım" sayfasının sonuna satır ekler.
///
/// Dosya ClosedXML ile yeniden oluşturulmaz; yalnızca ilgili hücreler OpenXML ile değiştirilir. Böylece filtre,
/// koşullu biçimlendirme, veri doğrulama (açılır listeler), adlandırılmış görünümler ve biçimler aynen korunur.
///  * Son dolu satırın altındaki önceden biçimlendirilmiş boş satırlar (No ve Adam x Saat formülleri hazır) kullanılır.
///  * Hazır satır kalmadıysa son satır kopyalanır (formüller kaydırılır) ve filtre / doğrulama / biçim aralıkları uzatılır.
///  * Sütun yerleri başlık metinlerinden bulunur (Makina, İş Adı ...), sütun sırası değişse de çalışır.
/// </summary>
public static class BakimListesiYazici
{
    public static List<YazilanSatir> SonunaEkle(string dosyaYolu, IReadOnlyList<BakimListesiSatiri> satirlar)
    {
        if (satirlar.Count == 0) return new();
        using var doc = SpreadsheetDocument.Open(dosyaYolu, true);
        var sonuc = SonunaEkle(doc, satirlar);
        doc.Save();
        return sonuc;
    }

    public static List<YazilanSatir> SonunaEkle(Stream akis, IReadOnlyList<BakimListesiSatiri> satirlar)
    {
        if (satirlar.Count == 0) return new();
        using var doc = SpreadsheetDocument.Open(akis, true);
        var sonuc = SonunaEkle(doc, satirlar);
        doc.Save();
        return sonuc;
    }

    private static List<YazilanSatir> SonunaEkle(SpreadsheetDocument doc, IReadOnlyList<BakimListesiSatiri> satirlar)
    {
        var wbPart = doc.WorkbookPart ?? throw new InvalidDataException("Çalışma kitabı okunamadı.");
        var sayfalar = wbPart.Workbook.Sheets?.Elements<Sheet>().ToList() ?? new();
        var sayfa = sayfalar.FirstOrDefault(s => TurkceMetin.Normallestir(s.Name?.Value).StartsWith("bakim"))
                    ?? throw new InvalidDataException("Dosyada 'Bakım' sayfası bulunamadı.");
        var sayfaSirasi = sayfalar.IndexOf(sayfa);
        var wsPart = (WorksheetPart)wbPart.GetPartById(sayfa.Id!.Value!);
        var ws = wsPart.Worksheet;
        var sheetData = ws.GetFirstChild<SheetData>() ?? throw new InvalidDataException("'Bakım' sayfası boş.");

        var sst = wbPart.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
            .Select(i => i.InnerText).ToList() ?? new List<string>();

        var satirXml = SatirlariNumarala(sheetData);

        // --- Başlık satırı ve sütunlar
        int baslikSatiri = 0;
        Dictionary<string, int>? kol = null;
        foreach (var (no, row) in satirXml.Take(30))
        {
            var metinler = new Dictionary<int, string>();
            foreach (var (k, h) in Hucreler(row))
                metinler.TryAdd(k, TurkceMetin.Normallestir(Metin(h, sst)));
            if (metinler.Count == 0) continue;
            if (!metinler.Values.Contains("makina") || !metinler.Values.Any(v => v.StartsWith("is adi"))) continue;
            var dizi = new string[metinler.Keys.Max() + 1];
            for (var i = 0; i < dizi.Length; i++) dizi[i] = metinler.TryGetValue(i, out var m) ? m : "";
            kol = BakimTakipOkuyucu.KolonHaritasi(dizi);
            baslikSatiri = no;
            break;
        }
        if (kol is null || !kol.ContainsKey("makina") || !kol.ContainsKey("isadi"))
            throw new InvalidDataException("'Bakım' sayfasında başlık satırı (Makina, İş Adı ...) bulunamadı.");

        // --- Son dolu satır: Makina, İş Adı ya da Açıklama sütununda değer olan en alttaki satır
        var doluKolonlar = new[] { "makina", "isadi", "aciklama" }.Where(kol.ContainsKey).Select(k => kol[k]).ToHashSet();
        var sonDolu = baslikSatiri;
        var enBuyukNo = 0;
        foreach (var (no, row) in satirXml)
        {
            if (no <= baslikSatiri) continue;
            foreach (var (k, h) in Hucreler(row))
            {
                if (doluKolonlar.Contains(k) && !string.IsNullOrWhiteSpace(Metin(h, sst))) sonDolu = Math.Max(sonDolu, no);
                if (kol.TryGetValue("no", out var noKol) && k == noKol
                    && double.TryParse(Metin(h, sst), NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                    enBuyukNo = Math.Max(enBuyukNo, (int)d);
            }
        }

        // Yeni satırlar biçimini son dolu satırdan alır (yoksa başlığın altındaki ilk satırdan)
        satirXml.TryGetValue(sonDolu > baslikSatiri ? sonDolu : baslikSatiri + 1, out var bicimSatiri);
        var eskiSon = satirXml.Count == 0 ? 0 : satirXml.Keys.Max();
        var sonuc = new List<YazilanSatir>();

        // Hazır satırlar biterse kopyalanacak şablon: yazmaya başlamadan önceki en alttaki satır
        var sablonNo = eskiSon;
        var sablon = satirXml.TryGetValue(eskiSon, out var enAlt) ? (Row)enAlt.CloneNode(true) : new Row();
        var bosSablon = sablonNo > sonDolu;

        for (var i = 0; i < satirlar.Count; i++)
        {
            var hedef = sonDolu + 1 + i;
            if (!satirXml.TryGetValue(hedef, out var row))
            {
                row = SatirKopyala(sablon, sablonNo, bosSablon, hedef);
                sheetData.Append(row);
                satirXml[hedef] = row;
            }
            row.Hidden = null;

            var s = satirlar[i];
            void Yaz(string anahtar, object? deger)
            {
                if (deger is null || deger is string str && string.IsNullOrWhiteSpace(str)) return;
                if (!kol.TryGetValue(anahtar, out var k)) return;
                var hucre = HucreBulVeyaOlustur(row, hedef, k, bicimSatiri);
                if (hucre.CellFormula is not null) return; // formüllü sütunlara dokunma
                DegerYaz(hucre, deger);
            }

            Yaz("makina", s.Makina);
            Yaz("tespit", s.TespitTarihi);
            Yaz("tip", s.Tip);
            Yaz("ekipman", s.Ekipman);
            Yaz("isadi", s.IsAdi);
            Yaz("aciklama", s.Aciklama);
            Yaz("istipi", s.IsTipi);
            Yaz("oncelik", s.Oncelik);
            Yaz("beyaz", s.BeyazYaka);

            // "No": formülse (SATIR()-3) önbellek değerini yaz ki dosya Excel'de açılmadan da okunabilsin; değilse sıradaki numara
            int no;
            if (kol.TryGetValue("no", out var noKolonu))
            {
                var noHucre = HucreBulVeyaOlustur(row, hedef, noKolonu, bicimSatiri);
                if (noHucre.CellFormula is not null)
                {
                    no = hedef - baslikSatiri;
                    noHucre.DataType = null;
                    noHucre.CellValue = new CellValue(no.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    no = ++enBuyukNo;
                    DegerYaz(noHucre, no);
                }
            }
            else
            {
                no = hedef - baslikSatiri;
            }

            sonuc.Add(new YazilanSatir(s.OlumsuzlukId, hedef, no));
        }

        // Hazır satırların dışına çıkıldıysa filtre, doğrulama ve biçim aralıklarını uzat
        var yeniSon = satirXml.Keys.Max();
        if (yeniSon > eskiSon)
            AraliklariUzat(wbPart, ws, sayfaSirasi, eskiSon, yeniSon);

        // Formüller Excel açılınca yeniden hesaplansın
        if (wbPart.Workbook.CalculationProperties is { } calc)
            calc.FullCalculationOnLoad = true;

        ws.Save();
        wbPart.Workbook.Save();
        return sonuc;
    }

    // ------------------------------------------------------------------ değişmezlik denetimi

    /// <summary>
    /// Çalışma kitabının "eklenmeden önce var olan" içeriğinin parmak izi: tüm sayfalardaki tüm hücrelerin
    /// (başvuru, tür, biçim, formül, değer) SHA-256 özeti. "Bakım" sayfasında yalnızca <paramref name="bakimSonSatir"/>
    /// ve öncesi hesaba katılır. Yazmadan önceki yedek ile yazdıktan sonraki dosyanın parmak izi aynı olmalıdır;
    /// değilse eski satırlardan biri değişmiş demektir.
    /// </summary>
    public static string Parmakizi(string dosyaYolu, int bakimSonSatir)
    {
        using var fs = new FileStream(dosyaYolu, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = SpreadsheetDocument.Open(fs, false);
        var wbPart = doc.WorkbookPart ?? throw new InvalidDataException("Çalışma kitabı okunamadı.");
        using var sha = System.Security.Cryptography.SHA256.Create();
        var sb = new StringBuilder();
        foreach (var sayfa in wbPart.Workbook.Sheets?.Elements<Sheet>() ?? Enumerable.Empty<Sheet>())
        {
            if (wbPart.GetPartById(sayfa.Id!.Value!) is not WorksheetPart wsPart) continue;
            var bakim = TurkceMetin.Normallestir(sayfa.Name?.Value).StartsWith("bakim");
            sb.Append("#S|").Append(sayfa.Name?.Value).Append('\n');
            var sheetData = wsPart.Worksheet.GetFirstChild<SheetData>();
            if (sheetData is null) continue;
            foreach (var (no, row) in SatirlariNumarala(sheetData))
            {
                if (bakim && no > bakimSonSatir) break;
                foreach (var (k, c) in Hucreler(row))
                {
                    var f = c.CellFormula?.Text;
                    var v = c.DataType?.Value == CellValues.InlineString ? c.InlineString?.InnerText : c.CellValue?.Text;
                    // Değeri formülle hesaplanan hücrelerde yalnızca formül karşılaştırılır (önbellek değeri Excel'de yeniden hesaplanır)
                    if (!string.IsNullOrEmpty(f)) v = null;
                    var t = c.DataType?.Value == CellValues.InlineString ? "s" : c.DataType?.InnerText;
                    if (string.IsNullOrEmpty(f) && string.IsNullOrEmpty(v) && c.StyleIndex is null) continue;
                    sb.Append(no).Append(':').Append(k).Append('|').Append(t).Append('|').Append(c.StyleIndex?.Value)
                      .Append('|').Append(f).Append('|').Append(v).Append('\n');
                }
            }
        }
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    // ------------------------------------------------------------------ satır / hücre yardımcıları

    private static SortedDictionary<int, Row> SatirlariNumarala(SheetData sheetData)
    {
        var sonuc = new SortedDictionary<int, Row>();
        var onceki = 0;
        foreach (var row in sheetData.Elements<Row>())
        {
            var no = row.RowIndex?.Value is uint r ? (int)r : onceki + 1;
            row.RowIndex ??= (uint)no;
            sonuc[no] = row;
            onceki = no;
        }
        return sonuc;
    }

    /// <summary>Satırdaki hücreler ve 0 tabanlı sütun numaraları (hücre başvurusu yoksa sıradan çıkarılır).</summary>
    private static IEnumerable<(int Kolon, Cell Hucre)> Hucreler(Row row)
    {
        var onceki = -1;
        foreach (var c in row.Elements<Cell>())
        {
            var k = KolonNo(c.CellReference?.Value) ?? onceki + 1;
            onceki = k;
            yield return (k, c);
        }
    }

    private static Cell HucreBulVeyaOlustur(Row row, int satirNo, int kolon, Row? bicimSatiri)
    {
        Cell? sonraki = null;
        foreach (var (k, c) in Hucreler(row))
        {
            if (k == kolon) return c;
            if (k > kolon) { sonraki = c; break; }
        }

        var yeni = new Cell { CellReference = KolonHarfi(kolon) + satirNo };
        if (bicimSatiri is not null)
        {
            foreach (var (k, bicim) in Hucreler(bicimSatiri))
            {
                if (k != kolon) continue;
                if (bicim.StyleIndex is not null) yeni.StyleIndex = bicim.StyleIndex.Value;
                break;
            }
        }
        if (sonraki is not null) row.InsertBefore(yeni, sonraki);
        else row.Append(yeni);
        return yeni;
    }

    private static void DegerYaz(Cell hucre, object deger)
    {
        hucre.CellValue = null;
        hucre.InlineString = null;
        switch (deger)
        {
            case DateTime d:
                hucre.DataType = null;
                hucre.CellValue = new CellValue(d.ToOADate().ToString("R", CultureInfo.InvariantCulture));
                break;
            case int n:
                hucre.DataType = null;
                hucre.CellValue = new CellValue(n.ToString(CultureInfo.InvariantCulture));
                break;
            case double n:
                hucre.DataType = null;
                hucre.CellValue = new CellValue(n.ToString("R", CultureInfo.InvariantCulture));
                break;
            default:
                var metin = XmlUygun(deger.ToString() ?? "");
                hucre.DataType = CellValues.InlineString;
                hucre.InlineString = new InlineString(new Text(metin) { Space = SpaceProcessingModeValues.Preserve });
                break;
        }
    }

    /// <summary>
    /// Hazır satır kalmadığında yeni satırı son satırdan kopyalar: biçimler ve formüller (satır numaraları kaydırılarak)
    /// korunur, kopyalanan satır doluysa değerleri silinir.
    /// </summary>
    private static Row SatirKopyala(Row sablon, int kaynakNo, bool bosSablon, int hedef)
    {
        var row = (Row)sablon.CloneNode(true);
        row.RowIndex = (uint)hedef;
        row.Hidden = null;
        var fark = hedef - kaynakNo;
        var onceki = -1;
        foreach (var c in row.Elements<Cell>().ToList())
        {
            var k = KolonNo(c.CellReference?.Value) ?? onceki + 1;
            onceki = k;
            c.CellReference = KolonHarfi(k) + hedef;
            if (c.CellFormula is { } f)
            {
                if (f.FormulaType?.Value == CellFormulaValues.Shared || f.FormulaType?.Value == CellFormulaValues.Array)
                {
                    // Paylaşımlı / dizi formüller kopyalanmaz; hücre boş biçimli kalır
                    c.CellFormula = null;
                }
                else
                {
                    f.Text = FormulKaydir(f.Text ?? "", fark);
                    f.Reference = null;
                }
                c.CellValue = null;
                c.InlineString = null;
                c.DataType = null;
            }
            else if (!bosSablon)
            {
                c.CellValue = null;
                c.InlineString = null;
                c.DataType = null;
            }
        }
        return row;
    }

    // ------------------------------------------------------------------ aralıkları uzatma

    private static void AraliklariUzat(WorkbookPart wbPart, Worksheet ws, int sayfaSirasi, int eskiSon, int yeniSon)
    {
        if (ws.GetFirstChild<SheetDimension>() is { Reference: not null } boyut)
            boyut.Reference = AralikUzat(boyut.Reference.Value!, eskiSon, yeniSon);

        if (ws.GetFirstChild<AutoFilter>() is { Reference: not null } filtre)
            filtre.Reference = AralikUzat(filtre.Reference.Value!, eskiSon, yeniSon);

        foreach (var siralama in ws.Descendants<SortState>())
            if (siralama.Reference?.Value is { } r)
                siralama.Reference = AralikUzat(r, eskiSon, yeniSon);
        foreach (var kosul in ws.Descendants<SortCondition>())
            if (kosul.Reference?.Value is { } r)
                kosul.Reference = AralikUzat(r, eskiSon, yeniSon);

        foreach (var cf in ws.Elements<ConditionalFormatting>())
            if (cf.SequenceOfReferences?.InnerText is { } r)
                cf.SequenceOfReferences = Liste(AralikUzat(r, eskiSon, yeniSon));

        foreach (var dv in ws.Descendants<DataValidation>())
            if (dv.SequenceOfReferences?.InnerText is { } r)
                dv.SequenceOfReferences = Liste(AralikUzat(r, eskiSon, yeniSon));

        // Excel 2010+ uzantı listesindeki doğrulama / biçim aralıkları (x14 → xm:sqref)
        foreach (var sq in ws.Descendants<DocumentFormat.OpenXml.Office.Excel.ReferenceSequence>())
            if (sq.Text is { } r)
                sq.Text = AralikUzat(r, eskiSon, yeniSon);

        // Filtre aralığının tanımlı adı (_xlnm._FilterDatabase)
        if (wbPart.Workbook.DefinedNames is { } adlar)
            foreach (var ad in adlar.Elements<DefinedName>())
                if (ad.LocalSheetId?.Value == (uint)sayfaSirasi && ad.Name?.Value == "_xlnm._FilterDatabase" && ad.Text is { } t)
                    ad.Text = Regex.Replace(t, @"\$(\d+)$", m => m.Groups[1].Value == eskiSon.ToString(CultureInfo.InvariantCulture)
                        ? "$" + yeniSon.ToString(CultureInfo.InvariantCulture) : m.Value);
    }

    private static ListValue<StringValue> Liste(string araliklar) =>
        new(araliklar.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => new StringValue(a)));

    /// <summary>"A4:T499 B4:B499" gibi aralık listesinde, bitişi eskiSon olan aralıkları yeniSon'a uzatır.</summary>
    internal static string AralikUzat(string araliklar, int eskiSon, int yeniSon) =>
        string.Join(' ', araliklar.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a =>
        {
            var m = Regex.Match(a, @"^(\$?[A-Z]{1,3}\$?\d+:\$?[A-Z]{1,3}\$?)(\d+)$");
            return m.Success && m.Groups[2].Value == eskiSon.ToString(CultureInfo.InvariantCulture)
                ? m.Groups[1].Value + yeniSon.ToString(CultureInfo.InvariantCulture)
                : a;
        }));

    // ------------------------------------------------------------------ formül / başvuru yardımcıları

    private static readonly Regex HucreBasvurusu = new(@"(?<![A-Za-z0-9_.$])(\$?)([A-Z]{1,3})(\$?)(\d{1,7})(?![A-Za-z0-9_(])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Formüldeki göreli satır başvurularını kaydırır ($ ile sabitlenenler ve tırnak içi metinler değişmez).</summary>
    internal static string FormulKaydir(string formul, int satirFarki)
    {
        if (satirFarki == 0 || formul.Length == 0) return formul;
        var parcalar = formul.Split('"');
        for (var i = 0; i < parcalar.Length; i += 2) // çift sıradakiler tırnak dışı
            parcalar[i] = HucreBasvurusu.Replace(parcalar[i], m =>
            {
                if (m.Groups[3].Value == "$") return m.Value;
                var satir = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) + satirFarki;
                return satir < 1 ? m.Value : m.Groups[1].Value + m.Groups[2].Value + satir.ToString(CultureInfo.InvariantCulture);
            });
        return string.Join('"', parcalar);
    }

    private static string? Metin(Cell c, List<string> sst)
    {
        if (c.DataType?.Value == CellValues.SharedString)
            return int.TryParse(c.CellValue?.Text, out var i) && i >= 0 && i < sst.Count ? sst[i] : null;
        if (c.DataType?.Value == CellValues.InlineString)
            return c.InlineString?.InnerText;
        return c.CellValue?.Text;
    }

    internal static int? KolonNo(string? hucreBasvurusu)
    {
        if (string.IsNullOrEmpty(hucreBasvurusu)) return null;
        var n = 0;
        var harf = 0;
        foreach (var ch in hucreBasvurusu)
        {
            if (ch is >= 'A' and <= 'Z') { n = n * 26 + (ch - 'A' + 1); harf++; }
            else if (ch is >= 'a' and <= 'z') { n = n * 26 + (ch - 'a' + 1); harf++; }
            else break;
        }
        return harf == 0 ? null : n - 1;
    }

    internal static string KolonHarfi(int kolon)
    {
        var sb = new StringBuilder();
        var n = kolon + 1;
        while (n > 0)
        {
            var r = (n - 1) % 26;
            sb.Insert(0, (char)('A' + r));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    /// <summary>XML'de bulunamayacak kontrol karakterlerini atar (satır sonu ve sekme kalır).</summary>
    private static string XmlUygun(string s)
    {
        if (s.All(ch => ch >= 0x20 || ch is '\n' or '\r' or '\t')) return s;
        return new string(s.Where(ch => ch >= 0x20 || ch is '\n' or '\r' or '\t').ToArray());
    }
}
