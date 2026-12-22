# Uzaktan Erişim (Tailscale) ve Wake-on-LAN Rehberi

Remote Control Suite, varsayılan olarak ev ağınızda (`http://<bilgisayar-adi>.local:52520`) çalışır. Ev dışından (mobil veri veya farklı bir Wi-Fi ağından) bilgisayarınıza **modemden port açmadan** güvenle bağlanmak için ücretsiz **Tailscale** kullanabilirsiniz.

---

## 1. Tailscale ile 3 Dakikada Uzaktan Erişim (Ücretsiz & Şifreli)

Tailscale, bilgisayarınız ve iPhone'unuz arasında doğrudan **WireGuard** tabanlı uçtan uca şifreli özel bir ağ (tailnet) kurar.

- **Port yönlendirme (Port Forwarding) gerekmez.**
- **Modem veya CGNAT engeline takılmaz.**
- **Tüm trafik şifrelidir; Remote Agent internete açık yayın yapmaz.**

### Adım 1 — Windows PC Kurulumu
1. [tailscale.com/download](https://tailscale.com/download) adresinden Windows uygulamasını indirip kurun.
2. Kişisel hesabınızla (Google, Microsoft, Apple veya GitHub) giriş yapın.
3. Tailscale sistem tepsisinde **Connected (Bağlı)** durumuna geçtiğinde bilgisayarınız `100.x.y.z` özel IP'sini ve `https://<pc-adi>.<tailnet>.ts.net` alan adını alır.

### Adım 2 — iPhone Kurulumu
1. App Store'dan **Tailscale** uygulamasını yükleyin.
2. **Aynı hesapla** giriş yapın ve VPN yapılandırmasına izin verin.
3. Tailscale anahtarını açık konuma getirin.

### Adım 3 — Otomatik HTTPS Sertifikası (`tailscale serve`)
Windows'ta PowerShell veya Komut İstemi'ni açıp aşağıdaki komutu bir kez çalıştırın:

```powershell
tailscale serve --bg 52520
```

Bu komut:
- Tailscale'in kendi yerel ters vekil sunucusunu arka planda (`--bg`) başlatır.
- Bilgisayarınız için otomatik geçerli bir **`https://<pc-adi>.<tailnet>.ts.net`** TLS sertifikası oluşturur.
- Trafiği güvenli şekilde yerel `http://127.0.0.1:52520` adresine (`X-Forwarded-For` / `X-Forwarded-Proto` başlıklarıyla) iletir.

> **Neden HTTPS önemli?** iOS Safari, HTTPS üzerinde **Ana Ekrana Ekle (PWA)**, gelişmiş **Pano (Clipboard)** erişimi ve **Ekranı Açık Tutma (Wake Lock)** özelliklerinin tamamını sorunsuz açar. Ayrıca WebSocket bağlantısı otomatik olarak şifreli `wss://` protokolüne yükselir.

Durumu kontrol etmek veya kapatmak için:

```powershell
# Aktif yönlendirmeleri görüntüle
tailscale serve status

# HTTPS yönlendirmesini kapat
tailscale serve off
```

> **İlk kullanımda not:** `tailscale serve` ilk kez çalıştırıldığında tailnet yönetim panelinden **MagicDNS** ve **HTTPS Certificates** ayarlarını onaylamanızı isteyen bir bağlantı gösterebilir. Bağlantıyı açıp etkinleştirmeniz yeterlidir.

### Adım 4 — Kontrol Panelinden QR ile Eşleştirme
1. Windows'ta **Remote Control Suite** kontrol panelini açın.
2. Sağdaki **QR ile Hızlı Eşleştir** kartında **Uzaktan (TS)** düğmesine geçin.
3. iPhone kameranızla QR kodu okutup açılan adreste onaylayın — Windows masaüstünde çıkan **Yeni cihaz bağlanmak istiyor** penceresinden **İzin Ver (Allow)** dediğinizde eşleştirme tamamlanır.
4. İsterseniz Safari'de **Paylaş → Ana Ekrana Ekle** diyerek kısayol oluşturabilirsiniz.

---

## 2. Wake-on-LAN (WoL) — Bilgisayarı Ev Ağından Uyandırma

> **Önemli sınır:** Wake-on-LAN **yalnızca aynı yerel ağda (LAN)** çalışır. iOS Safari (ve PWA uygulamaları) ham UDP yayın (magic packet) gönderemediği için uyandırma işlemi **iOS Kestirmeler (Shortcuts)** veya ücretsiz bir iOS WoL uygulaması üzerinden yapılır.

### Adım 1 — BIOS / UEFI Ayarı
1. Bilgisayarı yeniden başlatıp BIOS/UEFI ekranına girin.
2. Güç yönetimi (Power Management / Advanced) menüsünden **Wake on PCI-E / PME / Wake on LAN** seçeneğini **Enabled** yapın.
3. Anakartınızda varsa **ErP Ready / Deep Sleep** ayarını **Disabled** yapın (aksi halde PC kapalıyken ağ kartının elektriği kesilir).

### Adım 2 — Windows Ağ Bağdaştırıcısı Ayarı (Ethernet Önerilir)
1. **Aygıt Yöneticisi → Ağ bağdaştırıcıları** altından Ethernet kartınıza sağ tıklayıp **Özellikler**'i açın.
2. **Güç Yönetimi** sekmesinde şunları işaretleyin:
   - *Güç kazancı sağlamak için bilgisayar bu aygıtı kapatsın* (isteğe bağlı)
   - **Bu aygıt, bilgisayarı başlatsın**
   - **Yalnızca bir sihirli paket bilgisayarın uyanmasını sağlasın**
3. **Gelişmiş** sekmesinde **Wake on Magic Packet** (Sihirli Paket ile Uyandır) seçeneğini **Enabled** yapın.
4. (Önerilir) **Denetim Masası → Güç Seçenekleri → Güç düğmelerinin yapacaklarını seçin** bölümünden **Hızlı başlatmayı aç** seçeneğini kapatın; bazı sistemlerde kapanma sonrası WoL paketlerinin alınmasını engeller.

### Adım 3 — MAC Adresini Alın ve iOS Kestirmeler'e Ekleyin
1. Remote Control Suite Windows panelindeki **WoL MAC** satırından `AA:BB:CC:DD:EE:FF` biçimindeki adresi **MAC Kopyala** düğmesiyle kopyalayın.
2. iPhone'da **Kestirmeler (Shortcuts)** uygulamasına veya App Store'daki ücretsiz bir Wake-on-LAN uygulamasına (ör. *Mocha WOL*, *Wake Me Up* veya Kestirmeler destekli bir WoL aracı) bu MAC adresini ekleyin.
3. Ev Wi-Fi'sine bağlıyken kestirmeyi çalıştırdığınızda PC uyanır; Windows açıldığında `--tray` ile başlayan Remote Agent otomatik olarak tekrar erişilebilir olur.

*(İpucu: Ev dışından da uyandırmak isterseniz yalnızca aynı LAN'da 7/24 açık duran bir router WoL özelliği veya Raspberry Pi gibi bir Tailscale alt ağ yönlendiricisi gerekir.)*

---

## English Summary

- **Tailscale Remote Access (Free, No Port Forwarding):** Install Tailscale on both Windows PC and iPhone using the same account. Traffic travels directly over encrypted WireGuard (`100.x.y.z` / `*.ts.net`) with zero router configuration.
- **Automatic HTTPS (`tailscale serve`):** Run `tailscale serve --bg 52520` on Windows to expose `http://127.0.0.1:52520` at `https://<pc-name>.<tailnet>.ts.net` with a valid TLS certificate (enabling full iOS Safari PWA, Clipboard, Wake Lock, and automatic `wss://`). Check with `tailscale serve status` and disable with `tailscale serve off`.
- **QR Pairing:** Switch the QR card in the Windows dashboard to **Remote (TS)** and scan from iPhone, then approve the connection in the top-most Windows confirmation prompt.
- **Wake-on-LAN (LAN-only):** Enable **Wake on PCI-E/LAN** in BIOS/UEFI (disable **ErP**) and **Wake on Magic Packet** in the Windows Ethernet adapter settings. Copy the **WoL MAC** address from the dashboard and trigger it via **iOS Shortcuts** or a dedicated iOS WoL app (Safari PWAs cannot send raw UDP magic packets).
