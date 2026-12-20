<div align="center">

<img src="assets/icon.png" width="128" alt="Better Notifications simgesi: kırmızı noktalı bir zil">

# Better Notifications

Oyun oynarken mesajlarını gör.

[![Windows için indir](assets/download-tr.svg)](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe)

Tek küçük dosya, ücretsiz ve açık kaynak. Windows 10 ve 11 için.

[English](README.md)

</div>

![Oyunun üstünde üç bildirim kartı](assets/in-game-tr.png)

## Bu nedir?

Windows, oyun oynarken bildirimlerini gizler. Better Notifications onları oyunun üstünde, kendi kendine gelip giden küçük bir kartta gösterir.

- **Oyundan çıkmazsın.** Oyun odağını kaybetmez, nişan alırken yaptığın tıklamalar kartın içinden geçer.
- **Tek tıkla sohbet açılır.** İmlecin görünürken karta tıklarsan o mesaj açılır.
- **Aramalar hemen belli olur.** Kart dar ve uzun olur, ekranın kenarları çalma bitene kadar yanıp söner.
- **İzleyenler görmez.** Kart yayında ve kayıtta çıkmaz. İstersen bunu değiştirebilirsin.
- **Kimin geçeceğini sen seçersin.** Her uygulamayı, siteyi, kişiyi ve grubu ayrı ayrı açıp kapatabilirsin.
- **Kullandığın uygulamalarla çalışır.** WhatsApp, Discord, Telegram, tarayıcılar ve Windows bildirimi gönderen her şey.
- **Hafiftir.** Arka planda yaklaşık 30 MB bellek kullanır, işlemciye neredeyse hiç yük bindirmez.

## Oyun içinde

![Counter-Strike 2 içinde arama: altta dar bir kart, parlayan ekran kenarları](assets/game-call-tr.jpg)

| Counter-Strike 2 içinde mesaj | Battlefield 6 içinde arama |
|---|---|
| ![Üstte Discord mesaj kartı](assets/game-message-tr.jpg) | ![Sağ üst köşede arama kartı](assets/game-corner-tr.jpg) |

Kart ve efekt ekran görüntüsünde çıkmaz, bu yüzden uygulama onları bu oyun görüntülerinin üstüne çizdi. Oyuncu adları bulanıklaştırıldı, yazan kişi uydurma.

## İndir ve başlat

1. **[BetterNotifications.exe dosyasını indir](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe).**
2. **Kalacağı bir klasöre taşı**, örneğin Belgeler. Kurulum yok, uygulamanın tamamı bu dosya.
3. **Çift tıkla.** Uygulama imzalı olmadığı için Windows mavi bir uyarı gösterebilir. *Ek bilgi*, sonra *Yine de çalıştır* de.
4. **Windows sorarsa bildirimlere izin ver.** Uygulama onları okumak için buna ihtiyaç duyar.
5. **Açılan pencerede uygulamalarını seç.** Mesajlaşma uygulamaları zaten açık gelir.
6. ***Kart* sayfasında *Deneme kartı göster* düğmesine bas** ve nasıl göründüğüne bak. Sonra pencereyi kapat ve oyununa dön.

Uygulama saatin yanında, zil simgesinin altında çalışmaya devam eder. Ayarları tekrar açmak için zile tıkla. Bilgisayarla birlikte açılsın istersen *Genel > Windows ile başlat* ayarını aç.

**Güncelleme:** Zile sağ tıkla, *Çıkış* de ve dosyayı yenisiyle değiştir. Ayarların kalır.

**Kaldırma:** *Windows ile başlat* ayarını kapat, uygulamadan çık ve dosyayı sil. Ayarların `%APPDATA%\BetterNotifications` klasöründedir.

## Ekran görüntüleri

| Uygulamalarını seç | Her uygulamayı ayrı ayarla |
|---|---|
| ![Anahtarlarıyla uygulama listesi](assets/window-apps-tr.png) | ![WhatsApp sayfası: kişiler, gruplar ve aramalar](assets/window-whatsapp-tr.png) |
| **Kartı değiştir** | **Ses ve efekt seç** |
| ![Koyu görünümde kart sayfası](assets/window-card-tr.png) | ![Koyu görünümde ses ve efekt sayfası](assets/window-sound-tr.png) |

## Bilmende fayda var

- **Hangi oyunlar?** Kenarlıksız, pencereli ve çoğu tam ekran oyun. Eski tip *exclusive* tam ekran üstüne hiçbir şey çizdirmez, orada yalnızca sesi duyarsın.
- **Kart çıkmıyor mu?** Uygulamanın kendisi Windows bildirimi göndermeli. WhatsApp'ta veya Discord'da sessize aldığın sohbetler bildirim göndermez.
- **WhatsApp hiç bildirim göndermiyor mu?** Kullanıcı Hesabı Denetimi tamamen kapalıysa gönderemez. Tekrar aç ve bilgisayarını yeniden başlat.
- **Hile koruması:** Uygulama oyuna dokunmaz, üstüne normal bir pencere çizer. Belirli bir hile korumasının nasıl davranacağına kimse söz veremez.
- **FPS:** Cam kart ve ekran kenarı efekti, göründükleri sürece ekran kartına biraz yük bindirir. Düz kartın yükü yok denecek kadar azdır.

## Gizlilik

Bildirimlerin bilgisayarında okunur ve orada kalır. Hesap, sunucu ve takip yok. Uygulamanın indirdiği tek şey, yazan kişinin WhatsApp profil fotoğrafıdır; o da WhatsApp'ın kendi sunucusundan gelir.

## Geliştiriciler için

Derleyici Windows'un içinde gelir, bir şey kurman gerekmez. Bu komut `dist\BetterNotifications.exe` dosyasını derler ve testleri çalıştırır:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

Uygulama 15 dil konuşur ve her dil tek bir metin dosyasıdır. Düzeltmek ya da yeni dil eklemek için bkz. [CONTRIBUTING.md](CONTRIBUTING.md) (İngilizce).

[MIT lisansı](LICENSE). WhatsApp, Discord ya da burada adı geçen başka bir uygulama veya oyunla bağlantısı yoktur. Oyun görüntüleri sahiplerine aittir, lisansa dahil değildir.
