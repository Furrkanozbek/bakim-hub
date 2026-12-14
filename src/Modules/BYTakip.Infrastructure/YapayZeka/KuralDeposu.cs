using System.Text.Encodings.Web;
using System.Text.Json;
using BYTakip.Core.Oncelik;
using Microsoft.Extensions.Logging;

namespace BYTakip.Infrastructure.YapayZeka;

/// <summary>Önceliklendirme kurallarını App_Data/oncelik-kurallari.json dosyasından okur (yoksa varsayılanları yazar).</summary>
public sealed class KuralDeposu
{
    private static readonly JsonSerializerOptions JsonAyar = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly VeriYollari _yollar;
    private readonly ILogger<KuralDeposu> _log;

    public KuralDeposu(VeriYollari yollar, ILogger<KuralDeposu> log)
    {
        _yollar = yollar;
        _log = log;
        Yenile();
    }

    public OncelikAyarlari Ayarlar { get; private set; } = OncelikAyarlari.Varsayilan();
    public string DosyaYolu => _yollar.KuralDosyasi;
    public string? SonHata { get; private set; }

    /// <summary>Dosyayı yeniden okur. Hatalıysa önceki ayarlar korunur ve hata SonHata'ya yazılır.</summary>
    public bool Yenile()
    {
        try
        {
            if (!File.Exists(DosyaYolu))
            {
                Ayarlar = OncelikAyarlari.Varsayilan();
                File.WriteAllText(DosyaYolu, JsonSerializer.Serialize(Ayarlar, JsonAyar));
                SonHata = null;
                return true;
            }

            var okunan = JsonSerializer.Deserialize<OncelikAyarlari>(File.ReadAllText(DosyaYolu), JsonAyar);
            if (okunan is null || okunan.Kurallar.Count == 0)
                throw new InvalidDataException("Kural dosyasında hiç kural yok.");
            Ayarlar = okunan;
            SonHata = null;
            return true;
        }
        catch (Exception ex)
        {
            SonHata = ex.Message;
            _log.LogError(ex, "Kural dosyası okunamadı: {Yol}", DosyaYolu);
            return false;
        }
    }

    public void VarsayilanaDon()
    {
        Ayarlar = OncelikAyarlari.Varsayilan();
        File.WriteAllText(DosyaYolu, JsonSerializer.Serialize(Ayarlar, JsonAyar));
        SonHata = null;
    }
}
