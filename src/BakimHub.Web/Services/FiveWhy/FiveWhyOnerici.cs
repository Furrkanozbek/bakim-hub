using BYTakip.Core.Metinler;

namespace BakimHub.Web.Services.FiveWhy;

public sealed record BenzerAnaliz(FiveWhyAnalizi Analiz, double Skor);

/// <summary>
/// Fiix'ten ön doldurma: yalnız olgular (problem tanımı ve yapılan çözüm). 5 Neden'i kullanıcılar girer.
/// </summary>
public sealed record AnalizOnerisi(
    string? Problem,
    string? Cozum,
    List<string> Kaynaklar,
    List<BenzerAnaliz> Benzerler);

/// <summary>
/// Kullanıcının girdiği 5 Neden'e bakarak Copilot ajanının önerdiği kök neden, kategori, kodlar ve önleyici faaliyet.
/// </summary>
public sealed record KokNedenOnerisi(
    string? KokNeden,
    string? Kategori,
    string? ProblemKodu,
    string? NedenKodu,
    string? AksiyonKodu,
    string? NedenAciklamasi,
    string? Cozum,
    string? Onleyici,
    List<string> Uyarilar,
    string Kaynak);

/// <summary>Analizde seçilebilecek kodlar (Fiix'te görülenler + appsettings).</summary>
public sealed record KodListeleri(List<string> Problem, List<string> Neden, List<string> Aksiyon)
{
    public static readonly KodListeleri Bos = new(new(), new(), new());
}

/// <summary>
/// Kodlar Hub'da "KOD - Açıklama" biçiminde tutulur (ör. "ATMA - Atma (Şalter/Sigorta Atması)"); Fiix iş emrinde
/// yalnız kod ya da yalnız açıklama görünebilir. Bu yardımcı, bir değeri listedeki karşılığına eşler.
/// </summary>
public static class KodMetni
{
    public const string Ayirici = " - ";

    public static (string Kod, string? Aciklama) Parcala(string s)
    {
        var i = s.IndexOf(Ayirici, StringComparison.Ordinal);
        return i < 0 ? (s.Trim(), null) : (s[..i].Trim(), s[(i + Ayirici.Length)..].Trim());
    }

    public static string Normal(string? s) => TurkceMetin.Normallestir(s).Trim().ToLowerInvariant();

    /// <summary>Tam yazılış, kod kısmı ya da açıklama kısmı eşleşen liste öğesi; yoksa null.</summary>
    public static string? Bul(string deger, IEnumerable<string> liste)
    {
        var l = liste as IList<string> ?? liste.ToList();
        var n = Normal(deger);
        var nk = Normal(Parcala(deger).Kod);
        return l.FirstOrDefault(x => Normal(x) == n)
               ?? l.FirstOrDefault(x => Normal(Parcala(x).Kod) is var k && (k == nk || k == n))
               ?? l.FirstOrDefault(x => Parcala(x).Aciklama is { } a && Normal(a) == n);
    }
}

/// <summary>
/// Yerel yardımcılar (yapay zekâ kullanılmaz, veri dışarı çıkmaz):
/// Fiix'teki açıklama ve çözümden problem / çözüm ön doldurma, benzer tamamlanmış analizleri bulma
/// ve Copilot önerisinin forma yazılması.
/// </summary>
public static class FiveWhyOnerici
{
    /// <summary>Kök neden kategorileri (6M / Ishikawa).</summary>
    public static readonly string[] Kategoriler = { "Makine", "Metot", "Malzeme", "İnsan", "Ölçüm", "Çevre" };

    public static List<BenzerAnaliz> Benzerler(FiveWhyAnalizi a, IEnumerable<FiveWhyAnalizi> gecmis, int adet = 3)
    {
        var metin = Metin(a);
        if (metin.Length == 0) return new();
        return gecmis
            .Where(g => g.Id != a.Id && g.Durum == AnalizDurumu.Tamamlandi)
            .Select(g =>
            {
                var skor = MetinBenzerligi.Benzerlik(metin, GecmisMetni(g));
                if (AyniMakine(a, g)) skor += 0.15;
                else if (!string.IsNullOrEmpty(a.KisimAdi) && a.KisimAdi == g.KisimAdi) skor += 0.05;
                return new BenzerAnaliz(g, Math.Min(1, skor));
            })
            .Where(b => b.Skor >= 0.2)
            .OrderByDescending(b => b.Skor)
            .Take(adet)
            .ToList();
    }

    /// <summary>Problem tanımı (makine + Fiix açıklamasının ilk satırı) ve Fiix'te yapılan çözüm.</summary>
    public static AnalizOnerisi Oner(FiveWhyAnalizi a, IEnumerable<FiveWhyAnalizi> gecmis)
    {
        var kaynaklar = new List<string>();

        var ilkSatir = IlkSatir(a.ArizaAciklamasi, 220);
        string? problem = null;
        if (ilkSatir is not null)
        {
            problem = string.IsNullOrEmpty(a.MakineAdi) ? ilkSatir : $"{a.MakineAdi}: {ilkSatir}";
            kaynaklar.Add("Fiix açıklaması");
        }

        var parcalar = new List<string>();
        if (!string.IsNullOrWhiteSpace(a.FiixCozum)) parcalar.Add(a.FiixCozum!.Trim());
        var not = NotuTemizle(a.FiixTamamlamaNotu);
        if (not is not null && !parcalar.Any(p => MetinBenzerligi.Benzerlik(p, not) > 0.6)) parcalar.Add(Kisalt(not, 400));
        string? cozum = parcalar.Count > 0 ? Kisalt(string.Join(" · ", parcalar), 1000) : null;
        if (cozum is not null) kaynaklar.Add("Fiix çözüm / tamamlama notları");

        return new AnalizOnerisi(problem, cozum, kaynaklar, Benzerler(a, gecmis));
    }

    /// <summary>Problem ve çözümü yalnız boşsa yazar. Bir alan doldurulduysa true.</summary>
    public static bool BoslariDoldur(FiveWhyAnalizi a, AnalizOnerisi o)
    {
        var degisti = false;
        if (string.IsNullOrWhiteSpace(a.ProblemTanimi) && !string.IsNullOrWhiteSpace(o.Problem)) { a.ProblemTanimi = o.Problem; degisti = true; }
        if (string.IsNullOrWhiteSpace(a.Cozum) && !string.IsNullOrWhiteSpace(o.Cozum)) { a.Cozum = o.Cozum; degisti = true; }
        if (degisti && o.Kaynaklar.Count > 0) KaynakEkle(a, o.Kaynaklar);
        return degisti;
    }

    /// <summary>
    /// Copilot önerisini forma yazar. <paramref name="uzerineYaz"/> false ise yalnız boş alanlar doldurulur.
    /// 5 Neden'e hiç dokunulmaz.
    /// </summary>
    public static bool KokNedeniYaz(FiveWhyAnalizi a, KokNedenOnerisi o, bool uzerineYaz)
    {
        var degisti = false;
        string? Yaz(string? mevcut, string? yeni)
        {
            if (string.IsNullOrWhiteSpace(yeni)) return mevcut;
            if (!uzerineYaz && !string.IsNullOrWhiteSpace(mevcut)) return mevcut;
            if (mevcut != yeni) degisti = true;
            return yeni;
        }

        a.KokNeden = Yaz(a.KokNeden, o.KokNeden);
        a.KokNedenKategorisi = Yaz(a.KokNedenKategorisi, o.Kategori);
        a.ProblemKodu = Yaz(a.ProblemKodu, o.ProblemKodu);
        a.NedenKodu = Yaz(a.NedenKodu, o.NedenKodu);
        a.AksiyonKodu = Yaz(a.AksiyonKodu, o.AksiyonKodu);
        a.NedenAciklamasi = Yaz(a.NedenAciklamasi, o.NedenAciklamasi);
        a.Cozum = Yaz(a.Cozum, o.Cozum);
        a.OnleyiciFaaliyet = Yaz(a.OnleyiciFaaliyet, o.Onleyici);
        if (degisti) KaynakEkle(a, new[] { o.Kaynak });
        return degisti;
    }

    // ---------------------------------------------------------------------

    private static void KaynakEkle(FiveWhyAnalizi a, IEnumerable<string> yeni)
    {
        var liste = (a.OneriKaynagi ?? "").Split(" · ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var k in yeni)
            if (!liste.Contains(k)) liste.Add(k);
        a.OneriKaynagi = Kisalt(string.Join(" · ", liste), 500);
    }

    private static string Metin(FiveWhyAnalizi a)
        => $"{a.ArizaAciklamasi} {a.ProblemTanimi} {string.Join(' ', a.Nedenler())} {a.FiixNeden} {a.FiixNedenKodu} {a.FiixProblemKodu} {a.FiixCozum} {NotuTemizle(a.FiixTamamlamaNotu)}".Trim();

    private static string GecmisMetni(FiveWhyAnalizi g)
        => $"{g.ArizaAciklamasi} {g.ProblemTanimi} {string.Join(' ', g.Nedenler())} {g.KokNeden}";

    private static bool AyniMakine(FiveWhyAnalizi a, FiveWhyAnalizi b)
        => (!string.IsNullOrEmpty(a.MakineKodu) && a.MakineKodu == b.MakineKodu)
           || (!string.IsNullOrEmpty(a.MakineAdi) && a.MakineAdi == b.MakineAdi);

    /// <summary>Bakım Hub'ın eklediği imza satırlarını çıkarır.</summary>
    private static string? NotuTemizle(string? not)
    {
        if (string.IsNullOrWhiteSpace(not)) return null;
        var satirlar = not.Split('\n').Select(s => s.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith("— Bakım Hub", StringComparison.Ordinal));
        return TurkceMetin.Temizle(string.Join(" ", satirlar));
    }

    private static string? IlkSatir(string? metin, int enFazla)
    {
        if (string.IsNullOrWhiteSpace(metin)) return null;
        var ilk = metin.Split('\n').Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0);
        return ilk is null ? null : Kisalt(ilk, enFazla);
    }

    private static string Kisalt(string s, int n) => s.Length <= n ? s : s[..n].TrimEnd() + "…";
}
