# IdleCare Desktop

Windows masaüstü bakım uygulamasının C# / .NET 10 / WPF sürümü. Eski IdleCare `ayarlar.json` ayarları ilk açılışta korunarak yeni kullanıcı verisi klasörüne taşınır. 4.10.1 sürümünde **Genel → Tepsi simgesi** bölümünde dört görünüm bulunur. Mavi karo varsayılandır.

## Bakım tercihleri ve sonuçları

**Sistem ve Güncellemeler → Windows gizliliği** bölümünde DiagTrack hizmetinin başlatma türünü ve çalışma durumunu kontrol edebilirsiniz. Windows'un tanılama, reklam ve öneri ayarlarına giden bağlantılar ilgili ayarlar sayfasını açar.

- **DiagTrack’i kapat** tüm bilgisayarı etkiler ve yönetici izni gerektirir. Tanılama ve bazı bağlı özellikler etkilenebilir. Bu işlem Windows'un tüm veri aktarımını durdurmaz.
- **Önceki ayarı geri yükle** yalnızca IdleCare'in kaydettiği başlatma türünü ve çalışma durumunu geri getirir. Önceden devre dışı olan veya algılanan bir tanılama ilkesi tarafından yönetilen hizmete müdahale edilmez.
- Bu işlemler bakım ve otomatik izleme dışında, kullanıcı onayıyla yapılır. Geri almak isterseniz IdleCare'i kaldırmadan önce aynı bölümden önceki ayarı geri yükleyin.

**Sistem ve Güncellemeler → Oyun ve kayıt** bölümündeki iki kapatma seçeneği varsayılan olarak işaretsizdir. Seçenekleri kaydettiğinizde değişiklikler geçerli Windows hesabına uygulanır. Windows Oyun Modu ayrı yönetilir.

- **Arka planda oyun videosu kaydını kapat** yalnızca son anların otomatik kaydını kapatır. Elle kayıt ayarını değiştirmez.
- **Xbox Game Bar’ı devre dışı bırak** kumandayla açmayı ve Game Bar üzerinden kayıt almayı kapatır. Uygulama yüklü kalır. Bazı Windows sürümlerinde Win + G ile açılabilir.
- Bir seçeneğin işaretini kaldırıp kaydettiğinizde IdleCare, değiştirdiği Windows değerlerini geri yükler. Sonradan Windows üzerinden yaptığınız değişiklikleri korur. Önceki değerler kullanıcı hesabında saklanır.

- **RAM temizliği** isteğe bağlıdır. Çalışma kümeleri, sistem dosya önbelleği, değiştirilmiş dosyalar, iki bekleme listesi seçeneği, değiştirilmiş sayfalar, kayıt defteri ve bellek sayfası birleştirme işlemleri ayrı seçilir. Desteklenmeyen sistem işlemleri raporlanır. Bu işlemler performans artışı garantisi vermez.
- **Tarayıcı önbelleği** yalnızca kapalı tarayıcılarda temizlenir. Oturum izleri bulunan veya doğrulanamayan profiller atlanır. Firefox ve Opera için yerel klasör ile gezici profil birlikte denetlenir.
- **Windows bildirimleri** kurulumun Başlat menüsüne kaydettiği IdleCare.Desktop kimliğini kullanır.
- **Grafik ve Gezgin önbellekleri** için Windows silme izni verirse dosya son kullanım bittiğinde silinir. İzleme açıkken IdleCare kilitli NVIDIA DXCache, EBWebView ShaderCache ve Gezgin küçük resim önbelleği dosyalarını silmeyi en fazla 24 saat boyunca yeniden dener. Yalnızca bekleyen kayıtlar denetlenir. Dosya değişirse veya ilgili temizlik ayarı kapatılırsa istek geçersiz olur. Bekleyen dosyalar silinen boyuta dahil edilmez.

- **WinGet güncellemelerinde** IdleCare yalnızca paket kimliğiyle eşleştirilmiş işlem adlarına kapatma isteği gönderir. Açık uygulama kesin olarak eşleştirilemiyorsa onu elle kapatıp tekrar deneyin. Korumalı uygulamalar için IdleCare kapatma isteği göndermez.
- **Temizlik Geçmişi** son 30 günün tamamlanan bakım sayısına yalnızca normal veya uyarılarla tamamlanan bakımları ekler. Disk değişimi ve süre ölçümleri, yarıda kalan oturumlarda yapılan işlemleri de kapsar.

- **Akıllı önbellek temizliği** varsayılan olarak açıktır. En az 10 MiB temizlenen bir önbellek, art arda iki ölçümde 48 saat içinde önceki boyutunun en az %75’ine dönerse otomatik temizliği yedi gün ertelenir. Elle bakım ve dosya kilidi korumaları normal şekilde çalışır. Klasör kimlikleri yerel olarak özetlenir. Ek bir arka plan taraması yapılmaz.
- **Bu sürümü atla** seçimi uygulama kimliği, kaynak ve hedef sürümle sınırlıdır. **Atlamaları Kaydet** kurulum başlatmadan tercihleri kaydeder. Geri almak için işareti kaldırıp yeniden kaydedin. Hedef sürüm bilinmiyorsa bu seçenek kapalıdır.
- **Silinen boyut** kaldırılan dosyaların toplamıdır. **Net değişim** bakımın etkin olduğu süre boyunca yerel sabit disklerdeki boş alan farkıdır. Güncellemeler ve eş zamanlı çalışan diğer programlar bu farkı etkiler. Diskler eşleşmiyorsa veya eski kayıtta ölçüm yoksa çizgi gösterilir.

## Derleme

Derleme için Windows ve .NET 10 SDK gerekir. Aşağıdaki tüm komutları depo kökünde çalıştırın.

```powershell
dotnet build .\IdleCare.Desktop\IdleCare.Desktop.csproj -c Release
```

Çalışma ortamını içeren tek dosyalı Windows x64 paketi için şu komutu kullanın.

```powershell
dotnet publish .\IdleCare.Desktop\IdleCare.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ..\outputs\IdleCare-4.10.1-current
```

### Kurulum paketini oluşturma

Kurulum sihirbazı, Windows 10 1809 ve sonrasında WinGet eksikse **Uygulama güncellemeleri için WinGet’i kur** seçeneğini gösterir. Bu seçenek varsayılan olarak kapalıdır. Sessiz kurulumda WinGet adımı çalışmaz.

Seçildiğinde kurulum önce mevcut Microsoft Uygulama Yükleyicisi paketini kullanıcı hesabına kaydetmeyi dener. Gerekirse [Microsoft’un paketini](https://aka.ms/getwinget) indirir, imzayı ve paket kimliğini kontrol eder. İndirmeyi iptal etmek veya WinGet’in kurulamaması IdleCare kurulumunu engellemez.

Kurulum paketini doğrudan oluşturmak için PowerShell ve Inno Setup 6 gerekir. Bu adım uygulamayı da derler. Kurulum dosyası deponun bir üst dizininde `outputs\IdleCare-4.10.1-current\IdleCare-4.10.1-Setup.exe` konumuna yazılır.

~~~powershell
$payload = '..\outputs\IdleCare-4.10.1-current'
dotnet publish .\IdleCare.Desktop\IdleCare.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:DebugType=None -o $payload
if ($LASTEXITCODE -ne 0) { throw "Derleme başarısız." }
Copy-Item -LiteralPath .\README.txt, .\History.txt -Destination $payload -Force
$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (!$iscc) { $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" }
& $iscc .\IdleCare.Installer\IdleCareSetup.iss
if ($LASTEXITCODE -ne 0) { throw "Kurulum paketi oluşturulamadı." }
.\IdleCare.Installer\New-UpdateManifest.ps1 -Installer "$payload\IdleCare-4.10.1-Setup.exe"
~~~

ISCC.exe komutu bulunamazsa Inno Setup derleyicisinin tam yolunu kullanın.

Kararlı sürümü yayımlarken kurulum dosyasıyla birlikte aynı klasördeki `IdleCare-update.json` dosyasını da GitHub sürümüne ekleyin. Kurulum dosyası imzalanırsa veya yeniden derlenirse bu dosyayı son kurulum paketinden tekrar üretin. GitHub API istek sınırına ulaşıldığında IdleCare sürüm bilgilerini bu dosyadan okur. Her iki yolda da aynı dosya adı, indirme adresi, boyut ve SHA-256 denetimleri uygulanır.

## Windows 10 ve 11 x64 uyumluluğu

Derleme için .NET 10 SDK gerekir. Tek dosyalı x64 dağıtımına çalışma ortamı dahildir. WinGet veya Store aracı her Windows sürümünde kurulu olmayabilir. Bir aracın eksik olması diğer kaynakları engellemez.

Uyumluluk kontrollerini depo kökünden çalıştırın. Testler geçici dosyalar ve örnek güncelleme verileri kullanır. Gerçek bakım veya paket kurulumu başlatılmaz.

```powershell
dotnet run -c Release --project .\IdleCare.CompatibilityTests\IdleCare.CompatibilityTests.csproj
```

## Kaynak dosyaların düzeni

`MainWindow.xaml` arayüzün görünümünü tanımlar. `MainWindow.xaml.cs` pencerenin alanlarını kurar ve açılış sırasını yönetir. Pencereye ait diğer kodlar görevlerine göre `MainWindow.*.cs` dosyalarına ayrılmıştır:

| Dosya | Görevi |
| --- | --- |
| `MainWindow.Settings.cs` | Ayarlar ekranını kurar, dil ve arayüz metinlerini uygular. |
| `MainWindow.SettingsActions.cs` | Ayarları okur, doğrular, kaydeder ve varsayılana döndürür. |
| `MainWindow.Monitoring.cs` | İzleme görünümünü ve arka plan izleme görevini yönetir. |
| `MainWindow.Applications.cs` | Güncelleme önizlemesini, sürüm tercihlerini, seçili paketleri ve yeniden denemeyi yönetir. |
| `MainWindow.Updates.cs` | IdleCare sürüm denetimini ve doğrulanan kurulum paketinin açılmasını yönetir. |
| `CachePolicy.cs` | Hızla yeniden dolan önbelleklerin otomatik temizlikte ertelenmesine karar verir. |
| `VersionSkips.cs` | Atlanan sürümleri paket kimliği ve kaynakla eşleştirir. |
| `DiskSpaceSnapshot.cs` | Bakım başında ve sonunda aynı disklerin boş alanını karşılaştırır. |
| `MainWindow.Maintenance.cs` | Bakımı başlatır, ilerlemeyi gösterir ve iptali yönetir. |
| `MainWindow.Tools.cs` | Tamir, Defender taraması, kısayol ve rapor araçlarını içerir. |
| `WingetTableParser.cs` | WinGet tablolarını sabit sütun genişliklerine güvenmeden okur, güncelleme satırlarını paket kimliği ve sürüm biçimine göre doğrular. |
| `MaintenanceService.cs` | Bakım işlerini çakışmadan çalıştırır ve temizlik motoruna yönlendirir. |

Diğer servisler, izleme ve bakım işlerini arayüzden bağımsız tutar. Arayüz davranışı değiştirilecekse ilgili `MainWindow.*.cs` dosyasına bak; bakım veya izleme motoru değiştirilecekse ona ait servis dosyasına bak.

## Arayüz ve ayarlar

- Ayarlar `%LOCALAPPDATA%\IdleCare\settings.json` dosyasında saklanır. Eski masaüstü klasöründeki bakım kayıtları `%LOCALAPPDATA%\IdleCare\temizle geçmişi` klasörüne taşınır. Masaüstü klasörü yalnızca boş kaldığında kaldırılır.
- Temizlik geçmişi ve günlükler `%LOCALAPPDATA%\IdleCare\temizle geçmişi` altında tutulur. En fazla 500 bakım kaydı saklanır. Temizlik Geçmişi sekmesinde en son 200 kayıt listelenir. Son 30 günün özeti saklanan kayıtların tamamını dikkate alır.
- Ayarlar JSON biçimi bozuksa dosya `.corrupt-...bak` adıyla korunur ve kullanıcı bilgilendirilir; dosya okunamıyorsa üzerine yazma engellenir.
- Dil seçenekleri Türkçe, tek İngilizce ve Rusçadır.
- Düşük pil koruması otomatik bakımı ayarlanabilir pil düzeyine kadar erteler. Tam bakım elle başlatılırsa pil uyarısı gösterilir.
- İzleme sekmesi bakım kontrollerini, ilerleme bilgisini ve rapor düğmesini içerir. Bakım kısayolu Genel sekmesinden oluşturulur. Bellek testi, sistem onarımı ve Defender taraması Tanılama ve Onarım sekmesinden açılır.
- İzleme çubukları konsol yazı tipiyle uyumlu ASCII karakterleri kullanır; satır yüksekliği taşmayı önleyecek şekilde sabitlenmiştir.
- Pencere ve Windows `.exe` dosyası yalnızca bilgisayar çiziminden oluşan IdleCare simgesini kullanır.
- Bakım sürerken İzleme sekmesindeki kalan süre 2 saniyede bir yeniden hesaplanır. Windows Update indirme ve kurulum yüzdeleri ayrı değerlendirilir. WinGet için paket ilerlemesi, Microsoft Store için doğrulanan paketler ve önceki süreler kullanılır.
- Yüzde bildirmeyen bir adım için en az iki geçerli süre ölçümü gerekir. Yüzde 30 saniye boyunca ilerlemezse veya tahmin aşılırsa süre belirsiz gösterilir. İşlem devam eder. Sıfır yalnızca bakım motoru başarı bildirdiğinde gösterilir.
- Duraklatılan bakımda bekleme süresi ölçüme katılmaz. İzleme ekranı yalnızca kalan adımları çalıştırılacakları sırayla hesaba katar.
- Arka plan izleyicisi beklerken Windows'un iş parçacığı havuzunu ve desteklenen sistemlerde enerji tasarrufu önceliğini kullanır. Bakım öncesinde tüm ayarları yeniden okur ve normal önceliğine döner.
- Otomatik izleme etkinse izleyici Windows oturumu açıldığında başlar. Pille çalışırken de izleme devam eder. Otomatik bakımın pilde ertelenmesini ve pil eşiğini **Genel** sekmesinden ayarlayabilirsiniz. Windows’un 72 saatlik görev sınırı izleyiciye uygulanmaz.
- Bakım veya bekleyen yeniden başlatma sırasında önce İzleme sekmesindeki iptal düğmesini kullanın. İşlem sonlanınca otomatik izlemeyi durdurabilirsiniz.
- Otomatik bakımda adım süreleri bellekte izlenir. Canlı ilerleme `durum.json` dosyasına yazılır. `state.json` ilk bildirimde, adım veya özet değişince ve bakım bittiğinde güncellenir.
- Ayar değişiklikleri, erteleme, uykudan dönüş ve zamanlama izleyiciyi uyandırır. Pil değişiklikleri yalnızca pil koşulu bakım kararını etkileyebildiğinde değerlendirilir. Uzun bekleyişlerde her 30 dakikada dosya tarihleri kontrol edilir. Dosya bildirimleri kullanılamıyorsa dakikada bir yeniden denetlenir.
- Bakım ve uygulama güncelleme tamamlanma bildirimleri bilinen oyunlardan biri öndeyse veya bir uygulama tam ekranı kaplıyorsa ertelenir; oyun/uygulama kapandıktan sonra gösterilir.
- Tamir aracı DISM sağlık kontrolü ve onarımı, SFC sistem dosyası taraması, Windows’un kurulu olduğu sürücüde çevrimiçi disk denetimi, eski bileşen temizliği ve DNS önbelleği yenilemesini sıralı çalıştırır. Pencere kapanmadan dil değişikliği uygulanır; bir hata olursa dil seçimi geri alınır.
- Otomatik izleme Windows oturum açılışında yönetici yetkili bir görev olarak çalışır. Görevi eklerken Windows UAC onayı gerekir; tek dosyalı uygulama `Program Files\IdleCare` altına kopyalanır ve görev bu kopyadan başlar. El ile bakım yönetici izni gerektirirse UAC onayı alınır ve bakım görünmeyen yardımcı işlemde sürerken IdleCare ana penceresi açık kalır; ilerleme ve iptal ana pencereden izlenir.
- İzleme durumu ve günlükler diğer IdleCare parçalarıyla ortak durum klasörüne yazılır. Bakım aralığı ve boşta kalma süresi dolduğunda işlemci ve ağ yükü ölçülür. Bekleme durumu değişmedikçe durum dosyası yeniden yazılmaz. Hareketsizlik süresi doğrudan Windows'tan alınır.
- Arka plan görevi pencere kaynaklarını yüklemeden başlar. Bakım için gerekirse bildirim ve onay pencerelerini yöneten iş parçacığı devreye girer.
- İzleme günlüğü yaklaşık 1 MiB seviyesinde yenilenir ve önceki günlük de tutulur. Temizlik geçmişi bundan bağımsızdır.

Kurulu uygulamayı güncellemek için bakımın ve bekleyen yeniden başlatmanın tamamlanmasını bekleyin. **Genel → IdleCare Güncellemelerini Denetle** seçeneğini kullanın veya yeni sürümün kurulum dosyasını çalıştırın.
## Bakım kapsamı

Temizlik seçenekleri geçici dosyaları, tarayıcı önbelleklerini/geçmişini/oturum kurtarma verilerini, küçük resim ve shader önbelleklerini, uygulama günlüklerini, eski Windows bakım günlüklerini, Son Kullanılanlar listesini ve panoyu kapsar. DNS, Store ve Teslim İyileştirme önbellekleri ayrı ayarlardan yönetilir. Eski İndirilenler öğeleri ayara göre Geri Dönüşüm Kutusu'na taşınır veya kalıcı silinir; kutudaki belirlenen yaştan eski öğeler temizlenebilir.

Windows Update ve sürücüler Windows Update Agent üzerinden denetlenir; uygulama güncellemeleri WinGet, Microsoft Store ve kuruluysa Epic Games Launcher Preview kaynaklarını ayrı ayrı denetler. Güncelleme başlamadan önce seçili paket ve sürümler önizlenebilir. İşlem sonrasında her uygulamanın sonucu gösterilir, başarısız işlemler tekrar denenebilir. Son denemeler yerel güncelleme geçmişine kaydedilir. Tanınan geçici ağ/kaynak ve Windows Installer meşgul hatalarında WinGet en fazla iki ek deneme yapar; zaman aşımı ve kullanıcı müdahalesi gereken hatalar tekrarlanmaz. Hata sonuçları yönetici izni, uygulama kilidi, yeniden başlatma, kaynak onayı ve imza denetimi gibi olası nedenleri ve çözüm adımlarını gösterir. Sistem sürücüsünde 10 GB'dan az alan varsa uyarı gösterilir; bu uyarı güncellemeyi engellemez. Güncelleme önizlemesinde paket kimliği, kurulu sürüm ve hedef sürüm gösterilir. Dışlama listesi, Microsoft/Store seçeneği, bilinmeyen sürümler, zaman aşımı, korunan uygulamalar, kapanan uygulamayı yeniden açma ve zorla kapatma ayarları uygulanır. Zorla kapatma yalnızca IdleCare'in paket kimliğine bağlı bilinen süreç eşleşmelerinde kullanılır.

Tam bakımda Microsoft Defender tanımları güncellenir ve hızlı tarama başlatılır. Ayarlara bağlı olarak sistem olay günlüğünü tarama, kullanılmayan uygulamaları inceleme, haftalık DISM bileşen bakımı ve Windows Oyun Modu ayarını uygulama adımları da çalışır. Güvenli yeniden başlatma etkinse ve güncelleme gerektiriyorsa iptal edilebilir bir geri sayım başlar. Otomatik bakım boşta kalma süresini, işlemci yükünü, ağ trafiğini, pil düzeyini ve iki bakım arasındaki süreyi denetler.

## Yönetici ve geri alma bilgisi

Yeni bir tam bakımda IdleCare önce Windows sürücüsünde gerekirse Sistem Koruması’nı açmayı dener. Ardından geri yükleme noktası oluşturur ve Windows’un noktayı bildirmesini bekler. Doğrulama başarısız olursa temizlik başlamadan bakım durur. Geri yükleme noktası oluşturma sıklığı yalnızca bu işlem için değiştirilir ve önceki ayara döndürülür.

IdleCare oluşturduğu noktanın sıra numarasını ve benzersiz açıklamasını kaydeder. Her iki bilginin de eşleştiği noktaların en yeni beşini saklar. Elle oluşturulan veya kaydı bulunmayan noktalara dokunmaz.

`ResetBase` eski Windows güncellemelerinin kaldırılmasını engeller. El ile bakımda bu işlem ayrıca onaylanır; haftalık ağır bakım etkinse ayara göre otomatik çalışabilir. Uygulama güncellemelerinde açık uygulama kapatma ve `ZorlaKapat` da kaydedilmemiş çalışmayı kaybettirebilir.

`OlculuAgKontrolu` Windows bağlantı maliyeti, dolaşım ve arka plan veri kısıtlamasını denetler; `EkOlculuAglar` listedeki etkin profil adlarını ayrıca engeller. Windows bu bilgiyi okuyamazsa indirme adımları veri koruması için durdurulur.

## Bakım tercihleri

- Temizlik sekmesindeki geçici dosya seçeneği, çökme raporlarını da yönetir. Eski Windows günlükleri bağımsız olarak ayarlanır. Dosya yaşını hesaplarken oluşturulma ve son değişiklik tarihlerinden daha yeni olan kullanılır.
- Uygulamalar sekmesindeki Gelişmiş seçenekler bölümünde güncellenmeyecek paketlerin kimlikleri noktalı virgülle ayrılır. Güncelleme sırasında kapatılmayacak uygulamalar için ikinci bir liste vardır.
- Temizlik geçmişinde uygulama güncellemelerinin özeti yer alır. Her paket ve kaynak için son deneme sayılır. Windows'un yeniden başlatılmasını bekleyen paketler başarı oranına eklenmez.

## Tanılama ve önizleme

- **Tanılama ve Onarım → Sistemi Geri Yükle** düğmesi Windows’un geri yükleme sihirbazını açar. Noktayı seçip işlemi Windows’ta onaylayana kadar geri yükleme başlamaz. Onaylamadan önce çalışmalarınızı kaydedin. **Sistem Koruması’nı Aç** düğmesiyle koruma ayarlarını ve ayrılan alanı kontrol edebilirsiniz.
- Elle başlatılan tam bakım öncesinde temizlik adayları, tahmini boyutlar ve geri döndürülemez işlemler gösterilir. Tahminler kullanımda olan veya erişilemeyen dosyalar nedeniyle değişebilir; güncelleme indirmeleri ve geri yükleme noktası alanı önceden hesaplanamaz.
- Tanılama ve Onarım sekmesi sürücü sağlığı ve pil kapasitesi ölçümlerini gösterir.
- Uygulamalar sekmesindeki başlangıç yöneticisi kullanıcıya ait Run/RunOnce ve Başlangıç klasörü girdilerini açıp kapatabilir. Tüm kullanıcılar için kayıtlı başlangıç öğeleri salt okunur gösterilir; Windows Başlangıç Ayarları bağlantısı işletim sisteminin etki ölçümünü açar.
- Güncelleme önizlemesinde seçili paket için WinGet’ten yayıncı, kaynak ve kurulum bilgilerini isteyebilirsiniz. **Tanılama ve Onarım → İnternet ve WinGet Kaynaklarını Sına** düğmesi, WinGet kaynaklarının kataloglarına erişimi denetler. Bu kontroller güncelleme yüklemez.
