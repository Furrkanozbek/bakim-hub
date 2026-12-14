using System.Text.RegularExpressions;
using BYTakip.Core.Metinler;

namespace BYTakip.Infrastructure.IceAktarma;

/// <summary>JasperReports çıktılarındaki ortak parçalar: sayfa altlığı ve rapor başlığındaki parametreler.</summary>
public static partial class RaporParametreleri
{
    [GeneratedRegex(@"^Page\s+\d+\s+of", RegexOptions.IgnoreCase)]
    private static partial Regex SayfaAltligi();

    public static bool SayfaAltligiMi(string?[] hucreler) =>
        hucreler.Any(h => h is not null && SayfaAltligi().IsMatch(h));

    /// <summary>
    /// "This report was run on:", "From Date:" / "Başlangıç Tarihi:", "To Date:" / "Bitiş Tarihi:", "Maintenance Type:"
    /// gibi parametre satırlarını okur. Satır bir parametre satırıysa true döner.
    /// </summary>
    public static bool Oku(string?[] hucreler, object?[] satir, OpenWorkRaporu rapor)
    {
        for (var i = 0; i < hucreler.Length; i++)
        {
            var etiket = hucreler[i];
            if (etiket is null || !etiket.EndsWith(':')) continue;

            object? deger = null;
            for (var j = i + 1; j < satir.Length; j++)
            {
                if (hucreler[j] is not null) { deger = satir[j]; break; }
            }

            switch (TurkceMetin.Normallestir(etiket))
            {
                case "this report was run on":
                case "rapor tarihi":
                    rapor.RaporZamani = ExcelYardimci.Tarih(deger);
                    return true;
                case "from date":
                case "baslangic tarihi":
                    rapor.BaslangicTarihi = ExcelYardimci.Tarih(deger);
                    return true;
                case "to date":
                case "bitis tarihi":
                    rapor.BitisTarihi = ExcelYardimci.Tarih(deger);
                    return true;
                case "maintenance type":
                case "bakim tipi":
                    rapor.BakimTipiFiltresi = ExcelYardimci.Metin(deger)?.Trim('"', ' ');
                    return true;
                case "priority":
                case "assigned to user":
                case "asset":
                case "asset category":
                    return true;
            }
            return false;
        }
        return false;
    }
}
