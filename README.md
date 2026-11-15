# Backgammon Server

Online tavla oyunu için **otoriter (server-authoritative)** sunucu altyapısı.
ASP.NET Core + MagicOnion (gRPC/HTTP2 + MessagePack). İstemci Unity/C# (Android,
Google Play hedefli).

> **Durum: Aşama 1 ve Aşama 2 (sunucu tarafı) tamamlandı.** 211 test yeşil,
> derleme 0 uyarı. Aşama 2 sosyal özellikleri (sohbet, arkadaş/engel/şikâyet,
> seyirci, sıralama) sunucuda çalışıyor; gerçek küfür filtresi etkin. Unity
> istemcisi henüz yok.

---

## İçindekiler

- [Mimari ilke](#mimari-ilke)
- [Çözüm yapısı](#çözüm-yapısı)
- [Sürümler](#sürümler)
- [Hızlı başlangıç](#hızlı-başlangıç)
- [Geliştirme: cleartext (h2c) vs TLS](#geliştirme-cleartext-h2c-vs-tls)
- [Sırlar](#sırlar)
- [Gerçek tavla motoru ve bot adaptörü](#gerçek-tavla-motoru-ve-bot-adaptörü)
- [Dokümanlar](#dokümanlar)
- [Yedekleme (canlı sunucu)](#yedekleme-canlı-sunucu)
- [Testler](#testler)
- [Lisans](#lisans)

---

## Mimari ilke

**Kural kodu tek kopya, saf C#.**

- `Backgammon.Rules` sunucu tarafından **proje referansıyla** kullanılır.
- Kural kodu **hiçbir dile çevrilmez**, yeniden yazılmaz, ikinci kopya tutulmaz.
- `Backgammon.Rules` `netstandard2.1` olarak derlenir; **Unity 2022.3 LTS** aynı
  DLL'i kullanır.
- `Backgammon.Rules`'un sunucu, Unity veya veritabanı bağımlılığı **yoktur**;
  deterministiktir, statik global durum tutmaz.

Ayrıntı ve kanıt: [`docs/ARCHITECTURE.md` §4](docs/ARCHITECTURE.md).

---

## Çözüm yapısı

```text
BackgammonServer/
├── global.json                     # SDK 10.0.403 (sabit)
├── Directory.Build.props           # LangVersion 9.0, Nullable, warnings-as-errors
├── Directory.Packages.props        # Merkezî paket sürümleri (CPM)
├── appsettings.Secrets.example.json
├── docs/
│   ├── ARCHITECTURE.md
│   ├── PROTOCOL.md
│   ├── DECISIONS.md
│   ├── RUNBOOK.md
│   ├── STAGE2-SOCIAL.md
│   ├── UNITY_INTEGRATION.md
│   └── PRIVACY.md
├── scripts/                        # servis kurulum, yedekleme
│   └── backup/                     # Backup-All / Install-BackupTask / Restore-All
├── src/
│   ├── Backgammon.Contracts/       # netstandard2.1 — hub arayüzleri, DTO'lar
│   ├── Backgammon.Rules/           # netstandard2.1 — IGameRules, IBotBrain, IContentFilter
│   ├── Backgammon.Client/          # netstandard2.1 — UI'dan bağımsız istemci
│   ├── Backgammon.Server/          # net10.0 — ASP.NET Core + MagicOnion
│   │   ├── Auth/  Chat/  Data/  Hubs/  Infrastructure/
│   │   ├── Leaderboard/  Matches/  Matchmaking/  Services/  Social/  Spectator/
│   │   └── Data/Migrations/        # EF Core baseline (InitialSchema)
│   └── Backgammon.TestClient/      # net10.0 — konsol senaryo istemcisi
└── tests/
	└── Backgammon.Tests/           # net10.0 — xUnit birim + entegrasyon
```

Bağımlılık yönü **tek taraflıdır**:

```text
Server ──► Rules ──► Contracts
   │                     ▲
   └──► Client ──────────┘
TestClient ──► Client, Contracts
Tests ──► hepsi
```

`Contracts` hiçbir şeye bağımlı değildir. `Rules` yalnızca `Contracts`'a bağımlıdır.

---

## Sürümler

| Bileşen | Sürüm | Gerekçe |
| --- | --- | --- |
| .NET SDK | **10.0.403** | En yeni LTS; Windows Server 2022 resmî destekli |
| .NET hedefi (sunucu) | `net10.0` | LTS, destek 2028-11-14 |
| .NET hedefi (paylaşılan) | `netstandard2.1` | Unity 2022.3 uyumu |
| C# dili (paylaşılan) | **9.0** | Unity 2022.3 derleyici sınırı |
| MagicOnion | **7.11.0** | Unity 2022.3+ ve .NET 10 desteği |
| MessagePack | **3.1.12** | GHSA-qhrr-8q5h-9q3h güvenlik düzeltmesi |
| EF Core | 10.0.15 | SQLite; PostgreSQL'e geçiş yolu açık |
| Serilog | 10.0.0 / 7.0.0 | Dosyaya döner günlükleme |

Tüm sürümler `Directory.Packages.props` içinde sabittir. Gerekçeler:
[`docs/DECISIONS.md`](docs/DECISIONS.md).

### Doğrulama durumu (Aşama 0)

> **Platform değişikliği (2026-11-14):** Canlı sunucu Windows Server 2016'dan
> **Windows Server 2022**'ye taşındı ve tüm ortam geri yüklendi (bkz. ADR-018,
> ADR-019). Aşağıdaki ölçümler **Windows Server 2022 Datacenter (build 20348)**
> üzerinde tekrarlanmıştır.

| Doğrulama | Durum |
| --- | --- |
| .NET 10 runtime'ın Windows Server 2022'de çalışması | ✅ Gerçek makinede doğrulandı (10.0.15 runtime) |
| HTTP/2 over TLS + ALPN `h2` | ✅ Gerçek Server 2022'de doğrulandı |
| TLS 1.3 müzakeresi | ✅ Loopback'te `Tls13` (internet testinde istemci Win10 olduğu için `Tls12`) |
| Gerçek MagicOnion gRPC çağrısı (TLS üzerinden) | ✅ Loopback + internet üzerinden PASS |
| Cleartext HTTP/2 (h2c, geliştirme modu) | ✅ Doğrulandı |
| TLS 1.0/1.1 kapatma | ✅ Uygulandı ve internetten doğrulandı |
| Gerçek CA sertifikası | ✅ 4 adet Let's Encrypt sertifikası, `ssl_verify=0` |
| Cipher suite politikası (26 suite, TLS 1.3 başta) | ✅ Uygulandı |

Ayrıntılı kanıt: [`docs/RUNBOOK.md`](docs/RUNBOOK.md) §2.6–2.8,
[`docs/DECISIONS.md`](docs/DECISIONS.md) ADR-011 ve ADR-017.

---

## Hızlı başlangıç

### Gereksinimler

- Windows 10/11 (geliştirme) veya Windows Server 2022+ (canlı)
- .NET SDK 10.0.403
- PowerShell 5.1+

### Derleme

```powershell
dotnet restore
dotnet build -c Release
```

### Testler

```powershell
dotnet test
```

### Sunucuyu çalıştırma (geliştirme)

```powershell
cd src\Backgammon.Server
dotnet run
```

### Konsol test istemcisi

```powershell
dotnet run --project src\Backgammon.TestClient -- --scenario smoke
```

---

## Geliştirme: cleartext (h2c) vs TLS

Android **cleartext HTTP/2'ye izin vermez**; canlıda TLS zorunludur. Geliştirmede
ikisi de desteklenir ve yapılandırmayla seçilir.

### Geliştirme — cleartext (h2c)

`appsettings.Development.json`:

```json
{
  "Transport": { "Mode": "H2C", "GrpcPort": 5001, "HealthPort": 5002 }
}
```

- Sunucu: `HttpProtocols.Http2`, TLS yok.
- .NET istemcisi: `AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true)`.
- Unity istemcisi: `YetAnotherHttpHandler { Http2Only = true }`.
- **Not:** Cleartext'te HTTP/1.1 ve HTTP/2 aynı portta sunulamaz (ALPN TLS
  gerektirir). Bu yüzden health ayrı porttadır.

### Geliştirme — TLS

```powershell
dotnet dev-certs https --trust
dotnet dev-certs https -ep "$env:USERPROFILE\.aspnet\https\backgammon-dev.pfx" -p "<parola>"
```

`appsettings.Development.json`:

```json
{
  "Transport": {
	"Mode": "Tls",
	"GrpcPort": 5001,
	"HealthPort": 5002,
	"Tls": { "CertificatePath": "C:\\Users\\<siz>\\.aspnet\\https\\backgammon-dev.pfx" }
  }
}
```

Parola `user-secrets` ile verilir (aşağıya bakın).

> Unity'de `YetAnotherHttpHandler` **OS sertifika deposunu kullanmaz**. Geliştirme
> sertifikası için `RootCertificates` (PEM) verin veya yalnızca dev build'de
> `SkipCertificateVerification = true` kullanın.

### Canlı — TLS zorunlu

`Production` ortamında `Transport:Mode = H2C` ise uygulama **başlamaz** (fail-fast).
Sertifika ve TLS/HTTP2 adımları: [`docs/RUNBOOK.md` §2–3](docs/RUNBOOK.md).

### Canlı uç nokta (kurulu)

| Öğe | Değer |
|---|---|
| Adres | `https://game.koseli.com.tr:5002` |
| Protokol | HTTP/2 (TLS 1.2 / TLS 1.3, `ALPN=h2`) |
| Sertifika | Let's Encrypt, `CN=game.koseli.com.tr`, bitiş **2027-02-12** |
| Sertifika deposu | `LocalMachine\WebHosting` (IIS'e bağlı değil) |
| Güvenlik duvarı | `BG-GameServer-5002` (TCP 5002) |
| Dağıtım dizini | `C:\BackgammonServer` |

Kurulum, doğrulama ve sorun giderme: [`docs/RUNBOOK.md` §12](docs/RUNBOOK.md).

---

## Sırlar

**Repoda sır yok.** `.gitignore` şunları hariç tutar: `appsettings.Secrets.json`,
`appsettings.*.local.json`, `secrets.json`, `*.pfx`, `*.p12`, `*.key`, `*.pem`,
`*.snk`, `.env*`.

### Geliştirme (user-secrets)

```powershell
cd src\Backgammon.Server
dotnet user-secrets init
dotnet user-secrets set "Authentication:Jwt:SigningKey" "<en az 32 bayt>"
dotnet user-secrets set "Authentication:DevicePepper" "<rastgele>"
dotnet user-secrets set "Transport:Tls:CertificatePassword" "<pfx parolası>"
```

### Canlı (makine ortam değişkeni)

```powershell
[Environment]::SetEnvironmentVariable('Authentication__Jwt__SigningKey', '<değer>', 'Machine')
[Environment]::SetEnvironmentVariable('Authentication__DevicePepper', '<değer>', 'Machine')
[Environment]::SetEnvironmentVariable('Transport__Tls__CertificatePassword', '<değer>', 'Machine')
```

Şablon: [`appsettings.Secrets.example.json`](appsettings.Secrets.example.json)
(boş değerler, yalnızca anahtar isimleri).

---

## Gerçek tavla motoru ve bot adaptörü

Aşama 1'de `Backgammon.Rules` içinde **yer tutucu (placeholder)** uygulamalar
bulunur:

- `PlaceholderGameRules` — gerçek tavla kuralı değil; aralık içi hamleleri kabul
  eden yer tutucu. Sınıf adında ve XML doc'unda `Placeholder` olarak işaretlidir.
- `PlaceholderRandomBotBrain` — rastgele geçerli hamle seçen.

Gerçek C# tavla motorunuz ve bot yapay zekânız **sonraki adımda adaptörle**
bağlanacak. **Çeviri yok, adaptör var:**

```csharp
// Backgammon.Rules/Adapters/MyEngineGameRules.cs  (Aşama 2+)
public sealed class MyEngineGameRules : IGameRules
{
	private readonly MyBackgammonEngine _engine;   // mevcut motorunuz

	public GameStateDto CreateInitialState(...) => _engine.ToDto(...);
	public IReadOnlyList<MoveDto> GetLegalMoves(...) => _engine.LegalMoves(...);
	public TurnValidationResult ValidateTurn(...) => _engine.Validate(...);
	public GameStateDto ApplyTurn(...) => _engine.Apply(...);
	public MatchOutcome EvaluateMatch(...) => _engine.Evaluate(...);
}
```

Adaptör noktaları:

| Arayüz | Dosya | Amaç |
| --- | --- | --- |
| `IGameRules` | `src/Backgammon.Rules/IGameRules.cs` | Kural motoru |
| `IBotBrain` | `src/Backgammon.Rules/IBotBrain.cs` | Bot yapay zekâsı |

Sunucu yalnızca bu iki arayüzü tanır; DI ile hangi uygulamanın kullanılacağı
seçilir. Yer tutucudan gerçeğe geçiş **tek satırlık DI kaydı** ile olur.

---

## Dokümanlar

| Belge | İçerik |
| --- | --- |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | Mimari, kural paylaşımı kanıtı, oturum kurtarma, riskler |
| [`docs/PROTOCOL.md`](docs/PROTOCOL.md) | Hub arayüzleri, DTO'lar, hata kodları, idempotency |
| [`docs/DECISIONS.md`](docs/DECISIONS.md) | Her önemli karar ve gerekçesi (ADR) |
| [`docs/RUNBOOK.md`](docs/RUNBOOK.md) | TLS/HTTP2 doğrulaması, servis, yedek, sorun giderme, Plan B |
| [`docs/UNITY_INTEGRATION.md`](docs/UNITY_INTEGRATION.md) | Unity kurulumu, IL2CPP/AOT, Android kontrol listesi |
| [`docs/PRIVACY.md`](docs/PRIVACY.md) | KVKK veri envanteri ve saklama süreleri |
| [`docs/STAGE2-SOCIAL.md`](docs/STAGE2-SOCIAL.md) | Aşama 2 tasarımı: sohbet, filtre, rapor/engel, arkadaş, seyirci, lig + veri modeli |

### Hub'lar

| Hub | Aşama | Amaç |
| --- | --- | --- |
| `IAuthService` (unary) | 1 | Misafir girişi, token yenileme, hesap silme |
| `IBackgammonHub` | 1 | Eşleşme, maç, hamle, snapshot, kısa mesaj |
| `IChatHub` | 2 | Serbest metin sohbet (maç / oda / DM) |
| `ISocialHub` | 2 | Arkadaş, engel, şikâyet, koşullar, presence |
| `ISpectatorHub` | 2 | Gecikmeli seyirci yayını |
| `ILeaderboardHub` | 2 | Sıralama ve sezon |

Tel formatı: [`docs/PROTOCOL.md`](docs/PROTOCOL.md) §9–§13.

---

## Yedekleme (canlı sunucu)

Canlı sunucuda günlük otomatik yedek **kuruludur**: `BG-Backup-All` her gün
**03:45**'te SQL Server, MailEnable, IIS, DNS ve oyun veritabanını yedekler.
Diskte **tek set** tutulur (`C:\Backups\Current`, ≈ 161 MB): her çalıştırma
önceki yedeğin üzerine yazar. Yeni set `Staging` içinde kurulur ve ancak tüm
bileşenler başarılı olursa `Current` ile yer değiştirir; böylece başarısız bir
çalıştırma önceki iyi yedeği silmez.

```powershell
# elle çalıştır
Start-ScheduledTask -TaskName 'BG-Backup-All'

# sonucu doğrula
C:\Services\Backup\Restore-All.ps1 -Set C:\Backups\Current -Verify
```

Ayrıntı: [`docs/RUNBOOK.md`](docs/RUNBOOK.md) §6, karar: `DECISIONS.md` ADR-025.

---

## Testler

| Tür | Kapsam | Nerede |
| --- | --- | --- |
| Birim | Kural sözleşmesi, maç durum makinesi, idempotent hamle, eski sürüm, geçersiz hamle, kimlik/hız sınırı | `tests\Backgammon.Tests` |
| Birim (Aşama 2) | Kanal kimliği dilbilgisi, içerik filtresi (normalizasyon, kaçış varyantları, beyaz liste, şiddet politikası), lig kademesi, sohbet hız sınırı, batch/sıra, arkadaş/engel/şikâyet servisleri, seyirci gecikmesi, şema sürüklenmesi | `tests\Backgammon.Tests` |
| Entegrasyon | Gerçek sunucu sürecine karşı: iki istemci eşleşme + maç, kopma/geri dönme, hükmen, bot, yavaş bot, yeniden başlatma | `tests\Backgammon.Tests` |
| Entegrasyon (Aşama 2) | Gerçek sunucuya karşı: sohbet (maç/oda/DM), arkadaşlık, engel, şikâyet, seyirci katılımı, sıralama | `tests\Backgammon.Tests` |
| Konsol | Tüm senaryolar `PASS`/`FAIL` (kabul kanıtı) | `src\Backgammon.TestClient` |
| Yük | 200 eşzamanlı maç (400 bağlantı), rastgele kopmalar | `--scenario load-200` |

```powershell
dotnet test
dotnet run --project src\Backgammon.TestClient -- --scenario all
```

`dotnet test` **211 test** çalıştırır (198 birim + 13 entegrasyon). Entegrasyon
testleri gerçek `Backgammon.Server` sürecini başlatır, bu yüzden toplam süre
~35 s'dir. Konsol istemci senaryoları ayrıca korunur; `--scenario all` 10 senaryoyu
sırayla çalıştırır (~3,5 dk).

---

## Lisans

Tüm hakları saklıdır. (Lisans bilgisi yayın öncesi eklenecek.)
