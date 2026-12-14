# Bakım Hub – ilk kurulum betiği
# Kullanım (proje kök klasöründe):  powershell -ExecutionPolicy Bypass -File setup.ps1
#
# Geliştirme ortamı SQLite kullanır: veritabanı (src\BakimHub.Web\App_Data\bakimhub.db)
# uygulama ilk çalıştığında otomatik oluşturulur, ayrıca kurulum gerekmez.
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$project = "src/BakimHub.Web"

function Invoke-Step([string]$title, [scriptblock]$cmd) {
    Write-Host $title -ForegroundColor Cyan
    & $cmd
    if ($LASTEXITCODE -ne 0) {
        Write-Host ""
        Write-Host "HATA: '$title' adımı başarısız oldu (çıkış kodu $LASTEXITCODE). Kurulum durduruldu." -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

Invoke-Step "1/4  .NET SDK kontrol ediliyor..." { dotnet --version }
Invoke-Step "2/4  Araçlar ve paketler yükleniyor..." { dotnet tool restore; if ($LASTEXITCODE -eq 0) { dotnet restore } }
Invoke-Step "3/4  Proje derleniyor..." { dotnet build --no-restore -nologo -v q }

# İlk yönetici şifresi depoda tutulmaz; her geliştiricinin bilgisayarındaki user-secrets'ta saklanır.
Write-Host "4/4  Yönetici şifresi (user-secrets) kontrol ediliyor..." -ForegroundColor Cyan
$secrets = dotnet user-secrets list --project $project 2>$null
if (-not ($secrets -match "^Seed:AdminPassword\s*=")) {
    Write-Host "     İlk 'admin' kullanıcısı için bir şifre belirleyin (en az 8 karakter, büyük/küçük harf ve rakam)." -ForegroundColor Yellow
    $plain = Read-Host "     Şifre"
    if ([string]::IsNullOrWhiteSpace($plain)) {
        Write-Host "     Boş bırakıldı; admin kullanıcısı oluşturulmayacak. Sonra şu komutla ekleyebilirsiniz:" -ForegroundColor Yellow
        Write-Host "     dotnet user-secrets set ""Seed:AdminPassword"" ""<şifre>"" --project $project"
    } else {
        Invoke-Step "     Şifre kaydediliyor..." { dotnet user-secrets set "Seed:AdminPassword" $plain --project $project }
    }
} else {
    Write-Host "     Tanımlı." -ForegroundColor DarkGray
}

Write-Host ""
Write-Host "Kurulum tamam. Çalıştırmak için:  dotnet run --project $project" -ForegroundColor Green
Write-Host "Giriş: admin / (4. adımda belirlediğiniz şifre)" -ForegroundColor Yellow
