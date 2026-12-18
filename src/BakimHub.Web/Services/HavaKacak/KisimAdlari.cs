namespace BakimHub.Web.Services.HavaKacak;

/// <summary>
/// Kısımların Bakım Hub'daki adları. Fiix'teki varlık adlarına dokunulmaz: Fiix'e giden her şey (iş emri açıklaması,
/// varlık id'leri) Fiix adlarıyla kalır; bu adlar yalnız Hub ekranlarında, Excel şablonunda ve listelerde kullanılır.
/// Birden fazla Fiix kısmı aynı Hub adına bağlanırsa Hub'da tek kısım olarak birleşir (ör. Soğuk YM).
/// Sıra, kısım listelerindeki sıradır (üretim akışı). Listede olmayan yeni bir Fiix kısmı Fiix adıyla en sonda görünür.
/// </summary>
public static class KisimAdlari
{
    public sealed record Tanim(string Ad, int Sira);

    private static readonly (string HubAdi, string[] FiixAdlari)[] Liste =
    {
        ("Banbury", new[] { "Mixing" }),
        ("Sıcak YM", new[] { "Semi Finishing - Extrusion", "Semi Finishing - Calandering" }),
        ("Soğuk YM", new[] { "Semi Finishing - Textile", "Semi Finishing - Bead Machines", "Semi Finishing - Cutting" }),
        ("Konfeksiyon", new[] { "Building" }),
        ("Pişirme", new[] { "Curing" }),
        ("Finitura", new[] { "Finishing" }),
        ("Termik Santral", new[] { "THERMAL PLANT" }),
        ("AR-GE", new[] { "R&D" }),
        ("Ek Alanlar ve Atölyeler", new[] { "Facilities" })
    };

    private static readonly Dictionary<string, Tanim> FiixAdiIle = Liste
        .SelectMany((x, i) => x.FiixAdlari.Select(f => (Anahtar: Anahtar(f), Tanim: new Tanim(x.HubAdi, i))))
        .ToDictionary(x => x.Anahtar, x => x.Tanim);

    /// <summary>"Semi Finishing - Cutting", "semifinishing-cutting", "SEMI FINISHING CUTTING" aynı sayılır.</summary>
    private static string Anahtar(string? s)
        => new((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Hub'daki kısım adları, liste sırasıyla.</summary>
    public static IReadOnlyList<string> HubAdlari { get; } = Liste.Select(x => x.HubAdi).ToList();

    /// <summary>Fiix kısım adının Hub karşılığı (yoksa null).</summary>
    public static Tanim? Bul(string? fiixAdi) => FiixAdiIle.GetValueOrDefault(Anahtar(fiixAdi));

    /// <summary>
    /// Fiix adlarıyla kaydedilmiş bir yolu ("Main Production › Curing › VUL-01 › Motor") Hub adlarıyla gösterir
    /// ("Pişirme › VUL-01 › Motor"). Eski kayıtlar ve Fiix'e giden metinler Fiix adlarıyla kalır; ekranda çevrilir.
    /// </summary>
    public static string? YoluCevir(string? yol)
    {
        if (string.IsNullOrWhiteSpace(yol)) return yol;
        var parcalar = yol.Split(" › ");
        for (var i = parcalar.Length - 1; i >= 0; i--)
        {
            if (Bul(parcalar[i]) is not { } t) continue;
            return string.Join(" › ", new[] { t.Ad }.Concat(parcalar.Skip(i + 1)));
        }
        return yol;
    }
}
