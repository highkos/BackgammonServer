# Backgammon Server — İşletim Kılavuzu (RUNBOOK)

Hedef ortam: **Windows Server 2022** (canlı), Windows 10/11 (geliştirme).
Barındırma: **Kestrel, Windows Service olarak**. IIS kullanılmaz.

İçindekiler:
1. [Ön koşullar](#1-ön-koşullar)
2. [Windows Server 2022 TLS/HTTP2](#2-windows-server-2022-tlshttp2)
3. [Sertifika alma ve yenileme](#3-sertifika-alma-ve-yenileme)
4. [Windows Service kurulum/kaldırma](#4-windows-service-kurulumkaldırma)
5. [Yapılandırma ve sırlar](#5-yapılandırma-ve-sırlar)
6. [Yedekleme ve geri yükleme](#6-yedekleme-ve-geri-yükleme)
7. [Sağlık kontrolü ve izleme](#7-sağlık-kontrolü-ve-izleme)
8. [Çökme sonrası otomatik yeniden başlatma](#8-çökme-sonrası-otomatik-yeniden-başlatma)
9. [Sorun giderme](#9-sorun-giderme)
10. [Plan B: TLS/HTTP2 çalışmazsa](#10-plan-b-tlshttp2-çalışmazsa)
11. [Bakım penceresi](#11-bakım-penceresi)
12. [Oyun sunucusu altyapısı (`game.koseli.com.tr`)](#12-oyun-sunucusu-altyapısı-gamekoselicomtr)
13. [Canlı dağıtım (Windows Service)](#13-canlı-dağıtım-windows-service)
14. [Kural sağlayıcısı (`Rules:Provider`)](#14-kural-sağlayıcısı-rulesprovider--i̇şletim)

---

## 1. Ön koşullar

| Bileşen | Sürüm | Not |
| --- | --- | --- |
| .NET SDK (geliştirme) | 10.0.403 | `global.json` ile sabit |
| .NET Runtime / ASP.NET Core Runtime (canlı) | 10.0.x | Hosting Bundle gerekmez (IIS yok) |
| Windows | Server 2022 (build ≥ 20348) | Canlı |
| PowerShell | 5.1+ | Yönetici gerekli adımlar işaretli |

Kurulum (canlı, yönetici):

```powershell
# .NET 10 ASP.NET Core Runtime (x64) kurulumu — sürümü resmî indirme sayfasından doğrulayın
winget install --id Microsoft.DotNet.AspNetCore.10 -e
dotnet --list-runtimes
```

---

## 2. Windows Server 2022 TLS/HTTP2

Bu bölüm, gRPC'nin **HTTP/2 over TLS** üzerinden Windows Server 2022'de
çalışması için gereken her adımı sırayla verir. Her adımda **yönetici** ve
**yeniden başlatma** gereksinimi belirtilmiştir.

> **Platform notu.** Canlı platform **Windows Server 2022 Datacenter (build
> 20348)**'dir (ADR-018). Server 2016 üzerinde alınan ölçümler ADR-011'in eski
> sürümünde tarihsel kayıt olarak korunmuştur.

### 2.0 Gereksinim özeti (resmî dokümanlardan)

| Gereksinim | Kaynak | Server 2022 durumu |
| --- | --- | --- |
| HTTP/2 desteği | Kestrel HTTP/2 dokümanı: Windows Server 2016 / Windows 10+ | ✅ |
| **ALPN** | Kestrel HTTP/2 dokümanı | ✅ Schannel sağlar, ek yapılandırma yok |
| **TLS 1.2+** | Kestrel HTTP/2 dokümanı | ✅ Etkin |
| HTTP/2 uyumlu cipher suite'ler | Windows cipher suite dokümanı, KB4032720 | ✅ TLS 1.3 AEAD suite'leri listenin başında |
| TLS 1.3 | Protocols in TLS/SSL dokümanı | ✅ **Destekleniyor ve müzakere ediliyor** |

> **Kritik:** HTTP/2, TLS el sıkışmasında ALPN ile `h2` pazarlığına bağlıdır.
> ALPN yoksa veya seçilen cipher suite HTTP/2 uyumlu değilse bağlantı
> HTTP/1.1'e düşer ya da `ERR_HTTP2_INADEQUATE_TRANSPORT_SECURITY` alınır.

### 2.1 İşletim sistemi sürümünü doğrula

```powershell
[System.Environment]::OSVersion.Version
(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').ProductName
(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild
```

Beklenen: `ProductName` = `Windows Server 2022 ...`, `CurrentBuild` ≥ `20348`.
**Yönetici:** gerekmez. **Yeniden başlatma:** gerekmez.

### 2.2 TLS sürümlerini doğrula/etkinleştir

Server 2022'de TLS 1.2 ve TLS 1.3 varsayılan olarak etkindir; TLS 1.0/1.1 ise
**kapatılmalıdır**. Doğrulama:

```powershell
$base = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols'
foreach ($p in 'TLS 1.0','TLS 1.1','TLS 1.2','TLS 1.3') {
	foreach ($side in 'Server','Client') {
		$k = Join-Path $base "$p\$side"
		if (Test-Path $k) {
			$v = Get-ItemProperty $k
			"$p/$side Enabled=$($v.Enabled) DisabledByDefault=$($v.DisabledByDefault)"
		} else { "$p/$side (anahtar yok)" }
	}
}
```

Beklenen (bu makinede ölçülen):

```text
TLS 1.0/Server Enabled=0 DisabledByDefault=1
TLS 1.0/Client Enabled=0 DisabledByDefault=1
TLS 1.1/Server Enabled=0 DisabledByDefault=1
TLS 1.1/Client Enabled=0 DisabledByDefault=1
TLS 1.2/Server Enabled=1 DisabledByDefault=0
TLS 1.2/Client Enabled=1 DisabledByDefault=0
TLS 1.3/Server Enabled=1 DisabledByDefault=0
TLS 1.3/Client Enabled=1 DisabledByDefault=0
```

TLS 1.0/1.1'i kapatmak (**yönetici**, **yeniden başlatma**):

```powershell
$base = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols'
foreach ($p in 'TLS 1.0','TLS 1.1') {
	foreach ($side in 'Server','Client') {
		$k = Join-Path $base "$p\$side"
		New-Item -Path $k -Force | Out-Null
		New-ItemProperty -Path $k -Name 'Enabled'           -Value 0 -PropertyType DWord -Force | Out-Null
		New-ItemProperty -Path $k -Name 'DisabledByDefault' -Value 1 -PropertyType DWord -Force | Out-Null
	}
}
```

> **TLS 1.3'ü kapatmayın.** Server 2022 TLS 1.3'ü destekler ve doğrulama
> sırasında gerçekten müzakere edilmiştir (§2.6).

### 2.3 Cipher suite sırasını doğrula

Server 2022 varsayılan sırası HTTP/2 uyumludur ve TLS 1.3 suite'leri ile başlar.
Kontrol:

```powershell
$k = 'HKLM:\SYSTEM\CurrentControlSet\Control\Cryptography\Configuration\Local\SSL\00010002'
(Get-ItemProperty $k).Functions
```

Beklenen ilk girişler (bu makinede ölçülen, toplam **26** suite):

```text
TLS_AES_256_GCM_SHA384
TLS_AES_128_GCM_SHA256
TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384
TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256
TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256
TLS_DHE_RSA_WITH_AES_128_GCM_SHA256
...
```

RC4 / 3DES / EXPORT / NULL suite **yoktur**. Sıra bozulmuşsa (ör. CBC/3DES/RC4
öne geçmişse) düzeltin. Üç yol var:

**a) PowerShell ile (en hızlı, tek makine)** — **yönetici**:

```powershell
# HTTP/2 uyumlu suite'leri en üste taşı (0 = en üst)
Enable-TlsCipherSuite -Name 'TLS_AES_256_GCM_SHA384'                  -Position 0
Enable-TlsCipherSuite -Name 'TLS_AES_128_GCM_SHA256'                  -Position 1
Enable-TlsCipherSuite -Name 'TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384' -Position 2
Enable-TlsCipherSuite -Name 'TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256' -Position 3
Enable-TlsCipherSuite -Name 'TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384'   -Position 4
Enable-TlsCipherSuite -Name 'TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256'   -Position 5
```

`Enable-TlsCipherSuite` dokümanı "yeniden başlatma gerekmez" der; ancak
"Manage TLS" dokümanı cipher sırası değişikliklerinin **sonraki açılışta** etkili
olduğunu belirtir. **Güvenli taraf:** yeniden başlatın.

**b) Group Policy (çok makine / kalıcı)** — **yönetici + GPO yetkisi**:

`Computer Configuration → Administrative Templates → Network → SSL Configuration
Settings → SSL Cipher Suite Order` → *Enabled* → virgülle ayrılmış liste
(**≤ 1023 karakter**). Değişiklik **sonraki açılışta** etkili olur.

**c) MDM / Intune** — `Cryptography/TLSCipherSuites` Policy CSP.

> **Not:** `HKLM\SYSTEM\CurrentControlSet\Services\HTTP\Parameters\EnableHttp2Tls`
> yalnızca **HTTP.sys/IIS** içindir; **Kestrel'i etkilemez**. Kestrel kullanıyoruz,
> bu anahtara dokunmayın.

### 2.4 Kestrel yapılandırması

`appsettings.Production.json` (sır içermez):

```json
{
  "Transport": {
	"Mode": "Tls",
	"GrpcPort": 5001,
	"HealthPort": 5002,
	"Tls": {
	  "CertificatePath": "",
	  "CertificatePassword": "",
	  "CertificateStoreThumbprint": ""
	}
  }
}
```

Sertifika ve parola **ortam değişkeni / user-secrets** ile verilir (bkz. §5).

Kestrel ayarları (kod tarafı, Aşama 1'de uygulanacak):

```csharp
builder.WebHost.ConfigureKestrel(options =>
{
	options.Listen(IPAddress.Any, grpcPort, listen =>
	{
		listen.Protocols = HttpProtocols.Http2;   // gRPC için zorunlu
		listen.UseHttps(httpsOptions =>
		{
			// Server 2022: TLS 1.2 + TLS 1.3
			httpsOptions.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
			httpsOptions.ServerCertificate = LoadCertificate(config);
		});
	});

	options.Listen(IPAddress.Any, healthPort, listen =>
	{
		listen.Protocols = HttpProtocols.Http1;   // health/readiness
	});
});
```

`ConfigureHttpsDefaults` ile ortak ayar:

```csharp
builder.Services.Configure<KestrelServerOptions>(o => { /* portlar */ });
builder.Services.Configure<HttpsConnectionAdapterOptions>(o =>
{
	o.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
	o.ClientCertificateMode = ClientCertificateMode.NoCertificate;
});
```

> **Neden iki port?** Cleartext'te HTTP/1.1 ve HTTP/2 aynı portta sunulamaz
> (ALPN TLS gerektirir). TLS'te tek portta ikisi de sunulabilir; yine de health
> izleme araçlarıyla uyum için ayrı HTTP/1.1 portu kullanıyoruz.

### 2.5 Doğrulama — uçtan uca kanıt

**a) ALPN ve TLS sürümü (istemci tarafı):**

```powershell
curl.exe -v --http2 https://localhost:5001/ 2>&1 | Select-String 'ALPN|SSL connection|HTTP/2'
```

Beklenen çıktı satırları:

```text
* ALPN: server accepted h2
* SSL connection using TLSv1.3 / TLS_AES_256_GCM_SHA384
* using HTTP/2
```

**b) Sunucu tarafı protokol günlüğü:** her gRPC isteğinde
`HttpContext.Request.Protocol` loglanır. Beklenen: `HTTP/2`.

**c) Gerçek gRPC çağrısı:** `Backgammon.TestClient` ile
`dotnet run --project src/Backgammon.TestClient -- --scenario smoke`.

### 2.6 Gerçek Windows Server 2022 üzerinde yapılan doğrulama (kanıt)

> Bu bölümdeki tüm çıktılar **gerçek bir Windows Server 2022 Datacenter**
> makinesinde çalıştırılmıştır (hedef canlı sunucu; IP adresi güvenlik nedeniyle
> bu depoya yazılmamıştır, özel işletim kaydında tutulur). Tahmin veya simülasyon
> yoktur.

**Ortam (ölçülen):**

```text
ProductName : Microsoft Windows Server 2022 Datacenter
Version     : 10.0.20348   Build: 20348   64 bit
Hostname    : WIN-3B7VHG8DSJL
RAM         : 4 GB
.NET        : Microsoft.AspNetCore.App 8.0.34 / 10.0.15
              Microsoft.NETCore.App 8.0.34 / 10.0.15  (SDK kurulu değil)
IIS         : W3SVC Running (80/443 dolu, bkz. §2.8)
```

**Probe uygulaması:** `Microsoft.NET.Sdk.Web`, `net10.0`, Kestrel
`ListenAnyIP(5001, HttpProtocols.Http2 + UseHttps)` ve
`ListenAnyIP(5002, HttpProtocols.Http1)`, `AddMagicOnion()` +
`MapMagicOnionService()`, MagicOnion **7.11.0**, MessagePack **3.1.12**.
İstemci tarafı `GrpcChannel` + `MagicOnionClient.Create`.
Sertifika: **gerçek Let's Encrypt `CN=api.koseli.com.tr`** (WebHosting store,
thumbprint `A4E8E2CE…`), Kestrel'e **store thumbprint** ile verildi (özel anahtar
non-exportable olduğu için PFX'e aktarılmadı — bkz. §3.2 notu).

**a) Sunucu makinesinin kendisinden (loopback) — tam çıktı:**

```text
--- SERVER STDOUT ---
info: Microsoft.Hosting.Lifetime[14] Now listening on: https://[::]:5001
info: Microsoft.Hosting.Lifetime[14] Now listening on: http://[::]:5002
info: Microsoft.Hosting.Lifetime[0] Application started. Press Ctrl+C to shut down.
--- CLIENT (loopback on Server 2022) ---
RESULT=PASS
URL=https://127.0.0.1:5001
ECHO=hello-from-WIN-3B7VHG8DSJL
HTTP_PROTOCOL=HTTP/2
TLS_VERSION=Tls13
SERVER_OS=Microsoft Windows 10.0.20348
```

**b) Sunucu makinesinden gerçek alan adı ile (tam zincir doğrulama):**

```text
RESULT=PASS
URL=https://api.koseli.com.tr:5001
ECHO=hello-from-WIN-3B7VHG8DSJL
HTTP_PROTOCOL=HTTP/2
TLS_VERSION=Tls13
SERVER_OS=Microsoft Windows 10.0.20348
```

**c) Geliştirme makinesinden internet üzerinden (gerçek ağ yolu):**

```text
RESULT=PASS
URL=https://api.koseli.com.tr:5001
ECHO=hello-from-DESKTOP-2T0QNN5
HTTP_PROTOCOL=HTTP/2
TLS_VERSION=Tls12
SERVER_OS=Microsoft Windows 10.0.20348
```

> **Neden internet testinde `Tls12`?** Bu bir **istemci tarafı** kısıtıdır:
> geliştirme makinesi Windows 10 (19045) Schannel'i TLS 1.3 istemcisi olarak
> desteklemez. Sunucu TLS 1.3'ü sunmaktadır — loopback kanıtı (`Tls13`) bunu
> doğrular. Android/IL2CPP istemcisi TLS 1.3 kullanabilir.

**d) Sunucu tarafı günlük (protokol sunucuda da doğrulandı):**

```text
info: Microsoft.AspNetCore.Hosting.Diagnostics[1] Request starting HTTP/2 POST https://api.koseli.com.tr:5001/IProbeService/Ping - application/grpc -
info: Microsoft.AspNetCore.Routing.EndpointMiddleware[0] Executing endpoint 'gRPC - /IProbeService/Ping'
info: Microsoft.AspNetCore.Hosting.Diagnostics[2] Request finished HTTP/2 POST https://api.koseli.com.tr:5001/IProbeService/Ping - 200 - application/grpc 1.9278ms
```

`HTTP_PROTOCOL` değeri **sunucu tarafında** `HttpContext.Request.Protocol`,
`TLS_VERSION` ise `ITlsHandshakeFeature.Protocol` üzerinden okunup yanıtla geri
gönderilmiştir; yani protokol ve TLS sürümü sunucu tarafından da doğrulanmıştır.

**e) Cipher suite politikası (ölçülen, toplam 26):**

```text
  0  TLS_AES_256_GCM_SHA384
  1  TLS_AES_128_GCM_SHA256
  2  TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384
  3  TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256
  4  TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
  5  TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256
  6  TLS_DHE_RSA_WITH_AES_128_GCM_SHA256
```

RC4 / 3DES / EXPORT / NULL suite **yoktur**; ilk 6'sı HTTP/2 uyumlu AEAD'dir.

**f) TLS sürüm kabul testi (internetten, IIS 443, gerçek CA sertifikaları):**

```text
curl --tlsv1.2 --tls-max 1.2 https://api.koseli.com.tr/weatherforecast
  -> http_version=1.1 ssl_verify=0 code=200
curl --tlsv1.1 --tls-max 1.1 ...
  -> Recv failure: Connection was reset        (KAPALI)
curl --tlsv1.0 --tls-max 1.0 ...
  -> Recv failure: Connection was reset        (KAPALI)
```

**g) Tüm siteler internetten (gerçek CA sertifikaları):**

```text
https://koseli.com.tr/                     -> 200  ssl_verify=0
https://www.koseli.com.tr/                 -> 200  ssl_verify=0
https://posta.koseli.com.tr/               -> 302  ssl_verify=0
https://adminposta.koseli.com.tr/          -> 302  ssl_verify=0
https://api.koseli.com.tr/weatherforecast  -> 200  ssl_verify=0
```

**Sonuç:** Windows Server 2022 üzerinde **HTTP/2 over TLS, ALPN `h2`, TLS 1.3 ve
HTTP/2 uyumlu cipher suite ile gerçek MagicOnion gRPC çağrısı başarılıdır** —
hem loopback hem internet üzerinden. **Plan B'ye (bkz. §10) gerek yoktur.**

### 2.6.1 Oyun sunucusu alan adı ile doğrulama (`game.koseli.com.tr`)

§2.6'daki kanıt `api.koseli.com.tr` sertifikasıyla alınmıştı. Oyun sunucusu
**`game.koseli.com.tr`** üzerinde yayınlanacağı için aynı doğrulama, o alan adına
ait **gerçek Let's Encrypt sertifikasıyla** (WebHosting store, thumbprint
`A8C8D0A024CAC16D8048EA1D37FCC3265E158011`, geçerlilik bitişi 2027-02-12)
tekrarlandı.

**DNS (ölçülen):** `game.koseli.com.tr` → `A` → canlı sunucu IP'si (TTL 3600),
hem genel DNS'ten hem sunucunun kendi DNS'inden aynı sonuç.

**Probe:** `net10.0` Kestrel, `ListenAnyIP(5443, Http1AndHttp2 + UseHttps)` ve
`ListenAnyIP(5444, Http2)` (h2c), `AddGrpcHealthChecks()` +
`MapGrpcHealthChecksService()`. Sertifika Kestrel'e **store thumbprint** ile
verildi. Her istekte `HttpContext.Request.Protocol`,
`ITlsHandshakeFeature.Protocol` ve `ITlsHandshakeFeature.NegotiatedCipherSuite`
loglandı.

**a) Geliştirme makinesinden internet üzerinden, tam sertifika doğrulaması
(`--insecure` YOK):**

```text
CLIENT OK url=https://game.koseli.com.tr:5443 status=Serving
```

Sunucu tarafı günlük:

```text
REQ POST /grpc.health.v1.Health/Check | http=HTTP/2 | tls=Tls12 | cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384 | remote=::ffff:<geliştirme-makinesi-IP>
info: Microsoft.AspNetCore.Hosting.Diagnostics[2] Request finished HTTP/2 POST https://game.koseli.com.tr:5443/grpc.health.v1.Health/Check - 200 - application/grpc 168.5532ms
```

**b) Sunucunun kendisinden loopback (varsayılan TLS 1.2+1.3):**

```text
CLIENT OK url=https://127.0.0.1:5443 status=Serving
REQ POST /grpc.health.v1.Health/Check | http=HTTP/2 | tls=Tls13 | cipher=TLS_AES_256_GCM_SHA384 | remote=::ffff:127.0.0.1
```

**c) Sunucunun kendisinden loopback, TLS 1.3 zorlanmış (`SslProtocols.Tls13`):**

```text
CLIENT OK url=https://127.0.0.1:5443 status=Serving
REQ POST /grpc.health.v1.Health/Check | http=HTTP/2 | tls=Tls13 | cipher=TLS_AES_256_GCM_SHA384 | remote=::ffff:127.0.0.1
```

**d) h2c (şifresiz HTTP/2, geliştirme profili) — loopback:**

```text
CLIENT OK url=http://127.0.0.1:5444 status=Serving
REQ POST /grpc.health.v1.Health/Check | http=HTTP/2 | tls=none | cipher=none | remote=::ffff:127.0.0.1
```

**Özet tablo (ölçülen):**

| Yol | HTTP | TLS | Cipher |
| --- | --- | --- | --- |
| İnternet → `game.koseli.com.tr:5443` (tam doğrulama) | `HTTP/2` | `Tls12` | `TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384` |
| Loopback `:5443` (varsayılan) | `HTTP/2` | `Tls13` | `TLS_AES_256_GCM_SHA384` |
| Loopback `:5443` (TLS 1.3 zorunlu) | `HTTP/2` | `Tls13` | `TLS_AES_256_GCM_SHA384` |
| Loopback `:5444` (h2c) | `HTTP/2` | — | — |

> **Neden internet testinde `Tls12`?** Bu **istemci tarafı** bir kısıttır, sunucu
> tarafı değil. Geliştirme makinesi Windows 10 (build 19045) Schannel'inde
> `HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.3`
> anahtarı **yoktur** (ölçüldü) — yani Windows 10'da TLS 1.3 istemci olarak
> varsayılan kapalıdır. Sunucu TLS 1.3'ü sunmaktadır; loopback kanıtı (`Tls13`)
> bunu doğrular. TLS 1.3 istemci tarafında açmak için (**yönetici**, **yeniden
> başlatma**):
>
> ```powershell
> $k = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.3\Client'
> New-Item -Path $k -Force | Out-Null
> New-ItemProperty -Path $k -Name 'Enabled'           -Value 1 -PropertyType DWord -Force | Out-Null
> New-ItemProperty -Path $k -Name 'DisabledByDefault' -Value 0 -PropertyType DWord -Force | Out-Null
> ```
>
> Bu **zorunlu değildir**: TLS 1.2 + `TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384`
> (AEAD, PFS) HTTP/2 için tam uyumludur ve Android/IL2CPP istemcisi için de
> yeterlidir. Yalnızca TLS 1.3 zorlamak isteyen istemciler için gereklidir.

**Temizlik:** Probe uygulaması, geçici `BG-TLS-Probe-5443` güvenlik duvarı
kuralı ve `C:\Temp\bg-tls-*` klasörleri doğrulama sonunda **silinmiştir**
(ölçüldü: kural sayısı 0, klasör yok).

### 2.7 Bu makinede UYGULANAMAYAN / UYGULANMAYAN adımlar

| Adım | Durum | Neden | Etki |
| --- | --- | --- | --- |
| §2.1 OS sürümü doğrulama | ✅ Uygulandı | Build 20348 | — |
| §2.2 TLS 1.2/1.3 etkin | ✅ Uygulandı | Kayıt anahtarları `Enabled=1` | — |
| §2.2 TLS 1.0/1.1 kapatma | ✅ **Uygulandı** | `Enabled=0, DisabledByDefault=1`; internetten doğrulandı | — |
| §2.3 cipher sırası | ✅ Uygulandı | 6 zayıf cipher devre dışı, 26 suite kaldı, TLS 1.3 başta | — |
| §2.3(b) GPO cipher sırası | ➖ Kapsam dışı | Makine WORKGROUP'ta, domain GPO yok | Yok — yerel politika yeterli |
| Schannel EventLogging | ➖ Kapsam dışı | Yalnızca tanılama amaçlı | Yok |
| TLS 1.3 doğrulaması | ✅ Uygulandı | Loopback'te `Tls13` müzakere edildi | — |
| Gerçek CA sertifikası | ✅ Uygulandı | 4 adet Let's Encrypt sertifikası bağlı, `ssl_verify=0` | — |

Tahminle ilerlenmedi; uygulanamayan/uygulanmayan her adım yukarıda gerekçesiyle
listelendi.

### 2.8 Canlı sunucu paylaşım uyarısı (ölçülen)

Doğrulama yapılan makine **boş bir staging sunucusu değil, canlı bir üretim
sunucusudur**. Üzerinde şunlar çalışıyor:

```text
IIS siteleri : MailEnable WebMail, MailEnable WebAdmin,
               koseli, koseliapi, korsanski
80/443       : birden fazla site binding'i (posta./adminposta./koseli.com.tr/
               www.koseli.com.tr/api./korsanski.koseli.com.tr)
Sertifika    : 5 adet Let's Encrypt (koseli, posta, adminposta, api, korsanski)
SQL Server   : 2022 Developer (MSSQLSERVER)
Mail         : MailEnable 10.62 (25/110/143/465/993/995)
Node.js      : tmdb-embed-api (NSSM servisi, port 8787)
Zaman dilimi : Turkey Standard Time
```

**Sonuçları:**

1. **Port çakışması:** 80 ve 443 HTTP.sys (IIS) tarafından kullanılıyor. Kestrel
   bu portları **alamaz**. Oyun sunucusu ayrı portlarda (varsayılan 5001/5002)
   çalışmalı ve önüne bir ters vekil konmalı ya da ayrı bir IP/alt alan adı
   ayrılmalıdır.
2. **Ortak makine riski:** Oyun sunucusu bu makinede çalışacaksa, bir çökme veya
   bellek baskısı (4 GB RAM) mevcut web/mail/SQL hizmetlerini etkiler. Ayrı makine
   veya en azından kaynak limitleri (`Windows Service` + bellek sınırı) önerilir.
3. **Yeniden başlatma penceresi:** TLS/cipher değişiklikleri yeniden başlatma
   gerektirir; bu, canlı siteler için planlı bakım penceresi demektir.
4. **Sertifika:** ✅ Gerçek CA sertifikaları bağlı ve otomatik yenilenecek
   (win-acme, görev `\win-acme renew`). Ölçülen durum §3.3.1'de.
5. **SQL 1433:** SQL Server `0.0.0.0:1433` üzerinde dinler ama dış erişim
   `BG-SQL-1433-LocalOnly` firewall kuralı (`RemoteAddress=127.0.0.1`) ile
   engellenmiştir. Geliştirme makinesinden `Test-NetConnection -Port 1433` =
   **False** olarak doğrulandı.
6. **Sertifika kapsamı:** ✅ **Çözüldü.** `korsanski` için gerçek Let's Encrypt
   sertifikası alındı (`AD56A1DB…`, bitiş 2027-02-12) ve `*:443:` catch-all
   bağlama ile `IIS:\SslBindings\0.0.0.0!443` varsayılan bağlaması kaldırıldı.
   Eski kendinden imzalı sertifika (`CN=192.227.177.143`) `LocalMachine\My`
   deposundan silindi. **Tüm SSL bağlamaları artık SNI tabanlıdır**; bilinmeyen
   SNI adı veya çıplak IP ile HTTPS bağlantısı TLS katmanında reddedilir
   (`curl` → `000`). Ayrıntı: `04-RESTORE-REPORT.md` §15.1.
7. **WinRM 5985:** ✅ **Kısıtlandı.** Geniş `Windows Remote Management (HTTP-In)`
   kuralları devre dışı; yalnızca `BG-WinRM-5985-AdminOnly` etkin ve
   `RemoteAddress=31.206.125.4` (geliştirici makinesi). Ayrıntı ve kilitlenme
   dersi: §2.9.
8. **DNS tek nokta arızası:** ⚠ **Kısmen çözüldü.** Her iki NS de aynı IP'ye
   işaret ediyor; kalıcı çözüm registrar (Gri Teknoloji) panel erişimi
   gerektiriyor. Uygulanan ara çözümler: §2.10.

### 2.9 WinRM erişimini yönetici IP'sine kısıtlama

> ⚠ **Bu işlem sizi sunucudan kilitleyebilir.** Bant dışı bir yol (SMB `C$`
> paylaşımı veya RDP) hazır olmadan çalıştırmayın.

**Doğru sıra — kısıtlı kuralı ÖNCE oluştur ve doğrula, geniş kuralları AYRI
adımda kapat:**

```powershell
# 1) Kısıtlı kuralı oluştur (tek başına, ayrı bir Invoke-Command bloğunda)
New-NetFirewallRule -DisplayName 'BG-WinRM-5985-AdminOnly' `
  -Group 'Backgammon Server' `
  -Description 'WinRM HTTP 5985 - admin dev IP only' `
  -Direction Inbound -Protocol TCP -LocalPort 5985 -Action Allow `
  -RemoteAddress 31.206.125.4 -Profile Any

# 2) Kuralın gerçekten etkin olduğunu DOĞRULA
Get-NetFirewallRule -DisplayName 'BG-WinRM-5985-AdminOnly' |
  Select-Object DisplayName,Enabled,Action,Profile

# 3) Yeni bir PSSession ile erişimin hâlâ çalıştığını DOĞRULA
Test-NetConnection -ComputerName 192.227.177.143 -Port 5985

# 4) ANCAK ONDAN SONRA geniş kuralları kapat
Disable-NetFirewallRule -DisplayName 'Windows Remote Management (HTTP-In)'
Disable-NetFirewallRule -DisplayName 'Windows Remote Management (HTTP-In)' -Profile Public
Disable-NetFirewallRule -DisplayName 'BG-WinRM-5985'
```

**Beklenen son durum:**

| Kural | Enabled | Action | Remote | Profile |
|---|---|---|---|---|
| `WINRM-HTTP-In-TCP` | False | Allow | Any | Domain, Private |
| `WINRM-HTTP-In-TCP-PUBLIC` | False | Allow | LocalSubnet | Public |
| `BG-WinRM-5985` | False | Allow | Any | Any |
| **`BG-WinRM-5985-AdminOnly`** | **True** | Allow | **31.206.125.4** | Any |

**Kilitlenirseniz — bant dışı kurtarma (SMB + WMI/DCOM):**

```powershell
$cred = Get-Credential
New-PSDrive -Name S -PSProvider FileSystem -Root '\\192.227.177.143\C$' -Credential $cred
Set-Content S:\Temp\winrm-fix.ps1 -Value $script -Encoding UTF8

# New-CimSession varsayılan olarak WinRM kullanır — DCOM'a zorlayın
$opt = New-CimSessionOption -Protocol Dcom
$cs  = New-CimSession -ComputerName 192.227.177.143 -Credential $cred -SessionOption $opt
Invoke-CimMethod -CimSession $cs -ClassName Win32_Process -MethodName Create `
  -Arguments @{ CommandLine = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Temp\winrm-fix.ps1' }
```

**Tuzaklar:**

- `New-NetFirewallRule` **`-DisplayGroup` parametresini kabul etmez** — doğrusu
  `-Group`. Yanlış parametre verirseniz kural oluşmaz ama geniş kurallar
  kapanmış olur → kilitlenme.
- `New-CimSession` varsayılan olarak **WinRM** kullanır; WinRM kapalıyken
  `-SessionOption (New-CimSessionOption -Protocol Dcom)` **zorunludur**.
- `Invoke-Command` ile başlatılan süreçler oturum kapanınca ölür; kalıcı iş için
  `Invoke-CimMethod Win32_Process Create` veya SYSTEM olarak zamanlanmış görev
  kullanın.

### 2.10 DNS dayanıklılığı

`koseli.com.tr` için **her iki yetkili NS de aynı sunucuya ve aynı IP'ye**
(`192.227.177.143`) işaret eder. Sunucu düşerse alan adı tamamen çözümlenemez
hâle gelir. Kalıcı çözüm registrar delegasyonunu değiştirmektir; registrar
**Gri Teknoloji A.Ş.** (NIC `gri15`, +90-312-4727474), panel
`https://www.reg.com.tr` (WHMCS, SMS 2FA zorunlu).

> **Registrar paneli incelemesi (2026-11-14):** `reg.com.tr` **DNS barındırma
> hizmeti vermiyor.** Domain detay sayfasındaki "Gelişmiş DNS" bağlantısı aynı
> sayfaya dönüyor; panelde yalnızca `tabOverview`, `tabAutorenew`,
> `tabNameservers`, `tabReglock`, `tabRelease`, `tabAddons` sekmeleri var ve
> `tabAddons` sadece e-posta paketleri satıyor. Yani A/MX/TXT kaydı girebileceğimiz
> bir arayüz **yok**; delegasyonu reg.com.tr'ye çevirmek domaini kayıtsız
> bırakır. Bu yüzden "registrar'ın kendi DNS'i" seçeneği **elendi**.

Bu makinede uygulanan ara çözümler:

```powershell
# 1) DNS servis kurtarma politikası (3 kademeli otomatik yeniden başlatma)
sc.exe failure DNS reset= 86400 actions= restart/60000/restart/120000/restart/300000

# 2) Watchdog: 5 dakikada bir zone'u sorgular, cevap yoksa DNS'i yeniden başlatır
#    Görev: BG-DNS-Watchdog (SYSTEM)  ->  C:\tools\bg-dns-watchdog.ps1
#    Log : C:\Logs\dns-watchdog.log   (sağlıklıyken sessiz)

# 3) Günlük zone yedeği (03:30, 30 gün saklama)
#    Görev: BG-DNS-ZoneBackup (SYSTEM) ->  C:\tools\bg-dns-backup.ps1
#    Çıktı: C:\Backups\DNS\<zaman damgası>\<zone>.dns
#    Log  : C:\Logs\dns-backup.log
```

> **`dnscmd /zoneexport` tuzağı:** çıktıyı `C:\Windows\System32\dns\<zone>.dns`
> olarak yazarsanız **canlı zone dosyasının üzerine yazarsınız**. Yedek betiği bu
> yüzden `<zone>-export.txt` gibi farklı bir ad kullanıp sonra siliyor.
> `Export-DnsServerZone` bu sunucuda çalışmıyor (`Failed to export the zone
> content`).

**Zone durumu (doğrulanmış):** `@`, `adminposta`, `api`, `korsanski`, `ns1`,
`ns2`, `posta`, `www` → hepsi `192.227.177.143`. Eski sunucu hostname kaydı
`win-ees13c2cg49` silindi. NS kayıtları `ns1`/`ns2.koseli.com.tr`.

**Kalıcı çözüm seçenekleri** (registrar erişimi alındığında):

| Seçenek | Artı | Eksi |
|---|---|---|
| **A. Cloudflare (ücretsiz)** | Gerçek anycast, 2+ NS, DDoS koruması, ücretsiz | Mail/SPF/DKIM elle taşınır; proxy modu gRPC'yi bozar → **DNS-only** kalmalı |
| **B. İkincil DNS (AXFR)** | Zone tek yerde kalır | Sunucu düşerse ikincil eski veriyi sunar; A kaydı hâlâ ölü IP'yi gösterir |
| **C. İkinci sunucu** | Gerçek yedeklilik | Ek maliyet + yönetim |

> B ve C DNS'i kurtarır ama **hizmeti** kurtarmaz. Gerçek iş sürekliliği için
> ikinci bir uygulama sunucusu + yük dengeleyici gerekir (Aşama 1 kapsamı dışı).

**Karar (2026-11-14): D — delegasyon şimdilik değiştirilmiyor.** Registrar
paneline erişim var ve NS değişikliği teknik olarak mümkün, ancak reg.com.tr'de
DNS barındırma olmadığı için tek gerçek aday Cloudflare'di; kullanıcı bu aşamada
taşıma yapmamayı seçti. Mevcut azaltıcılar (servis kurtarma politikası, 5 dk
watchdog, günlük zone yedeği) yeterli kabul edildi. Karar ADR-019'da kayıtlı;
taşıma gerekirse aşağıdaki adımlar hazır.

**Cloudflare'e taşıma prosedürü (ileride gerekirse):**

1. Cloudflare'de `koseli.com.tr` zone'u oluştur, atanan 2 NS'i not et.
2. Zone dosyasından kayıtları içe aktar (`C:\Backups\DNS\<stamp>\koseli.com.tr.dns`
   veya repo dışı kasadaki `dns\koseli.com.tr.dns`):
   `A @/www/posta/adminposta/api/korsanski → 192.227.177.143` (**DNS-only,
   proxy KAPALI** — proxy gRPC/HTTP2'yi bozar), `MX 10 posta.koseli.com.tr`,
   `TXT @ v=spf1 a mx ip4:192.227.177.143 ~all`, `TXT _dmarc`, DKIM `test._domainkey`.
3. `reg.com.tr` → Domain Detayları → **DNS Değiştir** sekmesi
   (`POST /clientarea.php?action=domaindetails`, alanlar: `token`, `id=3706`,
   `sub=savens`, `referrer=clientarea`, `nschoice=custom`, `ns1..ns5`).
4. `Resolve-DnsName -Type NS -Server 1.1.1.1 koseli.com.tr` ile yayılımı doğrula.
5. Yayılım tamamlanana kadar yerel DNS'i **kapatma**; sonra `BG-DNS-Watchdog` ve
   `BG-DNS-ZoneBackup` görevlerini kaldır.

---
## 3. Sertifika alma ve yenileme

### 3.1 Geliştirme

```powershell
dotnet dev-certs https --clean
dotnet dev-certs https --trust
dotnet dev-certs https -ep "$env:USERPROFILE\.aspnet\https\backgammon-dev.pfx" -p "<parola>"
```

Unity istemcisi `YetAnotherHttpHandler` **OS sertifika deposunu kullanmaz**
(Mozilla webpki kökleri). Geliştirmede:
- `RootCertificates` ile dev sertifikasının PEM'ini verin, **veya**
- yalnızca geliştirmede `SkipCertificateVerification = true`.

### 3.2 Canlı (önerilen: Let's Encrypt / ACME veya kurumsal CA)

1. DNS A kaydı: `game.example.com` → sunucu IP.
2. Sertifika alımı (ör. `win-acme`):
   ```powershell
   .\wacs.exe --target manual --host game.example.com `
	   --store pemfiles --pemfilespath C:\Certs --accepttos
   ```
3. PFX'e dönüştür ve özel anahtarı koru:
   ```powershell
   $pwd = Read-Host -AsSecureString 'PFX parolası'
   openssl pkcs12 -export -out C:\Certs\backgammon.pfx `
	   -inkey C:\Certs\game.example.com-key.pem `
	   -in C:\Certs\game.example.com-crt.pem -passout pass:$pwd
   ```
4. Servis hesabına okuma izni:
   ```powershell
   icacls C:\Certs\backgammon.pfx /grant "NT AUTHORITY\NetworkService:(R)"
   ```
5. Sertifikayı yapılandırmaya bağla (ortam değişkeni, §5).
6. Servisi yeniden başlat: `Restart-Service BackgammonServer`.

> **Önemli — non-exportable özel anahtar.** `win-acme` ile alınan sertifikaların
> özel anahtarı varsayılan olarak **non-exportable**'dır; `Export-PfxCertificate`
> "Cannot export non-exportable private key" hatası verir. Bu durumda PFX üretmek
> yerine Kestrel'e **sertifika deposu + thumbprint** verin:
>
> ```csharp
> using var store = new X509Store(StoreName.WebHosting, StoreLocation.LocalMachine);
> store.Open(OpenFlags.ReadOnly);
> var cert = store.Certificates
>     .Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false)
>     .Single();
> ```
>
> Yapılandırma: `Kestrel:Certificates:Default:StoreName=WebHosting`,
> `StoreLocation=LocalMachine`, `Thumbprint=<thumbprint>`. Bu yöntem bu makinede
> doğrulanmıştır (§2.6).

### 3.3 Yenileme

- ACME istemcisini **zamanlanmış görev** olarak kurun (60 günde bir).
- Yenileme sonrası `Restart-Service BackgammonServer` çalıştırın (Kestrel
  sertifikayı başlangıçta okur).
- Sertifika bitişine **30 gün** kala uyarı veren bir izleme ekleyin.

#### 3.3.1 Bu makinede ölçülen yenileme durumu

Yenileme yapılandırmaları `C:\ProgramData\win-acme\acme-v02.api.letsencrypt.org\`
altında **4 adet** `*.renewal.json` olarak mevcut ve hepsi IIS'te bağlı
thumbprint'lerle eşleşiyor:

```text
-4048dSknUWF2MzpeKImLA  posta.koseli.com.tr        -> 603AD47C…  SiteId 5
57NNhInoOkOs2QSgRNlL9A  adminposta.koseli.com.tr  -> 0E6B3815…  SiteId 6
mmKbNEEmC0m6N0xpu9Mdjw  koseli.com.tr + www       -> 491F3DC9…  SiteId 2
rw4GHiARA0-pu-uUlnvNkg  api.koseli.com.tr         -> A4E8E2CE…  SiteId 3
```

`wacs.exe --renew` çalıştırıldı → **EXITCODE=0**, ACME hesabına bağlandı
(`acct/3998732952`), 4 yenileme de ayrıştırıldı:

```text
Renewal [Manual] posta.koseli.com.tr       is due after 2027/1/8
Renewal [Manual] adminposta.koseli.com.tr  is due after 2027/1/8
Renewal [Manual] koseli.com.tr             is due after 2027/1/8
Renewal [Manual] api.koseli.com.tr         is due after 2027/1/8
```

Zamanlanmış görev `\win-acme renew (acme-v02.api.letsencrypt.org)` durumu
**Ready**, sonraki çalışma **15.11.2026 09:19**, rastgele gecikme 4 saat,
`RenewalDays=55`.

> **Dikkat:** Yenileme yapılandırmaları `C:\win-acme` altında **değil**,
> `C:\ProgramData\win-acme\<endpoint>\` altındadır. `C:\win-acme` içinde
> yalnızca `wacs.exe` ve `settings.json` bulunur. Yanlış dizine bakıp "yenileme
> yok" sonucuna varmayın.

#### 3.3.2 Artık sertifika temizliği

WebHosting deposunda eski sunucudan kalan **4 artık sertifika** silindi
(hiçbiri IIS'te bağlı değildi):

```text
SİLİNDİ  DB2ADD0F…  CN=koseli.com.tr             21.12.2026
SİLİNDİ  D0FC42B3…  CN=koseli.com.tr             12.02.2027 15:40:25  (491F3DC9 ile değiştirildi)
SİLİNDİ  964CA98D…  CN=posta.koseli.com.tr       11.02.2027
SİLİNDİ  10050370…  CN=adminposta.koseli.com.tr  11.02.2027
```

Kalan 4 sertifika (hepsi IIS'e bağlı, hepsi **12.02.2027**'de doluyor):

```text
491F3DC9…  CN=koseli.com.tr             -> koseli (4 bağlama)
A4E8E2CE…  CN=api.koseli.com.tr         -> koseliapi
603AD47C…  CN=posta.koseli.com.tr       -> MailEnable WebMail
0E6B3815…  CN=adminposta.koseli.com.tr  -> MailEnable WebAdmin
```

Temizlik sonrası site sağlığı (internetten):

```text
https://koseli.com.tr/                     -> 200  ssl_verify=0
https://www.koseli.com.tr/                 -> 200  ssl_verify=0
https://posta.koseli.com.tr/               -> 302  ssl_verify=0
https://adminposta.koseli.com.tr/          -> 302  ssl_verify=0
https://api.koseli.com.tr/weatherforecast  -> 200  ssl_verify=0
```

---

## 4. Windows Service kurulum/kaldırma

### 4.1 Yayınlama

```powershell
dotnet publish src\Backgammon.Server\Backgammon.Server.csproj `
	-c Release -r win-x64 --self-contained false `
	-o C:\BackgammonServer
```

Framework-dependent için `Backgammon.Server.csproj` içinde:

```xml
<PropertyGroup>
  <IsTransformWebConfigDisabled>true</IsTransformWebConfigDisabled>
</PropertyGroup>
```

### 4.2 Kurulum (**yönetici**)

```powershell
$exe = 'C:\BackgammonServer\Backgammon.Server.exe'
New-Service -Name 'BackgammonServer' `
	-BinaryPathName "`"$exe`" --contentRoot `"C:\BackgammonServer`"" `
	-DisplayName 'Backgammon Game Server' `
	-Description 'Authoritative backgammon match server (Kestrel, gRPC/HTTP2).' `
	-StartupType Automatic
Start-Service -Name 'BackgammonServer'
Get-Service -Name 'BackgammonServer'
```

Servis hesabı olarak `NetworkService` yerine özel bir hesap kullanacaksanız
`-Credential` verin ve hesaba **"Log on as a service"** hakkı tanıyın
(`secpol.msc → Local Policies → User Rights Assignment`).

### 4.3 Kaldırma (**yönetici**)

```powershell
Stop-Service -Name 'BackgammonServer' -Force
sc.exe delete 'BackgammonServer'
```

### 4.4 Güncelleme

```powershell
Stop-Service -Name 'BackgammonServer'
# yeni sürümü C:\BackgammonServer üzerine kopyala
Start-Service -Name 'BackgammonServer'
```

Zarif kapanış: `Stop-Service` SIGTERM eşdeğeri gönderir; uygulama
`IHostApplicationLifetime` ile aktif maçları kaydeder (Aşama 1.9).

---

## 5. Yapılandırma ve sırlar

**Kural: repoda sır yok.** Sırlar yalnızca ortam değişkeni veya user-secrets ile.

### 5.1 Geliştirme

```powershell
cd src\Backgammon.Server
dotnet user-secrets init
dotnet user-secrets set "Authentication:Jwt:SigningKey" "<en az 32 baytlık rastgele>"
dotnet user-secrets set "Authentication:DevicePepper" "<rastgele>"
dotnet user-secrets set "Transport:Tls:CertificatePassword" "<pfx parolası>"
```

Rastgele değer üretmek için:

```powershell
[Convert]::ToBase64String((1..48 | ForEach-Object { Get-Random -Max 256 }))
```

### 5.2 Canlı (Windows Service)

Servis ortam değişkenleri **makine** düzeyinde verilir (**yönetici**):

```powershell
[Environment]::SetEnvironmentVariable('Authentication__Jwt__SigningKey', '<değer>', 'Machine')
[Environment]::SetEnvironmentVariable('Authentication__DevicePepper', '<değer>', 'Machine')
[Environment]::SetEnvironmentVariable('Transport__Tls__CertificatePassword', '<değer>', 'Machine')
Restart-Service -Name 'BackgammonServer'
```

> `__` (çift alt çizgi) .NET yapılandırma hiyerarşisinde `:` yerine kullanılır.

### 5.3 Şablon

`appsettings.Secrets.example.json` yalnızca **anahtar isimlerini** gösterir;
değerler boştur. Gerçek dosya `appsettings.Secrets.json` adıyla tutulur ve
`.gitignore` ile hariç tutulur.

### 5.4 Zorunlu yapılandırma anahtarları

| Anahtar | Zorunlu | Açıklama |
| --- | --- | --- |
| `Authentication:Jwt:SigningKey` | ✅ | ≥ 32 bayt; yoksa başlatma reddedilir |
| `Authentication:DevicePepper` | ✅ | Cihaz kimliği hash tuzu |
| `Transport:Mode` | ✅ | `Tls` veya `H2C` |
| `Transport:Tls:CertificatePath` / `CertificatePassword` | TLS'te ✅ | PFX |
| `Persistence:ConnectionString` | ✅ | SQLite yolu veya PostgreSQL |
| `Matchmaking:BotFallbackSeconds` | ❌ | Varsayılan 10 |
| `Match:DisconnectGraceSeconds` | ❌ | Varsayılan 60 |

`Production` ortamında `Transport:Mode=H2C` ise uygulama **başlamaz** (fail-fast).

---

## 6. Yedekleme ve geri yükleme

### 6.0 SQLite WAL modu — yedeklemeden önce okuyun

Sunucu, eşzamanlı yazıcıları serileştirmemek için veritabanını **WAL modunda**
açar (`PRAGMA journal_mode=WAL`, `synchronous=NORMAL`, `busy_timeout=15000`).
Bunun iki sonucu vardır:

- Veritabanı klasöründe `backgammon.db` yanında `backgammon.db-wal` ve
  `backgammon.db-shm` dosyaları **normaldir** ve silinmemelidir.
- **Çalışırken `backgammon.db` dosyasını düz `Copy-Item` ile kopyalamayın.** WAL dosyasındaki son
  işlemler kopyaya girmez ve tutarsız bir yedek elde edersiniz. Her zaman
  aşağıdaki `VACUUM INTO` yöntemini (veya servisi durdurup üç dosyayı birlikte
  kopyalamayı) kullanın.

### 6.1 Otomatik yedekleme (kurulu)

Bu makinede **günlük otomatik yedekleme çalışıyor**. Zamanlanmış görev:
`BG-Backup-All`, her gün **03:45** (Türkiye saati), `SYSTEM` olarak, en yüksek
yetkiyle. DNS zone yedeği (03:30) ile çakışmaz.

| Bileşen | Yöntem | Tipik boyut |
| --- | --- | --- |
| SQL Server kullanıcı DB'leri | `BACKUP DATABASE ... WITH COMPRESSION, CHECKSUM` | 8,9 MB |
| MailEnable posta kutuları | `robocopy` + ZIP | 65,7 MB |
| MailEnable yapılandırması | ZIP | 0,02 MB |
| IIS `applicationHost.config` | doğrudan kopya | 0,07 MB |
| IIS site içerikleri (5 site) | ZIP (site başına) | 86,5 MB |
| DNS zone'ları | `dnscmd /zoneexport` | < 0,01 MB |
| Backgammon SQLite DB | `sqlite3 VACUUM INTO` (WAL güvenli) | değişken |
| **Toplam** | | **~161 MB** |

Süre: **25–95 saniye**.

**Saklama: TEK SET.** Sunucuda disk alanı kısıtlı olduğu için her çalıştırma
önceki yedeğin **üzerine yazar**. Diskte her zaman yalnızca
`C:\Backups\Current` bulunur; ayak izi sabit **~161 MB**.

**Neden "önce sil, sonra yaz" değil:** yeni set `C:\Backups\Staging` içinde
kurulur ve **tüm bileşenler başarılı olduktan sonra** `Current` ile yer
değiştirir. Böylece:

- Yedek alınırken diskte geçici olarak 2 set bulunur (~322 MB, çalışma
  süresince), sonunda tek sete düşer.
- Bir bileşen başarısız olursa staging **atılır** ve **önceki iyi yedek
  korunur**. "Önce sil" yaklaşımında bu durumda hiç yedek kalmazdı.

**Bütünlük:** her set `manifest.json` içinde dosya başına SHA256 taşır.
`Restore-All.ps1 -Verify` bunları yeniden hesaplar.

**Alan koruması:** yedek öncesi boş alan ölçülür; 5 GB'ın altındaysa çalışma
**hiç başlamaz** ve mevcut sete dokunulmaz (çıkış kodu 1). Yedek sonrası boş
alan yine 5 GB altındaysa günlüğe `WARN` yazılır (yedek geçerlidir).

**Günlükler:** `C:\Backups\logs\backup-<stamp>.log`, 60 gün saklanır.

Klasör düzeni:

```text
C:\Backups\
├── Current\                        <- TEK yedek seti (her gün üzerine yazılır)
│   ├── manifest.json
│   ├── sql\{deneme,KorsanFlixDB,SmartMoneyDB}.bak
│   ├── mail\{postoffices,config}.zip
│   ├── iis\{applicationHost.config,sites.json,site-01..05.zip}
│   ├── dns\{koseli.com.tr,177.227.192.in-addr.arpa}.dns
│   └── game\backgammon.db          (oyun sunucusu veritabanı, VACUUM INTO ile)
├── Staging\                        <- yalnızca çalışma sırasında dolu
├── DNS\                            <- BG-DNS-ZoneBackup (03:30)
└── logs\backup-*.log
```

> **Kabul edilen risk:** tek set tutulduğu için, yedeğin alındığı andan
> itibaren 24 saat içinde fark edilmeyen bir veri bozulmasında geri dönülecek
> ikinci bir nesil yoktur. Bu, disk alanı kısıtı nedeniyle bilinçli bir
> tercihtir (`DECISIONS.md` ADR-025). Yedekler **saha dışına kopyalanmaz**;
> disk arızası veya fidye yazılımı hem canlı veriyi hem yedeği siler.

### 6.2 Kurulum / yeniden kurulum

Betikler `scripts\backup\` altında, sunucuda `C:\Services\Backup\` içine
kopyalanır. `sqlite3.exe` → `C:\Tools\sqlite3.exe` (sqlite.org, `sqlite-tools-win-x64`).

```powershell
# Yönetici PowerShell, sunucuda
Copy-Item .\scripts\backup\*.ps1 C:\Services\Backup\ -Force
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Install-BackupTask.ps1
```

Görevi kaldırma:

```powershell
Unregister-ScheduledTask -TaskName 'BG-Backup-All' -Confirm:$false
```

### 6.3 Elle yedek alma

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Backup-All.ps1
```

Parametreler: `-MinFreeGb`, `-SkipSql`, `-SkipMail`, `-SkipIis`, `-SkipDns`.
Çıkış kodu `0` = başarılı, `1` = en az bir bileşen başarısız (günlüğe ve
`manifest.json`'a yazılır; **önceki yedek korunur**).

### 6.4 Yedek doğrulama

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set C:\Backups\Current -Verify
```

Beklenen: her artefakt için `OK`, sonda `All artefacts verified.`

SQL yedeklerinin gerçekten geri yüklenebilir olduğunu ayrıca doğrulamak için:

```powershell
$set = 'C:\Backups\Current'
$c = New-Object System.Data.SqlClient.SqlConnection("Server=.;Integrated Security=SSPI;TrustServerCertificate=True")
$c.Open()
Get-ChildItem "$set\sql" -Filter *.bak | ForEach-Object {
	$cmd = $c.CreateCommand(); $cmd.CommandTimeout = 600
	$cmd.CommandText = "RESTORE VERIFYONLY FROM DISK = N'$($_.FullName)' WITH CHECKSUM"
	$cmd.ExecuteNonQuery() | Out-Null; "VERIFY OK $($_.Name)"
}
$c.Close()
```

### 6.5 Geri yükleme

`Restore-All.ps1` önce manifest'i doğrular, sonra seçilen bileşenleri geri
yükler. Servis çalışırken geri yüklemeyi **reddeder**.

```powershell
$set = 'C:\Backups\Current'

# Oyun veritabanı
Stop-Service BackgammonServer
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set $set -RestoreGame
Start-Service BackgammonServer

# SQL veritabanları
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set $set -RestoreSql

# IIS (W3SVC durdurulmalı)
Stop-Service W3SVC
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set $set -RestoreIis
Start-Service W3SVC

# MailEnable (ME* servisleri durdurulmalı)
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set $set -RestoreMail
```

`-Force` onay sorularını atlar (otomasyon için).
### 6.6 Oyun veritabanı tek başına

```powershell
& 'C:\Tools\sqlite3.exe' 'C:\BackgammonServer\data\backgammon.db' "VACUUM INTO 'C:\Backups\manual\backgammon.db';"
& 'C:\Tools\sqlite3.exe' 'C:\Backups\manual\backgammon.db' 'PRAGMA integrity_check;'
```

Beklenen: `ok`.
---

## 7. Sağlık kontrolü ve izleme

| Uç nokta | Port | Amaç |
| --- | --- | --- |
| `GET /health/live` | Health (HTTP/1.1) | Süreç canlı mı |
| `GET /health/ready` | Health (HTTP/1.1) | DB erişimi + yapılandırma hazır mı |

```powershell
Invoke-RestMethod http://localhost:5002/health/live
Invoke-RestMethod http://localhost:5002/health/ready
```

Günlükler: `C:\BackgammonServer\logs\backgammon-<tarih>.log`
(Serilog, günlük döner, 14 gün / 100 MB).

Kritik olaylar ayrıca Windows EventLog'a düşer (kaynak: `BackgammonServer`).

---

## 8. Çökme sonrası otomatik yeniden başlatma

```powershell
sc.exe failure 'BackgammonServer' reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe failureflag 'BackgammonServer' 1
sc.exe qfailure 'BackgammonServer'
```

Anlamı: ilk çökmede 5 sn, ikincide 15 sn, sonrakilerde 60 sn sonra yeniden
başlat; sayaç 24 saatte sıfırlanır.

---

## 9. Sorun giderme

| Belirti | Olası neden | Çözüm |
| --- | --- | --- |
| İstemci `HTTP/1.1` görüyor | ALPN pazarlığı olmuyor / TLS yok | §2.2, §2.3; `curl -v --http2` ile doğrula |
| `ERR_HTTP2_INADEQUATE_TRANSPORT_SECURITY` | HTTP/2 uyumsuz cipher önde | §2.3 ile GCM/ECDHE suite'leri öne al |
| `The server returned an invalid or unrecognized response` | h2c'de HTTP/1.1 istemci | İstemcide `Http2Only = true` |
| Unity'de `AuthenticationException` | YetAnotherHttpHandler OS deposunu kullanmıyor | `RootCertificates` (PEM) ver veya dev'de `SkipCertificateVerification` |
| Servis başlamıyor, EventLog'da 1064/7000 | Yol/izin hatası | `--contentRoot` doğru mu, ACL kontrol |
| `NU1902` derleme hatası | MessagePack sürümü | `Directory.Packages.props` 3.1.12 |
| Maç ilerlemiyor, log'da `StaleStateVersion` | İstemci eski sürümle gönderiyor | İstemci snapshot almalı (PROTOCOL §8) |
| Yüksek bellek | StreamingHub yanıt kuyruğu | `StreamingHubResponseQueueMaxLength` / `MaxSize` ayarla |
| SQLite `database is locked` | Eşzamanlı yazma | WAL modu + tek yazıcı; PostgreSQL'e geçiş değerlendir |

Tanılama için Schannel günlüğü (**yönetici**, **yeniden başlatma**):

```powershell
$k = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL'
New-ItemProperty -Path $k -Name 'EventLogging' -Value 1 -PropertyType DWord -Force
```

---

## 10. Plan B: TLS/HTTP2 çalışmazsa

### (a) Ters vekil / TLS sonlandırma

| Seçenek | gRPC'yi HTTP/2 ile uçtan uca taşır mı? | Artı | Eksi |
| --- | --- | --- | --- |
| **nginx** (`grpc_pass`) | ✅ Evet — vekil→arka uç HTTP/2 (h2c veya TLS) | Olgun, yaygın | Ek servis, yapılandırma; `grpc_pass` HTTP/2 gerektirir |
| **HAProxy** (`mode http` + `proto h2`) | ✅ Evet | Yüksek performans, TLS 1.3 | Karmaşık yapılandırma |
| **Caddy** (otomatik TLS) | ✅ Evet | Otomatik sertifika | Windows'ta servis olarak çalıştırma ek iş |
| **YARP** (Kestrel üzerinde) | ✅ Evet | .NET, aynı süreçte | TLS sorununu çözmez (aynı Schannel) |
| **IIS + ARR** (out-of-process) | ❌ **Hayır** — resmi doküman: "the reverse proxy connection to the Kestrel server uses **HTTP/1.1**" → gRPC kırılır | Windows'ta hazır | gRPC için **uygun değil** |
| **IIS in-process** (`hostingModel="inprocess"`) | ✅ Evet — resmi doküman: gRPC için **in-process hosting** + **Windows Server 2022 build 20348+** + TLS 1.2+ | Standart 443, ek port gerekmez | IIS'e bağımlılık; `UseWindowsService` kısıtıyla çelişir |

> **Resmi doğrulama (2026-11-14):**
> `learn.microsoft.com/aspnet/core/host-and-deploy/iis/protocols` — "Requirements
> to run gRPC on IIS: **In-process hosting**; **Windows 11 Build 22000 or later,
> Windows Server 2022 Build 20348 or later**; TLS 1.2 or later." Bu makine
> **build 20348**, yani IIS in-process gRPC **destekleniyor**. Buna karşılık
> out-of-process (ARR) arka uca **HTTP/1.1** ile gider ve gRPC **çalışmaz**.
> Bu yüzden ADR-017'de ters vekil seçeneği elendi; yedek plan **IIS in-process**
> (ADR-017 karar 3).

**Öneri:** TLS sorunu Schannel kaynaklıysa ters vekil **kök nedeni çözmez**;
yalnızca TLS'i başka bir yığına taşır. nginx/Caddy bu durumda işe yarar.

### (b) Desteklenen Windows sürümüne veya Linux'a taşıma

| Hedef | Kod değişikliği | Artı | Eksi |
| --- | --- | --- | --- |
| **Windows Server 2022/2025** | Yok | TLS 1.3, 2031+ destek, aynı araçlar | Lisans/maliyet, geçiş penceresi |
| **Linux (Ubuntu 24.04 LTS)** | Yok (Kestrel platformdan bağımsız) | TLS 1.3, düşük maliyet, systemd | Windows Service betikleri systemd'ye çevrilir; ekip bilgisi |

**Maliyet:** Kod tarafında **sıfır**. Yalnızca:
- `AddWindowsService()` yerine `AddSystemd()` (Linux) veya hiçbiri,
- servis kurulum betikleri (`scripts/install-service.ps1` → `backgammon.service`),
- sertifika yolu/izni,
- yedekleme betiği (SQLite yolu).

**Öneri:** (b) — özellikle **Server 2025**. Server 2022'nin genişletilmiş desteği
**14 Ekim 2031**'de bitiyor; o tarihe kadar Server 2025/2028'e geçiş planlanmalıdır
(ADR-010, ADR-018).

### (c) gRPC dışı taşıma (WebSocket)

| Öğe | Etki |
| --- | --- |
| MagicOnion | Kullanılamaz; hub semantiği, filtreler, grup yönetimi yeniden yazılır |
| Sözleşme | Arayüz-as-IDL kaybı; elle mesaj yönlendirme |
| Streaming | WebSocket doğal olarak çift yönlü, ama request/response eşlemesi elle |
| AOT/IL2CPP | WebSocket istemcisi Unity'de çalışır; ancak kendi protokolünüzü yazarsınız |
| Maliyet | **Yüksek** — 4–6 hafta ek iş, test yüzeyi büyür |

**Öneri:** Son çare. Yalnızca HTTP/2 hiçbir şekilde sağlanamıyorsa düşünülmeli.

### Karar ağacı

```text
TLS/HTTP2 çalışıyor mu?
├─ Evet → mevcut plan (Kestrel + TLS 1.2/1.3 + ALPN)   ← BU MAKİNEDE GEÇERLİ
└─ Hayır
   ├─ Sorun cipher/ALPN yapılandırması mı? → §2.2–2.3 düzelt
   ├─ Sorun Schannel/OS sürümü mü? → (b) Server 2025 veya Linux
   ├─ OS değiştirilemiyor mu? → (a) nginx/Caddy ile TLS sonlandırma
   └─ Hiçbiri olmuyor mu? → (c) WebSocket (son çare)
```

---

## 11. Bakım penceresi

**Pencere: Pazar 04:00–06:00 (Türkiye saati, UTC+3).** Gerekçe ve kapsam
`DECISIONS.md` ADR-020'de. Hizmetteki siteler yoğun kullanılmadığı için pencere
kısa tutulabilir; yine de öncesinde yedek alınır.

### 11.1 Pencere öncesi (Cuma veya Cumartesi)

Günlük otomatik yedek zaten çalışıyor (`BG-Backup-All`, 03:45). Pencereden
önce **taze** bir set almak için görevi elle tetikleyin ve sonucu doğrulayın:

```powershell
Start-ScheduledTask -TaskName 'BG-Backup-All'
do { Start-Sleep 5; $i = Get-ScheduledTaskInfo -TaskName 'BG-Backup-All' }
while ($i.LastTaskResult -eq 267009)          # 267009 = hâlâ çalışıyor
"result=$($i.LastTaskResult) (0 olmalı)"

powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set C:\Backups\Current -Verify
```

Ek olarak IIS'in kendi geri alma noktasını da alın (yapılandırma değişikliği
yapacaksanız):

```powershell
& "$env:windir\system32\inetsrv\appcmd.exe" add backup "pre-maint-$(Get-Date -Format yyyyMMdd-HHmm)"
```

### 11.2 Pencere içinde

1. Duyuru: oyun sunucusu varsa önce zarifçe durdur (aktif maçlar kaydedilir).
2. Bakım işlemini yap (Windows Update, TLS/cipher, SQL SP, .NET runtime).
3. Yeniden başlat.
4. **Doğrulama** — hepsi geçmeden pencere kapatılmaz:

```powershell
# Servisler
'DNS','W3SVC','MSSQLSERVER','MEMTAgent','BackgammonServer' | ForEach-Object {
  $s = Get-Service $_ -ErrorAction SilentlyContinue
  if($s){ '{0,-20} {1}' -f $_, $s.Status }
}

# TLS / HTTP2 (yerelden)
curl.exe -sS -o NUL -w "koseli  : HTTP/%{http_version} %{http_code}\n" https://koseli.com.tr/
curl.exe -sS -o NUL -w "www     : HTTP/%{http_version} %{http_code}\n" https://www.koseli.com.tr/
curl.exe -sS -o NUL -w "api     : HTTP/%{http_version} %{http_code}\n" https://api.koseli.com.tr/weatherforecast

# TLS 1.0/1.1 hâlâ kapalı mı (bağlantı sıfırlanmalı)
curl.exe -sS --tlsv1.0 --tls-max 1.0 -o NUL https://koseli.com.tr/ ; "TLS1.0 exit=$LASTEXITCODE (0 olmamalı)"

# DNS
Resolve-DnsName koseli.com.tr -Type NS -Server 127.0.0.1 | Where-Object Type -eq NS | Select-Object NameHost
Resolve-DnsName koseli.com.tr -Type MX -Server 127.0.0.1 | Where-Object Type -eq MX | Select-Object NameExchange

# SQL
Invoke-Sqlcmd -ServerInstance '.' -Query "SELECT name, state_desc FROM sys.databases"

# Mail portları
25,110,143,465,993,995 | ForEach-Object {
  $t = Test-NetConnection -ComputerName 127.0.0.1 -Port $_ -InformationLevel Quiet -WarningAction SilentlyContinue
  "port $_ : $t"
}
```

5. **Dış doğrulama** (geliştirme makinesinden veya telefondan):
   `koseli.com.tr`, `www`, `posta`, `api` → beklenen HTTP kodları; `korsanski`
   → 503 (bilinen, uygulama seviyesi).

### 11.3 Pencere sonrası

```powershell
# Sertifika yenileme sağlığı
& 'C:\Program Files\win-acme\wacs.exe' --renew --force  # gerekmiyorsa atla
Get-ChildItem Cert:\LocalMachine\WebHosting | Select-Object Subject,NotAfter

# Zamanlanmış görevler
Get-ScheduledTask -TaskName 'BG-*' | ForEach-Object {
  $i = Get-ScheduledTaskInfo -TaskName $_.TaskName
  '{0,-24} last={1} result={2}' -f $_.TaskName, $i.LastRunTime, $i.LastTaskResult
}
```

**Geri alma:** Bir adım hizmeti bozarsa `appcmd restore backup "pre-maint-<stamp>"`
(IIS), SQL `.bak` geri yükleme, MailEnable zip açma. TLS/cipher değişikliği
geri alınamıyorsa `Enable-TlsCipherSuite` ile eski suite geri eklenir ve
yeniden başlatılır.

### 11.4 Pencere gerektirmeyen işler

Mesai içinde güvenle yapılabilir: IIS site/pool değişikliği, win-acme
sertifika yenileme, uygulama dağıtımı, DNS kayıt değişikliği, güvenlik duvarı
kuralı ekleme, oyun sunucusu servisini yeniden başlatma.

---

## 12. Oyun sunucusu altyapısı (`game.koseli.com.tr`)

Bu bölüm, ADR-017'de kararlaştırılan topolojinin **sunucuda kurulmuş hâlini**
ve yeniden kurulum adımlarını içerir. Hepsi 2026-11-14'te uygulandı ve
doğrulandı.

### 12.1 Kurulu durum

| Öğe | Değer |
|---|---|
| DNS | `game.koseli.com.tr` A → `192.227.177.143` |
| Sertifika | `CN=game.koseli.com.tr`, Let's Encrypt, bitiş **2027-02-12** |
| Thumbprint | `A8C8D0A024CAC16D8048EA1D37FCC3265E158011` |
| Sertifika deposu | `LocalMachine\WebHosting` (**IIS'e bağlı değil**) |
| Yenileme | `C:\ProgramData\win-acme\acme-v02.api.letsencrypt.org\*.renewal.json` (6 adet) |
| Güvenlik duvarı | `BG-GameServer-5002` — TCP 5002, Inbound, Allow, Profile Any |
| Dağıtım dizini | `C:\BackgammonServer` |
| Portlar | `5001` h2c (yalnızca dev), `5002` TLS (prod), `5003` health (localhost) |

### 12.2 Sıfırdan kurulum

```powershell
# 1) DNS A kaydı
Add-DnsServerResourceRecordA -Name 'game' -ZoneName 'koseli.com.tr' `
  -IPv4Address '192.227.177.143' -CreatePtr:$false

# 2) Güvenlik duvarı (yalnızca 5002; 5001 ASLA açılmaz)
New-NetFirewallRule -DisplayName 'BG-GameServer-5002' `
  -Description 'Backgammon game server gRPC over TLS' `
  -Direction Inbound -Protocol TCP -LocalPort 5002 -Action Allow -Profile Any

# 3) Sertifika (Kestrel için depoya, IIS'e DEĞİL)
Push-Location 'C:\win-acme'
.\wacs.exe --baseuri https://acme-v02.api.letsencrypt.org/ `
  --source manual --host game.koseli.com.tr `
  --validation selfhosting --store certificatestore `
  --accepttos --notaskscheduler
Pop-Location

# 4) Dağıtım dizini
New-Item -ItemType Directory -Path 'C:\BackgammonServer' -Force
```

> **`--baseuri` zorunlu:** verilmezse win-acme **ZeroSSL**'e bağlanır ve
> `--emailaddress`/EAB istemediği için `Unable to retrieve required credentials`
> hatası verir. Mevcut 5 sertifika Let's Encrypt'te olduğu için aynı uç nokta
> kullanılmalıdır.
>
> **`--notaskscheduler`:** mevcut `win-acme renew (acme-v02.api.letsencrypt.org)`
> görevi tüm `*.renewal.json` dosyalarını zaten kapsar; yeni görev oluşturmak
> gereksizdir.
>
> **`--installation` verilmez:** sertifika IIS'e bağlanmamalıdır. Kestrel
> `WebHosting` deposundan okur.

### 12.3 Kestrel'de sertifikayı yükleme

```csharp
static X509Certificate2 LoadGameCert()
{
    using var store = new X509Store("WebHosting", StoreLocation.LocalMachine);
    store.Open(OpenFlags.ReadOnly);
    return store.Certificates
        .Find(X509FindType.FindBySubjectDistinguishedName,
              "CN=game.koseli.com.tr", validOnly: false)
        .Cast<X509Certificate2>()
        .OrderByDescending(c => c.NotAfter)
        .First();
}

builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(5002, lo =>
    {
        lo.Protocols = HttpProtocols.Http2;   // HTTP/1.1 kabul edilmez
        lo.UseHttps(LoadGameCert());
    });
});
```

**Özel anahtar izinleri:** win-acme anahtara `NT AUTHORITY\SYSTEM` ve
`BUILTIN\Administrators` için FullControl verir. Servis **LocalSystem** olarak
çalışıyorsa ek işlem gerekmez. Ayrı bir hesapla (`NT SERVICE\BackgammonServer`
gibi) çalıştırılacaksa anahtara okuma izni verilmelidir:

```powershell
$cert = Get-ChildItem Cert:\LocalMachine\WebHosting |
        Where-Object { $_.Subject -like '*game.koseli.com.tr*' }
$keyFile = "C:\ProgramData\Microsoft\Crypto\RSA\MachineKeys\$($cert.PrivateKey.CspKeyContainerInfo.UniqueKeyContainerName)"
$acl = Get-Acl $keyFile
$acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule(
  'NT SERVICE\BackgammonServer','Read','Allow')))
Set-Acl -Path $keyFile -AclObject $acl
```

### 12.4 Doğrulama

```powershell
# DNS (genel çözümleyiciler)
Resolve-DnsName game.koseli.com.tr -Type A -Server 1.1.1.1 -DnsOnly
Resolve-DnsName game.koseli.com.tr -Type A -Server 8.8.8.8 -DnsOnly

# Sertifika zinciri
$c = Get-ChildItem Cert:\LocalMachine\WebHosting | Where-Object { $_.Subject -like '*game*' }
$ch = New-Object System.Security.Cryptography.X509Certificates.X509Chain
$ch.ChainPolicy.RevocationMode = 'Online'
$ch.Build($c)          # True olmalı
$ch.ChainElements | ForEach-Object { $_.Certificate.Subject }

# Sertifika IIS'e bağlanmamış olmalı (çıktı boş)
Get-WebBinding | Where-Object { $_.bindingInformation -like '*game*' }

# Uçtan uca HTTP/2 (geliştirme makinesinden, .NET 10)
#   HttpRequestMessage.Version = HttpVersion.Version20
#   VersionPolicy = HttpVersionPolicy.RequestVersionExact
#   Beklenen: 200 OK, HTTP/2.0
```

**Bilinen davranış:** Windows 10 istemcilerinde TLS 1.3 testi başarısız olur
(SChannel TLS 1.3 desteği yok). Sunucu TLS 1.2 ve TLS 1.3'ü `ALPN=h2` ile sunar;
Android için taban çizgi TLS 1.2'dir.

### 12.5 Sorun giderme

| Belirti | Neden | Çözüm |
|---|---|---|
| `Unable to retrieve required credentials` | `--baseuri` verilmemiş, ZeroSSL'e düştü | `--baseuri https://acme-v02.api.letsencrypt.org/` ekle |
| `AddressInUseException` 5002'de | Eski süreç hâlâ dinliyor | `Get-NetTCPConnection -LocalPort 5002 -State Listen` → PID'i durdur |
| İstemci `HTTP/1.1` görüyor | `Protocols` ayarlanmamış | `lo.Protocols = HttpProtocols.Http2` |
| Sertifika bulunamıyor | Yanlış depo | `WebHosting` deposunu kullan (`My` değil) |
| Dışarıdan bağlantı zaman aşımı | Güvenlik duvarı | `BG-GameServer-5002` kuralını kontrol et |
| `ALPN` boş dönüyor | TLS 1.0/1.1 denemesi | TLS 1.2+ kullan |

### 12.6 Veritabanı şeması ve migration

Şema EF Core migration'larıyla yönetilir (ADR-034). Aşama 1'de `EnsureCreated()`
kullanıldığı için migration geçmişi yoktu; ilk migration `InitialSchema`
Aşama 1 + Aşama 2 şemasının tamamını oluşturur.

**Yapılandırma kapısı:**

| Anahtar | Geliştirme | Üretim | Anlamı |
|---|---|---|---|
| `Match:FinishedRetentionSeconds` | `300` | `300` | Biten maçın kayıtta kalma süresi; sonuç okuyabilen istemci için |
| `Database:AutoMigrate` | `true` | `false` | Açılışta `Migrate()` çağrılsın mı |
| `Database:FailOnPendingMigrations` | `true` | `true` | Bekleyen migration varsa başlamayı reddet |

Üretimde `AutoMigrate=false` olduğu için migration **elle** uygulanır. Bekleyen
migration varken servis başlatılırsa sunucu **başlamaz** ve günlüğe eksik
migration adlarını yazar — bu bilinçli bir güvenlik kapısıdır.

#### 12.6.1 Migration uygulama (üretim, sırayla)

```powershell
# 0) Yönetici PowerShell. Önce yedek al (RUNBOOK §11.1).
Start-ScheduledTask -TaskName 'BG-Backup-All'
Start-Sleep -Seconds 5
while ((Get-ScheduledTask -TaskName 'BG-Backup-All').State -eq 'Running') { Start-Sleep -Seconds 5 }
Get-Content 'C:\Backups\Current\manifest.json' | ConvertFrom-Json |
  Select-Object -ExpandProperty Stamp

# 1) Servisi durdur (dosya kilidi olmasın)
Stop-Service -Name 'BackgammonServer' -ErrorAction SilentlyContinue

# 2) Migration'ı uygula (dotnet-ef 10.0.15 global araç olarak kurulu)
Set-Location 'F:\Projects\VijualStudioski\BackgammonServer'
$env:ConnectionStrings__Default = 'Data Source=C:\BackgammonServer\data\backgammon.db'
dotnet ef database update --project src\Backgammon.Server

# 3) Servisi başlat ve sağlığı doğrula
Start-Service -Name 'BackgammonServer'
Invoke-RestMethod 'http://localhost:5003/health' | ConvertTo-Json
```

`dotnet ef database update` **idempotent**'tir: uygulanmış migration'ları atlar.
`BackgammonDbContextFactory` sayesinde komut gerçek host'u ayağa kaldırmaz,
üretim sırlarına ihtiyaç duymaz.

#### 12.6.2 `EnsureCreated()` ile üretilmiş eski bir veritabanını baseline'lama

Yalnızca **geliştirme** makinelerinde karşılaşılır (üretimde oyun sunucusu
hiç kurulmadı). `EnsureCreated()` şemayı kurmuş ama `__EFMigrationsHistory`
tablosunu yazmamıştır; `Migrate()` "tablo zaten var" hatası verir. Çözüm:
geçmişi elle tohumla.

```powershell
# sqlite3.exe: C:\Tools\sqlite3.exe (yedekleme betiğiyle birlikte kuruldu)
$db = 'C:\BackgammonServer\data\backgammon.db'
& C:\Tools\sqlite3.exe $db @"
CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
  "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
  "ProductVersion" TEXT NOT NULL
);
INSERT OR IGNORE INTO "__EFMigrationsHistory" ("MigrationId","ProductVersion")
VALUES ('20261115100549_InitialSchema','10.0.0');
"@
```

> **Dikkat:** baseline yalnızca şema gerçekten `InitialSchema` ile aynıysa
> doğrudur. Emin değilsen veritabanını silip yeniden oluştur (geliştirme
> verisi kaybı kabul edilebilir).

#### 12.6.3 Yeni migration ekleme (geliştirici)

```powershell
Set-Location 'F:\Projects\VijualStudioski\BackgammonServer'
dotnet ef migrations add <Ad> --project src\Backgammon.Server --output-dir Data\Migrations
dotnet build Backgammon.slnx
dotnet test tests\Backgammon.Tests\Backgammon.Tests.csproj
```

`DatabaseSchemaTests` model ile migration arasındaki kaymayı
(`HasPendingModelChanges`) yakalar; migration eklemeyi unutursan test kırmızı
olur.

#### 12.6.4 Geri alma

Migration'ların otomatik geri alması **yoktur**. Geri dönüş yolu:

1. Servisi durdur.
2. `Restore-All.ps1 -Set C:\Backups\Current -RestoreGame` ile veritabanını
   yedekten geri yükle (RUNBOOK §6.5).
3. Önceki sürümün ikililerini dağıt.
4. Servisi başlat.

Bu yüzden her migration öncesi yedek zorunludur.

### 12.7 Sohbet içerik filtresi (`Chat:Filter`)

Serbest metin sohbet, `Backgammon.Rules` içindeki `IContentFilter` üzerinden
süzülür. Üretimde `ProfanityContentFilter` kullanılır (ADR-036).

#### 12.7.1 Sağlayıcı seçimi

`appsettings.json` → `Chat:Filter:Provider`:

| Değer | Davranış |
| --- | --- |
| `Profanity` | **Varsayılan ve üretim değeri.** Gerçek filtre. |
| `Placeholder` | Yalnızca test/geliştirme. Açılışta `Warning` loglanır. |
| başka | Açılışta `InvalidOperationException` — servis başlamaz. |

`Placeholder` üretimde **kullanılmamalıdır**; Google Play kullanıcı içeriği
politikası gerçek filtre ister.

#### 12.7.2 Terim listesi

Yerleşik liste `src\Backgammon.Rules\Social\ProfanityTermList.cs` içindedir ve
`Backgammon.Rules`'un parçasıdır — yani Unity istemcisi de aynı listeyi
kullanır. Liste iki kategoriye ayrılır:

- **Mask** (sıradan küfür): mesaj gider, kelime `*` ile maskelenir. Yanlış
  pozitif zararsızdır.
- **Reject** (hakaret/tehdit): mesaj reddedilir (`ErrorCode.ChatContentRejected`
  = 6001) ve `ChatService.RecordViolationAsync` üzerinden susturma
  basamaklarına sayılır.

Eşleşme modları: `Exact` (tam kelime), `Prefix` (kelime başı — Türkçe
ek alması için), `Anywhere` (sınır yok — yalnızca uzun ve belirsiz olmayan
terimler için).

#### 12.7.3 Yeni terim ekleme (kod değiştirmeden)

Kod dağıtmadan terim eklemek için `appsettings.Production.json` (veya ortam
değişkeni) kullan:

```jsonc
{
  "Chat": {
    "Filter": {
      "Provider": "Profanity",
      "AdditionalTerms": [ "yeni_kufur", "baska_kufur" ],
      "Whitelist": [ "sikke", "piknik" ]
    }
  }
}
```

Ortam değişkeniyle (Windows Service için tercih edilen yol):

```powershell
# Dizin (:) ayırıcısı çift alt çizgi olur
[Environment]::SetEnvironmentVariable(
  'Chat__Filter__AdditionalTerms__0', 'yeni_kufur', 'Machine')
[Environment]::SetEnvironmentVariable(
  'Chat__Filter__Whitelist__0', 'sikke', 'Machine')
Restart-Service BackgammonServer
```

Kurallar:

- `AdditionalTerms` her zaman `Prefix` + `Mask` olarak yorumlanır. Tek
  karakterli veya yalnızca noktalama içeren girdiler sessizce atlanır
  (normalizasyon sonrası uzunluk < 2).
- `Whitelist` girdileri **katlanmış** (folded) biçimde karşılaştırılır, yani
  `SIKKE` ile `sikke` aynıdır. Beyaz liste, eşleşmeyi içeren **tam kelimeyi**
  korur.
- Değişiklikten sonra servisi yeniden başlatmak gerekir; liste açılışta
  derlenir.

#### 12.7.4 Doğrulama

Açılışta loglanan satırı kontrol et:

```
Content filter 'profanity-mask' active with 77 terms (0 configured, 10 whitelisted).
```

Terim sayısı beklediğinden farklıysa `AdditionalTerms`/`Whitelist`
bağlaması çalışmıyor demektir (ortam değişkeni adını kontrol et).

Davranışı canlıya çıkmadan doğrulamak için:

```powershell
Set-Location 'F:\Projects\VijualStudioski\BackgammonServer'
dotnet test tests\Backgammon.Tests\Backgammon.Tests.csproj `
  --filter "FullyQualifiedName~ProfanityContentFilterTests"
```

#### 12.7.5 Bilinen sınırlar

- Liste **başlangıç noktasıdır**, tam değildir. Her mağaza başvurusu öncesi
  gözden geçir.
- Normalizasyon agresiftir: tekrar eden harfler tekilleştirilir, ayırıcılar
  atılır, leetspeak katlanır. Bu yüzden `sikke` gibi kelimeler beyaz listeye
  alınmazsa yanlış maskelenebilir. Yeni bir yanlış pozitif görürsen çözüm
  kodu değiştirmek değil, `Whitelist`'e eklemektir.
- Mesaj başına en fazla 64 eşleşme taranır (`MaxMatches`); bu, kötü niyetli
  çok uzun girdilerde iş yükünü sınırlar.
- Filtre yalnızca **sohbet metnini** süzer. Görünen ad doğrulaması ayrıdır
  (`Auth:DisplayName` kuralları).

---

## 13. Canlı dağıtım (Windows Service)

Bu bölüm, `game.koseli.com.tr:5002` üzerinde çalışan **kurulu** dağıtımı ve onu
yeniden üretmeyi anlatır. Kurulum 2026-11-16'da yapıldı ve doğrulandı.

### 13.1 Kurulu durum

| Öğe | Değer |
| --- | --- |
| Servis adı | `BackgammonServer` |
| Görünen ad | Backgammon Game Server |
| Başlangıç türü | Automatic (Delayed Start) |
| Çalıştığı hesap | `LocalSystem` |
| İkili konumu | `C:\BackgammonServer\Backgammon.Server.exe` |
| İçerik kökü | `C:\BackgammonServer` |
| Veritabanı | `C:\BackgammonServer\data\backgammon.db` (SQLite, WAL) |
| Log | `C:\BackgammonServer\logs\backgammon-YYYYMMDD.log` |
| gRPC uç noktası | `https://[::]:5002` (TLS + HTTP/2) |
| Sağlık uç noktası | `http://localhost:5003` (yalnızca loopback) |
| Güvenlik duvarı | `BG-GameServer-5002` (TCP 5002 Inbound Allow) |
| Sertifika | `CN=game.koseli.com.tr`, `Cert:\LocalMachine\WebHosting`, bitiş 2027-02-12 |
| Çökme politikası | `sc.exe failure` → restart 5 s / 15 s / 60 s, `reset= 86400` |

### 13.2 Sırlar (makine ortam değişkeni)

`appsettings.Production.json` içinde **`Auth` bölümü yoktur**. Sırlar makine
düzeyinde ortam değişkeni olarak tutulur:

```powershell
# yönetici; değerleri ASLA repoya yazmayın
[Environment]::SetEnvironmentVariable('Auth__SigningKey',     '<64 karakter base64>', 'Machine')
[Environment]::SetEnvironmentVariable('Auth__DeviceIdPepper', '<64 karakter base64>', 'Machine')
[Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Production', 'Machine')
[Environment]::SetEnvironmentVariable('DOTNET_ENVIRONMENT',     'Production', 'Machine')
```

Üretmek için:

```powershell
$bytes = New-Object byte[] 48
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
[Convert]::ToBase64String($bytes)
```

> `Auth:DeviceIdPepper` en az **32 karakter** olmalıdır (`[MinLength(32)]`), aksi
> hâlde servis `OptionsValidationException` ile açılmaz.

### 13.3 Yayınlama

```powershell
Set-Location 'F:\Projects\VijualStudioski\BackgammonServer'
Remove-Item -Recurse -Force C:\Temp\bg-publish -ErrorAction SilentlyContinue
dotnet publish src\Backgammon.Server -c Release -r win-x64 --self-contained false -o C:\Temp\bg-publish
(Get-ChildItem C:\Temp\bg-publish -Recurse -File).Count   # ~145
```

`--self-contained false` seçildi: sunucuda .NET 10 ASP.NET Core Runtime kurulu,
böylece yayın boyutu ~14 MB kalır (self-contained ~90 MB).

### 13.4 Dağıtma

```powershell
# 1) paketle (ağ üzerinden tek dosya, hızlı)
Compress-Archive -Path 'C:\Temp\bg-publish\*' -DestinationPath 'C:\Temp\bg-publish.zip' -Force

# 2) sunucuya kopyala ve yerleştir
$cred = New-Object System.Management.Automation.PSCredential('Administrator',
    (ConvertTo-SecureString '<parola>' -AsPlainText -Force))
$s = New-PSSession -ComputerName 192.227.177.143 -Credential $cred
Copy-Item 'C:\Temp\bg-publish.zip' -Destination 'C:\Temp\bg-publish.zip' -ToSession $s -Force
Invoke-Command -Session $s -ScriptBlock {
    Stop-Service BackgammonServer -Force
    Start-Sleep -Seconds 3
    Remove-Item -Recurse -Force 'C:\Temp\bg-deploy' -ErrorAction SilentlyContinue
    Expand-Archive 'C:\Temp\bg-publish.zip' 'C:\Temp\bg-deploy' -Force
    # data/ ve logs/ korunur; veritabanı dosyalarına dokunulmaz
    robocopy 'C:\Temp\bg-deploy' 'C:\BackgammonServer' /E /NFL /NDL /NJH /NJS /R:1 /W:1 `
        /XF '*.db' '*.db-wal' '*.db-shm'
    Start-Service BackgammonServer
    Start-Sleep -Seconds 8
    Get-Service BackgammonServer | Select-Object Name,Status
}
Remove-PSSession $s
```

> **`robocopy exit=3` normaldir** (dosya kopyalandı + fazlalıklar silindi).
> `exit >= 8` gerçek hatadır.
>
> **Çalışan exe'nin üzerine yazılamaz** — servisi durdurmadan kopyalamayın.

### 13.5 Doğrulama

```powershell
Invoke-Command -Session $s -ScriptBlock {
    $log = Get-ChildItem 'C:\BackgammonServer\logs' -Filter '*.log' |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    Get-Content $log.FullName -Tail 30
}
```

Beklenen satırlar:

```
Content filter 'profanity-mask' active with 77 terms (0 configured, 10 whitelisted).
Game rules 'tavlaai-v1' active (provider TavlaAI).
Bot brain 'tavlaai-onnx-search-d1-v15' active (provider TavlaAI).
Seeded 3 chat room(s).
Now listening on: https://[::]:5002
Now listening on: http://localhost:5003
Application started. Hosting environment: Production; Content root path: C:\BackgammonServer
Evicted finished match m_...   (maç bittikten Match:FinishedRetentionSeconds sonra)
```

> **ONNX modeli dağıtılmadıysa** log şu uyarıyı verir ve bot sezgisel beyne düşer:
>
> ```
> warn: Bot brain 'tavlaai-heuristic-pip-v1' active (provider TavlaAI) but the neural network is NOT in use: model file 'C:\BackgammonServer\models\model.onnx' was not found. The online opponent will play differently from the offline client.
> ```
>
> Bu durumda `C:\BackgammonServer\models\model.onnx` (630 287 B) ve
> `C:\BackgammonServer\models\bearoff1_v1.bin` (2 496 208 B) dosyalarının
> yerinde olduğunu doğrulayın. `robocopy` bu klasörü de kopyalar; `models\`
> klasörü publish çıktısında **bulunmak zorundadır** (`Backgammon.Server.csproj`
> içinde `Content` + `CopyToPublishDirectory`).

Sağlık kontrolü (sunucu üzerinde):

```powershell
Invoke-RestMethod http://localhost:5003/health
# {"status":"ok","activeMatches":0,...}
```

İnternetten taşıma kanıtı (istemci bağlandıktan sonra log'da):

```
Connection 0HNQ3OR8I07US from ::ffff:31.206.125.4: http=HTTP/2 tls=Tls12 cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
```

> `tls=Tls12` görünmesi **beklenen**: Windows 10 istemcilerinde TLS 1.3 istemci
> tarafı varsayılan olarak kapalıdır (`SCHANNEL\Protocols\TLS 1.3\Client` anahtarı
> yok). Sunucu tarafı TLS 1.3 loopback testinde kanıtlanmıştır — `RUNBOOK.md` §2.6.1.

### 13.6 Veritabanı migration'ı

`appsettings.Production.json` içinde `Database:AutoMigrate = false` ve
`Database:FailOnPendingMigrations = true`. Yani **şema değişikliği olan bir
sürüm otomatik uygulanmaz, açılış durur**. Bilinçli bir güvenlik ağıdır.

Migration uygulamak (bakım penceresinde):

```powershell
# 1) yedek al
Invoke-Command -Session $s -ScriptBlock { & 'C:\Services\Backup\Backup-All.ps1' }

# 2) tek seferlik override ile başlat
Invoke-Command -Session $s -ScriptBlock {
    Stop-Service BackgammonServer -Force
    [Environment]::SetEnvironmentVariable('Database__AutoMigrate', 'true', 'Machine')
    Start-Service BackgammonServer
    Start-Sleep -Seconds 15
    Get-Content 'C:\BackgammonServer\logs\backgammon-*.log' -Tail 20 |
        Select-String 'migration|Migrat'
    Stop-Service BackgammonServer -Force
    [Environment]::SetEnvironmentVariable('Database__AutoMigrate', $null, 'Machine')
    Start-Service BackgammonServer
}
```

Doğrulama:

```powershell
Invoke-Command -Session $s -ScriptBlock {
    & 'C:\Tools\sqlite3.exe' 'C:\BackgammonServer\data\backgammon.db' `
        'SELECT "MigrationId" FROM "__EFMigrationsHistory";'
}
```

### 13.7 Tek komutla dağıtım ve WinRM IP kısıtı

`scripts\deploy\Deploy-Live.ps1` §13.3–§13.5 adımlarını tek komutta yapar:
yayınlar, `models\` ve `onnxruntime.dll` dosyalarının pakette olduğunu doğrular,
paketler, WinRM ile kopyalar, servisi yeniden başlatır, `/health` ve açılış
logundaki `Bot brain` satırını kontrol eder. Veritabanı dosyalarına dokunmaz.

```powershell
.\scripts\deploy\Deploy-Live.ps1 -Credential (Get-Credential Administrator)
```

> **WinRM IP kısıtı.** Canlı sunucuda `BG-WinRM-5985-AdminOnly` kuralı yalnızca
> tek bir yönetici IP'sine izin verir (§2.9). İnternet servis sağlayıcısı dinamik
> IP veriyorsa adres değişir ve WinRM **sessizce kapanır**:
>
> ```
> New-PSSession : ... WinRM işlemi tamamlayamıyor ...
> Test-NetConnection 192.227.177.143 -Port 5985   # False
> ```
>
> Bu bir sunucu arızası değildir; gRPC (5002) ve RDP (3389) açık kalır. Çözüm:
> yeni IP'yi kurala ekleyin (sunucuya RDP ile bağlanıp):
>
> ```powershell
> $ip = (Invoke-RestMethod 'https://api.ipify.org?format=json').ip
> Set-NetFirewallRule -DisplayName 'BG-WinRM-5985-AdminOnly' `
>     -RemoteAddress $ip
> Get-NetFirewallRule -DisplayName 'BG-WinRM-5985-AdminOnly' |
>     Get-NetFirewallAddressFilter
> ```
>
> Alternatif olarak kuralı bir CIDR bloğuna (`31.206.124.0/23` gibi) açın; tek
> IP'den daha az bakım gerektirir ama saldırı yüzeyini büyütür. Tercih edilen
> yöntem, dağıtım öncesi IP'yi güncellemektir.

#### 13.7.1 GitHub kimliği ve uzak URL

Hedef depo **`https://github.com/highkos/BackgammonServer`**'dir. Uzak URL bunu
gösterirken `Permission to highkos/BackgammonServer.git denied to <başka-hesap>`
alınırsa sorun URL değil, Windows kimlik deposundaki GitHub hesabıdır.

```powershell
git remote -v
git config --show-origin --get-all credential.helper
git ls-remote --heads origin master
git push origin HEAD
```

- `origin` `master` dalını gösterir; `git push origin HEAD` yeni bir upstream
  yazmaya gerek kalmadan mevcut dalı gönderir.
- Push için istenen GitHub kullanıcısı/token'ı kullanılmalı; Windows'taki başka
  hesabın yetkisi hedef depo için geçerli sayılmamalıdır.
- Kimlik bilgilerini remote URL'ye, kaynak dosyaya, Markdown'a veya log'a yazmayın.
  Token'ı yalnızca tek işlemlik kimlik doğrulamasında kullanın ve kalıcı Git
  kimlik deposunu değiştirmeden önce mevcut hesabın etkisini değerlendirin.
- Commit yazarı ile push yapan hesap farklı kavramlardır. Gerektiğinde commit
  kimliği tek komuta özel `git -c user.name=highkos -c user.email=<adres> commit`
  ile belirlenebilir; bu işlem GitHub yetkisi vermez.

#### 13.7.2 WinRM kapalıysa SMB + WMI/DCOM ile dağıtım

2026-12-18 dağıtımında 5985 ve 5986 kapalı, **445 (SMB) açıktı**. WinRM IP
kısıtını gevşetmeden §2.9'daki kurtarma kanalıyla dağıtım tamamlandı. Bu yol,
`Deploy-Live.ps1` WinRM oturumu açamadığında kullanılabilir.

```powershell
$cred = Get-Credential Administrator
New-PSDrive -Name BGDeploy -PSProvider FileSystem `
    -Root '\\192.227.177.143\C$' -Credential $cred
$opt = New-CimSessionOption -Protocol Dcom
$cs = New-CimSession -ComputerName 192.227.177.143 `
    -Credential $cred -SessionOption $opt
```

Uygulanan güvenli sıra:

1. Yerelde Release paketini üret; model dosyaları ve `onnxruntime.dll` pakette
   olmalı. Uzak ve yerel dosyaların SHA256'sını karşılaştırarak delta hesapla.
   `.db`, `.db-wal`, `.db-shm`, `.pdb` ve `.xml` dosyalarını kopyalama.
2. Değişen dosyaları zip'le; küçük parçalar hâlinde `BGDeploy:\Temp` altına
   kopyala. Uzak PowerShell'i **DCOM üzerinden `Win32_Process.Create`** ile
   başlatıp parçaları 1 MB'lık akış tamponuyla birleştir.
3. Uygulama betiği değişen canlı dosyaları ayrı bir yedek klasöre alsın,
   servisi durdurup dosyaları kopyalasın ve yeniden başlatsın.
4. Sağlık kontrolü geçemezse yedek dosyaları geri kopyalayıp servisi yeniden
   başlatsın. Başarı veya başarısızlık bağımsız log dosyasına yazılsın.
5. Sonucu SMB üzerinden oku; DLL hash'lerini karşılaştır, servis/bellek ve
   `Game rules`, `Bot brain`, `Cube adviser` satırlarını doğrula. Yerel ve
   uzak geçici paketleri sil.

**Önemli ayrıntılar:**

- `New-CimSession` için `-SessionOption (New-CimSessionOption -Protocol Dcom)`
  zorunludur; varsayılan yine WinRM'e gider.
- DCOM ile başlatılan PowerShell'in standart çıktısı yerel oturuma dönmez.
  Sağlık/servis/bellek sonucunu uzakta UTF-8 bir dosyaya `Set-Content` ile
  yazıp SMB'den okuyun. `Invoke-CimMethod CIM_DataFile.Copy` kullanmak yerine
  bu betik-yaklaşımı doğrulanmıştır.
- Uzak paketler `C:\Temp\bgdeploy*`, yedekler `C:\Temp\bgbackup*` altında
  tutulmalı; canlı dizinde `.db*` dosyalarına dokunulmamalıdır.
- SMB'den okunan `Deployment finished` satırını `Select-String` veya
  `Contains()` ile arayın; dizi için `-match` kullanmak yanlış zaman aşımı
  kararı üretebilir.

**18 Aralık 2026 ölçümü:** 9 DLL/yapılandırma dosyası (~954 KB) güncellendi,
model dosyaları hash bazında aynı kaldı. Sağlık `ok`, servis `Running`, yerel
ve canlı DLL hash'leri eşleşti; TavlaAI ile ONNX hamle/küp ağları aktif,
boş RAM 598 MB idi. Yeniden başlatmadan sonra kullanıcı aynı maça version 13
ile geri döndü. Uygulama betiği ve yedek, log'daki başlangıç bitiş kaydıyla
kanıtlanmadan başarılı sayılmamalıdır.

#### 13.7.3 RAM kısıtı — 4 GB host (zorunlu kural)

Canlı makine **4 GB RAM**'e sahiptir ve oyun sunucusu, SQL Server ve IIS ile
paylaşılır. Geçmişte 22 MB'lık paketi tek `Copy-Item` ile göndermek host'u
tüketti: `wsmprovhost` ~2 GB'a çıktı, WinRM yeni host açamadı ve oyun sunucusu
`OutOfMemoryException` üretmeye başladı (turn gönderimleri `InternalError`).

Bu yüzden `Deploy-Live.ps1` RAM'e duyarlıdır:

| Kural | Nasıl |
| --- | --- |
| Yalnızca **değişen** dosyalar gönderilir | Uzak dosyaların SHA256'sı ile delta hesaplanır (tipik dağıtım 6–7 küçük DLL) |
| Büyük paket tek parça gönderilmez | 2 MB'lık parçalara bölünür, uzakta akışla birleştirilir |
| Bellek şişmesi yok | Ne istemci ne sunucu paketi bütün olarak belleğe almaz |
| Uzun ömürlü WinRM host'u yok | Kopya bitince oturum kapanır; durdur/kopyala/başlat adımı bir `.bat` ile `Win32_Process` üzerinden çalışır |

İlk kurulumda veya model değiştiğinde tam paket gerekir:

```powershell
.\scripts\deploy\Deploy-Live.ps1 -Credential (Get-Credential Administrator) -AllFiles
```

Dağıtım sonrası doğrulama `freeRAM` değerini de yazar. 500 MB'ın altındaysa
dağıtımdan sonra sunucuya RDP ile bağlanıp `wsmprovhost` süreçlerini kapatın:

```powershell
Get-Process wsmprovhost -ErrorAction SilentlyContinue | Stop-Process -Force
```

**Tüm çalışmalarda geçerli kural:** bu host'ta büyük dosya transferi, uzun süre
açık kalan WinRM oturumu veya büyük bellek kullanan toplu işlem (self-play,
ONNX toplu çıkarım, migration) çalıştırmayın. Bellek gerektiren işleri yerel
makinede yapın; sunucuya yalnızca sonuç dosyalarını gönderin.

### 13.8 Log ve disk

- Serilog günlük dosya, gün başına yeni dosya, 14 gün saklama.
- `C:\BackgammonServer\logs` büyümesi izlenmeli; tek C: sürücüsü ~37 GB boş.
- `TransportDiagnostics` her **bağlantı** için bir satır yazar (4096 kayıtla
  sınırlı, `Connection.Id` ile tekilleştirilir). Gürültü olursa
  `appsettings.Production.json` içinde
  `"Backgammon.Server.Infrastructure.TransportDiagnostics": "Warning"` yapın.

### 13.9 Servis yönetimi

```powershell
Get-Service BackgammonServer
Restart-Service BackgammonServer
Stop-Service BackgammonServer -Force
sc.exe qc BackgammonServer
sc.exe qfailure BackgammonServer
```

Servisi kaldırmak:

```powershell
Stop-Service BackgammonServer -Force
sc.exe delete BackgammonServer
Remove-NetFirewallRule -DisplayName 'BG-GameServer-5002'
# C:\BackgammonServer klasörünü SİLMEDEN önce yedek alın (RUNBOOK §6)
```

---
## 14. Kural sağlayıcısı (`Rules:Provider`) — işletim

Aşama 4'ten itibaren sunucu iki kural kümesinden birini çalıştırabilir. Seçim
**yapılandırma** iledir; ikili aynıdır.

| Değer | Nerede | Ne çalışır |
| --- | --- | --- |
| `Placeholder` | `appsettings.json` (geliştirme) | `PlaceholderGameRules` + rastgele bot |
| `TavlaAI` | `appsettings.Production.json` (canlı) | Gerçek motor (`tavlaai-v1`) + ONNX aramalı bot (`tavlaai-onnx-search-d1-v15`) |

### 14.1 Açılış doğrulaması

`Program.cs` içindeki `ValidateRules(app)` sağlayıcıyı **açılışta** çözer. Beklenen
log satırları:

```
Game rules 'tavlaai-v1' active (provider TavlaAI).
Bot brain 'tavlaai-onnx-search-d1-v15' active (provider TavlaAI).
```

Bilinmeyen veya kullanılamayan sağlayıcı açılışı **durdurur**:

```
Unhandled exception. System.InvalidOperationException: Unknown Rules:Provider 'Bogus'. ...
```

Bu, "sessizce yer tutucuya düşme" riskini ortadan kaldırır.

### 14.2 Sağlayıcıyı değiştirme (bakım penceresi gerekmez)

```powershell
# canlı sunucuda
$cfg = 'C:\BackgammonServer\appsettings.Production.json'
(Get-Content $cfg -Raw) -replace '"Provider":\s*"[^"]*"', '"Provider": "TavlaAI"' |
    Set-Content $cfg -Encoding UTF8
Restart-Service BackgammonServer
Start-Sleep -Seconds 8
Get-Content 'C:\BackgammonServer\logs\backgammon-*.log' -Tail 20 |
    Select-String 'Game rules|Bot brain'
```

> **Dikkat:** `Rules:Provider` değişikliği **devam eden maçları etkilemez** —
> `MatchSession` kural örneğini oluşturulma anında alır. Yeni maçlar yeni
> sağlayıcıyla başlar. Yine de canlıda değiştirmeyi bakım penceresine denk getirin.

### 14.3 Motor deposu olmayan makinede derleme

`Directory.Build.props` içindeki `TavlaAIEngineProject` / `TavlaAIEngineAvailable`
özellikleri motor bulunamadığında `TAVLAI_ENGINE` sabitini tanımlamaz ve motoru
kullanan dosyaları derlemeden çıkarır. Bu durumda `Rules:Provider=TavlaAI`
**çalışmaz** (açılış durur) — bu bilinçli bir güvenlik ağıdır.

```powershell
# motor başka bir yerdeyse
dotnet build Backgammon.slnx -p:TavlaAIEngineProject=D:\TavlaAI\Backgammon.Core\Backgammon.Core.csproj
```

### 14.4 Unity istemcisine derleme dağıtımı

```powershell
Set-Location 'F:\Projects\VijualStudioski\BackgammonServer'
pwsh -File scripts\unity\Sync-UnityPlugins.ps1
```

Betik `Backgammon.Contracts.dll`, `Backgammon.Rules.dll`,
`Backgammon.Rules.TavlaAI.dll` ve `Backgammon.Client.dll` dosyalarını
`F:\Projects\Unity\Tavla3D\Assets\Plugins\Managed` altına kopyalar ve motor
deposunun kendi eklenti senkron betiğini çağırır. İdempotenttir; `-SkipBuild`
ve `-SkipEngine` anahtarları vardır.

> **Sürüm uyumu:** Unity'deki `MessagePack` **3.1.12** olmalıdır
> (`Assets/packages.config`). Sunucu ile aynı olmazsa tel formatı bozulur.

### 14.5 Aşama 4 dağıtım kaydı (2026-11-16)

| Adım | Sonuç |
| --- | --- |
| `dotnet publish src\Backgammon.Server -c Release -r win-x64 --self-contained false` | 145 dosya |
| Servis durduruldu, `robocopy /E` ile `C:\BackgammonServer` üzerine yazıldı (`*.db*` hariç) | `robocopy exit=3` (kopyalandı + fazlalıklar) |
| Servis başlatıldı | `Running` |
| Açılış logu | `Game rules 'tavlaai-v1' active`, `Bot brain 'tavlaai-onnx-search-d1-v15' active`, `Seeded 3 chat room(s).`, `Now listening on: https://[::]:5002` |
| Canlı uçtan uca sonda | 30 tur, hepsi kabul; bar girişi (`-1->22`), toplama (`5->0`), çift zar 4 adım |
| Taşıma kanıtı | `Connection ... from ::ffff:31.206.125.4: http=HTTP/2 tls=Tls12 cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384` |

Sondanın çalıştırılması (geliştirme makinesinde, geçici proje):

```powershell
# C:\Temp\bg-live-probe2 — Backgammon.Client + Backgammon.Rules.TavlaAI referansları
dotnet run -c Release
# beklenen: LOGIN ok protocol=2 ... RULES=tavlaai-v1 BOT=tavlaai-onnx-search-d1-v15 ... RESULT=PASS
```

### 14.6 Geri alma

```powershell
# 1) önceki ikiliye dön (yedekten)
Stop-Service BackgammonServer
robocopy 'C:\Backups\Current\app' 'C:\BackgammonServer' /E /XF '*.db' '*.db-wal' '*.db-shm'
Start-Service BackgammonServer

# 2) veya yalnızca kural sağlayıcısını yer tutucuya çek
(Get-Content 'C:\BackgammonServer\appsettings.Production.json' -Raw) `
    -replace '"Provider":\s*"[^"]*"', '"Provider": "Placeholder"' |
    Set-Content 'C:\BackgammonServer\appsettings.Production.json' -Encoding UTF8
Restart-Service BackgammonServer
```

> Yedek setinde `app` klasörü yoksa (yalnızca veri yedekleniyorsa) geri dönüş
> için önceki `dotnet publish` çıktısını saklayın. `Backup-All.ps1` uygulama
> ikilisini **kopyalamaz**; yalnızca veriyi yedekler.

### 14.7 Tam maç doğrulama kaydı (2026-11-17, commit `e09b94b`)

`e09b94b` (biten maçların kayıt tahliyesi düzeltmesi) canlıya alındıktan
sonra, gerçek kurallarla (**tavlaai-v1** + **tavlaai-onnx-search-d1-v15**)
uçtan uca tam bir 5 puanlık bot maçı oynandı.

| Kanıt | Değer |
| --- | --- |
| Maç kimliği | `m_741a365dca864ceb941731426ae615f7` |
| Sonuç | `RESULT=PASS` — 90 hamle, 362 olay, 3 oyun |
| Skor ilerlemesi | gammon 2-0 → tek 3-0 → gammon 5-0 |
| Bitiş | `phase=Finished winner=White reason=CheckersBorneOff score=5-0` |
| DB kaydı | `Phase=2 (Finished)`, `Winner=1 (White)`, `EndReason=1 (CheckersBorneOff)`, `ScoreWhite=5`, `ScoreBlack=0` |
| Zar denetimi | `MatchDiceRolls` tablosunda 179 kayıt (her tur + açılış zarları) |
| Puanlama | `RatingApplied=0` — `RateBotMatches=false` gereği bot maçı puanlanmaz |
| Tahliye | `activeMatches=0` (FinishedRetentionSeconds=300 sonrası) |

Ayrıca aynı oturumda **bağlantı kopma cezası** doğrulandı: sonda erken
kapatıldığında 60 sn grace sonrası maç `DisconnectForfeit` ile bitti ve
kayıt tahliye düzeltmesi çalıştı.

> **Sonda yazarken dikkat:** `SubmitTurnAsync` döndüğünde sıra hâlâ
> gönderende görünür — sıra değişimi ayrı bir `TurnStarted` yayınında gelir.
> Gönderim döngüsünde `lastPlayedVersion` izleyin; yalnız
> `StateVersion > lastPlayedVersion && Turn == ben && Dice.Remaining.Length > 0`
> iken gönderin. `NotYourTurn`/`StaleStateVersion` alırsanız
> `RequestSnapshotAsync()` çekip devam edin.

### 14.8 Auto-pass sıra zehirlenmesi düzeltmesi (2026-11-17)

**Belirti (canlıda yakalandı):** Sunucu, hamlesi olmayan insan oyuncu için
otomatik pas yaptıktan sonra o oyuncu bir daha hamle gönderemiyordu. Her
gönderim sessizce `WasDuplicate=true` ile yutuluyor, 30 sn sonra
`TurnTimeout` → `Forfeit` ile maç kaybediliyordu.

**Kök neden:** `ScheduleNoMovePass` ve `ScheduleBotTurn` paylaşılan
`_botClientSeq` sayacını kullanıyordu ve `HandleTurnAsync` bu değeri
oyuncunun `LastClientSeqWhite/Black` alanına yazıyordu. İnsanın kendi
istemci sayacı (1, 2, 3…) zehirlenmiş değerden küçük kaldığı için tüm
sonraki gönderimler idempotency kontrolünde "tekrar" sayılıyordu.

**Düzeltme:** `TurnMessage.IsServerGenerated` bayrağı eklendi.
`HandleBotTurnAsync` sunucu üretimli turları `isServerGenerated: true` ile
kurar; `HandleTurnAsync` bu turlarda hem idempotency kontrolünü hem de
`LastClientSeq*` güncellemesini atlar. Sunucu üretimli turlar istemci
tekrarı olamaz (generation + `ExpectedStateVersion` + sıra korumaları var).

**Regresyon testleri:** `SubmitTurn_AfterANoMovePass_IsNotSwallowedAsADuplicate`
ve `TurnTimeout_AutoPassPlaysForThePlayer` içindeki `LastClientSeqWhite == 0`
assert'i. Düzeltme geri alındığında iki test de `Expected: 0, Actual: 1` ile
başarısız olur (doğrulandı).

**Canlı doğrulama (2026-11-17 18:40, `m_6c8cc0fcb6ae43839c5c92b0976fb921`):**

| Kanıt | Değer |
| --- | --- |
| Sonuç | `RESULT=PASS` — 59 tur, 253 olay, 108 sn |
| Auto-pass | 4 kez gözlendi, hepsi ~1520 ms (`NoMovePassDelayMs=1500`) |
| Auto-pass sonrası gönderim | 4/4 kabul edildi (v25→v30, v49→v54, v57→v62, v69→v74) |
| Duplicate | 0 |
| Bitiş | `phase=Finished winner=White reason=CheckersBorneOff score=5-0` |
| DB maç satırı | `Phase=2`, `Winner=1`, `EndReason=1`, `StateVersion=254`, `ScoreWhite=5` |
| **`LastClientSeqWhite`** | **59** — prob'un gönderdiği tur sayısıyla birebir |
| **`LastClientSeqBlack`** | **0** — bot artık insan sayacına yazmıyor |
| İnsan seq aralığı | 1..59, boşluksuz monotonik |
| Taşıma | `http=HTTP/2 tls=Tls13 cipher=TLS_AES_256_GCM_SHA384` |

> **Dağıtım notu:** `dotnet publish` **`-r win-x64 --self-contained false`**
> ile çalıştırılmalıdır. RID verilmezse tüm platformların native SQLite
> kütüphaneleri çıktıya girer (167 dosya / 66 MB yerine 145 dosya / 35 MB,
> zip 28.6 MB yerine 13.1 MB).

