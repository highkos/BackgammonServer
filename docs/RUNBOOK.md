# Backgammon Server — İşletim Kılavuzu (RUNBOOK)

Hedef ortam: **Windows Server 2016** (canlı), Windows 10/11 (geliştirme).
Barındırma: **Kestrel, Windows Service olarak**. IIS kullanılmaz.

İçindekiler:
1. [Ön koşullar](#1-ön-koşullar)
2. [Server 2016 TLS/HTTP2](#2-server-2016-tlshttp2)
3. [Sertifika alma ve yenileme](#3-sertifika-alma-ve-yenileme)
4. [Windows Service kurulum/kaldırma](#4-windows-service-kurulumkaldırma)
5. [Yapılandırma ve sırlar](#5-yapılandırma-ve-sırlar)
6. [Yedekleme ve geri yükleme](#6-yedekleme-ve-geri-yükleme)
7. [Sağlık kontrolü ve izleme](#7-sağlık-kontrolü-ve-izleme)
8. [Çökme sonrası otomatik yeniden başlatma](#8-çökme-sonrası-otomatik-yeniden-başlatma)
9. [Sorun giderme](#9-sorun-giderme)
10. [Plan B: TLS/HTTP2 çalışmazsa](#10-plan-b-tlshttp2-çalışmazsa)

---

## 1. Ön koşullar

| Bileşen | Sürüm | Not |
| --- | --- | --- |
| .NET SDK (geliştirme) | 10.0.403 | `global.json` ile sabit |
| .NET Runtime / ASP.NET Core Runtime (canlı) | 10.0.x | Hosting Bundle gerekmez (IIS yok) |
| Windows | Server 2016 (build ≥ 14393) | Canlı |
| PowerShell | 5.1+ | Yönetici gerekli adımlar işaretli |

Kurulum (canlı, yönetici):

```powershell
# .NET 10 ASP.NET Core Runtime (x64) kurulumu — sürümü resmî indirme sayfasından doğrulayın
winget install --id Microsoft.DotNet.AspNetCore.10 -e
dotnet --list-runtimes
```

---

## 2. Server 2016 TLS/HTTP2

Bu bölüm, gRPC'nin **HTTP/2 over TLS** üzerinden Windows Server 2016'da
çalışması için gereken her adımı sırayla verir. Her adımda **yönetici** ve
**yeniden başlatma** gereksinimi belirtilmiştir.

### 2.0 Gereksinim özeti (resmî dokümanlardan)

| Gereksinim | Kaynak | Server 2016 durumu |
| --- | --- | --- |
| HTTP/2 desteği | Kestrel HTTP/2 dokümanı: Windows Server 2016 / Windows 10+ | ✅ |
| **ALPN** | Kestrel HTTP/2 dokümanı | ✅ Schannel sağlar, ek yapılandırma yok |
| **TLS 1.2+** | Kestrel HTTP/2 dokümanı | ✅ Varsayılan açık |
| HTTP/2 uyumlu cipher suite'ler | Windows 10 v1607 / Server 2016 cipher dokümanı, KB4032720 | ✅ Varsayılan sıra uyumlu |
| TLS 1.3 | Protocols in TLS/SSL dokümanı | ❌ Desteklenmiyor (Win11/Server 2022+) |

> **Kritik:** HTTP/2, TLS el sıkışmasında ALPN ile `h2` pazarlığına bağlıdır.
> ALPN yoksa veya seçilen cipher suite HTTP/2 uyumlu değilse bağlantı
> HTTP/1.1'e düşer ya da `ERR_HTTP2_INADEQUATE_TRANSPORT_SECURITY` alınır.

### 2.1 İşletim sistemi sürümünü doğrula

```powershell
[System.Environment]::OSVersion.Version
(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').ProductName
(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild
```

Beklenen: `ProductName` = `Windows Server 2016 ...`, `CurrentBuild` ≥ `14393`.
**Yönetici:** gerekmez. **Yeniden başlatma:** gerekmez.

### 2.2 TLS 1.2 sunucu tarafını doğrula/etkinleştir

Server 2016'da TLS 1.2 varsayılan olarak etkindir; yine de doğrulayın.

```powershell
$base = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols'
foreach ($p in 'TLS 1.0','TLS 1.1','TLS 1.2') {
	$srv = Join-Path $base "$p\Server"
	if (Test-Path $srv) {
		"$p Server: Enabled=$((Get-ItemProperty $srv -ErrorAction SilentlyContinue).Enabled) " +
		"DisabledByDefault=$((Get-ItemProperty $srv -ErrorAction SilentlyContinue).DisabledByDefault)"
	} else { "$p Server: anahtar yok (varsayılan davranış)" }
}
```

TLS 1.2'yi açıkça etkinleştirmek gerekirse (**yönetici**, **yeniden başlatma**):

```powershell
$srv = 'HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.2\Server'
New-Item -Path $srv -Force | Out-Null
New-ItemProperty -Path $srv -Name 'Enabled' -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path $srv -Name 'DisabledByDefault' -Value 0 -PropertyType DWord -Force | Out-Null
```

> **TLS 1.3'ü etkinleştirmeye çalışmayın.** Server 2016 TLS 1.3 desteklemez;
> ilgili kayıt anahtarları yok sayılır ve tanılama kafa karıştırır.

### 2.3 Cipher suite sırasını doğrula

Server 2016 varsayılan sırası HTTP/2 uyumludur. Kontrol:

```powershell
Get-TlsCipherSuite | Select-Object -First 12 Name, Protocol
```

Beklenen ilk dörtlü (HTTP/2 uyumlu, GCM + ECDHE):

```text
TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384
TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256
TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256
```

Sıra bozulmuşsa (ör. CBC/3DES/RC4 öne geçmişse) düzeltin. Üç yol var:

**a) PowerShell ile (en hızlı, tek makine)** — **yönetici**:

```powershell
# HTTP/2 uyumlu suite'leri en üste taşı (0 = en üst)
Enable-TlsCipherSuite -Name 'TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384' -Position 0
Enable-TlsCipherSuite -Name 'TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256' -Position 1
Enable-TlsCipherSuite -Name 'TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384'   -Position 2
Enable-TlsCipherSuite -Name 'TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256'   -Position 3
Get-TlsCipherSuite | Select-Object -First 8 Name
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
			httpsOptions.SslProtocols = SslProtocols.Tls12; // Server 2016'da TLS 1.3 yok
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
	o.SslProtocols = SslProtocols.Tls12;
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
* SSL connection using TLSv1.2 / ECDHE-RSA-AES256-GCM-SHA384
* using HTTP/2
```

**b) Sunucu tarafı protokol günlüğü:** her gRPC isteğinde
`HttpContext.Request.Protocol` loglanır. Beklenen: `HTTP/2`.

**c) Gerçek gRPC çağrısı:** `Backgammon.TestClient` ile
`dotnet run --project src/Backgammon.TestClient -- --scenario smoke`.

### 2.6 Bu makinede yapılan doğrulama (kanıt)

Geliştirme makinesi: **Windows 10 Pro 19045** (Server 2016 değil), **yönetici
yetkisi yok**. Buna rağmen HTTP/2 + TLS uçtan uca doğrulandı.

**ALPN/TLS probe sonucu:**

```text
Target      : www.microsoft.com:443
NegotiatedProtocol : h2
SslProtocol        : Tls12
CipherAlgorithm    : TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384
```

**MagicOnion gRPC probe sonucu** (Kestrel `HttpProtocols.Http2` + `UseHttps`,
`netstandard2.1` Contracts + `net10.0` Server/Client, MagicOnion 7.11.0,
MessagePack 3.1.12):

```text
[CLIENT] requestVersion=2.0 responseVersion=2.0 status=200
[CLIENT] RESULT=pong:hello
```

```text
info: Microsoft.AspNetCore.Hosting.Diagnostics[1]
	  Request starting HTTP/2 POST https://localhost:5001/IProbeService/PingAsync - application/grpc
[SERVER] protocol=HTTP/2 alpn=h2
info: Microsoft.AspNetCore.Hosting.Diagnostics[2]
	  Request finished HTTP/2 POST https://localhost:5001/IProbeService/PingAsync - 200 - application/grpc 91.5ms
```

**Sonuç:** HTTP/2 over TLS, ALPN `h2`, TLS 1.2 ve HTTP/2 uyumlu cipher suite ile
gRPC çağrısı başarılı. Derleme **0 uyarı, 0 hata**.

### 2.7 Bu makinede UYGULANAMAYAN adımlar

| Adım | Neden uygulanamadı | Etki |
| --- | --- | --- |
| Server 2016'ya özgü kayıt politikaları | Makine Windows 10 19045, Server 2016 değil | Düşük — aynı Schannel/ALPN yığını; canlıda §2.2–2.3 uygulanmalı |
| `Enable-TlsCipherSuite` | Yönetici yetkisi yok | Düşük — varsayılan sıra zaten HTTP/2 uyumlu |
| GPO cipher sırası | Yönetici/domain yetkisi yok | Düşük — canlıda §2.3(b) |
| Schannel EventLogging | Yönetici + yeniden başlatma gerekir | Yok — yalnızca tanılama |
| TLS 1.3 doğrulaması | Server 2016 desteklemiyor | Yok — tasarım TLS 1.2'ye sabit |

Tahminle ilerlenmedi; uygulanamayan her adım yukarıda gerekçesiyle listelendi.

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

### 3.3 Yenileme

- ACME istemcisini **zamanlanmış görev** olarak kurun (60 günde bir).
- Yenileme sonrası `Restart-Service BackgammonServer` çalıştırın (Kestrel
  sertifikayı başlangıçta okur).
- Sertifika bitişine **30 gün** kala uyarı veren bir izleme ekleyin.

---

## 4. Windows Service kurulum/kaldırma

### 4.1 Yayınlama

```powershell
dotnet publish src\Backgammon.Server\Backgammon.Server.csproj `
	-c Release -r win-x64 --self-contained false `
	-o C:\Services\BackgammonServer
```

Framework-dependent için `Backgammon.Server.csproj` içinde:

```xml
<PropertyGroup>
  <IsTransformWebConfigDisabled>true</IsTransformWebConfigDisabled>
</PropertyGroup>
```

### 4.2 Kurulum (**yönetici**)

```powershell
$exe = 'C:\Services\BackgammonServer\Backgammon.Server.exe'
New-Service -Name 'BackgammonServer' `
	-BinaryPathName "`"$exe`" --contentRoot `"C:\Services\BackgammonServer`"" `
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
# yeni sürümü C:\Services\BackgammonServer üzerine kopyala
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

### 6.1 Yedekleme betiği

`scripts\backup.ps1`:

```powershell
param(
	[string]$DbPath = 'C:\Services\BackgammonServer\Data\backgammon.db',
	[string]$BackupDir = 'D:\Backups\Backgammon',
	[int]$KeepDays = 14
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$target = Join-Path $BackupDir "backgammon-$stamp.db"

# SQLite WAL ile tutarlı çevrimdışı kopya
$sqlite = 'C:\Tools\sqlite3.exe'
& $sqlite $DbPath "VACUUM INTO '$target';"
if ($LASTEXITCODE -ne 0) { throw "Yedekleme başarısız: $LASTEXITCODE" }

Get-ChildItem $BackupDir -Filter 'backgammon-*.db' |
	Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-$KeepDays) } |
	Remove-Item -Force

Write-Host "Yedek alındı: $target"
```

Zamanlanmış görev (**yönetici**):

```powershell
$action  = New-ScheduledTaskAction -Execute 'powershell.exe' `
	-Argument '-NoProfile -ExecutionPolicy Bypass -File C:\Services\BackgammonServer\scripts\backup.ps1'
$trigger = New-ScheduledTaskTrigger -Daily -At 03:30
Register-ScheduledTask -TaskName 'BackgammonBackup' -Action $action -Trigger $trigger `
	-RunLevel Highest -User 'SYSTEM'
```

### 6.2 Geri yükleme

```powershell
Stop-Service -Name 'BackgammonServer'
Copy-Item 'D:\Backups\Backgammon\backgammon-20261120-033000.db' `
	'C:\Services\BackgammonServer\Data\backgammon.db' -Force
Remove-Item 'C:\Services\BackgammonServer\Data\backgammon.db-wal','C:\Services\BackgammonServer\Data\backgammon.db-shm' -ErrorAction SilentlyContinue
Start-Service -Name 'BackgammonServer'
```

### 6.3 Yedek doğrulama

```powershell
& 'C:\Tools\sqlite3.exe' 'D:\Backups\Backgammon\backgammon-<stamp>.db' 'PRAGMA integrity_check;'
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

Günlükler: `C:\Services\BackgammonServer\logs\backgammon-<tarih>.log`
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
| **IIS + ARR** | ⚠️ Riskli — HTTP/2 genellikle sonlandırılır, arka uca HTTP/1.1 gider → gRPC kırılır | Windows'ta hazır | gRPC için uygun değil |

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

**Öneri:** (b) — özellikle **Server 2022/2025**. ADR-010'daki 2027-01-13 EOL
riski de böylece kapanır.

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
├─ Evet → mevcut plan (Kestrel + TLS 1.2 + ALPN)
└─ Hayır
   ├─ Sorun cipher/ALPN yapılandırması mı? → §2.2–2.3 düzelt
   ├─ Sorun Server 2016/Schannel mi? → (b) Server 2022/2025 veya Linux  ← ÖNERİ
   ├─ OS değiştirilemiyor mu? → (a) nginx/Caddy ile TLS sonlandırma
   └─ Hiçbiri olmuyor mu? → (c) WebSocket (son çare)
```
