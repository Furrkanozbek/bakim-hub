using BYTakip.Infrastructure.DisaAktarma;
using BYTakip.Infrastructure.IceAktarma;
using BYTakip.Infrastructure.Veri;
using BYTakip.Infrastructure.YapayZeka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BYTakip.Infrastructure;

public static class ServisKaydi
{
    public static IServiceCollection AddBYTakip(this IServiceCollection s, IConfiguration config, string icerikKoku)
    {
        var bolum = config.GetSection(BYTakipAyarlari.Bolum);
        s.Configure<BYTakipAyarlari>(bolum);
        var ayar = bolum.Get<BYTakipAyarlari>() ?? new BYTakipAyarlari();

        var yollar = new VeriYollari(ayar, icerikKoku);
        s.AddSingleton(yollar);

        s.AddDbContextFactory<AppDbContext>(o => o.UseSqlite($"Data Source={yollar.VeritabaniYolu}"));

        s.AddSingleton<KuralDeposu>();
        s.AddSingleton<OncelikModeli>();
        s.AddSingleton<OncelikServisi>();
        s.AddSingleton<OlumsuzlukServisi>();
        s.AddSingleton<IceAktarmaServisi>();
        s.AddSingleton<BakimListesiServisi>();
        s.AddSingleton<KlasorIzleyici>();
        s.AddHostedService(sp => sp.GetRequiredService<KlasorIzleyici>());
        s.AddSingleton<OutlookIzleyici>();
        s.AddHostedService(sp => sp.GetRequiredService<OutlookIzleyici>());
        return s;
    }

    /// <summary>Veritabanını oluşturur ya da eski sürümden yükseltir, varsayılan makina/liste değerlerini ekler ve skorları tazeler.</summary>
    public static async Task VeritabaniHazirlaAsync(this IServiceProvider sp, CancellationToken ct = default)
    {
        var dbf = sp.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var yollar = sp.GetRequiredService<VeriYollari>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("BYTakip.Veritabani");
        await using (var db = await dbf.CreateDbContextAsync(ct))
        {
            var yeni = await db.Database.EnsureCreatedAsync(ct);
            await SemaGuncelleyici.GuncelleAsync(db, yeni, yollar.VeritabaniYolu, log, ct);
            await VeriTohumlayici.TohumlaAsync(db, ct);
        }

        // Açık kayıtların "kaç gündür açık" gibi bağlam puanları her gün değişir
        await sp.GetRequiredService<OncelikServisi>().TumunuYenidenHesaplaAsync(ct);
    }
}
