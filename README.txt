IdleCare 4.10.1
Bilgisayar bakım ve izleme uygulaması

TEPSİ SİMGESİ

Genel → Tepsi simgesi bölümünde Mavi karo, Zaman halkası, Yalın rakam veya Klasik görünümünü seçip kaydedin. Klasik görünüm IdleCare logosunu korur.
Mavi sayı bir sonraki bakımın en erken başlama zamanına, yeşil sayı devam eden bakımın tahmini bitişine kalan süreyi gösterir. Rakamlar dakika, H saat, D gün anlamına gelir. Ayrıntılar için fareyi simgenin üzerine getirin.
Bir dakikadan az kaldığında <1 görünür. Süre hesaplanamıyorsa soru işareti, uygun koşullar bekleniyorsa saat simgesi görünür. İzleme kapalıyken pencereyi gizlerseniz kırmızı çarpı görünür.

YEDEKLEME VE GERİ YÜKLEME

Standart mod varsayılandır. Sistem geri yükleme noktası kişisel dosyalarınızı yedeklemez.
Tam mod için Yedekleme ve Geri Yükleme sekmesinden klasörleri ve hedefi seçip ayarları kaydedin. Disk arızasına karşı farklı bir fiziksel disk kullanın. Varsayılan olarak beş sürüm saklanır.
Yedek eksikse İndirilenler ve Geri Dönüşüm Kutusu temizliği atlanır. Kutunun içeriği yedeklenmez. Ayrıntılar için Raporu Gör düğmesini kullanın.
Dosyaları Geri Yükle ile tarihi ve dosyaları seçin. Windows yeniden kurulduysa Diskten Yedek Aç ile yedek klasöründeki tarihli JSON dosyasını seçin. Veri dosyalarını aynı klasörde tutun.

SİSTEM AYARLARI

Tanılama ve Onarım → Sistemi Geri Yükle düğmesi Windows sihirbazını açar. Geri yüklemeyi onaylamadan önce çalışmalarınızı kaydedin. Onay sonrasında bilgisayar yeniden başlatılır.

Geri yükleme noktası doğrulanamadığında tam bakım durur. Tanılama ve Onarım → Sistem Koruması’nı Aç ile Windows'un kurulu olduğu sürücünün koruma durumunu ve ayrılan alanı kontrol edebilirsiniz.

Sistem ve Güncellemeler → Windows gizliliği bölümünde DiagTrack hizmetini kontrol edebilirsiniz. Hizmeti kapatmak tüm kullanıcıları etkiler ve yönetici izni gerektirir. Geri almak için aynı bölümde Önceki ayarı geri yükle düğmesini kullanın. Bu işlem Windows'un tüm veri aktarımını durdurmaz. Tanılama, reklam ve öneri tercihlerini ilgili Windows ayarlarından yönetebilirsiniz.

Sistem ve Güncellemeler → Oyun ve kayıt bölümündeki arka plan kaydını ve Xbox Game Bar'ı kapatma seçenekleri varsayılan olarak işaretsizdir. Değişiklikler kaydettiğinizde uygulanır. Game Bar seçeneği kumandayla açmayı ve elle kaydı da kapatır. Bazı Windows sürümlerinde Win + G çalışmaya devam edebilir. Önceki ayarlara dönmek için işareti kaldırıp kaydedin.

BAKIM TERCİHLERİ
Temizlik sekmesindeki Akıllı önbellek temizliği, hızla yeniden dolan klasörleri otomatik bakımda yedi gün erteler. Elle başlatılan bakım bu klasörleri normal şekilde temizler.
Güncelleme Önizlemesi'nde Bu sürümü atla kutusunu işaretleyip Atlamaları Kaydet düğmesine basın. Geri almak için işareti kaldırıp tekrar kaydedin. Sürüm numarası bilinmeyen güncellemeler için bu seçenek kapalıdır.
Temizlik Geçmişi'nde Silinen boyut kaldırılan dosyaların toplamını, Net değişim ise bakım sırasındaki boş alan farkını gösterir. Diğer uygulamaların yazdığı veriler ve indirilen güncellemeler bu farkı azaltabilir. Ölçüm yoksa çizgi gösterilir.

BAŞLATMA
IdleCare.exe dosyasına çift tıklayın. Bu paket Windows 10 ve 11 x64 için hazırlanmıştır. .NET çalışma ortamı pakete dahildir.
İlk açılışta Windows görüntüleme diline göre Türkçe, Rusça veya İngilizce kullanılır. Dili Genel sekmesinden değiştirebilirsiniz.
Yeni profillerde İndirilenler ve Geri Dönüşüm Kutusu temizliği, geçmiş ve tarayıcı oturumu silme, açık uygulamaları kapatma ve ResetBase kapalıdır. Kayıtlı tercihler yükseltmede korunur.

ÖZELLİKLER
- Türkçe, İngilizce ve Rusça arayüz seçenekleri
- Boşta kalma koşullarına göre otomatik bakım ve izleme
- Kullanıcı geri döndüğünde otomatik bakımı duraklatma ve sonraki uygun zamanda kalan işlemlerle devam etme
- Otomatik bakımda kısa adımlara öncelik verme ve aynı sürümde tekrarlayan hatalar için 48 saat bekleme
- Genel sekmesinden IdleCare güncellemesi denetimi ve kurulum dosyasının SHA-256 doğrulaması
- Temizlik Geçmişi sekmesinde son 30 günlük alan ve aktif süre özeti
- Geçici dosya, önbellek ve gizlilik temizliği
- Uygulamayı kapatmadan uygun önbellekleri temizleme ve bakım sırasında kilidi açılan dosyaları yeniden deneme
- Chrome, Edge, Brave, Firefox ve Opera kapalıyken önbellekleri denetlenir. Oturum açılan sitelerin geçici dosyaları ayırt edilemiyorsa profil atlanır. Paylaşılan Windows WebCache korunur.
- RAM temizliği varsayılan olarak kapalıdır. Temizlik bölümündeki sekiz işlemden istediklerinizi seçebilirsiniz. Tüm öncelikleri boşaltma, düşük öncelikli listeyi de kapsar. Önbellekleri boşaltmak uygulamaları geçici olarak yavaşlatabilir.
- Windows izin verirse uygun önbellek dosyaları kullanım bittiğinde silinir. İzleme açıkken kilitli NVIDIA, WebView ve Gezgin önbellekleri 24 saate kadar yeniden denenir.
- IdleCare yalnızca kendi oluşturduğunu doğruladığı geri yükleme noktalarından son beşini saklar. Diğer noktalar korunur.
- Bakım ve uygulama güncellemesi bildirimlerini Windows gösterir. Windows bildirim ayarları ve Rahatsız Etmeyin geçerlidir.
- Windows, sürücü, WinGet ve Microsoft Store uygulama güncellemeleri
- Bakım ilerlemesi, kalan süre tahmini ve rapor dışa aktarma
- Seçilen uygulamaların güncellenmesi PowerShell penceresinde uygulama sırası ve sonucunu gösterir

AYARLAR VE DURUM
Temizlik sekmesindeki Saklama süreleri bölümünden geçici dosya ve çökme raporu temizliğini kapatabilirsiniz. Geçici dosya ve günlük yaşı, eski Windows günlükleri seçiliyken de kullanılır. Süreli temizlikte dosyanın hem oluşturulma hem son değiştirilme tarihinin seçilen süreden eski olması gerekir.
Uygulamalar sekmesindeki Gelişmiş seçenekler bölümünde güncellenmeyecek paket kimliklerini noktalı virgülle ayırarak girin. Güncelleme sırasında kapatılmayacak uygulamaları ayrı bir alanda belirleyebilirsiniz.

Ayarlar %LOCALAPPDATA%\IdleCare\settings.json dosyasında saklanır. İzleme durumu ve günlükler %LOCALAPPDATA%\IdleCare altındadır.

Windows sistem pili bildiriyorsa Genel sekmesinde düşük pil eşiği, Tanılama sekmesinde pil sağlığı görünür. Pil Sağlığını Ölç düğmesi raporu oluşturur ve tam dolum kapasitesinin tasarım kapasitesine oranını gösterir. Ölçüm eksikse veya tam dolum kapasitesi tasarım değerini %10’dan fazla aşıyorsa yüzde verilmez. Sürücü sağlığı taraması yönetici onayı ister. Yalnızca Ethernet kullanıldığında ölçülü ağ ayarları gizlenir. Bir seçeneği kapattığınızda ona bağlı alanlar kilitlenir ve kayıtlı değerler korunur.

Değiştirdiğiniz ayarın yanında kayıtlı ve yeni değeri görünür. Geri al düğmesi ilgili ayarı tek başına geri alır. İzleme sekmesinde otomatik bakımı bir saat erteleyebilir veya ertelemeyi erken kaldırabilirsiniz. Başarısız güncellemelerin sonuç penceresinde Hata Ayrıntısını Kopyala düğmesi yer alır.

YÖNETİCİ İZNİ
Bazı bakım adımları Windows Yönetici izni ister. Windows izin penceresi açıldığında yalnızca bu adımı başlatmak için onay verin.

OTOMATİK İZLEME VE POWERSHELL
IdleCare ayarlar değiştiğinde veya bekleme süresi dolduğunda bakım koşullarını yeniden değerlendirir. Beklerken durum dosyasındaki zaman damgasının sabit kalması normaldir. Hareketsizlik süresini İzleme sekmesinde görebilirsiniz.

Kurulumda otomatik izlemeyi seçerseniz IdleCare, Windows oturum açılışında arka planda çalışır. Ağ bağlantı türünü kontrol ederken PowerShell kullanabilir. Bazı bilgisayarlarda PowerShell penceresi kısa süreliğine görünebilir; bu IdleCare'in bağlantı kontrolüdür ve kendiliğinden kapanır.

UYGULAMA GÜNCELLEME İLERLEMESİ
Uygulamalar sekmesinde “Uygulama güncellemelerini denetle” düğmesi bir önizleme açar. Uygulamaları seçip işlemi onayladığınızda PowerShell penceresi açılır. Seçili uygulamalar sırayla gösterilir; güncellenen, atlanan ve başarısız olan uygulamalar yazılır. İşlem bitince pencereyi Enter tuşuyla kapatabilirsiniz.

KALDIRMA
Windows Ayarlar > Uygulamalar bölümünden IdleCare'i kaldırabilir veya Başlat menüsündeki "IdleCare'i Kaldır" kısayolunu kullanabilirsiniz. Kaldırma, IdleCare otomatik izleme görevini siler. Kişisel ayar ve günlük dosyaları korunur.

DESTEK
Sorun bildirimi: GitHub Issues

UYGULAMA GÜNCELLEMELERİ
WinGet veya Microsoft Store komut satırı aracı bulunmadığında o kaynaktan güncelleme alınamaz. IdleCare, kullanılabilen diğer kaynakları denetlemeye devam eder.
Uygulamaları otomatik güncelle seçeneği açıkken Bakımı Başlat ve otomatik bakım, kurulu Epic Games Launcher Preview için Epic’in kendi Windows paketini de denetler. Daha yeni bir sürüm varsa imzayı ve sürümü doğrular, ardından normal kullanıcı yetkileriyle kurar. Bu denetim oyunları güncellemez.

WinGet uygulama listesi artık tablo başlıklarını uygulama olarak değerlendirmez. Paket kimlikleri ve sürüm alanları doğrulanır; okunamayan satırlar güncelleme başlatmadan atlanır.


MANUEL BAKIM
Yönetici izni gereken elle başlatılan bakımda UAC onayı istenir. Tam bakım aynı Windows hesabıyla onaylanmalıdır. Ana IdleCare penceresi kapanmaz; bakım ilerlemesi ve iptal isteği bu pencerede çalışmaya devam eder.
