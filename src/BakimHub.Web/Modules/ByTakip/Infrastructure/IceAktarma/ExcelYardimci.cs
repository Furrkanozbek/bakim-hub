using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace BYTakip.Infrastructure.IceAktarma;

public sealed record ExcelSayfasi(string Ad, List<object?[]> Satirlar);

/// <summary>.xls (BIFF, JasperReports çıktısı dahil) ve .xlsx dosyalarını ham hücre dizisi olarak okur.</summary>
public static class ExcelYardimci
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static int _kodSayfasiKaydi;

    private static readonly string[] TarihBicimleri =
    {
        "dd.MM.yyyy", "dd.MM.yyyy HH:mm", "dd.MM.yyyy HH:mm:ss", "d.M.yyyy", "d.M.yyyy HH:mm",
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss",
        "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "MM/dd/yyyy HH:mm", "MMM d, yyyy h:mm:ss tt"
    };

    public static List<ExcelSayfasi> Oku(Stream akis)
    {
        if (Interlocked.Exchange(ref _kodSayfasiKaydi, 1) == 0)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        Stream okunacak = akis;
        if (!akis.CanSeek)
        {
            var ms = new MemoryStream();
            akis.CopyTo(ms);
            ms.Position = 0;
            okunacak = ms;
        }

        var sayfalar = new List<ExcelSayfasi>();
        using var okuyucu = ExcelReaderFactory.CreateReader(okunacak, new ExcelReaderConfiguration { LeaveOpen = true });
        do
        {
            var satirlar = new List<object?[]>();
            while (okuyucu.Read())
            {
                var dizi = new object?[okuyucu.FieldCount];
                for (var i = 0; i < dizi.Length; i++)
                    dizi[i] = okuyucu.GetValue(i);
                satirlar.Add(dizi);
            }
            sayfalar.Add(new ExcelSayfasi(okuyucu.Name ?? "", satirlar));
        } while (okuyucu.NextResult());

        return sayfalar;
    }

    public static object? Hucre(object?[] satir, int? kolon) =>
        kolon is int k && k >= 0 && k < satir.Length ? satir[k] : null;

    public static string? Metin(object? deger)
    {
        switch (deger)
        {
            case null:
            case DBNull:
                return null;
            case string s:
                s = s.Trim();
                return s.Length == 0 ? null : s;
            case DateTime d:
                return d.ToString("dd.MM.yyyy HH:mm", Tr);
            case double dbl:
                return dbl.ToString(CultureInfo.InvariantCulture);
            default:
                var t = Convert.ToString(deger, CultureInfo.InvariantCulture)?.Trim();
                return string.IsNullOrEmpty(t) ? null : t;
        }
    }

    public static DateTime? Tarih(object? deger)
    {
        switch (deger)
        {
            case null:
            case DBNull:
                return null;
            case DateTime d:
                return d;
            case double dbl when dbl > 20000 && dbl < 80000:
                return DateTime.FromOADate(dbl);
            case int i when i > 20000 && i < 80000:
                return DateTime.FromOADate(i);
        }

        var s = Metin(deger);
        if (s is null) return null;
        s = s.Trim('"');
        if (DateTime.TryParseExact(s, TarihBicimleri, Tr, DateTimeStyles.AllowWhiteSpaces, out var t1)) return t1;
        if (DateTime.TryParseExact(s, TarihBicimleri, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t2)) return t2;
        if (DateTime.TryParse(s, Tr, DateTimeStyles.AllowWhiteSpaces, out var t3)) return t3;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t4)) return t4;
        return null;
    }

    public static double? Sayi(object? deger)
    {
        switch (deger)
        {
            case null:
            case DBNull:
                return null;
            case double d:
                return d;
            case int i:
                return i;
            case long l:
                return l;
            case decimal m:
                return (double)m;
        }
        var s = Metin(deger);
        if (s is null) return null;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
        if (double.TryParse(s, NumberStyles.Float, Tr, out v)) return v;
        return null;
    }

    public static int? Tamsayi(object? deger)
    {
        var d = Sayi(deger);
        return d.HasValue && Math.Abs(d.Value - Math.Round(d.Value)) < 1e-9 ? (int)Math.Round(d.Value) : null;
    }
}
