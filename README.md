<p align="center">
  <img src="assets/logo.png" alt="SCT Makro Logo" width="128" height="128" />
</p>

<h1 align="center">SCT Makro</h1>

<p align="center">
  Yüksek hassasiyetli, sıfır dış bağımlılıklı Windows Auto-Clicker ve Evrensel Tuş Makrosu.<br/>
  Tek dosya native <code>.exe</code> • 1 ms hassas zamanlayıcı • Toggle & Hold • Jitter • GitHub <code>csc.exe</code> otomatik güncelleme.
</p>

---

## Özellikler

- **Evrensel Hedef Tuş Desteği:** Fare tuşları (`Sol Tık`, `Sağ Tık`, `Orta Tık`, `Yan Tuş 1/2`) ve **tüm klavye tuşları** desteklenir.
- **Global Aç/Kapa Kısayolu:** Oyun içinde veya masaüstünde her yerden çalışan düşük seviyeli global hook (`WH_KEYBOARD_LL` + `WH_MOUSE_LL`).
- **Çift Çalışma Modu:**
  - **Aç / Kapa (Toggle):** Kısayola bir kez bas başlat, bir kez bas durdur.
  - **Basılı Tut (Hold):** Kısayola basılı tuttuğun sürece hızlı basar, bıraktığın an keser.
- **1 ms Hassas CPS Motoru (`1–200 CPS`):** Windows 15.6 ms zamanlayıcı kısıtını aşan `timeBeginPeriod(1)` + `Stopwatch` hibrit döngü.
- **DirectInput / Oyun Uyumlu Gönderim:** Win32 `SendInput` + Hardware ScanCode (`KEYEVENTF_SCANCODE`) + gerçekçi basılı tutma süresi + kendi sinyallerini yok sayan `INJECTED` döngü koruması.
- **İnsanlaştırılmış Ritim (Jitter ±%15):** Doğal üçgen dağılımlı hız sapması ve değişken basılı tutma süresi.
- **Acil Durdurma & Güvenlik:** `Ctrl + Shift + Esc` her koşulda makroyu anında durdurur ve basılı kalan tuş bırakılır.
- **GitHub Kaynak Tabanlı Otomatik Güncelleme:** Repoda `.exe` tutulmaz; uygulama yeni sürümü GitHub'dan (`version.json`) kontrol eder, fail-closed SHA-256 doğrulaması yapar ve yerel `.NET Framework csc.exe` ile kendi `.exe`'sini derleyip atomik olarak yeniler.

## Yerel Derleme (Kurulum Gerektirmez)

Windows 10 / 11'de yerleşik `.NET Framework 4.x` ile tek tıkla derlenir:

```powershell
.\build.ps1
```

veya `build.bat` dosyasına çift tıklayın — birkaç saniye içinde `SCTMakro.exe` oluşur.

## Doğrulama & Test

```powershell
.\test_verify.ps1
```

## Yayınlama (Geliştirici)

```bash
node scripts/push-github.mjs
```
