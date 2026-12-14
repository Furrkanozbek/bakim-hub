using System.Text.Json;
using BYTakip.Core.Varliklar;
using Microsoft.Extensions.Logging;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Transforms;
using Microsoft.ML.Transforms.Text;

namespace BYTakip.Infrastructure.YapayZeka;

public sealed class ModelGirdisi
{
    public string Metin { get; set; } = "";
    public string Ekipman { get; set; } = "";
    public string Disiplin { get; set; } = "";
    /// <summary>"P1" (Acil) … "P4" (Düşük). Tahminde boş bırakılır.</summary>
    public string Etiket { get; set; } = "";
}

public sealed class ModelCiktisi
{
    [ColumnName("PredictedLabel")]
    public string Tahmin { get; set; } = "";

    [ColumnName("Score")]
    public float[] Skorlar { get; set; } = Array.Empty<float>();
}

/// <param name="Metin">Normalleştirilmiş birleşik metin (iş adı, açıklama, not, OpenWork notları).</param>
/// <param name="HamMetin">Kural motoruna verilecek ham metin.</param>
public sealed record EgitimOrnegi(string Metin, string? Ekipman, string? Disiplin, OncelikSeviyesi Etiket, string HamMetin);

public sealed class ModelBilgisi
{
    public DateTime EgitimZamani { get; set; }
    public int OrnekSayisi { get; set; }
    public OncelikSeviyesi[] Siniflar { get; set; } = Array.Empty<OncelikSeviyesi>();
    public Dictionary<string, int> SinifDagilimi { get; set; } = new();
    public double? ModelDogruluk { get; set; }
    public double? ModelBirSeviyeDogruluk { get; set; }
    public double? HibritDogruluk { get; set; }
    public double? HibritBirSeviyeDogruluk { get; set; }
}

/// <summary>
/// Yerel (çevrimdışı) ML.NET öncelik sınıflandırıcısı. Hiçbir dış servise / API'ye bağlanmaz;
/// model dosyası App_Data/model/oncelik-modeli.zip içinde durur.
///
/// Boru hattı: metin → kelime 1–2 gram + karakter 3 gram (TF, L2) ⊕ ekipman one-hot ⊕ disiplin one-hot
///            → SDCA Maximum Entropy (çok sınıflı lojistik regresyon) → 4 öncelik sınıfı için olasılık.
/// </summary>
public sealed class OncelikModeli : IDisposable
{
    private readonly VeriYollari _yollar;
    private readonly ILogger<OncelikModeli> _log;
    private readonly object _kilit = new();

    private PredictionEngine<ModelGirdisi, ModelCiktisi>? _motor;
    private OncelikSeviyesi[] _siniflar = Array.Empty<OncelikSeviyesi>();

    private static readonly JsonSerializerOptions JsonAyar = new() { WriteIndented = true };

    public OncelikModeli(VeriYollari yollar, ILogger<OncelikModeli> log)
    {
        _yollar = yollar;
        _log = log;
        Yukle();
    }

    public bool Hazir
    {
        get { lock (_kilit) return _motor is not null; }
    }

    public ModelBilgisi? Bilgi { get; private set; }

    public static string Etiket(OncelikSeviyesi s) => "P" + (int)s;

    private static OncelikSeviyesi? EtiketCoz(string? e) =>
        e is { Length: 2 } && e[0] == 'P' && int.TryParse(e.AsSpan(1), out var n) && Enum.IsDefined(typeof(OncelikSeviyesi), n)
            ? (OncelikSeviyesi)n
            : null;

    private void Yukle()
    {
        try
        {
            if (!File.Exists(_yollar.ModelYolu) || !File.Exists(_yollar.ModelBilgiYolu)) return;
            var bilgi = JsonSerializer.Deserialize<ModelBilgisi>(File.ReadAllText(_yollar.ModelBilgiYolu));
            if (bilgi is null || bilgi.Siniflar.Length < 2) return;

            var ml = new MLContext(seed: 42);
            var model = ml.Model.Load(_yollar.ModelYolu, out _);
            var motor = ml.Model.CreatePredictionEngine<ModelGirdisi, ModelCiktisi>(model);
            lock (_kilit)
            {
                _motor?.Dispose();
                _motor = motor;
                _siniflar = bilgi.Siniflar;
                Bilgi = bilgi;
            }
            _log.LogInformation("Öncelik modeli yüklendi ({Ornek} örnek, {Zaman})", bilgi.OrnekSayisi, bilgi.EgitimZamani);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Öncelik modeli yüklenemedi; yalnızca kurallar kullanılacak.");
        }
    }

    /// <summary>Sınıf olasılıkları; model eğitilmemişse null.</summary>
    public IReadOnlyDictionary<OncelikSeviyesi, double>? Tahmin(string metin, string? ekipman, string? disiplin)
    {
        lock (_kilit)
        {
            if (_motor is null) return null;
            var cikti = _motor.Predict(new ModelGirdisi { Metin = metin, Ekipman = ekipman ?? "", Disiplin = disiplin ?? "" });
            return Olasiliklar(cikti, _siniflar);
        }
    }

    private static Dictionary<OncelikSeviyesi, double> Olasiliklar(ModelCiktisi c, OncelikSeviyesi[] siniflar)
    {
        var sonuc = new Dictionary<OncelikSeviyesi, double>();
        if (c.Skorlar.Length == siniflar.Length && siniflar.Length > 0)
        {
            var toplam = c.Skorlar.Sum(s => Math.Max(0, (double)s));
            for (var i = 0; i < siniflar.Length; i++)
                sonuc[siniflar[i]] = toplam > 0 ? Math.Max(0, c.Skorlar[i]) / toplam : 1.0 / siniflar.Length;
        }
        else if (EtiketCoz(c.Tahmin) is { } t)
        {
            sonuc[t] = 1.0;
        }
        return sonuc;
    }

    private static IEstimator<ITransformer> HatOlustur(MLContext ml)
    {
        var metinAyar = new TextFeaturizingEstimator.Options
        {
            CaseMode = TextNormalizingEstimator.CaseMode.Lower,
            KeepDiacritics = false,
            KeepPunctuations = false,
            KeepNumbers = true,
            WordFeatureExtractor = new WordBagEstimator.Options { NgramLength = 2, UseAllLengths = true },
            CharFeatureExtractor = new WordBagEstimator.Options { NgramLength = 3, UseAllLengths = false },
            Norm = TextFeaturizingEstimator.NormFunction.L2,
        };

        return ml.Transforms.Conversion.MapValueToKey("Label", nameof(ModelGirdisi.Etiket),
                keyOrdinality: ValueToKeyMappingEstimator.KeyOrdinality.ByValue)
            .Append(ml.Transforms.Text.FeaturizeText("MetinOzellik", metinAyar, nameof(ModelGirdisi.Metin)))
            .Append(ml.Transforms.Categorical.OneHotEncoding("EkipmanOzellik", nameof(ModelGirdisi.Ekipman)))
            .Append(ml.Transforms.Categorical.OneHotEncoding("DisiplinOzellik", nameof(ModelGirdisi.Disiplin)))
            .Append(ml.Transforms.Concatenate("Features", "MetinOzellik", "EkipmanOzellik", "DisiplinOzellik"))
            .Append(ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(labelColumnName: "Label", featureColumnName: "Features"))
            .Append(ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));
    }

    private static ModelGirdisi Girdi(EgitimOrnegi o, bool etiketli = true) => new()
    {
        Metin = o.Metin,
        Ekipman = o.Ekipman ?? "",
        Disiplin = o.Disiplin ?? "",
        Etiket = etiketli ? Etiket(o.Etiket) : ""
    };

    /// <summary>
    /// Modeli eğitir, çapraz doğrulama ile başarımını ölçer, diske kaydeder ve tahminlerde kullanılmaya başlar.
    /// </summary>
    /// <param name="hibritTahmin">Çapraz doğrulamada model olasılıkları + kurallar ile nihai seviyeyi üreten fonksiyon.</param>
    public ModelBilgisi Egit(IReadOnlyList<EgitimOrnegi> ornekler,
        Func<EgitimOrnegi, IReadOnlyDictionary<OncelikSeviyesi, double>, OncelikSeviyesi> hibritTahmin,
        CancellationToken ct = default)
    {
        var siniflar = ornekler.Select(o => o.Etiket).Distinct().OrderBy(s => s).ToArray();
        if (siniflar.Length < 2)
            throw new InvalidOperationException("Model eğitimi için en az iki farklı öncelik seviyesinde etiketli kayıt gerekli.");

        var ml = new MLContext(seed: 42);
        var (mDog, mBir, hDog, hBir) = CaprazDogrula(ml, ornekler, hibritTahmin, ct);
        ct.ThrowIfCancellationRequested();

        var veri = ml.Data.LoadFromEnumerable(ornekler.Select(o => Girdi(o)).ToList());
        var model = HatOlustur(ml).Fit(veri);

        Directory.CreateDirectory(_yollar.ModelKlasoru);
        var gecici = _yollar.ModelYolu + ".tmp";
        ml.Model.Save(model, veri.Schema, gecici);
        File.Move(gecici, _yollar.ModelYolu, overwrite: true);

        var bilgi = new ModelBilgisi
        {
            EgitimZamani = DateTime.Now,
            OrnekSayisi = ornekler.Count,
            Siniflar = siniflar,
            SinifDagilimi = ornekler.GroupBy(o => o.Etiket).OrderBy(g => g.Key)
                .ToDictionary(g => g.Key.Metin(), g => g.Count()),
            ModelDogruluk = mDog,
            ModelBirSeviyeDogruluk = mBir,
            HibritDogruluk = hDog,
            HibritBirSeviyeDogruluk = hBir,
        };
        File.WriteAllText(_yollar.ModelBilgiYolu, JsonSerializer.Serialize(bilgi, JsonAyar));

        var motor = ml.Model.CreatePredictionEngine<ModelGirdisi, ModelCiktisi>(model);
        lock (_kilit)
        {
            _motor?.Dispose();
            _motor = motor;
            _siniflar = siniflar;
            Bilgi = bilgi;
        }
        _log.LogInformation("Öncelik modeli eğitildi: {Ornek} örnek, model doğruluğu {Dog:P0}, hibrit {Hib:P0}",
            ornekler.Count, mDog, hDog);
        return bilgi;
    }

    /// <summary>Katmanlı k-katlı çapraz doğrulama (model ve hibrit için tam isabet ve ±1 seviye isabet).</summary>
    private static (double?, double?, double?, double?) CaprazDogrula(MLContext ml, IReadOnlyList<EgitimOrnegi> ornekler,
        Func<EgitimOrnegi, IReadOnlyDictionary<OncelikSeviyesi, double>, OncelikSeviyesi> hibritTahmin, CancellationToken ct)
    {
        var n = ornekler.Count;
        if (n < 15) return (null, null, null, null);
        var k = n >= 50 ? 5 : 3;

        var rnd = new Random(42);
        var katlar = new int[n];
        foreach (var grup in Enumerable.Range(0, n).GroupBy(i => ornekler[i].Etiket))
        {
            var sirali = grup.OrderBy(_ => rnd.Next()).ToList();
            for (var j = 0; j < sirali.Count; j++) katlar[sirali[j]] = j % k;
        }

        int toplam = 0, mDog = 0, mBir = 0, hDog = 0, hBir = 0;
        for (var f = 0; f < k; f++)
        {
            ct.ThrowIfCancellationRequested();
            var egitim = Enumerable.Range(0, n).Where(i => katlar[i] != f).Select(i => ornekler[i]).ToList();
            var test = Enumerable.Range(0, n).Where(i => katlar[i] == f).Select(i => ornekler[i]).ToList();
            var egSiniflar = egitim.Select(o => o.Etiket).Distinct().OrderBy(s => s).ToArray();
            if (egSiniflar.Length < 2 || test.Count == 0) continue;

            var model = HatOlustur(ml).Fit(ml.Data.LoadFromEnumerable(egitim.Select(o => Girdi(o)).ToList()));
            using var motor = ml.Model.CreatePredictionEngine<ModelGirdisi, ModelCiktisi>(model);
            foreach (var o in test)
            {
                var p = Olasiliklar(motor.Predict(Girdi(o, etiketli: false)), egSiniflar);
                if (p.Count == 0) continue;
                var tahmin = p.MaxBy(x => x.Value).Key;
                var hibrit = hibritTahmin(o, p);
                toplam++;
                if (tahmin == o.Etiket) mDog++;
                if (Math.Abs((int)tahmin - (int)o.Etiket) <= 1) mBir++;
                if (hibrit == o.Etiket) hDog++;
                if (Math.Abs((int)hibrit - (int)o.Etiket) <= 1) hBir++;
            }
        }

        if (toplam == 0) return (null, null, null, null);
        return ((double)mDog / toplam, (double)mBir / toplam, (double)hDog / toplam, (double)hBir / toplam);
    }

    /// <summary>Kayıtlı modeli siler (yalnızca kurallar kullanılır).</summary>
    public void Sifirla()
    {
        lock (_kilit)
        {
            _motor?.Dispose();
            _motor = null;
            _siniflar = Array.Empty<OncelikSeviyesi>();
            Bilgi = null;
        }
        if (File.Exists(_yollar.ModelYolu)) File.Delete(_yollar.ModelYolu);
        if (File.Exists(_yollar.ModelBilgiYolu)) File.Delete(_yollar.ModelBilgiYolu);
    }

    public void Dispose()
    {
        lock (_kilit) _motor?.Dispose();
    }
}
