# Backgammon Server — Mimari

> Durum: **Aşama 0 (araştırma ve plan)**. Bu belge üretim kodu içermez; Aşama 1'de
> uygulanacak mimariyi, sınırları ve doğrulanmış varsayımları tanımlar.
>
> Dil kuralı: kod, sınıf adları ve commit mesajları İngilizce; belgeler ve kullanıcıya
> verilen açıklamalar Türkçe.

## 1. Amaç ve kapsam

İki kişilik, **otoriter (server-authoritative)** online tavla maçları için sunucu altyapısı:

- ASP.NET Core + MagicOnion (gRPC / HTTP/2 / MessagePack)
- Eşleşme bulunamazsa sunucu tarafında bot rakip
- İleride seyirci modu, serbest metin chat, mesaj bırakma, arkadaş listesi, sıralama
- Ağ katmanı oyundan bağımsız; Unity/C# mobil oyuna sonradan DLL/UPM olarak eklenecek

Bu aşamada **Unity projesine ve mevcut tavla oyununa dokunulmaz**. Aynı derlenmiş
`Backgammon.Rules` kütüphanesi hem sunucuda hem (ileride) Unity'de çalışacaktır.

## 2. Değişmez ilkeler

1. **Kural kodu tek kopya, saf C#.** Hamle doğrulama ve maç ilerletme yalnızca
   `Backgammon.Rules` içinde yaşar. TypeScript'e veya başka bir dile çevrilmez,
   yeniden yazılmaz, ikinci bir kopya tutulmaz.
2. **Tek yönlü bağımlılık.** `Server → Rules → Contracts`. `Rules` sunucuya, Unity'ye,
   veritabanına veya ağa bağımlı değildir.
3. **Otorite sunucuda.** Zarı yalnızca sunucu atar (`RandomNumberGenerator`). İstemci
   yalnızca *niyet* gönderir; sunucu doğrular ve uygular.
4. **İstemciye güvenilmez.** Her mesaj boyut, hız, kimlik, yetki ve sürüm açısından
   sunucuda doğrulanır.
5. **Sırlar repoda yok.** `user-secrets` / ortam değişkeni; `.gitignore`; örnek şablon.
6. **Docker yok.** Windows + PowerShell. Canlı: **Windows Server 2022**, Kestrel Windows
   Service olarak (IIS değil).
7. **TLS canlıda zorunlu.** Android düz HTTP/2'ye (cleartext) izin vermez. Geliştirmede
   h2c yapılandırmayla açılabilir.

## 3. Çözüm yapısı

```
BackgammonServer/
├─ global.json                     # SDK 10.0.403 pin
├─ Directory.Build.props           # LangVersion 9.0 (netstandard2.1 / Unity uyumu)
├─ Directory.Packages.props        # Merkezi paket sürümleri
├─ appsettings.Secrets.example.json
├─ docs/
│  ├─ ARCHITECTURE.md
│  ├─ PROTOCOL.md
│  ├─ DECISIONS.md
│  ├─ RUNBOOK.md
│  ├─ UNITY_INTEGRATION.md
│  └─ PRIVACY.md
├─ scripts/                        # install/uninstall service, backup, TLS checks
├─ src/
│  ├─ Backgammon.Contracts/        # netstandard2.1 — DTO, hub arayüzleri, hata kodları
│  ├─ Backgammon.Rules/            # netstandard2.1 — IGameRules, IBotBrain, placeholder
│  ├─ Backgammon.Server/           # net10.0 — ASP.NET Core + MagicOnion
│  ├─ Backgammon.Client/           # netstandard2.1 — UI'dan bağımsız istemci
│  └─ Backgammon.TestClient/       # net10.0 — konsol senaryo çalıştırıcı
└─ tests/
   └─ Backgammon.Tests/            # net10.0 — xUnit birim + entegrasyon
```

### 3.1 Bağımlılık diyagramı

```mermaid
flowchart LR
	Contracts[Backgammon.Contracts<br/>netstandard2.1]
	Rules[Backgammon.Rules<br/>netstandard2.1]
	Client[Backgammon.Client<br/>netstandard2.1]
	Server[Backgammon.Server<br/>net10.0]
	TestClient[Backgammon.TestClient<br/>net10.0]
	Tests[Backgammon.Tests<br/>net10.0]
	Unity[Unity 2022.3+<br/>Android / IL2CPP]

	Rules --> Contracts
	Client --> Contracts
	Client --> Rules
	Server --> Contracts
	Server --> Rules
	Server --> Client
	TestClient --> Client
	TestClient --> Contracts
	Tests --> Server
	Tests --> Client
	Tests --> Rules
	Unity -. aynı DLL/UPM .-> Contracts
	Unity -. aynı DLL/UPM .-> Rules
	Unity -. aynı DLL/UPM .-> Client
```

Kurallar:

- `Contracts` hiçbir oyun mantığı içermez; yalnızca tel formatı ve arayüzler.
- `Rules` yalnızca `Contracts`'a bağımlıdır. `UnityEngine`, ASP.NET Core, EF Core,
  `System.Net`, dosya sistemi, saat, rastgelelik veya statik global durum **yoktur**.
- `Server`, `Rules`'u **proje referansı** ile kullanır; NuGet paketi veya kopya yoktur.
- `Client`, `Rules`'u referans alır; böylece istemci de aynı geçerlilik hesabını yapar.
  Sunucu yine de her hamleyi bağımsız doğrular (istemci hesabına güvenilmez).
- `TestClient` ve `Tests` yalnızca test/otomasyon içindir; canlıya çıkmaz.

## 4. Kural kodunun tek kopya paylaşımı (zorunlu doğrulama)

### 4.1 Sunucu `Rules`'u proje referansıyla kullanır

`src/Backgammon.Server/Backgammon.Server.csproj` içinde:

```xml
<ItemGroup>
  <ProjectReference Include="..\Backgammon.Rules\Backgammon.Rules.csproj" />
  <ProjectReference Include="..\Backgammon.Contracts\Backgammon.Contracts.csproj" />
</ItemGroup>
```

`Backgammon.Rules.csproj` içinde **hiçbir** `PackageReference` yoktur; yalnızca
`Backgammon.Contracts` proje referansı vardır. Böylece:

- Sunucu, kural kodunun derlenmiş tek bir kopyasını kullanır.
- Kural kodu hiçbir dile çevrilmez; sunucuda çalışan kod ile Unity'de çalışacak kod
  aynı kaynak dosyalardan üretilir.
- `Rules` içinde `#if UNITY_*`, `#if NET*` gibi platform koşulları **bulunmaz**.

### 4.2 Unity profiliyle uyum

| Öğe | Değer | Gerekçe |
| --- | --- | --- |
| `TargetFramework` | `netstandard2.1` | Unity 2022.3 LTS'in desteklediği profil; MagicOnion.Client de netstandard2.1 hedefliyor |
| `LangVersion` | `9.0` | Unity 2022.3 C# 9 derleyicisi; C# 10+ sözdizimi (file-scoped namespace, global using, required) kullanılmaz |
| `ImplicitUsings` | `disable` | C# 10 özelliği; Unity derleyicisinde yok |
| Paket bağımlılığı | yok | `Rules` saf BCL kullanır (`System`, `System.Collections.Generic`, `System.Threading`, `System.Threading.Tasks`) |
| `UnityEngine` | yok | Kural kodu oyun motorundan bağımsız |
| Determinizm | var | Girdi aynıysa çıktı aynı; saat/rastgelelik/dosya/global durum yok |
| Statik global durum | yok | Tüm durum parametre olarak geçer; eşzamanlı maçlar birbirini etkilemez |

### 4.3 Doğrulama kanıtı

Aşama 0'da `%TEMP%\bg-verify` altında kurulan 3 projeli deneme, bu kombinasyonun
derlendiğini ve çalıştığını kanıtladı:

- `Contracts` (`netstandard2.1`) + `MagicOnion.Abstractions 7.11.0` + `MessagePack 3.1.12`
  → **0 uyarı, 0 hata**.
- `Server` (`net10.0`) `Contracts`'ı proje referansıyla kullandı; MagicOnion gRPC çağrısı
  TLS üzerinden HTTP/2 ile başarılı oldu.
- `Client` (`net10.0`) aynı `Contracts` assembly'sini kullandı.

Aşama 1'de aynı doğrulama gerçek çözümde tekrarlanacak:

```powershell
dotnet build Backgammon.sln -warnaserror
dotnet list src\Backgammon.Rules\Backgammon.Rules.csproj package
# Beklenen: "no packages found" (yalnızca Contracts proje referansı)
```

Ek olarak `Rules` için bir mimari test yazılacak: assembly'nin referansları arasında
`UnityEngine*`, `Microsoft.AspNetCore*`, `Microsoft.EntityFrameworkCore*`,
`System.Net.Http*` **bulunmadığını** doğrular.

## 5. Çalışma zamanı mimarisi

```mermaid
flowchart TB
	subgraph ClientSide["İstemci (Unity / .NET)"]
		Game[Oyun kodu]
		OnlineGame[IOnlineGame]
		BgClient[Backgammon.Client]
		RulesC[Backgammon.Rules]
		Channel[GrpcChannel + YetAnotherHttpHandler]
		Game --> OnlineGame --> BgClient
		BgClient --> RulesC
		BgClient --> Channel
	end

	subgraph ServerSide["Backgammon.Server (Kestrel, Windows Service)"]
		Kestrel[Kestrel<br/>HTTP/2 + TLS]
		Auth[AuthService<br/>Unary]
		Hub[BackgammonHub<br/>StreamingHub]
		MM[MatchmakingService<br/>IHostedService]
		Registry[MatchSessionRegistry]
		Actor[MatchSession Actor<br/>Channel&lt;MatchMessage&gt;]
		Timers[MatchTimerService<br/>Task.Delay + CT]
		Bot[BotTurnScheduler<br/>IBotBrain]
		Groups[IMulticastGroupProvider<br/>maç grupları]
		Db[(EF Core<br/>SQLite / PostgreSQL)]
		Kestrel --> Auth
		Kestrel --> Hub
		Hub --> MM
		Hub --> Registry
		MM --> Registry
		Registry --> Actor
		Actor --> Timers
		Actor --> Bot
		Actor --> Groups
		Actor --> Db
		Groups -. push .-> Hub
	end

	Channel <== "gRPC / HTTP/2 / MessagePack" ==> Kestrel
```

### 5.1 Barındırma

- **Kestrel**, **Windows Service** olarak (`AddWindowsService`). IIS kullanılmaz.
- İki Kestrel endpoint'i:
  - **gRPC endpoint**: `HttpProtocols.Http2`, canlıda TLS zorunlu.
  - **Health endpoint**: `HttpProtocols.Http1`, yalnızca localhost veya iç ağ; `/health/live`,
	`/health/ready`. HTTP/2-only portunda HTTP/1.1 health check çalışmaz.
- Geliştirmede h2c (`Tls:Enabled=false`) serbest; canlıda `Tls:Enabled=true` zorunlu.
- TLS sertifikası: Windows sertifika deposu (tercih) veya PFX yolu; parola sır olarak.
- Zarif kapanış: yeni eşleşme kabulü durur, aktif maçlar kaydedilir, zamanlayıcılar iptal
  edilir, bağlantılar kapatılır.

**Port topolojisi (canlı makine paylaşımlı — ADR-017).** IIS 80/443'ü
sahiplendiği için Kestrel bu portları bağlayamaz:

| Ortam | Port | Protokol | Dış erişim |
|---|---|---|---|
| Development | `5001` | h2c (cleartext HTTP/2) | Hayır |
| Production | `5002` | TLS (HTTP/2 + HTTP/1.1) | Evet — `game.koseli.com.tr:5002` |
| Production | `5003` | HTTP/1.1 health, `127.0.0.1` | Hayır |

Güvenlik duvarında yalnızca `5002/TCP` açılır (`BG-GameServer-5002`).

**Canlı altyapı — kuruldu ve doğrulandı (2026-11-14):**

| Öğe | Değer | Doğrulama |
|---|---|---|
| DNS | `game.koseli.com.tr` A → `192.227.177.143` | `1.1.1.1` ve `8.8.8.8` üzerinden çözümlendi |
| Sertifika | `CN=game.koseli.com.tr`, Let's Encrypt, bitiş **2027-02-12**, thumbprint `A8C8D0A0…` | Zincir `ISRG Root X1`'e kadar geçerli; `WebHosting` deposunda; **IIS'e bağlanmadı** |
| Yenileme | 6. `*.renewal.json` (`win-acme renew` görevi otomatik kapsar) | Yapılandırma sayısı 5 → **6** |
| Güvenlik duvarı | `BG-GameServer-5002` (TCP 5002, Inbound, Allow, Any) | Etkin |
| Dağıtım dizini | `C:\BackgammonServer` | Oluşturuldu |

**Uçtan uca kanıt (geliştirme makinesinden, internet üzerinden):**

```text
GET https://game.koseli.com.tr:5002/   (HttpVersionPolicy.RequestVersionExact)
STATUS   : 200 OK
VERSION  : HTTP/2.0
BODY     : protocol=HTTP/2 tls=True host=game.koseli.com.tr:5002
```

**Negatif testler (sunucu tarafından, .NET 10):**

| Test | Sonuç |
|---|---|
| HTTP/1.1 exact | ❌ Reddedildi (`SocketException`) — port yalnızca HTTP/2 |
| HTTP/1.0 exact | ❌ Reddedildi |
| TLS 1.0 | ❌ Reddedildi (`Win32Exception`) |
| TLS 1.1 | ❌ Reddedildi |
| TLS 1.2 | ✅ Kabul, `ALPN=h2` |
| TLS 1.3 | ✅ Kabul, `ALPN=h2` |

> **Not:** Geliştirme makinesi Windows 10 (19045) olduğu için SChannel'da TLS 1.3
> yok; oradan yapılan testte TLS 1.3 reddedilir. Bu **istemci kısıtıdır**, sunucu
> kısıtı değil. Sunucu build 20348 TLS 1.3 sunuyor (registry: `TLS 1.3\Server`
> `Enabled=1`, `DisabledByDefault=0`). Android istemciler için taban çizgi
> **TLS 1.2**'dir.

### 5.2 Neden Kestrel + Windows Service?

- Kullanıcının değişmez kısıtı: IIS yerine Kestrel, Windows Service olarak.
- Kestrel, .NET 10 ile birlikte gelir; HTTP/2 + TLS + ALPN desteği yerleşiktir.
- Windows Service, sunucu açılışında otomatik başlar; `sc.exe failure` ile çökme sonrası
  otomatik yeniden başlatma yapılandırılır.
- **Ters vekil kullanılmaz.** Resmi doküman
  (`learn.microsoft.com/aspnet/core/host-and-deploy/iis/protocols`) out-of-process
  barındırmada "the reverse proxy connection to the Kestrel server uses **HTTP/1.1**"
  der; bu gRPC'yi (HTTP/2 trailer + reset frame) kırar. Bu yüzden IIS ARR elenmiştir.
- **Yedek plan:** IIS **in-process** barındırma. Aynı doküman gRPC için
  "**In-process hosting**; Windows Server 2022 Build **20348** or later; TLS 1.2+"
  şartlarını verir ve bu makine build 20348'dir. Yalnızca 5002 portu açılamıyorsa
  kullanılır; out-of-process'e asla düşülmez.

## 6. Kimlik ve oturum

### 6.1 Misafir girişi

- İstemci, cihazda üretilmiş opak bir `deviceId` (GUID) saklar.
- Sunucu `HMAC-SHA256(devicePepper, deviceId)` hesaplar ve `PlayerEntity.DeviceHash`
  üzerinden hesabı bulur; yoksa yeni misafir hesabı oluşturur.
- `devicePepper` yalnızca sır olarak tutulur; repoda yoktur.
- Misafir hesabı cihaza bağlıdır. Cihaz verisi silinirse hesap kurtarılamaz; bu davranış
  belgelenir. Google Play Games bağlama noktası arayüz olarak bırakılır, Aşama 1'de
  uygulanmaz.

### 6.2 JWT ve yenileme

- **Access token**: HS256 JWT, 15 dk, `sub` (playerId), `name`, `jti`, `ver` (protokol
  sürümü). Cihaz kimliği veya başka PII token'a konmaz.
- **Refresh token**: 256-bit rastgele, yalnızca SHA-256 özeti DB'de, 30 gün, her
  yenilemede rotasyon. Aynı token ikinci kez kullanılırsa token ailesi iptal edilir
  (hırsızlık tespiti).
- Hub bağlantısında `Authorization: Bearer <access token>` doğrulanır (`[Authorize]`).
- `ver` claim'i `ProtocolVersion.Current` ile uyuşmazsa bağlantı `ProtocolVersionMismatch`
  ile reddedilir.

### 6.3 Görünen ad

- 3–20 karakter, `\p{L}\p{N}` + boşluk + `_` + `-`; baş/son boşluk yok; kontrol
  karakteri yok; Unicode normalizasyonu (FormKC) uygulanır.
- Küfür/uygunsuz içerik filtresi Aşama 2'de arayüz olarak eklenecek; Aşama 1'de temel
  karakter/length doğrulaması yeterli.

### 6.4 Hesap silme

- `IAuthService.DeleteAccountAsync` (kimlik doğrulamalı, onay alanı zorunlu).
- PII hemen anonimleştirilir; token'lar iptal edilir; devam eden maçlar iptal edilir.
- Denetim için maç/zar/hamle kayıtları anonim oyuncu kimliğiyle saklanır; saklama
  süresi `docs/PRIVACY.md`'de tanımlanır.

### 6.5 Aynı hesabın ikinci cihazdan bağlanması

- `ConnectionRegistry` `playerId → connectionId` tutar.
- Yeni bağlantı geldiğinde eski bağlantıya `SessionReplaced` hatası gönderilir ve
  bağlantı kapatılır.
- Eski istemci otomatik yeniden bağlanmayı **durdurur** (sonsuz "kick" döngüsünü önler).
- Maç oturumu bağlantıya değil oyuncu kimliğine bağlı olduğu için maç kaybolmaz; yeni
  bağlantı `HelloAsync` → `JoinMatchAsync` → snapshot ile devam eder.

## 7. Eşleşme (matchmaking)

- `MatchmakingService` bir `IHostedService`'tir; `Channel<MatchmakingRequest>` ile
  komut alır, periyodik olarak (varsayılan 500 ms) kuyruğu tarar.
- Kuyruk kaydı: `playerId`, `rating`, `enqueuedAt`, `connectionId`, `protocolVersion`.
- Aralık genişlemesi: `range = BaseRange + floor(elapsed / StepSeconds) * RangeStep`,
  `MaxRange` ile sınırlı. Varsayılan: 100 → 200 → 400 → 800, adım 5 sn, max 800.
- Eşleşme seçimi: aralık içindeki en yakın rating; eşitlikte en uzun bekleyen.
- **Bot'a düşme**: bekleme `BotFallbackSeconds` (varsayılan 10 sn) aşılırsa bot rakip.
  Bot, `PlayerEntity.IsBot=true` olan sunucu tarafı bir oyuncudur; insan oyuncuyla aynı
  maç oturumu akışını kullanır. DTO'da `IsBot=true` şeffaf şekilde işaretlenir.
- Bot maçları **derecelendirmesiz** (rating delta 0) olacak şekilde tasarlandı; bot
  çiftliği ile puan kazanımı engellenir. (Onay bekleyen karar — `DECISIONS.md`.)
- Kuyruk yalnızca bellekte tutulur; sunucu yeniden başlarsa kuyruk kaybolur, istemci
  yeniden kuyruğa girer. Bu davranış belgelenir.
- Aynı oyuncu ikinci kez kuyruğa girerse `AlreadyEnqueued`; aktif maçı varsa
  `AlreadyInMatch` döner.

## 8. Maç oturumu (otoriter aktör)

### 8.1 Aktör modeli

Her maç için **tek bir `MatchSession`** ve **tek bir `Channel<MatchMessage>`** vardır.
Kanalın tek okuyucusu maç döngüsüdür; yazarlar çoktur (hub metotları, zamanlayıcılar,
bot zamanlayıcısı, eşleşme servisi, kapanış). Böylece maç durumu için yarış koşulu
oluşmaz.

```csharp
// Şekil (Aşama 1'de uygulanacak)
var channel = Channel.CreateUnbounded<MatchMessage>(new UnboundedChannelOptions
{
	SingleReader = true,
	SingleWriter = false,
	AllowSynchronousContinuations = false,
});

await foreach (var message in channel.Reader.ReadAllAsync(stoppingToken))
{
	switch (message)
	{
		case SubmitTurnMessage m: await HandleSubmitTurnAsync(m); break;
		case TurnTimeoutMessage m: await HandleTurnTimeoutAsync(m); break;
		case DisconnectTimeoutMessage m: await HandleDisconnectTimeoutAsync(m); break;
		case BotTurnMessage m: await HandleBotTurnAsync(m); break;
		case ShutdownMessage m: await HandleShutdownAsync(m); break;
	}
}
```

Kanal sınırsızdır; kötüye kullanımı hub tarafındaki hız sınırı, mesaj boyutu sınırı ve
tek eşzamanlı istek kuralı engeller. Kanalın dolması maç işleme hattını bloke etmez.

### 8.2 Durum ve sürümleme

- `StateVersion` her başarılı durum değişiminde artar (turn uygulama, timeout, kopma,
  hükmen, maç sonu).
- İstemci her hamlede `ClientSeq` (oyuncu başına monoton artan) ve
  `ExpectedStateVersion` gönderir.
- **İdempotency**: aynı `ClientSeq` tekrar gelirse işlem tekrarlanmaz; son 16 sonuç
  halka tamponundan önceki yanıt döner.
- `ClientSeq <= LastProcessedClientSeq` ve önbellekte yoksa `TurnAlreadySubmitted`
  + güncel snapshot döner.
- `ExpectedStateVersion != StateVersion` ise `StaleStateVersion` + tam snapshot döner;
  istemci snapshot ile senkronlanır.
- Süre ölçümü **sunucu saatiyle** yapılır; istemci saatine güvenilmez. Heartbeat
  `ServerTime` (UTC) ile istemci saat farkını hesaplar, yalnızca UI için kullanır.

### 8.3 Zar

- Yalnızca sunucu atar: `System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 7)`.
- Zar, tur başında bir kez atılır ve `DiceRollEntity` olarak kaydedilir (denetim).
- Çift zarda 4 alt hamle hakkı; `DiceDto.Values` 4 elemanlı olur.
- Zar tekrarı yoktur; istemci zar gönderemez.

### 8.4 Hamle doğrulama

- `IGameRules.ValidateTurn(state, dice, player, moves)` ile doğrulanır.
- Geçersiz hamle `InvalidMove` + snapshot ile reddedilir; durum değişmez.
- Hamle uygulandıktan sonra `IGameRules.IsMatchOver` ve `GetScore` ile maç sonu kontrolü.
- Maç sonunda rating güncellenir, `MatchEntity` ve `RatingHistoryEntity` yazılır.

### 8.5 Zamanlayıcılar

- Tur süresi: `TurnTimeSeconds` (varsayılan 30 sn) + `ReserveTimeSeconds` (varsayılan 300 sn).
- Süre aşımı davranışı yapılandırılabilir:
  - `AutoPlayRandomLegalTurn` (varsayılan): süre aşımında sunucu, geçerli hamlelerden
	rastgele birini oynar; tur karşı tarafa geçer.
  - `Forfeit`: süre aşımında hükmen yenilgi.
- Kopma toleransı: `DisconnectGraceSeconds` (varsayılan 60 sn). Süre içinde dönen oyuncu
  snapshot ile devam eder; dönmezse `DisconnectForfeit`.
- Tüm zamanlayıcılar `Task.Delay` + `CancellationToken` kullanır; **thread uyutma yok**.
  Süre dolduğunda kanala mesaj yazılır; maç döngüsü işler.
- Maç bittiğinde, hükmen olduğunda veya oyuncu ayrıldığında ilgili zamanlayıcılar iptal
  edilir.

### 8.6 Bot zamanlama kuralı (1.3 ile kesişim)

- Botun yapay gecikmesi ve hamle hesaplaması **maç işleme kanalını asla bloke etmez**.
- Bot sırası geldiğinde `BotTurnScheduler` bağımsız bir `Task.Delay(botDelay, ct)` başlatır.
- Gecikme bitince `IBotBrain.ChooseTurnAsync` **thread pool** üzerinde hesaplanır.
- Sonuç, normal bir istemci hamlesi gibi `ClientSeq` ve `ExpectedStateVersion` ile kanala
  **mesaj olarak geri gönderilir**.
- Kanal bunu insan hamlesiyle aynı doğrulamadan geçirir. Bu arada durum değişmişse
  (süre aşımı, maç bitti, vazgeçme) bot mesajı reddedilir/atılır ve zamanlayıcılar iptal
  edilir.
- Bot hesabı uzun sürse bile diğer maçlar ve aynı maçın süre/kopma olayları işlenmeye
  devam eder.
- Test: yavaş bot + eşzamanlı kopma/süre aşımı senaryosu (Aşama 1 kabul kriteri).

## 9. Bağlantı kopması ve oturum kurtarma

### 9.1 MagicOnion'ın yerleşik desteği: YOK

Resmî doküman ve kaynak koddan doğrulandı:

> "1 Hub instance is created on the server for each client connection. The Hub instance
> is destroyed when the client is disconnected. **Once the Hub is destroyed, it cannot be
> resumed.** After disconnection is detected, you need to establish a connection again."
>
> "The state of the user when reconnecting must be managed by the application. For
> example, you need to implement processes such as restoring or continuing user
> information when reconnecting using the user ID."

Ayrıca grup üyeliği bağlantıya bağlıdır; bağlantı koptuğunda istemci gruptan otomatik
çıkarılır. Bu nedenle **oturum kurtarma uygulama katmanında** uygulanır.

### 9.2 Uygulama düzeyinde kurtarma tasarımı

```mermaid
sequenceDiagram
	participant C as Backgammon.Client
	participant H as BackgammonHub
	participant S as MatchSession
	participant G as Match Group

	Note over C,H: Bağlantı koptu (Wi-Fi/4G geçişi)
	H->>S: Disconnect(playerId)
	S->>S: Grace timer başlat (60 sn)
	S->>G: OnOpponentConnectionChanged(Disconnected)
	C->>C: Üstel backoff + jitter ile yeniden bağlan
	C->>H: Yeni bağlantı + JWT
	C->>H: HelloAsync(protocolVersion)
	H-->>C: ActiveMatchId + ServerConfig
	C->>H: JoinMatchAsync(matchId)
	H->>G: Add(playerId, Client)
	H->>S: Reconnect(playerId)
	S->>S: Grace timer iptal
	H-->>C: Tam snapshot (StateVersion)
	S->>G: OnOpponentConnectionChanged(Reconnected)
	C->>H: SubmitTurnAsync(ClientSeq, ExpectedStateVersion, moves)
```

Adımlar:

1. İstemci bağlantıyı kaybeder; `WaitForDisconnectAsync` ile nedenini öğrenir.
2. `ReconnectPolicy` üstel geri çekilme + jitter uygular (ör. 0.5s, 1s, 2s, 4s, ... max 30s).
3. Kullanıcı oyundan ayrıldıysa (`LeaveAsync` / uygulama kapanışı) yeniden bağlanma durur.
4. Yeniden bağlanınca access token gerekirse refresh edilir; hub'a JWT ile bağlanılır.
5. `HelloAsync` ile sunucu saati, oyuncu profili ve **aktif maç kimliği** alınır.
6. `JoinMatchAsync(matchId)` ile maç grubuna yeniden katılınır.
7. `RequestSnapshotAsync` (veya `JoinMatchAsync` yanıtı) ile **tam snapshot** alınır.
8. `StateVersion` ve `ClientSeq` ile senkron devam eder; eski sürüm reddedilirse snapshot
   ile yeniden senkronlanır.

Sunucu tarafı:

- Maç durumu `MatchSession`'da, **bağlantıdan bağımsız** tutulur; anahtar `playerId`.
- Hub örneği ve grup üyeliği kopmada yok sayılır; `OnDisconnected` yalnızca maç
  oturumuna "oyuncu koptu" mesajı yazar.
- Maç grubu, MagicOnion'ın **application-managed group** (`IMulticastGroupProvider`)
  özelliğiyle maç oturumu katmanında tutulur; böylece hub örneği olmadan da yayın
  yapılabilir. Grup, maç bitene kadar yaşar; boş kalması grubu silmez.
- Yeniden bağlanan istemci aynı `playerId` anahtarıyla gruba eklenir; eski kayıt varsa
  önce `Remove` sonra `Add` yapılır (Multicaster `Add` davranışına güvenilmez).

### 9.3 Sınırlar

- Hub örneğinde tutulan hiçbir durum maç için kritik değildir.
- Grup üyeliği kaybolabilir; istemci her yeniden bağlanmada yeniden katılır.
- Sunucu, istemcinin koptuğunu hemen fark etmeyebilir; heartbeat (MagicOnion v7+)
  ile tespit hızlandırılır. Yine de maç oturumu kendi tolerans süresini sunucu saatiyle
  yönetir.

## 10. Kalıcılık

- EF Core 10 + SQLite (varsayılan), PostgreSQL'e geçiş için `Persistence:Provider`
  anahtarı ve `Npgsql.EntityFrameworkCore.PostgreSQL` paketi.
- `IDbContextFactory<BackgammonDbContext>` ile kısa ömürlü context'ler; maç aktörü
  dışında eşzamanlı yazma yok.
- SQLite: WAL modu, `busy_timeout`, tek yazar kuralı; maç başına yazmalar aktör
  tarafından sıralanır.
- Tablolar: `Players`, `RefreshTokens`, `Matches`, `DiceRolls`, `Moves`,
  `MatchEvents`, `RatingHistory`, `QuickChatLogs`.
- Her tur sonunda maç durumu (`StateJson`, `StateVersion`) kaydedilir; zar ve hamleler
  ayrı satırlarda denetim için tutulur.
- **Yeniden başlatma davranışı**: varsayılan `Matches:RestartBehavior=Resume` —
  son commit edilmiş turdan devam; durum bozuksa `AbortWithRatingPreserved`.
  Alternatif `AbortWithRatingPreserved` yapılandırmayla seçilebilir. Her iki davranış
  belgelenir ve test edilir. (Onay bekleyen karar — `DECISIONS.md`.)
- Migration'lar: Development'ta otomatik; Production'da `--migrate` bayrağı veya
  ayrı script ile (otomatik migration canlıda önerilmez).

## 11. Gerçek zamanlı gruplar ve seyirci

- Maç başına bir **application-managed group**: `match:{matchId}`.
- Grup anahtarı `playerId`; oyuncu istemcileri `Client` (receiver) olarak eklenir.
- **Aşama 2'de uygulandı**: seyirci grubu maç grubundan ayrıdır
  (`SpectatorGroupRegistry`, `spectators:{matchId}`). Seyirci canlı olay **almaz**.
- `GroupMatchNotifier.MatchEvent` her olayı önce maç grubuna canlı yayınlar, sonra
  `SpectatorBroadcastService.Enqueue` ile gecikmeli kuyruğa bırakır.
- Gecikme `Spectator:BroadcastDelayMs` (varsayılan 30 000 ms) ve **tur süresinden küçük
  olamaz** (`SpectatorOptionsValidator`, ADR-031) — böylece seyirci bilgiyi oturan
  oyuncuya iletemez.
- Gecikmeli yayın `Task.Run` + `Task.Delay` ile yapılır; maç aktörünü **bloklamaz**,
  istisna fırlatmaz, seyirci yoksa hiç çalışmaz.
- `MatchFinished` / `MatchAborted` olayında akış `OnSpectatorMatchEnded` ile kapanır.

## 11.1 Aşama 2 bileşen haritası

| Bileşen | Sorumluluk | Ömür |
| --- | --- | --- |
| `ChatChannelId` | Kanal kimliği ayrıştırma/normalize (yapısal, yetki türetir) | statik |
| `ChatRateLimiter` | Oyuncu+kanal token bucket + oyuncu başına 60 sn pencere | singleton |
| `ChatGroupRegistry` | Kanal üyeliği + gönderen hariç fan-out (MagicOnion grubu **değil**) | singleton |
| `ChatWritePipeline` | Kanal başına aktör; `Chat:BatchWindowMs` birleştirme; boşluksuz `Sequence` | singleton |
| `ChatService` | Yetki, filtre, susturma, DM teslim satırları | scoped |
| `ChatRoomSeeder` | `Chat:Rooms` yapılandırmasını DB'ye tohumlar; kaldırılan oda **silinmez**, kapatılır | hosted |
| `ChatRetentionService` | 6 saatte bir tür bazlı saklama süresi temizliği | hosted |
| `SocialService` | Arkadaş/engel/koşullar; `IsBlockedEitherWayAsync` paylaşılan yardımcı | scoped |
| `SocialGroupRegistry` | Sosyal olay fan-out | singleton |
| `PresenceService` | `Social:PresenceDebounceMs` ile geciktirilmiş presence yayını | singleton |
| `ReportService` | Şikâyet + otomatik gizleme eşiği | scoped |
| `SpectatorGroupRegistry` | Maç başına seyirci kümesi + oyuncu→maç ters indeksi | singleton |
| `SpectatorBroadcastService` | Gecikmeli yayın kuyruğu (bloklamaz) | singleton |
| `SpectatorService` | Canlı maç listesi, katılma yetkisi/limitleri | scoped |
| `SeasonService` | Sezon açma/kapatma, yumuşak sıfırlama, `FinalRank` | scoped |
| `LeaderboardSnapshotService` | `Leaderboard:SnapshotIntervalSeconds` ile snapshot yenileme | hosted |
| `LeaderboardService` | Yalnızca materyalize snapshot'tan okur | scoped |
| `PlayerHubBase` | 4 yeni hub'ın ortak kimlik/hız/supersede davranışı | — |

**Neden `ChatGroupRegistry` MagicOnion grubu değil?** MagicOnion `IGroup` gönderen
hariç yayın ve canlı üye sayısı sunmaz; ayrıca grup üyeliği bağlantıya bağlıdır ve
kopmada kaybolur. Sohbet üyeliği oyuncu kimliğine bağlı olmalı, bu yüzden kendi
registry'miz kullanılır (ADR-027).

## 12. Hazır kısa mesaj / emoji

- Serbest metin yok; yalnızca önceden tanımlı `QuickChatId` (int) değerleri.
- Sunucu, kimliğin izinli listede olduğunu doğrular; metin sunucuda eşlenir.
- Hız sınırı: oyuncu başına `QuickChatMinIntervalMs` (varsayılan 2000 ms) ve maç başına
  dakikalık üst sınır.
- Yalnızca maç içi; maç dışı çağrı `Forbidden`.
- `QuickChatLogs` tablosuna yazılır (kötüye kullanım/rapor için), saklama süresi
  `docs/PRIVACY.md`'de.

## 13. Güvenlik ve dayanıklılık

| Konu | Tasarım |
| --- | --- |
| Girdi doğrulama | Tüm DTO alanları sunucuda aralık/format/uzunluk kontrolünden geçer |
| Mesaj boyutu | gRPC `MaxReceiveMessageSize` 64 KB, `MaxSendMessageSize` 256 KB |
| Hız sınırı | `System.Threading.RateLimiting` ile oyuncu/bağlantı başına token bucket |
| Bağlantı başına istek | Eşzamanlı işlenen hub isteği sınırı (ör. 4) |
| Yetki | Her hub metodunda `playerId` o maçın katılımcısı mı kontrolü |
| Hata sızıntısı | İstemciye kod + mesaj; stack trace yok (`IsReturnExceptionStackTraceInErrorDetail=false`) |
| İkinci cihaz | Eski bağlantı düşürülür; istemci otomatik yeniden bağlanmayı durdurur |
| Sırlar | `user-secrets` / ortam değişkeni; repoda yok; `.gitignore` + örnek şablon |
| PII | En az veri; cihaz kimliği hash'lenir; token'da PII yok; `docs/PRIVACY.md` |
| Denetim | Zar ve hamle kayıtları; maç olayları; korelasyon kimliği ile log |
| TLS | Canlıda zorunlu; TLS 1.2+; HTTP/2 uyumlu cipher sırası |

## 14. Gözlemlenebilirlik ve işletim

- **Log**: Serilog, günlük dönen dosya (14 gün, 100 MB, paylaşımlı), Development'ta
  console. Yapılandırılmış alanlar: `MatchId`, `PlayerId`, `ConnectionId`,
  `StateVersion`, `ClientSeq`, `CorrelationId`. PII/token loglanmaz.
- **Health**: `/health/live` (süreç), `/health/ready` (DB + matchmaking + match registry).
- **Metrikler**: bağlantı sayısı, kuyruk uzunluğu, aktif maç sayısı, tur süresi,
  bot gecikmesi, hata kodları. (Aşama 1'de `System.Diagnostics.Metrics` ile.)
- **Zarif kapanış**: `HostOptions.ShutdownTimeout=30s`; aktif maçlar kaydedilir.
- **Çökme sonrası**: `sc.exe failure` ile 5s/10s/30s aralıklarla yeniden başlatma.
- **Yedekleme**: `scripts/backup/Backup-All.ps1` (görev `BG-Backup-All`, her gün 03:45) →
  SQL `BACKUP … WITH CHECKSUM`, MailEnable/IIS/DNS kopyası ve oyun DB'si için `VACUUM INTO`;
  tek set `C:\Backups\Current`, staging + atomik yer değiştirme, SHA256 manifest.
  Geri yükleme/doğrulama: `Restore-All.ps1 -Set <yol> -Verify`. Ayrıntı `RUNBOOK.md` §6.

## 15. Aşama 2 — sosyal özellikler (uygulandı)

> **Ayrıntılı tasarım ve veri modeli: [`STAGE2-SOCIAL.md`](STAGE2-SOCIAL.md).**
> Tel formatı: [`PROTOCOL.md`](PROTOCOL.md) §9–§13.

Aşama 1 mimarisi aşağıdakileri **kırmadan** karşıladı; hepsi sunucu tarafında uygulandı:

| Özellik | Uygulama |
| --- | --- |
| Serbest metin sohbet | `IChatHub` + `ChatMessageEntity` + `IContentFilter` (Rules içinde) |
| Mesaj bırakma | `MessageDeliveryEntity`; alıcı çevrimdışıysa satır yazılır, `GetPendingMessagesAsync` ile teslim |
| Arkadaş listesi | `FriendshipEntity` + `ISocialHub` |
| Engelleme | `BlockEntity`; eşleşme, DM ve seyirciyi de kapatır |
| Raporlama | `ReportEntity` + `Moderation:AutoHideReportThreshold` |
| Seyirci modu | `ISpectatorHub` + `SpectatorBroadcastService` (gecikmeli, ayrı grup) |
| Sıralama/lig | `SeasonEntity`, `PlayerSeasonStatEntity`, `LeaderboardSnapshotEntity` + `ILeaderboardHub` |
| Küfür filtresi | `Backgammon.Rules.Social.ProfanityContentFilter` — **kural kütüphanesinde**, çünkü istemci de aynı sonucu üretmeli. Normalizasyon tabanlı (leetspeak/aksan/ayırıcı/tekrar katlama), üç eşleşme modu, maskele-vs-reddet şiddet politikası, beyaz liste (ADR-036) |

**Aşama 1'e dokunulmayan noktalar:** maç aktörü, zar/hamle doğrulama, oturum kurtarma,
`IBackgammonHub` sözleşmesi. Sohbet ve sosyal çağrılar ayrı hub'larda olduğu için
reddedilen bir sohbet mesajı canlı maçı hiçbir şekilde etkilemez (ADR-027).

## 15.1 Aşama 3 — istemci sarmalayıcıları, uyum testi ve canlı dağıtım

Aşama 2 hub'ları artık `Backgammon.Client` içinde de sarmalanmış durumda; Unity tarafı
MagicOnion API'sini doğrudan görmek zorunda değil.

| Bileşen | Sorumluluk |
| --- | --- |
| `ClientSession` | Değişmez `(GrpcChannel, AccessToken, PlayerDto)` üçlüsü; `CreateCallOptions()` her çağrıya `authorization: Bearer <token>` ekler |
| `GameErrorTranslator` | `RpcException` → `GameErrorException`; `"<kod> \| <mesaj>"` tel formatını tek yerde çözer, trailer'lara ve `ExtractMessagePart`'a düşer, bilinmeyen kodda `InternalError` |
| `Stage2HubClient<THub, TReceiver>` | Dört sarmalayıcının ortak tabanı: `ConnectAsync`/`DisconnectAsync`, `CallAsync`, `Dispatch`, `IsConnected`, `Session`; `protected internal abstract TReceiver CreateReceiver()` test dikişi |
| `ChatClient` | `IChatHub` sarmalayıcısı; `MessageReceived`, `MessageHidden`, `MembersChanged` olayları, 7 hub metodu |
| `SocialClient` | `ISocialHub` sarmalayıcısı; 4 olay, 11 hub metodu |
| `SpectatorClient` | `ISpectatorHub` sarmalayıcısı; `SpectatorEvent`, `MatchEnded`, `SpectatorCountChanged` |
| `LeaderboardClient` | `ILeaderboardHub` sarmalayıcısı; `GetLeaderboardAsync`, `GetActiveSeasonAsync` |
| `Stage2Clients` | Dördünü bir arada tutan paket; `SessionEstablished`'a abone olur, yeniden bağlanmada tekrar bağlanır, hub bazında hatayı izole eder. `WhenAttached` bir `Task` **özelliğidir** |

**Uyum testi (motor sertifikasyonu).** `tests/Backgammon.Tests/RulesConformanceTests.cs`
`GameRulesConformanceTests` adlı **soyut** bir taban sınıf içinde 30 test barındırır
(determinizm, sürüm ilerlemesi, geçersiz hamle reddi, zar tüketimi, maç bitişi, bot
hamlesinin kurala uygunluğu, statik durum yokluğu). Gerçek tavla motoru bağlanırken
**tek bir alt sınıf** yazılır:

```csharp
public sealed class RealEngineConformanceTests : GameRulesConformanceTests
{
	protected override IGameRules CreateRules() => new RealGameRules();
	protected override IBotBrain CreateBot() => new RealBotBrain();
}
```

Bu, "kural kodu tek kopya" ilkesinin test tarafındaki karşılığıdır: motor değişse de
sertifikasyon paketi aynı kalır.

**Taşıma teşhisi.** `Infrastructure/TransportDiagnostics.cs` her **bağlantı** için bir kez
`http=`, `tls=`, `cipher=` alanlarını loglar (`Connection.Id` ile tekilleştirilir, 4096
kayıtla sınırlı). Canlıda gRPC'nin gerçekten HTTP/2 + TLS üzerinden gittiğinin sürekli
kanıtıdır; `RUNBOOK.md` §2.6.1 ve §13.5'teki kanıtlar bu satırdan alınmıştır.

**Canlı dağıtım.** `BackgammonServer` Windows Service (Automatic/Delayed, LocalSystem,
`sc.exe failure` 5s/15s/60s), `C:\BackgammonServer`, `game.koseli.com.tr:5002` (TLS/HTTP2),
`localhost:5003` (health, yalnızca loopback). Sırlar **makine ortam değişkeni** olarak
tutulur (`Auth__SigningKey`, `Auth__DeviceIdPepper`), `appsettings.Production.json` içinde
`Auth` bölümü **yoktur**. Ayrıntı: `RUNBOOK.md` §13, `DECISIONS.md` ADR-037.

## 15.2 Aşama 4 — gerçek tavla motoru adaptörü ve Unity çevrimiçi mod

Aşama 4 iki işi birlikte yapar: sunucuyu **gerçek** tavla motoruna bağlar ve Unity
istemcisine **çevrimiçi mod** kazandırır. "Kural kodu tek kopya" ilkesi (Bölüm 4)
her iki tarafta da korunur.

### 15.2.1 Adaptör katmanı

```
Backgammon.Contracts  (netstandard2.1)   ← DTO'lar, hub arayüzleri, hata kodları
        ▲                    ▲
        │                    │
Backgammon.Rules      Backgammon.Rules.TavlaAI   ← TEK buluşma noktası
   (IGameRules,            │        │
    IBotBrain,             │        └──► Backgammon.Core  (kullanıcının motoru)
    IContentFilter)        │
        ▲                  │
        └──────────────────┴── Backgammon.Server  (Rules:Provider ile seçer)
```

| Bileşen | Sorumluluk |
| --- | --- |
| `TavlaAiBoardMapper` | DTO ↔ motor tahtası eşlemesi. **Ayna kuralı:** `dtoIndex = 24 - tavlaPoint`. Bar: DTO `-1` ↔ motor `0` (beyaz) / `25` (siyah). Toplama: DTO `24` ↔ motor `25` (beyaz) / `0` (siyah). `SetRemainingDice` zarı artan sırada yazar, çift/eksik zarı kabul eder |
| `TavlaAiGameRules` | `IGameRules`. `GetLegalMoves` → `LegalMoveGenerator.GenerateAllLegalMoves` + kaynak nokta başına `GenerateFirstSteps` (bar önce), `(From<<16) \| (To<<8) \| Die` ile tekilleştirme. `ApplyTurn` → `BackgammonEngine.ApplyStep` sırayla; motorun `DebugAssert` istisnası `ErrorCode.InvalidMove`'a çevrilir |
| `ITavlaAiPositionScorer` | Eğitilmiş ağ için **dikiş**: `Score(AfterStateList, index, perspective)` |
| `HeuristicPositionScorer` | `heuristic-pip-v1`: pip × 10, blot × −6, rakip blot × +2, toplanan pul × 30, bardaki pul × −40, terminal bonus 1000 |
| `TavlaAiBotBrain` | `IBotBrain`. `GenerateAfterStates` → en yüksek puanlı diziyi `MoveDto[]`'ye çevirir; pas için boş dizi |
| `TavlaAiSearchBotBrain` | `IMatchAwareBotBrain`. **Çevrimdışı istemcinin birebir aynısı:** `BackgammonSearch` (depth 1) + `MatchAwareEvaluator` → `BearoffAwareEvaluator` → `OnnxPolicyValueEvaluator` |
| `PolicyValueAdapter` | `IPositionEvaluator` + `IPolicyEvaluator` → `IPolicyValueEvaluator` köprüsü (istemcideki `Backgammon.UI.PolicyValueAdapter`'ın kopyası; `Backgammon.UI` sunucudan referans edilemez) |
| `TavlaAiRulesProvider` | Sunucu giriş noktası: `ProviderName = "TavlaAI"`, `IsAvailable`, `IsOnnxAvailable`, `CreateRules()`, `CreateBot()`, `CreateBot(modelPath, bearoffPath, out fallbackReason)` |

**Derleme kapısı.** `Directory.Build.props`:

```xml
<TavlaAIEngineProject Condition="'$(TavlaAIEngineProject)' == ''">..\TavlaAI_Project\Backgammon.Core\Backgammon.Core.csproj</TavlaAIEngineProject>
<TavlaAIEngineAvailable Condition="Exists('$(TavlaAIEngineProject)')">true</TavlaAIEngineAvailable>
<TavlaAIInferenceProject Condition="'$(TavlaAIInferenceProject)' == ''">..\TavlaAI_Project\Backgammon.Inference\Backgammon.Inference.csproj</TavlaAIInferenceProject>
<TavlaAIInferenceAvailable Condition="Exists('$(TavlaAIInferenceProject)')">true</TavlaAIInferenceAvailable>
```

`TavlaAIEngineAvailable != true` iken `TAVLAI_ENGINE` sabiti tanımlanmaz ve motoru
kullanan 5 dosya `<Compile Remove>` ile derlemeden çıkarılır. `TAVLAI_ONNX` ise
**yalnızca** motor ve çıkarım katmanı birlikte varsa tanımlanır; yoksa
`TavlaAiSearchBotBrain` ve `PolicyValueAdapter` derlemeden çıkar ve sunucu
heuristik beyne düşer. Böylece motor deposu olmayan bir makinede
`dotnet build Backgammon.slnx` yine başarılı olur; üretimde `Rules:Provider=TavlaAI`
istenirse `ValidateRules` açılışı durdurur.

**Sağlayıcı seçimi.** `Rules:Provider` = `Placeholder` (geliştirme) / `TavlaAI`
(üretim). Açılış logu:

```
Game rules 'tavlaai-v1' active (provider TavlaAI).
Bot brain 'tavlaai-onnx-search-d1-v15' active (provider TavlaAI, ONNX search).
```

Model bulunamaz veya yüklenemezse açılış **durmaz**, uyarı loglanır ve heuristik
beyin devreye girer:

```
Bot brain 'tavlaai-heuristic-pip-v1' active (provider TavlaAI) but the neural network is NOT in use: ONNX model not found at '...'. The online opponent will play differently from the offline client.
```

**Sertifikasyon.** `TavlaAiRulesConformanceTests : GameRulesConformanceTests`
(30 test) motoru `IGameRules` sözleşmesine karşı doğrular; `TavlaAiAdapterTests`
(15) eşleme/zar/toplama kenar durumlarını, `RulesProviderIntegrationTests` (3)
sağlayıcı fabrikasını ve model-yokken-geri-düşme davranışını, `TavlaAiOnnxBotTests`
(9) ise ONNX beyninin yasal/deterministik hamle ürettiğini kapsar. Motor değişse de
sertifikasyon paketi aynı kalır.

### 15.2.3 Çevrimiçi ve çevrimdışı yapay zekâ paritesi

**Sorun.** Sunucu botu `HeuristicPositionScorer` (pip sayımı) kullanıyordu; çevrimdışı
istemci ise `OnnxPolicyValueEvaluator` + `BackgammonSearch` kullanıyordu. Aynı oyuncu
iki farklı rakip görüyordu.

**Çözüm.** `TavlaAiSearchBotBrain`, çevrimdışı `GameOrchestrator.EnsureChain()`
zincirinin **birebir aynısını** kurar:

```
BackgammonSearch.Search(state, SearchSettings.Default /* DepthPly = 1 */, ...)
   └─ MatchAwareEvaluator        (maç oyununda; MET + HeuristicOutcomeDistributionEvaluator)
        └─ PolicyValueAdapter
             └─ BearoffAwareEvaluator   (bearoff DB varsa)
                  └─ OnnxPolicyValueEvaluator
                       └─ OnnxModelHandle  (models/model.onnx)
```

| Parite noktası | Sunucu | Çevrimdışı |
| --- | --- | --- |
| Model dosyası | `models/model.onnx` (en iyi oyun ağı, `corpus_sl_v2/mp100_2ply/seed1`, contact ER 0.0068) | `StreamingAssets/models/model.onnx` |
| Küp modeli | `models/cube.onnx` (küp ER 0.0026) | `StreamingAssets/models/cube.onnx` |
| Bearoff DB | `models/bearoff1_v1.bin` | `StreamingAssets/bearoff/bearoff1_v1.bin` (aynı dosya) |
| Arama | `SearchSettings.Default`, `DepthPly = 1` | `SearchSettings.Default`, `DepthPly = 1` |
| Değerlendirici zinciri | `MatchAware` → `BearoffAware` → `ONNX` | aynı |
| Maç bağlamı | `MatchStateDto.Score` + `TargetPoints` → `state.whiteScore/blackScore/matchLength` | `BackgammonState` alanları |
| Determinizm | Aynı girdi → aynı hamle (`TavlaAiOnnxBrain_IsDeterministic`) | aynı |

**Eşzamanlılık.** `OnnxModelHandle` paylaşılabilir, ancak `OnnxPolicyValueEvaluator`
(IoBinding havuzu) ve `SearchWorkspace` değildir. `TavlaAiSearchBotBrain` bu yüzden
tek bir `SemaphoreSlim` ile bot sıralarını serileştirir. Depth 1'de bir tur ~0,1 s;
`Match:BotComputeTimeoutMs` yine üst sınırı koyar.

**Maç bağlamı taşıma.** `IMatchAwareBotBrain` (`IBotBrain`'i genişletir, additive)
`ChooseTurnAsync(..., MatchStateDto match, ...)` ekler. `MatchSession.ScheduleBotTurn`
botu bu arayüz için kontrol eder, yoksa eski imzaya düşer. Böylece `IBotBrain`
sözleşmesi ve Unity istemcisi değişmez.

**Geri düşme.** Model yoksa/bozuksa `TavlaAiRulesProvider.CreateBot` heuristik beyne
döner ve `fallbackReason` döndürür; `Program.CreateBotBrain` bunu **uyarı** olarak
loglar. Maç asla model yüzünden düşmez.

### 15.2.2 Unity çevrimiçi mod

| Bileşen | Sorumluluk |
| --- | --- |
| `GameMode` (`TavlaAI`) | `Local` = mevcut çevrimdışı oyun; `Online` = sunucu yetkili |
| `GameBootstrap.SetGameMode` | Çevrimiçi modda yerel zar/kup/yapay zeka döngüsünü kapatır, girişi kilitler |
| `GameBootstrap.ApplyOnlineState` | Sunucu `BackgammonState`'ini `GameOrchestrator.LoadState` ile yükler; tahta yalnızca buradan güncellenir |
| `GameBootstrap.OnlineMoveCommitted` | Oyuncunun tamamladığı `MoveSequence`'i köprüye verir |
| `OnlineBoardAdapter` | Saf C#: `BoardStateDto`/`MoveDto` ↔ `BackgammonState`/`MoveSequence`. EditMode'da test edilir (13 test) |
| `OnlineGameBridge` | `IOnlineGame` uygulaması: `BackgammonClient` + `Stage2Clients` sahibi, snapshot → `ApplyOnlineState`, hamle → `SubmitTurnAsync` |
| `UnityDispatcher` | `IDispatcher` → `UnityMainThreadDispatcher.Enqueue` |
| `MagicOnionBootstrap` | `[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]` + `GrpcChannelProviderHost.Initialize` + `YetAnotherHttpHandler { Http2Only = true }` |
| `MagicOnionGeneratedClientInitializer` | `[MagicOnionClientGeneration]` — IL2CPP için zorunlu kaynak üreticisi |

**Taşıma dikişi.** `ClientOptions.HttpHandlerFactory` (`Func<HttpMessageHandler>?`)
Unity'nin `YetAnotherHttpHandler` örneğini enjekte etmesini sağlar;
`Backgammon.Client` Unity'ye özel hiçbir tip görmez. `ConfigureHttpHandler` fabrikadan
**sonra** çalışır (geliştirme sertifikası için). `ClientTransportTests` (3 test) bu
dikişi doğrular.

**Paket seti (doğrulanmış).** UPM: `com.cysharp.magiconion.client.unity` 7.11.0,
`com.cysharp.yetanotherhttphandler` 1.10.0, `com.cysharp.unitask` 2.5.11,
`com.github-glitchenzo.nugetforunity`. NuGet (`Assets/packages.config`, tam kapanış):
`MagicOnion.Client` 7.11.0 + `Grpc.Net.Client`/`Grpc.Core.Api`/`Grpc.Net.Common` 2.57.0
+ `MessagePack` 3.1.12 + `System.IO.Pipelines` 8.0.0 + `Microsoft.NET.StringTools`
17.11.4 (MessagePack'ın çalışma zamanı bağımlılığı) ve kalan transitifler.

**Yeniden üretilebilirlik.** `scripts/unity/Sync-UnityPlugins.ps1` dört paylaşılan
derlemeyi (`Contracts`, `Rules`, `Rules.TavlaAI`, `Client`) `Assets/Plugins/Managed`
altına kopyalar ve motor deposunun kendi eklenti senkron betiğini çağırır. Elle
kopyalama desteklenmez.

**Ölçülen kanıt (2026-11-16).**

| Doğrulama | Sonuç |
| --- | --- |
| `dotnet build Backgammon.slnx` | 0 uyarı, 0 hata |
| `dotnet test` | **315/315 geçti** (34 s) |
| Unity batchmode derleme | `TavlaAI.Online.dll` + `TavlaAI.Online.Tests.EditMode.dll` üretildi, 0 hata |
| Unity EditMode testleri | **20/20 geçti** (13'ü `OnlineBoardAdapterTests`) |
| Canlı açılış logu | `Game rules 'tavlaai-v1' active`, `Bot brain 'tavlaai-heuristic-pip-v1' active` |
| Canlı uçtan uca maç | 30 tur, hepsi gerçek motor tarafından kabul edildi; bar girişi (`-1->22`), toplama (`5->0`), çift zar 4 adım dahil |
| Taşıma | `http=HTTP/2 tls=Tls12 cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384` |
## 16. Riskler ve açık sorular

| # | Risk / soru | Etki | Öneri |
| --- | --- | --- | --- |
| R1 | ~~Windows Server 2016 genişletilmiş destek 13.01.2027'de bitiyor~~ → **ÇÖZÜLDÜ**: platform **Windows Server 2022**'ye taşındı (genişletilmiş destek **14.10.2031**) | 2031 sonrası canlı güvenlik yaması yok | 2031 öncesi Server 2025/2028 veya Linux'a geçiş planı. `DECISIONS.md` ADR-010, ADR-018 |
| R2 | ~~Server 2016'da TLS 1.3 yok~~ → **ÇÖZÜLDÜ**: Server 2022'de TLS 1.3 mevcut ve doğrulamada müzakere edildi | Yok | `RUNBOOK.md` §2.6 |
| R3 | ~~Bu makine Server 2016 değil ve yönetici değil~~ → **ÇÖZÜLDÜ**: gerçek Windows Server 2022 Datacenter (build 20348) üzerinde uçtan uca doğrulandı | Yok | Kanıt: `RUNBOOK.md` §2.6, `DECISIONS.md` ADR-011 |
| R4 | MagicOnion'da yerleşik oturum kurtarma yok | Yeniden bağlanma uygulama katmanında | Tasarım uygulandı; test edilecek |
| R5 | Bot maçlarının rating'e etkisi | Puan çiftliği | Varsayılan: derecelendirmesiz; onay bekliyor |
| R6 | Yeniden başlatmada maç devamı | Karmaşıklık | Varsayılan `Resume`; `AbortWithRatingPreserved` alternatifi; onay bekliyor |
| R7 | SQLite eşzamanlı yazma | 200+ maç yükü | WAL + maç başına sıralı yazma; PostgreSQL'e geçiş yolu hazır |
| R8 | Android cleartext yasağı | Geliştirme zorluğu | Geliştirmede TLS + dev cert veya geçici `network_security_config`; canlıda TLS |
| R9 | Unity 2022.3 C# 9 sınırı | Paylaşılan kodda C# 10+ kullanılamaz | `LangVersion=9.0`; mimari test |
| R10 | `Enable-TlsCipherSuite` yeniden başlatma gereksinimi dokümanlarda çelişkili | Bakım penceresi | Yeniden başlatma önerilir; `RUNBOOK.md`'de not |
| R11 | **Canlı sunucu paylaşımlı** (kullanıcı onayladı): IIS 80/443'ü kullanıyor (MailEnable + 5 site), SQL Server 2022, Node.js, 4 GB RAM | Kestrel 80/443'ü alamaz; bellek baskısı mevcut siteleri düşürebilir | **ÇÖZÜLDÜ (tasarım + altyapı kuruldu)**: Kestrel Windows Service, `5001` h2c (yalnızca dev) / `5002` TLS (prod), `game.koseli.com.tr:5002`. **Ters vekil kullanılmaz** — IIS ARR out-of-process arka uca HTTP/1.1 ile gider ve gRPC'yi kırar (resmi doküman). Yedek plan: IIS **in-process** (build 20348 destekli). Kaynak limitleri + `sc.exe failure`. **Altyapı 2026-11-14'te kuruldu ve doğrulandı**: DNS A kaydı, 6. Let's Encrypt sertifikası (`A8C8D0A0…`, bitiş 2027-02-12), `BG-GameServer-5002` güvenlik duvarı, `C:\BackgammonServer`; internetten `HTTP/2.0 200` alındı. `DECISIONS.md` ADR-017, `RUNBOOK.md` §2.8, §10, §12 |
| R12 | ~~TLS 1.0/1.1 canlıda hâlâ açık~~ → **ÇÖZÜLDÜ**: TLS 1.0/1.1 kapatıldı, internetten doğrulandı (bağlantı sıfırlanıyor) | Yok | `RUNBOOK.md` §2.2, §2.6(f) |
| R13 | **DNS tek nokta arızası — KABUL EDİLDİ (bilinçli erteleme)**: sunucu kendi yetkili ad sunucusu (`ns1`/`ns2.koseli.com.tr` → **aynı IP** `192.227.177.143`) | Sunucu düşerse alan adı tamamen çözümlenemez | Ara çözüm uygulandı: DNS servis kurtarma politikası + `BG-DNS-Watchdog` (5 dk) + `BG-DNS-ZoneBackup` (günlük). Registrar **Gri Teknoloji A.Ş.** (NIC `gri15`) panel erişimi **alındı** (domain id 3706) ama `reg.com.tr` **DNS barındırma sunmuyor**; tek aday Cloudflare'di ve kullanıcı 2026-11-14'te ertelemeyi seçti. Taşıma prosedürü hazır. `RUNBOOK.md` §2.10, `DECISIONS.md` ADR-019 karar 15 |
| R14 | **Tek yedek nesli, aynı fiziksel diskte** | Veri kaybı | **KISMEN KAPANDI (2026-11-15)**: `BG-Backup-All` her gün 03:45'te SQL + MailEnable + IIS + DNS + oyun DB'sini yedekler (161 MB, tek set `C:\Backups\Current`, staging + atomik yer değiştirme, SHA256 manifest, `Restore-All.ps1 -Verify`). **Kalan risk:** (a) yalnızca **tek nesil** var — 24 saat içinde fark edilmeyen bozulmada geri dönülecek ikinci yedek yok; (b) yedekler aynı diskte, disk arızası/fidye hem canlı veriyi hem yedeği siler; (c) yedekler şifrelenmemiş. Saha dışı kopya kullanıcı talimatıyla **kapsam dışı** (2026-11-15). `DECISIONS.md` ADR-025. |
| R15 | ~~**WinRM 5985 (HTTP)** internete açık~~ → **ÇÖZÜLDÜ**: geniş kurallar devre dışı, yalnızca `BG-WinRM-5985-AdminOnly` (`RemoteAddress=31.206.125.4`) etkin | Yok | `RUNBOOK.md` §2.9, `DECISIONS.md` ADR-019 karar 13 |
| R16 | ~~**`korsanski` catch-all kendinden imzalı sertifika**~~ → **ÇÖZÜLDÜ**: gerçek Let's Encrypt sertifikası (`AD56A1DB…`) alındı, `*:443:` catch-all ve `0.0.0.0!443` varsayılan bağlaması kaldırıldı, eski kendinden imzalı sertifika silindi. Tüm SSL bağlamaları SNI tabanlı | Yok | `RUNBOOK.md` §2.8(6), `DECISIONS.md` ADR-019 karar 12 |
| R17 | **Sohbet sıra numarası bellekte tutuluyor** (`ChatWritePipeline.NextSequence`); sunucu yeniden başlarsa `MAX(Sequence)`'dan tohumlanır | Aynı kanalda eşzamanlı iki süreç yazarsa çakışma | Tek süreç varsayımı belgeli; çok örnekli dağıtımda kanal başına dağıtık kilit veya DB sequence gerekir. Bugün tek örnek çalışıyor |
| R18 | **`ChatGroupRegistry` ve `SpectatorGroupRegistry` süreç içi** | Ölçek-out'ta üyeler bölünür | Tek örnek mimarisi; ölçek-out gerekirse Redis backplane. `DECISIONS.md` ADR-027 |
| R19 | **Seyirci gecikmesi `Task.Delay` ile bellekte** | Sunucu yeniden başlarsa bekleyen gecikmeli olaylar kaybolur | Kabul edildi: seyirci akışı en iyi çaba; yeniden bağlanan seyirci `JoinAsync` ile taze snapshot alır |
| R20 | ~~**`IContentFilter` yer tutucu**~~ → **kapatıldı** | `ProfanityContentFilter` üretimde (ADR-036); `Placeholder` yalnızca testlerde | Normalizasyon tabanlı eşleştirme + beyaz liste + `Chat:Filter:AdditionalTerms` (RUNBOOK §12.7). Terim listesi her mağaza başvurusu öncesi gözden geçirilmeli |
| R21 | ~~**`Backgammon.Client` Aşama 2 hub'larını sarmalamıyor**~~ → **ÇÖZÜLDÜ (2026-11-16)**: `ChatClient`, `SocialClient`, `SpectatorClient`, `LeaderboardClient` ve `Stage2Clients` paketi eklendi; 24 sarmalayıcı testi yeşil | Yok | `ARCHITECTURE.md` §15.1, `UNITY_INTEGRATION.md` §7 |
| R22 | **`TransportDiagnostics` bağlantı başına tek satır loglar**; 4096 kayıtla sınırlı | Uzun süreli yoğun trafikte teşhis kaydı düşebilir (yalnızca log, işlev kaybı yok) | Kabul edildi: teşhis amaçlı, `Information` seviyesinde; gürültü olursa `appsettings.Production.json` içinde `Backgammon.Server.Infrastructure.TransportDiagnostics` kategorisi `Warning`'e çekilir |
| R23 | **Unity projesi sürüm kontrolünde değil** (`F:\Projects\Unity\Tavla3D`) | Unity tarafındaki değişiklikler geri alınamaz, kim yaptığı izlenemez | `scripts/unity/Sync-UnityPlugins.ps1` derlemeleri yeniden üretir; sahne/prefab/asmdef değişiklikleri için Unity projesinin bir git deposuna alınması önerilir. Bugün `manifest.json.bak` elle yedek olarak tutuluyor |
| R24 | **`Assets/packages.config` tam kapanış olarak elle tutuluyor** (NuGetForUnity CLI transitif çözümleme yapmaz) | Yeni bir MagicOnion sürümünde bağımlılık listesi elle güncellenmeli | Sürüm yükseltmesinde `dotnet list package --include-transitive` ile kapanış yeniden üretilir; `UNITY_INTEGRATION.md` §3.2'de komut var |
| R25 | **TavlaAI motoru henüz tamamlanmadı**; adaptör `BackgammonEngine`/`LegalMoveGenerator` API'sine bağlı | Motor API'si kırıcı biçimde değişirse adaptör derlenmez | Adaptör tek projedir (`Backgammon.Rules.TavlaAI`); kural kodu etkilenmez. `TAVLAI_ENGINE` kapısı sayesinde motor yoksa çözüm yine derlenir. Bot sezgiseldir (`heuristic-pip-v1`); eğitilmiş ağ `ITavlaAiPositionScorer` ile bağlanır |
| R26 | **`MessagePack` Unity'de 3.1.12'ye sabit**; sunucuyla aynı olmalı | Sürüm kayması tel formatını bozar | `Assets/packages.config` ve `Directory.Packages.props` birlikte güncellenir; `ProtocolVersion` uyuşmazlığı `ProtocolVersionMismatch` ile reddedilir |
| R28 | **`GameBootstrap` `DontDestroyOnLoad`; sahne kaldırılınca görünümleri yok olur** | Yok edilmiş `RectTransform`'a dokunmak `MissingReferenceException` fırlatıyordu | **KAPATILDI**: `Update()` ve `RefreshViews()` `BoardView == null` kontrolüyle erken çıkıyor. PlayMode testleri bunu yakaladı |
| R27 | **Biten maçlar `Match:FinishedRetentionSeconds` (300 s) boyunca kayıtta kalır** | Bellek kullanımı maç başına birkaç KB; 300 s sonra temizlenir | Kabul edildi — çevrimdışı biten maçın sonucunu okuyabilmek için gerekli |

## 17. Kaynaklar

- .NET 10 supported OS: <https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md>
- .NET support policy: <https://dotnet.microsoft.com/platform/support/policy/dotnet-core>
- Windows Server 2016 lifecycle: <https://learn.microsoft.com/lifecycle/products/windows-server-2016>
- Windows Server 2022 lifecycle: <https://learn.microsoft.com/lifecycle/products/windows-server-2022>
- Kestrel HTTP/2: <https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/http2>
- Windows TLS registry settings: <https://learn.microsoft.com/windows-server/security/tls/tls-registry-settings>
- Windows 10/Server 2016 cipher suites: <https://learn.microsoft.com/windows/win32/secauthn/tls-cipher-suites-in-windows-10-v1607>
- TLS cipher suites in Windows 11 / Server 2022: <https://learn.microsoft.com/windows/win32/secauthn/tls-cipher-suites-in-windows-11>
- MagicOnion StreamingHub fundamentals: <https://cysharp.github.io/MagicOnion/streaminghub/fundamentals>
- MagicOnion Unity: <https://cysharp.github.io/MagicOnion/installation/unity>
- MagicOnion source generator: <https://cysharp.github.io/MagicOnion/source-generator/client>
- MagicOnion heartbeat: <https://cysharp.github.io/MagicOnion/streaminghub/heartbeat>
- MagicOnion application-managed group: <https://cysharp.github.io/MagicOnion/streaminghub/group-application-managed>
- YetAnotherHttpHandler: <https://github.com/Cysharp/YetAnotherHttpHandler>

---

## Çalışma kuralı — 4 GB canlı host (her görevde geçerli)

Canlı sunucu **192.227.177.143** yalnızca **4 GB RAM**'e sahiptir ve oyun
sunucusu, SQL Server, IIS ve Windows ile paylaşılır. Tüm çalışmalarda:

- Sunucuya **büyük dosya tek parça gönderilmez**; dağıtım
  `scripts\deploy\Deploy-Live.ps1` ile yapılır (delta + 2 MB parçalı aktarım).
- **Uzun süre açık WinRM oturumu bırakılmaz.** Her `New-PSSession` kapatılır;
  uzun süren işler `Win32_Process` + `.bat` ile başlatılır.
- Sunucuda **bellek yoğun iş çalıştırılmaz** (self-play, toplu ONNX çıkarımı,
  büyük migration, toplu test). Bunlar yerelde yapılır; sunucuya yalnızca
  sonuç dosyası gönderilir.
- Dağıtım/doğrulama çıktısındaki `freeRAM` izlenir; 500 MB altındaysa
  `wsmprovhost` süreçleri kapatılır.
- Toplu işlem gerekiyorsa önce `Get-CimInstance Win32_OperatingSystem` ile boş
  bellek kontrol edilir.

Ayrıntı: `docs/RUNBOOK.md` §13.7.1, `docs/DECISIONS.md` ADR-048.
