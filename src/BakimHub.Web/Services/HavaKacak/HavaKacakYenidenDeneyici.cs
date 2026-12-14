namespace BakimHub.Web.Services.HavaKacak;

/// <summary>
/// Fiix'e gönderilemeyen ya da yarım kalan hava kaçak bildirimlerini 5 dakikada bir kontrol eder
/// (her kayıt için bekleme 10 dk × deneme sayısı, en fazla <see cref="HavaKacakServisi.EnFazlaDeneme"/> deneme).
/// </summary>
public sealed class HavaKacakYenidenDeneyici(HavaKacakServisi servis, ILogger<HavaKacakYenidenDeneyici> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var bekleme = TimeSpan.FromMinutes(1); // açılışta kısa bekle
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(bekleme, stoppingToken); }
            catch (OperationCanceledException) { return; }
            bekleme = TimeSpan.FromMinutes(5);

            try
            {
                var sayi = await servis.BekleyenleriGonderAsync(stoppingToken);
                if (sayi > 0) logger.LogInformation("Hava kaçak: {Sayi} bekleyen bildirim Fiix'e tekrar gönderildi.", sayi);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Hava kaçak: bekleyen bildirimler gönderilirken hata");
            }
        }
    }
}
