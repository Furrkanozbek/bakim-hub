namespace BYTakip.Infrastructure.IceAktarma;

/// <summary>Dosyanın hangi OpenWork raporu olduğunu içeriğinden anlar ve uygun okuyucuyu çağırır.</summary>
public static class RaporOkuyucu
{
    public sealed class TaninmayanRaporException : Exception
    {
        public TaninmayanRaporException()
            : base("Dosya tanınan bir OpenWork raporu değil (ne 'Open Work Order Details with Tasks' ne de 'Banbury Düzeltici Bakım Raporu').") { }
    }

    public static OpenWorkRaporu Oku(Stream akis)
    {
        var sayfalar = ExcelYardimci.Oku(akis);
        if (OpenWorkRaporOkuyucu.Tanir(sayfalar)) return OpenWorkRaporOkuyucu.Oku(sayfalar);
        if (DuzelticiBakimRaporOkuyucu.Tanir(sayfalar)) return DuzelticiBakimRaporOkuyucu.Oku(sayfalar);
        throw new TaninmayanRaporException();
    }
}
