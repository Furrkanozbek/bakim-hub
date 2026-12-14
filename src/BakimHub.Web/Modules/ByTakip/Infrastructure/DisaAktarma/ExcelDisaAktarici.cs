using BYTakip.Core.Varliklar;
using ClosedXML.Excel;

namespace BYTakip.Infrastructure.DisaAktarma;

/// <summary>Olumsuzlukları mevcut "Bakım Takip Listesi" sütun düzeninde (+ YZ sütunları) Excel'e aktarır.</summary>
public static class ExcelDisaAktarici
{
    private static readonly string[] Basliklar =
    {
        "No", "Makina", "Tespit Tarihi", "Tip", "Ekipman / Bölüm", "İş Adı", "Açıklama / Tespit", "İş Tipi", "Öncelik",
        "Sorumlu (Beyaz Yaka)", "Sorumlu Personel (Mavi Yaka)", "Kişi Sayısı", "Tahmini İş Süresi (saat)", "Adam x Saat",
        "Yedek Parça Durumu", "Termin", "Tamamlanma Tarihi", "Termin Durumu", "Not", "Durum",
        "YZ Skor", "YZ Öncelik", "İSG Riski", "YZ Gerekçe", "Kaynak", "OpenWork Bildirimleri", "Sistem No"
    };

    public static byte[] Olustur(IEnumerable<Olumsuzluk> kayitlar, DateTime bugun)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Olumsuzluklar");

        ws.Cell(1, 1).Value = "Banbury Makinaları – Bakım Takip Listesi (YZ öncelikli)";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = $"Oluşturulma: {DateTime.Now:dd.MM.yyyy HH:mm}";
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.Gray;

        const int baslikSatiri = 3;
        for (var i = 0; i < Basliklar.Length; i++)
            ws.Cell(baslikSatiri, i + 1).Value = Basliklar[i];

        var baslik = ws.Range(baslikSatiri, 1, baslikSatiri, Basliklar.Length);
        baslik.Style.Font.Bold = true;
        baslik.Style.Font.FontColor = XLColor.White;
        baslik.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F3A5F");
        baslik.Style.Alignment.WrapText = true;
        baslik.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        var r = baslikSatiri;
        var sira = 0;
        foreach (var o in kayitlar)
        {
            r++;
            sira++;
            var c = 1;
            Yaz(ws.Cell(r, c++), sira);
            Yaz(ws.Cell(r, c++), o.Makina);
            Yaz(ws.Cell(r, c++), o.TespitTarihi);
            Yaz(ws.Cell(r, c++), o.Disiplin);
            Yaz(ws.Cell(r, c++), o.Ekipman);
            Yaz(ws.Cell(r, c++), o.IsAdi);
            Yaz(ws.Cell(r, c++), o.Aciklama);
            Yaz(ws.Cell(r, c++), o.IsTipi);
            Yaz(ws.Cell(r, c++), o.Oncelik?.Metin());
            Yaz(ws.Cell(r, c++), o.SorumluBeyazYaka);
            Yaz(ws.Cell(r, c++), o.SorumluMaviYaka);
            Yaz(ws.Cell(r, c++), o.KisiSayisi);
            Yaz(ws.Cell(r, c++), o.TahminiSureSaat);
            Yaz(ws.Cell(r, c++), o.AdamSaat);
            Yaz(ws.Cell(r, c++), o.YedekParcaDurumu);
            Yaz(ws.Cell(r, c++), o.Termin);
            Yaz(ws.Cell(r, c++), o.TamamlanmaTarihi);
            Yaz(ws.Cell(r, c++), o.TerminDurumu(bugun));
            Yaz(ws.Cell(r, c++), o.Not);
            Yaz(ws.Cell(r, c++), o.Durum.Metin());
            Yaz(ws.Cell(r, c++), o.YzSkor);
            var yzHucre = ws.Cell(r, c++);
            Yaz(yzHucre, o.YzOncelik?.Metin());
            if (o.YzOncelik is { } yz)
            {
                yzHucre.Style.Fill.BackgroundColor = yz switch
                {
                    OncelikSeviyesi.Acil => XLColor.FromHtml("#F8D7DA"),
                    OncelikSeviyesi.Yuksek => XLColor.FromHtml("#FFE5CC"),
                    OncelikSeviyesi.Orta => XLColor.FromHtml("#FFF6CC"),
                    _ => XLColor.FromHtml("#E2EFDA"),
                };
            }
            Yaz(ws.Cell(r, c++), o.IsgRiski ? "Evet" : null);
            Yaz(ws.Cell(r, c++), o.YzGerekce?.Replace('\n', ';'));
            Yaz(ws.Cell(r, c++), o.Kaynak.Metin() + (o.KaynakNo.HasValue ? $" #{o.KaynakNo}" : ""));
            Yaz(ws.Cell(r, c++), o.IsEmirleri.Count == 0 ? null : string.Join(", ", o.IsEmirleri.Select(w => w.NoMetni)));
            Yaz(ws.Cell(r, c), o.Id);
        }

        if (r > baslikSatiri)
            ws.Range(baslikSatiri, 1, r, Basliklar.Length).SetAutoFilter();
        ws.SheetView.FreezeRows(baslikSatiri);

        ws.Columns().AdjustToContents(baslikSatiri, r);
        foreach (var kolon in ws.ColumnsUsed())
        {
            if (kolon.Width > 60) kolon.Width = 60;
            if (kolon.Width < 8) kolon.Width = 8;
        }
        ws.Row(baslikSatiri).Height = 32;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void Yaz(IXLCell hucre, object? deger)
    {
        switch (deger)
        {
            case null:
                return;
            case string s:
                hucre.Value = s;
                break;
            case DateTime d:
                hucre.Value = d;
                hucre.Style.DateFormat.Format = "dd.MM.yyyy";
                break;
            case int i:
                hucre.Value = i;
                break;
            case double dbl:
                hucre.Value = dbl;
                break;
            default:
                hucre.Value = deger.ToString();
                break;
        }
    }
}
