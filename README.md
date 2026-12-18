# Bakım Hub

Bakım Departmanı web uygulamalarını (Kalibrasyon Takip, BY Olumsuzluk Takip, Arıza Analizi, Fiix CMMS …) tek bir portalda toplayan merkezi giriş ve yönlendirme platformu.

**Teknoloji:** .NET 8 Blazor Web App (Interactive Server) · MudBlazor 7 · EF Core 8 + SQL Server (geliştirmede SQLite) · ASP.NET Core Identity · Data Protection API

## Durum

| Faz | Kapsam | Durum |
|---|---|---|
| 1 | Veritabanı şeması, Admin paneli, dinamik uygulama ekleme, RBAC, audit | ✅ Bu sürümde |
| 2 | Açılır-kapanır sidebar, sekmeli iframe çalışma alanı, üst bar, açık/koyu tema | ✅ Bu sürümde |
| 3 | İç .NET 8 uygulamaları için JWT/nonce SSO kütüphanesi | ⏳ `launch` uç noktasında TODO |
| 4 | Fiix vb. harici sistemler için otomatik giriş adaptörü | ⏳ `launch` uç noktasında TODO |

## Kurulum (ilk kez)

Gereksinim: .NET 8 SDK (veya üstü). Geliştirme ortamında **SQLite** kullanılır, ayrıca veritabanı kurulumu gerekmez.

```powershell
cd "Bakım Hub"
powershell -ExecutionPolicy Bypass -File setup.ps1
dotnet run --project src/BakimHub.Web
```

Kurulum betiği son adımda ilk `admin` kullanıcısının şifresini sorar ve **user-secrets**'a kaydeder (şifre depoya girmez).
Elle tanımlamak için:

```powershell
dotnet user-secrets set "Seed:AdminPassword" "<şifre>" --project src/BakimHub.Web
```

Tarayıcıda `https://localhost:7180` açılır; `admin` ve belirlediğiniz şifreyle girin. Şifre yalnızca veritabanında admin henüz yokken kullanılır.

Veritabanı dosyası ilk çalıştırmada `src/BakimHub.Web/App_Data/bakimhub.db` olarak oluşur.
Veri modeli değiştiğinde (yeni kolon vb.) geliştirme ortamında bu dosyayı silip uygulamayı yeniden başlatmak yeterlidir.

## Veritabanı sağlayıcısı (SQLite ↔ SQL Server)

Sağlayıcı `Database:Provider` ayarıyla seçilir:

| Ortam | Dosya | Sağlayıcı |
|---|---|---|
| Geliştirme | `appsettings.Development.json` | `Sqlite` – `Data Source=bakimhub.db` |
| Canlı | `appsettings.json` | `SqlServer` – EF Core migration'larıyla (`Data/Migrations`) |

Canlıya geçerken `appsettings.json` içindeki bağlantıyı fabrika SQL Server'ına çevirin:

```json
"HubDb": "Server=SUNUCU\\INSTANCE;Database=BakimHub;Trusted_Connection=True;TrustServerCertificate=True"
```

SQL Server'da şema, uygulama açılışında migration'larla otomatik kurulur/güncellenir. Model değişikliğinde yeni migration eklemek için (SQL Server ayarlarıyla çalışsın diye ortamı belirtin):

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
dotnet ef migrations add <DegisiklikAdi> --project src/BakimHub.Web --output-dir Data/Migrations
```

Canlı ortamda yönetici şifresini dosyaya yazmak yerine ortam değişkeniyle verin (`Seed__AdminPassword`).

## Fiix CMMS API bağlantısı

*Yönetim → Fiix bağlantısı* ekranından Application Key, Access Key ve Secret Key girilir (Secret Key şifreli saklanır, geri gösterilmez).
"Bağlantıyı test et" sırasıyla şunları dener: Ping (adres + imza), ardından WorkOrder, WorkOrderStatus, Asset ve User nesnelerine erişim.
Fiix hata durumunda da HTTP 200 döndüğü için hata, yanıttaki `error` nesnesinden okunur.

Notlar:
- API anahtarı, oluşturulduğu Fiix kullanıcısının yetkileriyle çalışır; canlıda sınırlı yetkili ayrı bir entegrasyon kullanıcısı kullanın.
- Kota: lisans başına günde 1.000 çağrı.
- **SQL Server'a geçmeden önce** yeni tablolar için migration ekleyin (geliştirmedeki SQLite yeni tabloları kendisi ekler):
  `$env:ASPNETCORE_ENVIRONMENT="Production"; dotnet ef migrations add FiixConnection --project src/BakimHub.Web --context HubDbContext --output-dir Data/Migrations`

## Kullanıcı tipleri ve yetkiler (yönetim paneli)

Her kullanıcının bir **kullanıcı tipi** vardır; tip, sol menüde hangi modüllerin görüneceğini belirler.
İlk çalıştırmada şu tipler oluşturulur: Yönetici, BY Mekanik / Elektronik Yönetici, Sıcak YM Mekanik / Elektronik Yönetici,
Konfeksiyon Mekanik / Elektronik Yönetici, Pişirme Mekanik / Elektronik Yönetici, Finitura Mekanik / Elektronik Yönetici.

- **Yönetim paneli** yalnız *Yönetici* tipindekilere açıktır (sol menü → Yönetim):
  - *Kullanıcılar* (`/admin/users`): kullanıcı ekleme, silme, düzenleme (tip, aktif/pasif), şifre yenileme ve kişiye özel
    ek modül yetkisi. Kendi hesabınızı silemez, pasif yapamaz, Yönetici tipinden çıkaramazsınız; sistemde en az bir aktif
    Yönetici kalır.
  - *Kullanıcı tipleri* (`/admin/kullanici-tipleri`): tip × modül tablosu. İşaret konunca/kalkınca o tipteki herkesin
    menüsü anında değişir. Tip eklenir, adı değiştirilir; kullanıcısı olan tip ve Yönetici tipi silinemez.
- **Erişim kuralı**: kullanıcının modülleri = tipinde açık olanlar + kişiye özel ek yetkiler. Kapalı bir modülün adresi
  (ör. `/by`) doğrudan yazılsa da sayfa gösterilmez. Yöneticiler her modülü açabilir.
- **İlk tip modülleri** (değiştirilebilir): Yönetici → hepsi; diğer tipler → Hava Kaçak Bildirimi, Fiix İş Emri, Fiix CMMS;
  BY tipleri ayrıca BY Olumsuzluk Takip. Var olan tiplere sonraki çalıştırmalarda dokunulmaz.
- Önceki sürümden gelen yöneticiler (Admin rolü) otomatik olarak *Yönetici* tipine alınır. Tipi olmayan diğer kullanıcılar
  eskisi gibi yalnız kendilerine verilen yetkileri görür.
- **Teknik**: tipler ASP.NET Identity rolleri olarak tutulur (`AspNetRoles`, modüller `AspNetRoleClaims` → `hub:uygulama`).
  Veritabanı şeması değişmez; SQLite dosyasını silmek ya da SQL Server migration'ı gerekmez.
  Kod: `Services/KullaniciTipiServisi.cs`, `Services/UserAdminService.cs`, `Components/Pages/Admin/`.

## BY Olumsuzluk Takip modülü (`/by`)

Ayrı çalışan BY Olumsuzluk Takip uygulaması Hub'a modül olarak taşındı:

- Modülün tamamı Hub projesinin içindedir (ayrı proje yok), `src/BakimHub.Web/Modules/ByTakip` altında:
  - `Core/` ve `Infrastructure/`: orijinal kaynak kodu, mantık değiştirilmeden; ad alanları da korunmuştur
    (`BYTakip.Core.*`, `BYTakip.Infrastructure.*`). Yalnızca `RaporTuru.FiixApi` ve `IceAktarmaServisi.FiixIceAktarAsync` eklendi.
    Paketleri (ExcelDataReader, ClosedXML, Microsoft.ML, CodePages) `BakimHub.Web.csproj` içindedir.
  - `Pages/`, `Shared/`, `ByLayout.razor`: ekranlar (`/by`, `/by/olumsuzluklar`, `/by/olumsuzluk/{id}`, `/by/fiix`, …).
  - Stiller `wwwroot/css/bytakip.css` içinde `.by-modul` kabına kapsanmıştır; tema Hub'ın seçimini izler.
- **Veri kaynağı Fiix API** (`Services/ByTakip`): eski uygulamadaki Outlook ve klasör izleyicileri kaldırıldı (rapor e-postası / "By veriler" klasörü artık kullanılmaz; gerekirse *İçe aktar* sayfasından elle Excel yüklenir). Fiix'teki açık iş emirleri ile
  BY Takip'in zaten bildiği iş emirlerinin kapanışları alınır; eşleştirme, tekrar tespiti, olumsuzluk açma, YZ önceliği ve
  Bakım Takip Excel'ine otomatik ekleme orijinal kurallarla çalışır. Otomatik senkron varsayılan olarak **kapalıdır**:
  `/by/fiix` sayfasında önce *Önizle*, sonra *Şimdi senkronla*, doğrulanınca otomatik senkronu açın.
- **Tamamla** (Olumsuzluklar listesi, satır sonunda): yalnız *BY tamamlama* yetkisi olan tipler (ilk kurulumda BY Mekanik /
  Elektronik Yönetici) ve Yöneticiler görür. Olumsuzluğu tamamlar ve bağlı, Fiix'te hâlâ açık tüm iş emirlerini seçilen
  kapanış durumuna (varsayılan Closed / Completed) alır; isteğe bağlı tamamlama notu ve açık görevlerin tamamlanması da yazılır.
  Kapatılamayan iş emirleri listelenir, kayıt sayfasındaki "Fiix'e uygula" ile tekrar denenir. Aynı kural kayıt sayfasında da
  geçerlidir: yetkisi olmayan "Tamamlandı" durumunu seçemez, Fiix kapanış panelini görmez. Yetki *Kullanıcı tipleri*
  ekranındaki "BY tamamlama" sütunundan verilir. WO numarası olmayan bağlı kayıtlar (Düzeltici Bakım raporu satırları) Fiix'te
  kapatılamaz.
- Veri klasörü: `appsettings.json → BYTakip:VeriKlasoru` (varsayılan `C:\BYTakip\App_Data`, eski uygulamayla aynı;
  veri taşıma gerekmez). **Eski BY Takip uygulaması (localhost:5080) aynı anda çalışmamalıdır.**
- Projede artık iki DbContext var; EF komutlarında `--context HubDbContext` verin.

## Hava Kaçak Bildirimi (`/hk` QR formu, `/hava-kacak` yönetim)

Makinelere yapıştırılan QR kodu telefonla okutulunca açılan form; kaçağı Fiix'te **Düzeltici Bakım iş emri** olarak açar.

- **Form (`/hk`, `/hk/{FiixAssetId}`)**: statik sayfa + `wwwroot/js/hava-kacak.js` (telefonda Blazor/SignalR bağlantısı
  gerekmez). Yer seçimi üç açılır listeyle yapılır: **Kısım → Makine → Alt ekipman (isteğe bağlı)**; ayrıca ad/kodla arama
  vardır. QR bir makineye aitse üç kutu kendiliğinden dolar. (Fiix ağacında üst = `intAssetParentID`, yoksa
  `intAssetLocationID`, yoksa `intSiteID`.) Şiddet (küçük/orta/büyük), kaçak noktası, açıklama
  ve en fazla 4 fotoğraf alınır. Fotoğraflar telefonda 1600 px JPEG'e küçültülüp gönderilir.
- **Fiix'e yazılanlar**: `WorkOrder` (AddRequest: açıklama, `intSiteID`, `intMaintenanceTypeID` = Düzeltici Bakım,
  `intWorkOrderStatusID`, şiddete göre `intPriorityID`, bildiren için `intRequestedByUserID` ya da `strNameUserGuest` /
  `strPhoneUserGuest`) → `WorkOrderAsset` (seçilen varlık) → fotoğraflar `POST /api/upload?action=uploadFile`
  (multipart, `sourceInfo = WORK_ORDER_INFO`, iş emrinin Dosyalar sekmesi; biçim resmi Fiix JS istemcisiyle aynı).
- **Kayıp yok**: her bildirim önce `HavaKacakBildirimleri` tablosuna yazılır, fotoğraflar Fiix'e yüklenene kadar
  `App_Data\hava-kacak\fotolar\{id}` altında bekler. Fiix'e ulaşılamazsa ya da bir adım yarım kalırsa
  `HavaKacakYenidenDeneyici` 5 dakikada bir tekrar dener (en fazla 6 kez). Elle tekrar: */hava-kacak → Tekrar gönder*.
  İş emri id'si ilk adımda kaydedildiği için tekrar denemede ikinci iş emri açılmaz.
- **Koruma**: antiforgery, IP başına 10 dakikada 10 bildirim, günlük limit (varsayılan 100), çift dokunuşta aynı kayıt
  (istemci anahtarı), dosya türü baytlardan kontrol edilir (JPEG/PNG/WEBP/HEIC, en fazla 7 MB). İstenirse
  *Ayarlar → "Yalnızca Hub'a giriş yapmış kullanıcılar"* ile anonim bildirim kapatılır.
- **Ayarlar (`/hava-kacak/ayarlar`, Admin)**: bakım tipi ve başlangıç durumu (boşsa adından bulunur: "Düzeltici Bakım" /
  "Corrective", "Requested/Talep" ya da "Open/Açık"), şiddet → öncelik eşlemesi, formda listelenecek varlık kategorileri
  (boşsa lokasyon + ekipman; parçalar listelenmez), **QR adresi** (telefonların erişebildiği Hub adresi, ör.
  `https://bakimhub.ptg.local`).
- **QR etiketleri (`/hava-kacak/qr`)**: yer arayıp seçin ya da "altındakiler" ile bir departman/makinenin tamamını ekleyin;
  A4'e 3 ya da 2 sütun yazdırılır. QR'lar tarayıcıda çizilir (`wwwroot/js/lib/qrcode.js`, MIT, sunucuya paket eklenmez).
- **API kotası**: varlık listesi 12 saatte bir okunur (1.000 varlık başına 1 çağrı, `App_Data\hava-kacak\varliklar.json`
  önbelleği). Her bildirim ~3–4 çağrı.
- **Fiix'e göre doğrulanmalı**: iş emri kodunun (`strCode`) API ile açılan iş emrinde otomatik oluştuğu ve
  misafir alanlarının API kullanıcısına açık olduğu (değilse zorunlu alanlarla tekrar dener; bildiren açıklamada yazar).
  İlk canlı denemeyi bir test makinesiyle yapın.
- Banbury makinelerinde açılan hava kaçağı iş emirleri de Düzeltici Bakım tipinde olduğundan BY Olumsuzluk Takip'in
  Fiix senkronuna düşer.
- **SQL Server**: yeni tablolar (`HavaKacakAyarlari`, `HavaKacakBildirimleri`) için migration ekleyin (geliştirmedeki SQLite
  bunları kendisi ekler):
  `$env:ASPNETCORE_ENVIRONMENT="Production"; dotnet ef migrations add FiixVeHavaKacak --project src/BakimHub.Web --context HubDbContext --output-dir Data/Migrations`
- Kullanıcıların menüde görmesi için *Yönetim → Yetkiler*'den "Hava Kaçak Bildirimi" atanır (QR formu yetki istemez).

## Kısım → Makine → Alt ekipman

Hava Kaçak formu ve Fiix İş Emri (form + Excel) yer seçimini aynı kuralla yapar (`HavaKacakVarlikServisi.Agac.Kisimlar`).
Kısımlar Fiix ağacından otomatik bulunur: tesis altındaki bölgelerden (Facilities, Main Production, R&D, Utilities) inilir;
bir düğümün çocuklarının alt ağaç yüksekliği medyanı 3 ya da daha azsa o düğüm **kısımdır**, çocukları **makinedir**, makinenin
altındaki her şey **alt ekipmandır**.

**Hub'daki kısım adları** (`Services/HavaKacak/KisimAdlari.cs`; Fiix'teki adlar değişmez):

| Hub | Fiix |
|---|---|
| Banbury | Mixing |
| Sıcak YM | Semi Finishing - Extrusion + Semi Finishing - Calandering |
| Soğuk YM | Semi Finishing - Textile + Semi Finishing - Bead Machines + Semi Finishing - Cutting |
| Konfeksiyon | Building |
| Pişirme | Curing |
| Finitura | Finishing |
| Termik Santral | THERMAL PLANT |
| AR-GE | R&D |
| Ek Alanlar ve Atölyeler | Facilities |

Birden fazla Fiix kısmı aynı Hub adına bağlıysa Hub'da tek kısım olur; makine listesi hepsinin makinelerini içerir.
Ekranlardaki yollar Hub adıyla gösterilir ("Pişirme › VUL-01 › Motor"). Fiix'e giden metinler (ör. hava kaçağı iş emri
açıklamasındaki "Yer:") ve kayıtlı yollar Fiix adlarıyla kalır; eski kayıtlar da ekranda çevrilerek görünür. Excel'de Kısım
sütununa Hub adı, Fiix adı ya da Fiix kodu yazılabilir. Fiix'te yeni bir kısım açılırsa listede Fiix adıyla en sonda görünür;
Hub adı vermek için `KisimAdlari.cs` listesine eklenir. JSON uçları: `/hk/api/kisimlar`, `/hk/api/makineler?kisim=`,
`/hk/api/alt?makine=`, `/hk/api/konum?id=`.

## Fiix İş Emri (`/is-emri`)

Fiix'te iş emri açma sekmesi: tek tek form ile ya da Excel'den toplu.

- **Form (`/is-emri`)**: Kısım → Makine → Alt ekipman (isteğe bağlı) açılır listeleri (ya da kod/adla hızlı arama), bakım tipi,
  öncelik, durum, sorun açıklaması, atanan kullanıcı (Assign to) ve iş tanımları (labor task: açıklama, tahmini süre **dk**, tür,
  isteğe bağlı göreve özel atanan). Bakım tipi / öncelik / durum / kullanıcı listeleri Fiix API'den canlı gelir
  (`MaintenanceType`, `Priority`, `WorkOrderStatus`, `User`; 30 dk önbellek). Ekipman ağacı Hava Kaçak modülüyle ortaktır
  (kategoriler: *Hava kaçak → Ayarlar*).
- **Süre dönüşümü**: Fiix'te tahmini süre **saat** cinsindendir (0,15 = 9 dk). Dakikalar `/60` ile 2 haneye yuvarlanır
  (15 dk → 0,25). Her görevin süresi göreve, toplamı iş emrinin *Estimated Labor Hours* alanına yazılır; iş emri açıldıktan
  sonra geri okunup doğrulanır, farklıysa toplam tekrar yazılır.
- **Atama**: Fiix'te atama görevler üzerinden yapılır; atanan kullanıcı her göreve (`intAssignedToUserID`) yazılır. Görev
  girilmemiş ama kullanıcı seçilmişse açıklamadan tek görev açılıp atanır (`FiixIsEmri:GorevsizAtamadaTekGorevAc`).
- **Fiix'e yazılanlar**: `WorkOrder` (açıklama, `intSiteID`, `intWorkOrderStatusID`, `intMaintenanceTypeID`, `intPriorityID`,
  Hub kullanıcısıyla aynı adlı Fiix kullanıcısı varsa `intRequestedByUserID`, toplam saat) → `WorkOrderAsset` + `WorkOrderTask`'lar
  (tek `BatchRequest` ile; desteklenmezse tek tek, Fiix'te oluşmuş olanlar tekrar eklenmez) → geri okuma.
  İş emri başına ~3 API çağrısı (günlük kota 1.000).
- **Excel ile toplu (`/is-emri/toplu`)**: *Kısım* sütunu (açılır liste) makineyi o kısmın altında arar; boşsa tüm fabrikada arar.
  *Excel şablonunu indir* butonu güncel Fiix listeleri (açılır liste) ve kısım / makine / alt ekipman listesiyle
  şablon üretir (`/is-emri/sablon.xlsx`). Her satır bir iş tanımıdır; aynı **İş Emri No**'lu satırlar tek iş emri olur, No boşsa
  satır üstteki iş emrine eklenir. Yüklenince kontrol tablosu çıkar; hatalı iş emirleri gönderilmez, açılanlar işaretlenir
  (tekrar basınca yalnız kalanlar gider). Tek seferde en fazla `FiixIsEmri:ExcelEnFazlaIsEmri` (100).
- **Ayarlar (`/is-emri/ayarlar`, Admin)**: Türkçe adlar, muayene sonuç adları ve Fiix alan kontrolü. Tahmini süre alanının API adı Fiix belgesinde yazmadığı için ilk kullanımda
  bilinen adlar denenir (`dblTimeEstimatedHours` …); bu ekran bulunanı gösterir. Görev türü sayıları (`intTaskType`) da buradan
  mevcut görevlere bakılarak doğrulanır. Gerekirse `appsettings.json → FiixIsEmri` ile elle verilir:
  ```json
  "FiixIsEmri": {
    "GorevTurleri": [ { "Ad": "Genel", "Deger": 0 }, { "Ad": "Metin", "Deger": 1 }, { "Ad": "Muayene", "Deger": 3 } ],
    "IsEmriTahminiSureAlani": "", "GorevTahminiSureAlani": "",
    "GorevsizAtamadaTekGorevAc": true, "TopluIstekKullan": true, "ExcelEnFazlaIsEmri": 100
  }
  ```
- **Yetki**: menüde görünmesi ve iş emri açabilmek için *Yönetim → Yetkiler*'den "Fiix İş Emri" atanır (yöneticiler her zaman).
  Her açılan iş emri denetim kaydına yazılır ("Fiix iş emri açıldı"). Yeni tablo yok; SQL Server için migration gerekmez.
- **Türkçe adlar**: bakım tipi, öncelik ve durumlar ekranda ve Excel şablonunda Türkçe görünür (ör. "THERE IS A RISK IN MY MACHINE"
  → "Makinemde Risk Var", "Low" → "Düşük"). Fiix'e kaydın id'si gittiği için Fiix'teki ad değişmez. Yerleşik sözlük + *Ayarlar*
  ekranından elle düzeltme (`App_Data\is-emri\ayarlar.json`). Excel'de Türkçe ya da orijinal ad yazılabilir.
- **Muayene görevleri**: Fiix'te her muayene görevinin sonuçları ayrı `TaskResultValue` kayıtlarıdır (`strTaskResult` = PASS/FAIL/NA,
  `strLabel` = görünen ad). Hub, açtığı muayene görevlerinin (`intTaskType` = 3) sonuç adlarını "Sağlam / Arızalı" yapar
  (varsa değiştirir, yoksa ekler; adlar *Ayarlar*'dan değiştirilebilir). Fiix'teki mevcut kayıtlara dokunulmaz.
- **Doğrulanan Fiix alanları** (WO 692 görevlerinden): görev süresi `dblTimeEstimatedHours`, tür `intTaskType` (Genel 0, Muayene 3),
  atanan `intAssignedToUserID`. İş emrinin tahmini işçilik süresi Fiix'te görevlerden toplanır.
- **Görünüm (Prometeon marka kuralları)**: `Prometeon-Frontend-Agents-Skills` paketindeki brandbook ve app-shell kurallarına göre:
  beyaz baskın zemin, #212B59 yalnızca vurgu, REM yazı tipi (`wwwroot/fonts`, yerel, OFL lisanslı), düz köşeler, gölgesiz 1px
  çizgiler, gradyan/emoji/sarı-turuncu yok, durumlar eğik çizgi + metin, tablolar kutusuz (başlık altında 2px mavi çizgi).
  Akılda kalan tek öğe "iş yükü şeridi": görev süreleri slash eğiminde parçalar. Stiller `wwwroot/css/is-emri.css`
  (yalnızca `.ie-modul` içi); koyu tema marka dışı türetilmiş bir uyarlamadır.
- **Tema**: üst bardaki tema düğmesiyle açık / koyu / bilgisayarın ayarı seçilir; seçim tarayıcıda saklanır (tüm Hub için).
  BY Takip ve Hava Kaçak QR formu da aynı seçimi izler.
- **İlk canlı deneme**: önce *Ayarlar* ekranını açın, sonra test makinesinde 2 görevli bir iş emri açıp Fiix'te süreleri,
  görev türlerini ve atananları kontrol edin.

## Görünüm (Prometeon marka kuralları, tüm Hub)

`Prometeon-Frontend-Agents-Skills` paketine göre: REM yazı tipi (`wwwroot/fonts`, CDN yok), beyaz baskın zemin, #212B59
yalnızca vurgu, gri yan menü, 2px köşe, gölge ve gradyan yok, durumlar renkli eğik çizgi + metin, tablolar 2px lacivert
başlık çizgisiyle açılır, marka öğesi slash (−14°). Tema: `Components/Layout/HubTheme.cs` (MudBlazor paleti) +
`wwwroot/css/app.css` (kabuk, giriş sayfası, ortak başlık `.hub-baslik`, modül sekmeleri `.hub-sekmeler`). BY Takip ve
Hava Kaçak stilleri dosyalarının sonundaki "marka katmanı" ile uyarlanır. Açık/koyu seçim (`hub.tema`, localStorage)
`App.razor`'daki erken betikle giriş sayfası ve `/hk` dahil her sayfaya uygulanır (`html[data-hub-koyu]`).
Koyu tema ve beyaz logonun koyu zeminde kullanımı markada tanımlı değildir (türetilmiş; merkez onayı gerekir).

## Birlikte geliştirme (GitHub)

Depo **özel (private)** tutulur; ekip üyeleri *collaborator* olarak eklenir.

**İlk kurulum (her geliştirici):**

```powershell
git clone https://github.com/<hesap>/<depo>.git C:\Dev\BakimHub
cd C:\Dev\BakimHub
powershell -ExecutionPolicy Bypass -File setup.ps1
dotnet run --project src/BakimHub.Web
```

> Depoyu **OneDrive dışındaki** bir klasöre (ör. `C:\Dev\BakimHub`) klonlayın. OneDrive eşitlemesi `.git` klasörünü ve
> açık SQLite dosyalarını bozabilir.

**Çalışma düzeni:**

1. `main` her zaman derlenen, çalışan sürümdür; doğrudan `main`'e gönderilmez.
2. Her iş için dal açın: `git switch -c ozellik/ariza-analizi` (öneki: `ozellik/`, `duzeltme/`).
3. Sık commit, gün sonunda `git push`. Bitince GitHub'da **Pull Request** açın; diğer kişi gözden geçirip birleştirir.
4. Başlamadan önce `git switch main` → `git pull`, sonra dalınızda `git merge main` ile güncel kalın.
5. Ortak dosyalarda (`Program.cs`, `BakimHub.sln`, `DbSeeder.cs`, `MainLayout.razor`) değişikliği küçük tutun;
   çakışma en çok bu dosyalarda çıkar.

**Depoya girmemesi gerekenler** (`.gitignore` bunları dışarıda bırakır):

- Şifreler, API anahtarları → `dotnet user-secrets` veya `appsettings.*.local.json`
- `App_Data/`, `*.db` → herkesin yerel veritabanı kendisine aittir
- Fiix anahtarları zaten veritabanında şifreli durur, dosyalarda yer almaz.

## 5 Why Analiz (`/5-why-analiz`)

> Eskiden "Arıza Analiz" (`/ariza-analiz`) adıyla eklenmişti; o ad ve adres ileride eklenecek ayrı modüle bırakıldı.
> Açılışta mevcut uygulama kaydı yeniden adlandırılır (yetkiler korunur) ve `App_Data/ariza-analiz` verisi `App_Data/5-why`'a taşınır.
> Ayar bölümü `ArizaAnaliz` → `FiveWhy` oldu.

1 saati geçen duruşlar için 5 Neden kök neden analizi. Kayıtlar Fiix'ten otomatik gelir ve kısmın yöneticisine düşer;
5 Neden'i ekip girer, kök neden / kategori / kodlar elle ya da Copilot önerisiyle doldurulur. Analiz tamamlanınca neden
açıklaması, neden kodu, aksiyon kodu ve çözüm Fiix'teki iş emrinin Tamamlama sekmesine yazılır; **Fiix'te dolu olan alanlara
dokunulmaz** (`FiveWhy:FiixeYaz`, `FiixAnalizYazici.cs`). Kodlar Fiix'e id ile yazılır, bu yüzden Fiix kod listesinin API'den
okunabilmesi gerekir (sınıflar `RCAProblem`, `RCACause`, `RCAAction`). İş emri alanları: `intRCAProblemID` (Sorun Kodu),
`intRCACauseID` (Neden Kodu), `intRCAActionID` (Aksiyon Kodu); kısa Neden / Çözüm metinlerinin adları doğrulanmadı, iş emrinde
var olan ilk aday kullanılır (farklıysa `FiixNedenMetniAlani`, `FiixCozumMetniAlani`). Sorun kodu da (Fiix'te boşsa) yazılır. Sonuç analizde
görünür; tamamlanmış analizde "Fiix'e tekrar yaz" düğmesi vardır.

- **Duruşun bulunması** (`Services/FiveWhy/FiveWhyServisi.cs`, saatte bir; 5 Why Analiz ekranında Yöneticiler
  "Fiix'i şimdi tara" ile de çalıştırır): `SureKaynagi = Otomatik` iken iki kaynak birlikte kullanılır:
  (1) Fiix'teki ekipman çevrimdışı kayıtları (`AssetOfflineTracker`, bitiş alanı `dtmOffLineTo`); bitiş boşsa bağlı iş emrinin tamamlanma zamanı
  bitiş sayılır, iş emri tamamlanmadıysa duruş sürüyor kabul edilir; (2) çevrimdışı kaydı olmayan arıza bakım tiplerindeki
  (`ArizaBakimTipleri`) tamamlanmış iş emirlerinin açılış → tamamlanma süresi. `EnAzDurusDakika` (60) dakikayı geçenler alınır;
  aynı iş emrine bağlı birden fazla duruş toplanır. `Offline` yalnız (1), `IsEmri` yalnız (2). İlk taramada son 30 gün.
  `HaricBakimTipleri` (varsayılan Planlı Bakım) analiz açmaz; iş emri süresi `IsEmriSuresiEnFazlaSaat` (72) saati aşarsa duruş
  sayılmaz. Eşik yükseltilince kimsenin çalışmadığı kısa analizler kaldırılır. Elenen kayıtların nedeni tarama mesajında yazar.
- **Kime düşer**: ekipmanın kısmı (Hub adı: Konfeksiyon, Pişirme …) ve iş emrinin bakım tipinden disiplin
  (Mekanik Arıza → Mekanik, Elektronik / Elektrik / Enstrüman / Ölçüm → Elektronik, diğerleri Genel). *Kullanıcı tipleri*
  ekranındaki "5 Why analizi kısımları" sütununda o kısmı seçili tipler görür; tip adında Mekanik ya da Elektronik geçiyorsa
  yalnız kendi disiplinini (Genel olanları her ikisi de) görür. İlk kurulumda: BY → Banbury, Sıcak YM, Konfeksiyon, Pişirme,
  Finitura tipleri kendi kısımlarına bağlanır. Soğuk YM, Termik Santral, AR-GE ve Ek Alanlar hiçbir tipe bağlı değildir:
  bunları yalnız Yöneticiler görür (istenirse bir tipe eklenir). Üst bardaki zil, kişiye düşen açık analiz sayısını gösterir.
- **Ön doldurma** (`FiveWhyOnerici.cs`, yerel): yalnız olgular. Problem tanımı iş emri açıklamasından, yapılan çözüm
  Fiix çözüm ve tamamlama notlarından alınır (boşsa). Neden zinciri otomatik doldurulmaz. Yan panelde aynı makine /
  kısımdaki benzer tamamlanmış analizler (kök neden, kategori, aksiyon kodu, önleyici) gösterilir.
- **Kök neden sınıflandırması**: kategori (6M: Makine, Metot, Malzeme, İnsan, Ölçüm, Çevre), problem / neden / aksiyon kodu.
  Kod kutuları şunları önerir: Fiix'in arıza kodu listeleri (API'den günde bir okunur, `FiixKodServisi`, önbellek
  `App_Data/5-why-analiz/fiix-kodlari.json`; Yönetici "Fiix kodlarını yenile" ile elle de okur), taranan iş emirlerinde görülen
  kodlar ve `FiveWhy:ProblemKodlari / NedenKodlari / AksiyonKodlari`. Fiix sınıf adları doğrulanmadığı için
  `Problem`, `Cause`, `Action` denenir; farklıysa `FiveWhy:ProblemKoduSiniflari / NedenKoduSiniflari / AksiyonKoduSiniflari`
  ile verilir. Sonuç listenin altında yazar. Listede olmayan kod da elle yazılabilir.
  Yeni sütunlar var olan veritabanına açılışta eklenir (`FiveWhySemasi`, veri korunur).
- **Fiix alanları**: iş emrinde bilinen alan adları (`dv_intCauseID`, `dv_intActionID`, `dv_intProblemID`, `strCompletionNotes`,
  çözüm / neden metinleri …) denenir; bu kiracıda okunabilenler ilk taramada bulunup saklanır. Kiracıya özel alan varsa
  `FiveWhy:EkIsEmriAlanlari`'na adı yazılır.
- **Veri**: ayrı SQLite dosyası `App_Data/5-why-analiz/5-why-analiz.db` (Hub SQL Server'da olsa da migration gerekmez).
- **Copilot ile kök neden ve kodları bul (isteğe bağlı)**: 5 Neden'i ekip girer (tamamlamak için en az
  `FiveWhy:EnAzNedenSayisi`, varsayılan 3). En az 2 neden girilince düğme açılır; Copilot Studio'da kurulan şirket
  ajanına Direct Line ile sunucudan bağlanılır (kullanıcıların Microsoft girişi ya da Copilot lisansı gerekmez). Ajan zinciri
  değiştirmez; kök neden, 6M kategorisi, problem / neden / aksiyon kodu (yalnız Hub'ın verdiği listelerden, aşağıya bakın),
  önleyici faaliyet ve zincir uyarıları önerir.
  Kullanıcı "Boş alanlara yaz" ya da "Tümünü yaz" ile forma alır. Kategori ve kodlar yalnız Hub'da tutulur, Fiix'e yazılmaz.
  Ayarlar `FiveWhy:Copilot`; gizli anahtar **user-secrets / ortam değişkeninde** (`FiveWhy__Copilot__Gizli`), asla
  appsettings.json'da değil. Kurulum ve ajan talimatı: [`docs/copilot-ajani.md`](docs/copilot-ajani.md).

## Yeni modül ekleme: Arıza Analizi (`/ariza`)

Modüller BY Olumsuzluk Takip ile aynı düzende eklenir; böylece Hub'ın girişini, yetkilendirmesini, menüsünü ve temasını
kendiliğinden kullanır, ayrı oturum gerekmez.

**1. İş mantığı** Hub projesinin içinde, modül klasöründe (BY Takip ve Hava Kaçak gibi; ayrı proje açılmaz):
`src/BakimHub.Web/Modules/ArizaAnalizi/Core/` (kurallar, varlıklar) ve `.../Infrastructure/` (veri, dış servisler).
Gereken paketler `BakimHub.Web.csproj`'a eklenir; servis kaydı için `services.AddArizaAnalizi(config, contentRoot)` gibi bir
uzantı metodu yazılıp `Program.cs`'ten çağrılır (örnek: `Modules/ByTakip/Infrastructure/ServisKaydi.cs`).

**2. Ekranlar** (`src/BakimHub.Web/Modules/ArizaAnalizi/`):

- `Pages/_Imports.razor` içinde `@layout ArizaLayout` ve `@attribute [Authorize]`.
- Tüm sayfa rotaları `/ariza` ile başlar (`@page "/ariza"`, `@page "/ariza/analiz/{Id:int}"` …).
- Stiller `wwwroot/css/ariza.css` içinde `.ariza-modul` sınıfına kapsanır ve `Components/App.razor`'a eklenir;
  global seçici (`body`, `h1`, `.btn` …) yazmayın, Hub'ın görünümünü bozar.
- Giriş yapan kullanıcı: `AuthenticationStateProvider` / `[CascadingParameter] Task<AuthenticationState>`.

**3. Hub'a bağlama** (tek seferlik, küçük değişiklikler):

- `Program.cs`: `builder.Services.AddArizaAnalizi(builder.Configuration, builder.Environment.ContentRootPath);`
  ve gerekiyorsa açılışta veritabanı hazırlığı.
- `Data/DbSeeder.cs → KnownApplications()`: "Arıza Analizi" kaydında `Url = "/ariza"`,
  `IntegrationType = IntegrationType.HubModule`, `OpenMode = OpenMode.Embedded`.
  Örnek adresli mevcut kayıt açılışta otomatik güncellenir; menüde ve ana sayfada görünür.
- Kullanıcı yetkisi: *Yönetim → Yetkiler* ekranından "Arıza Analizi" atanır.
- Ayarlar `appsettings.json` içinde `"ArizaAnalizi": { … }` bölümünde; gizli değerler user-secrets'ta.

**4. Fiix verisi gerekiyorsa** `FiixService` (`Find`, `FindAllAsync`, `Change`) ve `FiixJson` yardımcılarını
enjekte edip kullanın; Fiix tarih filtreleri `FiixJson.ToFiltreTarihi` ile UTC ISO metin olarak verilmelidir.

## Proje yapısı

```
src/BakimHub.Web
├── Data/                 Entity'ler, DbContext, ilk veri (seed)
├── Services/             Uygulama kataloğu, kullanıcı yönetimi, audit, şifreleme, çalışma alanı durumu
├── Endpoints/            /launch/{id} (uygulama başlatıcı + audit) ve /Account/Logout
├── Components/
│   ├── Layout/           MainLayout (logo, sidebar, sekmeli iframe alanı), tema
│   ├── Pages/            Ana sayfa, uygulama sayfası, Hesap bilgilerim
│   ├── Pages/Admin/      Uygulamalar, Kullanıcılar, Yetkiler, Denetim kayıtları
│   └── Account/          Giriş, erişim yok (statik SSR)
├── Modules/
│   ├── ByTakip/          BY Olumsuzluk Takip: Core/, Infrastructure/ (iş mantığı), Pages/, Shared/ (ekranlar)
│   ├── HavaKacak/        Hava kaçak bildirimi ekranları ve QR formu
│   └── IsEmri/           Fiix iş emri (form, Excel ile toplu, ayarlar)
└── wwwroot/              CSS, JS, yazı tipi, Prometeon logoları (açık/koyu)
```

## Veritabanı tabloları

- **AspNetUsers / AspNetRoles …** – Identity (kullanıcılar, `Admin` / `User` rolleri)
- **Applications** – Ad, URL, ikon, entegrasyon tipi, açılış şekli (iframe / yeni sekme), sıra, aktiflik
- **UserAppMappings** – Kullanıcı ↔ uygulama yetkisi + harici kullanıcı adı + *şifrelenmiş* parola
- **AuditLogs** – Giriş/çıkış, uygulama açılışları, reddedilen erişimler, tüm yönetim işlemleri (IP + tarayıcı)
- **DataProtectionKeys** – Şifreleme anahtarları (sunucu değişse de şifreler çözülebilir)

## Güvenlik notları

- Harici parolalar Data Protection API ile (AES-256-CBC + HMACSHA256) kullanıcıya özel amaçla şifrelenir; hiçbir ekranda geri gösterilmez.
- 5 hatalı denemede hesap 15 dk kilitlenir. Pasif yapılan / rolü değişen kullanıcının açık oturumları en geç 5 dk içinde düşer.
- Her uygulama açılışı `/launch/{id}` üzerinden geçer: yetki burada tekrar kontrol edilir ve audit'e yazılır. Faz 3'te kısa ömürlü, tek kullanımlık token üretimi de burada yapılacak.
- Hub HTTPS üzerinden çalıştığı için gömülü (iframe) açılan alt uygulamalar da **HTTPS** olmalı; aksi halde tarayıcı karışık içerik olarak engeller.
- Fiix gibi `X-Frame-Options` gönderen sistemler iframe'de açılmaz → bu uygulamalarda *Açılış şekli: Yeni sekmede* seçin.
