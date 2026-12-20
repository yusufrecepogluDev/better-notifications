<img src="assets/icon.png" width="96" alt="">

# Better Notifications

[English](README.md)

**[BetterNotifications.exe dosyasını indir](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe)** (tek küçük dosya, kurulum yok)

**Oyun oynarken mesajları kaçırıyor musun?** Windows, oyun sırasında bildirimleri gizler. Better Notifications onları oyunun üstünde gösterir, seni maçtan çıkarmaz.

![Oyun sahnesi üstünde üç kart](assets/card-tr.png)

- Oyun odağını kaybetmez. Nişan alırken yaptığın tıklamalar kartın içinden geçer.
- İmleç görünürken karta tıklarsan ilgili sohbet açılır.
- Yayınını veya kaydını izleyenler kartı görmez.
- Hangi uygulamanın, kişinin ve grubun geçeceğini sen seçersin.

![Ayarlar penceresi](assets/settings-tr.png)

![Ayarlar penceresi, koyu](assets/settings-dark-tr.png)

## Neleri ayarlayabilirsin

| | |
|---|---|
| **Uygulamalar** | Her biri ayrı ayrı: WhatsApp, Discord, Telegram, tarayıcılar ve Windows bildirimi gönderen her şey |
| **WhatsApp** | Kişiler, gruplar ve aramalar ayrı ayrı |
| **Discord** | Özel mesajlar ve sunucu mesajları ayrı ayrı |
| **Tarayıcılar** | Her site ayrı ayrı. Mesajlaşma siteleri açık, diğerleri kapalı başlar |
| **Kişiler** | Yalnızca bazı adları göster, bazılarını hiç gösterme ya da önemli olarak işaretle |
| **Kart** | Altı konum, üç boyut, ekranda kalma süresi; mesajı, yalnızca adı ya da yalnızca uygulamayı gösterme |
| **Uyarı** | Ekran kenarı efekti, ses, ses düzeyi, kendi ses dosyan (MP3, WAV, MP4 ve diğerleri) |
| **Oyun** | Her zaman ya da yalnızca tam ekranda |

Ayarlar Windows'un açık ya da koyu görünümüne uyar, hepsine klavyeyle de ulaşılır.

## Kurulum

Windows 11 ya da Windows 10 2004 ve sonrası gerekir, 64 bit.

1. [BetterNotifications.exe](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe) dosyasını indir ya da kendin derle (aşağıda).
2. İndirilenler dışında, kalacağı bir klasöre koy ve çalıştır. Kurulacak bir şey yok.
3. Windows sorarsa bildirimlerine erişmesine izin ver.

Dosya imzalı olmadığı için Windows ilk açılışta mavi bir uyarı gösterebilir: *Ek bilgi*, sonra *Yine de çalıştır*.

Güncellemek için uygulamadan tepsi simgesiyle çık ve dosyayı yenisiyle değiştir. Kaldırmak için *Ayarlar > Genel > Windows ile başlat* ayarını kapat, çık ve dosyayı sil. Ayarların `%APPDATA%\BetterNotifications` klasöründedir.

## Diller

English, 简体中文, Español, العربية, Português, Bahasa Indonesia, Français, 日本語, Русский, Deutsch, हिन्दी, Türkçe, 한국어, Tiếng Việt, Italiano. Uygulama Windows'un diliyle açılır. Yanlış bir sözcük mü gördün? Her dil tek bir metin dosyasıdır, bkz. [CONTRIBUTING.md](CONTRIBUTING.md).

## Bilmende fayda var

- **Kenarlıksız ve pencereli oyunlarda çalışır.** Windows'un tam ekran iyileştirmelerini kullanan tam ekran oyunlarda da çalışır, çoğu oyun böyledir. Eski tip *exclusive* tam ekran üstüne hiçbir pencere çizdirmez. Orada hazır uyarı sesleri iki kez çalar.
- **Uygulamanın Windows bildirimi göndermesi gerekir.** WhatsApp'ta sohbeti sessize aldıysan veya Discord'da bildirimleri kapattıysan gösterilecek bir şey yoktur.
- **Windows'un kendi bildirimi ayrıdır.** Oyun dışındayken Windows kendi bildirimini de gösterebilir ve izleyenler onu görebilir. Nasıl kapatılacağı *Ayarlar > Oyun ve yayın* sayfasında yazar.
- **WhatsApp hiç bildirim göndermiyor mu?** Kullanıcı Hesabı Denetimi tamamen kapalıysa (`EnableLUA=0`) WhatsApp Desktop bildirim gönderemez. Tekrar aç ve bilgisayarı yeniden başlat.
- **Sistemi yormaz:** Arka planda yaklaşık 30 MB bellek kullanır, işlemciye neredeyse hiç yük bindirmez. Ayarlar penceresi ayrı bir işlemdir, kapatınca belleği geri verilir. Cam kart ve kenar efekti ekranı okumak zorundadır, bu yüzden göründükleri sürece ekran kartına biraz yük bindirir. Düz kart bunu yapmaz.
- **Hile koruması:** Uygulama oyuna dokunmaz. Birçok başka katman uygulaması gibi üstüne normal bir pencere çizer. Belirli bir hile korumasının nasıl davranacağına kimse söz veremez.

## Gizlilik

Bildirimler bilgisayarında okunur ve orada kalır. Hesap, sunucu ve takip yok. İndirilen tek şey, yazan kişinin WhatsApp profil fotoğrafıdır; o da WhatsApp'ın kendi sunucusundan gelir. Günlük dosyasında ad veya mesaj bulunmaz.

Uygulama, fotoğrafı bulmak ve grupları kişilerden ayırmak için Windows'un bildirim veritabanını (`wpndatabase.db`) okur. Ona hiçbir şey yazmaz.

## Derleme

Bir şey kurman gerekmez, derleyici Windows'un içinde gelir:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

Sonuç `dist\BetterNotifications.exe` olur.

## Katkı

Yeni dil eklemek tek bir metin dosyası ister. Bkz. [CONTRIBUTING.md](CONTRIBUTING.md) (İngilizce).

[MIT](LICENSE) lisanslıdır. WhatsApp, Discord ya da burada adı geçen başka bir uygulamayla bağlantısı yoktur.
