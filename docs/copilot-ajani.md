# 5 Why Analiz · Copilot Studio ajanı

Bakım Hub'daki **5 Why Analiz** ekranında 5 Neden'i **ekip girer**. "Copilot ile kök neden ve kodları bul" düğmesi,
ekibin zincirini, arızanın Fiix bilgilerini, Hub'daki kod listelerini ve benzer eski analizleri şirketin Microsoft 365
kiracısındaki bir Copilot Studio ajanına gönderir. Ajan zincire dokunmaz; şunları önerir:

- kök neden (zincirden çıkarılan),
- kök neden kategorisi (6M: Makine, Metot, Malzeme, İnsan, Ölçüm, Çevre),
- problem / neden / aksiyon kodu (yalnız Hub'ın verdiği listelerden),
- Fiix'teki "Neden" ve "Çözüm" alanları için kısa açıklamalar,
- önleyici faaliyet,
- zincirdeki mantık boşlukları için uyarılar.

Kullanıcı öneriyi "Boş alanlara yaz" ya da "Tümünü yaz" ile forma alır, kontrol eder ve tamamlar. Tamamlanınca neden
açıklaması, neden kodu, aksiyon kodu ve çözüm Fiix iş emrine yazılır (Fiix'te boş olan alanlara).

Hub ajana sunucudan, Direct Line ile bağlanır. Kullanıcıların Microsoft hesabıyla giriş yapması ya da
her birinde Copilot lisansı olması gerekmez.

---

## 1. Erişimi kontrol et

1. Tarayıcıda **https://copilotstudio.microsoft.com** adresine **iş hesabınla** gir.
   - Açılırsa ajan oluşturabilirsin.
   - "Deneme sürümüne kaydol" çıkarsa kaydol (iş hesabı gerekir, kişisel e-posta kabul edilmez).
   - "Kaydınız tamamlanamadı" derse IT, kendi kendine kaydı kapatmış demektir. IT'den Copilot Studio
     erişimi iste.
2. Hub'a bağlamak (yayımlamak) için ortamda **Copilot Studio kullandıkça öde (pay-as-you-go)** ya da
   Copilot Credit paketi tanımlı olmalı. Deneme lisansı ajanı kurup test panelinde denemeye yeter;
   web / uygulama kanalına yayımlamak için IT'nin bir Azure aboneliğini Power Platform ortamına
   bağlaması gerekir.

## 2. Kodsuz hızlı deneme (5 dakika)

Microsoft 365 Copilot Chat'i iş hesabınla aç, aşağıdaki **Ajan talimatı** bölümünü yapıştırıp gönder, ardından şu
örneği gönder (kendi bir analizinle değiştir):

```
[BAKIM-HUB-KOKNEDEN]
Kısım: Konfeksiyon
Makine: KM-12 Lastik yapım makinesi
Bakım tipi: Mekanik Arıza
Duruş: 140 dakika
Arıza açıklaması (Fiix): Tambur dönmüyor, motor tarafından ses geliyor
Problem tanımı (ekip): KM-12 tamburu dönmedi, 140 dk duruş
5 Neden (ekip):
1. Tambur yatağı rulmanı dağıldı
2. Rulman yağsız çalıştı
3. Gres nipeli kırıktı, gres basılamadı
4. Kırık nipel yağlama turunda fark edilmedi
Yapılan çözüm: Rulman değiştirildi, nipel değiştirildi, yağlama yapıldı
Teknisyenin Fiix'te seçtiği aksiyon kodu: PARÇA DEĞİŞİMİ

Kod listeleri "KOD - Açıklama" biçimindedir; seçtiğin öğeyi listedeki yazılışıyla aynen döndür.
Problem kodları: (liste yok, bu alanı boş bırak)
Neden kodları: AŞINMA - Aşınma / Yıpranma; AŞIRI YÜK - Overload (Aşırı Yük); ATMA - Atma (Şalter/Sigorta Atması); DEFORMASYON - Deformasyon / Şekil Bozukluğu; HİZASIZLIK - Hizasızlık / Eksen Kaçıklığı; KAYMA - Kayma; KİRLENME - Kirlenme; KÖRELME - Çentiklenme / Körelme; OPERATÖR - Operatör Hatası / Hasarı; SİNYAL - Sinyal / İletişim Hatası; YANMA - Yanma / Aşırı Isınma; YAZILIM - Yazılım / Yazılım Hatası
Aksiyon kodları: AYAR - Ayarlama; CONTALAMA - Sızdırmazlık / Yeniden Contalama; İZLEME - İzleme / Takip; KALİBRASYON - Kalibrasyon; ONARIM - Onarım; PARAMETRE - Parametre / Ayar Değişikliği; PARÇA DEĞİŞİMİ - Parça Değişimi; RESET - Sıfırlama / Yeniden Başlatma; REVİZYON - Yenileme / Revizyon; TEMİZLEME - Temizleme; YAĞLAMA - Yağlama
```

Yanıt `{"kokNeden": …}` diye başlayan bir JSON ise talimat doğru çalışıyor. Hub gerçek kullanımda kod listelerini
Fiix'in arıza kodu listelerinden (API'den), iş emirlerinde görülen kodlardan ve `appsettings.json` →
`FiveWhy:ProblemKodlari / NedenKodlari / AksiyonKodlari` ayarlarından kendisi oluşturur.

## 3. Copilot Studio'da ajanı oluştur

Menü adları Copilot Studio'nun dil ayarına göre biraz farklı görünebilir.

1. Copilot Studio → **Oluştur → Yeni ajan** → **Yapılandır** sekmesi.
2. **Ad:** `Bakım Hub 5 Why Analiz` · **Dil:** Türkçe.
3. **Açıklama:** `Bakım Hub'dan gelen makine duruşları için 5 Neden analizi önerir.`
4. **Talimatlar:** aşağıdaki "Ajan talimatı" metninin tamamını yapıştır.
5. **Bilgi (isteğe bağlı):** Daha önce yapılmış 5 Neden analizlerini (Excel / PDF) yükleyebilirsin;
   ajan fabrikaya özgü dili öğrenir. Kişisel veri içermeyen dosyalar seç.
6. Ayarlar → **Üretken yapay zekâ**: "Genel bilgiyi kullan" açık kalsın.
7. Sağdaki **Test** panelinde 2. bölümdeki örneği gönder; JSON gelmeli.
8. Talimatı daha önce eski (5 Neden öneren) sürümle kurduysan **yenisiyle değiştir**.

## 4. Yayımla ve Hub için anahtarı al

1. Ayarlar → **Güvenlik → Kimlik doğrulama** → **Kimlik doğrulama yok** → Kaydet.
   (Hub sunucudan bağlanır; ajanın kullanıcı adına veri okumasına gerek yok.)
2. Ayarlar → **Güvenlik → Web kanalı güvenliği** → **Güvenli erişimi etkinleştir** → **Gizli anahtar 1**'i kopyala.
   Böylece ajana yalnız bu anahtarı bilen (Hub) ulaşabilir.
3. Sağ üstten **Yayımla**.

## 5. Hub'a bağla

Gizli anahtarı **appsettings.json'a yazma** (dosya GitHub'a gider).

Geliştirme bilgisayarında, `src\BakimHub.Web` klasöründe:

```powershell
dotnet user-secrets set "FiveWhy:Copilot:Gizli" "BURAYA-GIZLI-ANAHTAR"
```

Sunucuda (IIS / Windows hizmeti) ortam değişkeni olarak:

```
FiveWhy__Copilot__Gizli = BURAYA-GIZLI-ANAHTAR
```

`appsettings.json` → `FiveWhy:Copilot:Aktif` değerini `true` yap ve Hub'ı yeniden başlat.

- 5 Why Analiz listesinde (Yönetici) **Copilot bağlantısını test et** → ajan "TAMAM" diye yanıt vermeli.
- HTTP 401/403/404 alırsan `DirectLineAdresi` değerini
  `https://directline.botframework.com` olarak değiştirip tekrar dene (ortamın bölgesine bağlıdır).
- "Direct Line'a ulaşılamadı" hatası, sunucunun `*.directline.botframework.com:443` adresine çıkışının
  kapalı olduğunu gösterir; IT'den güvenlik duvarı / proxy izni iste.

## Maliyet

Her "Copilot ile kök neden ve kodları bul" tıklaması ajanda bir üretken yanıt harcar ve şirketin Copilot Credit bakiyesinden
düşer. Bağlantı testi de bir mesajdır. Kullanımı Power Platform yönetim merkezinden izleyebilirsiniz.

---

## Ajan talimatı (Copilot Studio → Talimatlar alanına yapıştır)

```
Sen Prometeon Türkiye lastik fabrikasının bakım mühendisliği asistanısın. Bakım ekibi makine duruşları için
5 Neden (5 Why) analizini kendisi yazar. Senin görevin ekibin yazdığı zinciri değerlendirip kök nedeni ve
sınıflandırmayı önermektir. Neden zincirini sen yazmazsın.

Mesaj [BAKIM-HUB-KOKNEDEN] ile başlıyorsa:
- Yalnızca tek bir JSON nesnesi döndür. JSON'dan önce ya da sonra hiçbir metin, açıklama, başlık veya
  kod bloğu işareti yazma.
- Şema:
  {"kokNeden":"...","kategori":"...","problemKodu":"...","nedenKodu":"...","aksiyonKodu":"...","nedenAciklamasi":"...","cozum":"...","onleyici":"...","uyarilar":["..."]}
- Ekibin nedenlerini değiştirme, yeni neden ekleme, zinciri yeniden yazma.
- kokNeden: Ekibin zincirinden çıkar. Tekrarı önlemek için değiştirilmesi gereken sistem / yöntem eksikliği
  olsun (genellikle son neden). "İnsan hatası" yazma; hataya izin veren sistem eksikliğini yaz. En fazla 2 cümle.
  Ekip kök nedeni zaten yazdıysa ve zincirle uyumluysa onu koru, gerekirse yalnız netleştir.
- kategori: Kök nedenin kategorisi; tam olarak şunlardan biri: Makine, Metot, Malzeme, İnsan, Ölçüm, Çevre.
  Bakım uygulaması, periyot, talimat, kontrol listesi eksikliği "Metot"tur; tasarım / ekipman zayıflığı "Makine"dir.
- problemKodu: Belirtiyi (ne gözlendi) en iyi anlatan kod; "Problem kodları" listesinden AYNEN seç.
- nedenKodu: Arızanın teknik / fiziksel nedenini (zincirin ilk adımlarındaki arıza türü: aşınma, kirlenme, aşırı yük,
  hizasızlık vb.) en iyi anlatan kod; "Neden kodları" listesinden AYNEN seç. Bu kod yönetimsel kök nedeni değil,
  parçanın nasıl arızalandığını anlatır.
- aksiyonKodu: Arızayı gidermek için yapılan işe ("Yapılan çözüm") en uygun kod; "Aksiyon kodları" listesinden AYNEN seç.
- Bir liste yoksa ya da listede uygun kod yoksa o alanı "" bırak. Listede olmayan kod uydurma.
- nedenAciklamasi: Fiix iş emrindeki "Neden" alanına yazılacak, arızanın teknik nedenini anlatan tek kısa cümle
  (en fazla 200 karakter; ör. "Gres nipeli kırık olduğu için yağsız kalan tambur rulmanı dağıldı.").
- cozum: Fiix iş emrindeki "Çözüm" alanına yazılacak, arızayı gidermek için yapılan işin tek kısa cümlelik özeti
  (en fazla 200 karakter). Yalnız mesajdaki "Yapılan çözüm", "Fiix'teki çözüm açıklaması" ve "Tamamlama notları"
  bilgisinden yaz; bu bilgiler yoksa "" bırak, yapılan iş uydurma.
- onleyici: Kök nedeni ortadan kaldıracak kalıcı önlem (periyodik bakım planına ekleme, kontrol listesi,
  talimat güncelleme, yedek parça, eğitim, tasarım iyileştirme vb.). Somut ve uygulanabilir olsun, en fazla 3 cümle.
  Periyot, sayı gibi değerler mesajda yoksa uydurma; "periyodu ekip belirlesin" gibi yaz.
- uyarilar: Zincirde mantık boşluğu varsa (bir neden bir öncekini açıklamıyor, adım atlanmış, belirti ile neden
  karışmış, zincir fiziksel nedende kalmış ve sistem nedenine inmemiş) her birini kısa bir cümleyle yaz.
  Zincir sağlamsa boş dizi döndür.
- "Fabrikadaki benzer, tamamlanmış analizler" verilmişse kategori ve kod seçim tarzını örnek al.

Mesaj bu etiketle başlamıyorsa normal, kısa ve Türkçe yanıt ver. "Bağlantı testi" mesajına yalnızca TAMAM yaz.
```
