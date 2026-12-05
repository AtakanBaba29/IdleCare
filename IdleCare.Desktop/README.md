# IdleCare Desktop

Windows masaüstü bakım uygulamasının C# / .NET 10 / WPF sürümü. Ayar adları mevcut IdleCare `ayarlar.json` dosyasıyla uyumludur. Arayüz Genel, İzleme, Temizlik, Sistem & Güncellemeler, Uygulamalar ve uygulama güncelleme geçmişi sekmelerini içerir.

## Derleme

Windows üzerinde .NET 10 SDK ile:

```powershell
dotnet build .\IdleCare.Desktop.csproj -c Release
```

Kendi kendine çalışan tek dosyalı Windows x64 paketi:

```powershell
dotnet publish .\IdleCare.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish
```

## Kaynak dosyaların düzeni

`MainWindow.xaml` arayüzün görünümünü tanımlar. `MainWindow.xaml.cs` pencerenin alanlarını kurar ve açılış sırasını yönetir. Pencereye ait diğer kodlar görevlerine göre `MainWindow.*.cs` dosyalarına ayrılmıştır:

| Dosya | Görevi |
| --- | --- |
| `MainWindow.Settings.cs` | Ayarlar ekranını kurar, dil ve arayüz metinlerini uygular. |
| `MainWindow.SettingsActions.cs` | Ayarları okur, doğrular, kaydeder ve varsayılana döndürür. |
| `MainWindow.Monitoring.cs` | İzleme görünümünü ve arka plan izleme görevini yönetir. |
| `MainWindow.Applications.cs` | WinGet uygulama listesini gösterir; önizleme, seçili güncelleme ve yeniden denemeyi yönetir. |
| `MainWindow.Maintenance.cs` | Bakımı başlatır, ilerlemeyi gösterir ve iptali yönetir. |
| `MainWindow.Tools.cs` | Tamir, Defender taraması, kısayol ve rapor araçlarını içerir. |
| `WingetTableParser.cs` | WinGet tablolarını sabit sütun genişliklerine güvenmeden okur, güncelleme satırlarını paket kimliği ve sürüm biçimine göre doğrular. |
| `MaintenanceService.cs` | Bakım işlerini çakışmadan çalıştırır ve temizlik motoruna yönlendirir. |

Diğer servisler, izleme ve bakım işlerini arayüzden bağımsız tutar. Arayüz davranışı değiştirilecekse ilgili `MainWindow.*.cs` dosyasına bak; bakım veya izleme motoru değiştirilecekse ona ait servis dosyasına bak.

## Arayüz ve ayarlar

- Ayarlar, Windows'un Masaüstü konumundaki `temizle geçmişi\ayarlar.json` dosyasında saklanır; Masaüstü OneDrive'a veya başka bir klasöre taşındıysa Windows'un belirlediği konum kullanılır. Son bakım zamanları `%LOCALAPPDATA%\IdleCare` altındaki küçük durum dosyalarında tutulur.
- Ayarlar JSON biçimi bozuksa dosya `.corrupt-...bak` adıyla korunur ve kullanıcı bilgilendirilir; dosya okunamıyorsa üzerine yazma engellenir.
- Dil seçenekleri Türkçe, İngiliz İngilizcesi, Amerikan İngilizcesi ve Rusçadır.
- Düşük pil koruması otomatik bakımı ayarlanabilir pil düzeyine kadar erteler. Tam bakım elle başlatılırsa pil uyarısı gösterilir.
- İzleme paneli eski siyah konsol görünümüne döndürüldü; bakım kontrolleri, tamir araçları, kısayol ve rapor düğmeleri panelin altında korunur.
- İzleme çubukları konsol yazı tipiyle uyumlu ASCII karakterleri kullanır; satır yüksekliği taşmayı önleyecek şekilde sabitlenmiştir.
- Pencere ve Windows `.exe` dosyası yalnızca bilgisayar çiziminden oluşan IdleCare simgesini kullanır.
- Bakım sürerken İzleme sekmesindeki ETA iki saniyede bir yeniden hesaplanır. Sekme görünmüyorken pencere yenilemesi durur; arka plan izleyicisi bakım eşiği uzakken dakikada bir, eşik yaklaşınca 15 saniyede bir örnek alır.
- Bakım ve uygulama güncelleme tamamlanma bildirimleri bilinen oyunlardan biri öndeyse veya bir uygulama tam ekranı kaplıyorsa ertelenir; oyun/uygulama kapandıktan sonra gösterilir.
- Tamir aracı DISM sağlık kontrolü ve onarımı, SFC sistem dosyası taraması, C: çevrimiçi disk denetimi, eski bileşen temizliği ve DNS önbelleği yenilemesini sıralı çalıştırır. Pencere kapanmadan dil değişikliği uygulanır; bir hata olursa dil seçimi geri alınır.
- Otomatik izleme Windows oturum açılışında yönetici yetkili bir görev olarak çalışır. Görevi eklerken Windows UAC onayı gerekir; tek dosyalı uygulama `Program Files\IdleCare` altına kopyalanır ve görev bu kopyadan başlar. El ile bakım yönetici izni gerektirirse UAC onayı alınır ve bakım görünmeyen yardımcı işlemde sürerken IdleCare ana penceresi açık kalır; ilerleme ve iptal ana pencereden izlenir.
- İzleme günlüğü, Windows'un Masaüstü konumundaki `temizle geçmişi\\idlecare.log` dosyasına eklenir. İzleme durumu sinyalleri `%LOCALAPPDATA%\\IdleCare` ve `%PROGRAMDATA%\\IdleCare` altındaki kullanıcı ve ortak durum klasörlerine yazılır. Arka plan izleyicisi CPU, bellek ve ağ kullanımını ölçer; GPU ölçümü yapmaz.

Mevcut sürüm, kurulu arka plan görevinin exe dosyasını uygulama güncellendiğinde kendi kendine değiştirmez. Görevin güvenli kopyasını değiştiren otomatik akış bu sürümde yoktur.

## Bakım kapsamı

Temizlik seçenekleri geçici dosyaları, tarayıcı önbelleklerini/geçmişini/oturum kurtarma verilerini, küçük resim ve shader önbelleklerini, uygulama günlüklerini, eski Windows bakım günlüklerini, Son Kullanılanlar listesini ve panoyu kapsar. DNS, Store ve Teslim İyileştirme önbellekleri ayrı ayarlardan yönetilir. Eski İndirilenler öğeleri ayara göre Geri Dönüşüm Kutusu'na taşınır veya kalıcı silinir; kutudaki belirlenen yaştan eski öğeler temizlenebilir.

Windows Update ve sürücüler Windows Update Agent üzerinden denetlenir; uygulama güncellemeleri WinGet kullanır. Güncelleme başlamadan önce seçili paket ve sürümler önizlenebilir. İşlem sonrasında her uygulamanın sonucu gösterilir, başarısızlar tekrar denenebilir ve son 300 sonuç geçmişte saklanır. Tanınan geçici ağ/kaynak ve Windows Installer meşgul hatalarında WinGet en fazla iki ek deneme yapar; zaman aşımı ve kullanıcı müdahalesi gereken hatalar tekrarlanmaz. Hata sonuçları yönetici izni, uygulama kilidi, yeniden başlatma, kaynak onayı ve imza denetimi gibi olası nedenleri ve çözüm adımlarını gösterir. Sistem sürücüsünde 10 GB'dan az alan varsa uyarı gösterilir; bu uyarı güncellemeyi engellemez. Uygulama ekranında paket kimliği, kurulu/yeni sürüm, güncelleme seçimi, arama ve açık uygulama durumu yer alır. Dışlama listesi, Microsoft/Store seçeneği, bilinmeyen sürümler, zaman aşımı, korunan uygulamalar, kapanan uygulamayı yeniden açma ve zorla kapatma ayarları uygulanır. Zorla kapatma yalnızca IdleCare'in paket kimliğine bağlı bilinen süreç eşleşmelerinde kullanılır.

Diğer adımlar sistem olay günlüğünü tarar, Windows Defender tanımlarını günceller ve isteğe göre hızlı tarama başlatır, kullanılmayan uygulamalar için kullanıcı onayı ister, haftalık DISM bileşen bakımı yapar, Windows Oyun Modu ayarını uygular ve güncelleme yeniden başlatma isterse iptal edilebilir sayaç başlatır. Otomatik bakım boşta kalma, CPU, ağ trafiği, pil eşiği ve iki bakım arasındaki süre koşullarını izler.

## Yönetici ve geri alma bilgisi

Sistem geri yükleme noktası her tam bakımın ilk adımıdır. Geri yükleme oluşturma için gereken Windows sıklık ayarı yalnızca bu işlem süresince değiştirilir ve önceki değerine geri döndürülür. Saklama sırasında yalnızca IdleCare'in oluşturduğu noktalar değerlendirilir ve en yeni beş nokta tutulur; Windows'un ve diğer uygulamaların noktaları silinmez. Sistem Koruması kapalıysa veya nokta oluşturulamazsa tam bakım güvenlik için durur.

`ResetBase` eski Windows güncellemelerinin kaldırılmasını engeller. El ile bakımda bu işlem ayrıca onaylanır; haftalık ağır bakım etkinse ayara göre otomatik çalışabilir. Uygulama güncellemelerinde açık uygulama kapatma ve `ZorlaKapat` da kaydedilmemiş çalışmayı kaybettirebilir.

`OlculuAgKontrolu` Windows bağlantı maliyeti, dolaşım ve arka plan veri kısıtlamasını denetler; `EkOlculuAglar` listedeki etkin profil adlarını ayrıca engeller. Windows bu bilgiyi okuyamazsa indirme adımları veri koruması için durdurulur.
