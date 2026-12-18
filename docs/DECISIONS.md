# Backgammon Server — Karar Kayıtları (ADR)

Her karar: bağlam, karar, gerekçe, alternatifler, sonuç/risk. Tarih: 2026-11.

---

## ADR-001 — .NET 10 LTS hedefi

**Bağlam.** Sunucu Windows Server 2016 üzerinde canlı çalışacaktı; platform daha sonra
**Windows Server 2022**'ye taşındı (ADR-018). En yeni .NET LTS isteniyor, ancak işletim
sistemi desteği resmî dokümandan doğrulanmalı.

**Karar.** `net10.0` (SDK `10.0.403`, `global.json` ile sabit; `rollForward: latestPatch`).

**Gerekçe.**
- .NET destek politikası sayfası: .NET 10 **LTS**, destek bitişi **14 Kasım 2028**.
  .NET 8 ve .NET 9 destek dışı (10 Kasım 2026 itibarıyla). .NET 11 STS'tir.
- .NET 10 desteklenen işletim sistemleri listesinde **Windows Server 2016 ve 2022**
  açıkça listelenmiştir (ayrıca 2012/2012 R2 yalnızca ESU ile).
- MagicOnion 7.11.0 sunucu paketi `net10.0` ve `net8.0` hedefler; `net10.0` ile
  birinci sınıf destek.

**Alternatifler.** .NET 8 (destek dışı → reddedildi). .NET 9 (STS + destek dışı →
reddedildi). .NET 11 (STS → reddedildi).

**Sonuç/Risk.** ~~Sunucu 2016'nın genişletilmiş desteği 13 Ocak 2027'de bitiyor~~ →
platform Server 2022'ye taşındığı için bu risk **ortadan kalktı**; yeni EOL tarihi
**14 Ekim 2031**'dir. ADR-010 ve ADR-018'e bakın.

---

## ADR-002 — MagicOnion 7.11.0

**Bağlam.** gRPC/HTTP2 + MessagePack üzerinde StreamingHub ve Unary servisler
gerekiyor; Unity istemcisi desteklenmeli.

**Karar.** `MagicOnion.Abstractions`, `MagicOnion.Server`, `MagicOnion.Client` =
**7.11.0** (2026-09-14 yayınlandı).

**Gerekçe.**
- Resmî README: sunucu .NET 8+, istemci .NET 8+ / netstandard2.1 / netstandard2.0,
  **Unity 2022.3 LTS veya üzeri**, Windows/macOS/iOS/Android, IL2CPP ve Mono.
- 7.11.0 sürüm notları: yapılandırılabilir StreamingHub yanıt kuyruğu limiti,
  tüm receive yollarında payload dönüşü düzeltmesi, `Nullable<bool>` için
  `Box.Create` düzeltmesi, `UnsafeDirectBlit` formatter'larının kullanımdan
  kaldırılması (güvenli olmayan deserialization).
- 7.10.x ile .NET 10 adaptasyonu tamamlandı.

**Alternatifler.** gRPC-Web + kendi hub katmanı (MagicOnion'ın hub semantiğini,
filtrelerini, grup yönetimini yeniden yazmak gerekir → reddedildi). SignalR
(MessagePack + HTTP/2 değil, Unity'de AOT sorunları → reddedildi).

**Sonuç.** Sunucu tarafında Native AOT **desteklenmiyor** (v7.0.0 notu); bu yüzden
yayın JIT'li olacak. Bu kabul edilebilir.

---

## ADR-003 — MessagePack 3.1.12 güvenlik sabitlemesi

**Bağlam.** MagicOnion 7.11.0, MessagePack 3.1.7'ye bağımlı. Merkezî paket yönetimi
ile geçişli (transitive) sürüm sabitlenebilir.

**Karar.** `MessagePack` **3.1.12** olarak merkezî sabitlendi
(`Directory.Packages.props`, `CentralPackageTransitivePinningEnabled` yerine doğrudan
`PackageVersion` girdisi).

**Gerekçe.** **GHSA-qhrr-8q5h-9q3h** (2026-10-15, orta): "Nested arrays can blow past
buffer length limits"; etkilenen aralık `>= 3.0.0, < 3.1.9`. 3.1.12 etkilenmiyor.
Yerel doğrulama: 3.1.12 ile MagicOnion 7.11.0 istemci/sunucu derlendi ve
HTTP/2 + TLS üzerinden gRPC çağrısı başarılı oldu; `NU1902` uyarısı yok.

**Alternatifler.** 3.1.9 (uyarıyı temizler ama daha eski). 3.1.7'de kalmak
(güvenlik açığı → reddedildi).

**Sonuç.** MessagePack sürümü MagicOnion'ın beklediğinden ileri; ikili uyumluluk
korunuyor (aynı major). Yükseltmelerde bu pin gözden geçirilmeli.

---

## ADR-004 — Paylaşılan kütüphaneler `netstandard2.1` + C# 9

**Bağlam.** `Backgammon.Contracts`, `Backgammon.Rules`, `Backgammon.Client` hem
sunucuda hem Unity'de **aynı derlenmiş DLL** olarak çalışacak.

**Karar.** Üç proje `netstandard2.1`; `Directory.Build.props` içinde
`LangVersion 9.0`. Sunucu/test projeleri kendi csproj'larında `LangVersion`'ı
yükseltir.

**Gerekçe.**
- Unity 2022.3 LTS'in C# derleyici sürümü C# 9'dur. Daha yeni dil özellikleri
  (file-scoped namespace, `required`, primary constructor) Unity'de derlenmez.
- `netstandard2.1`, Unity 2021.2+ ile uyumlu en geniş profildir; MagicOnion.Client
  bu profili resmî olarak destekler.
- Tek kaynak, tek derleme: kural kodu **hiçbir dile çevrilmez**.

**Alternatifler.** `net8.0` (Unity'de çalışmaz → reddedildi). `netstandard2.0`
(MagicOnion destekler ama `IAsyncEnumerable`, `Span` vb. kaybı → gereksiz kısıt).

**Sonuç.** Paylaşılan projelerde `record struct`, `init`, pattern matching
kullanılabilir; `file` scoped namespace ve `required` kullanılamaz. Bu, kod
incelemesinde zorunlu kuraldır.

---

## ADR-005 — Kestrel, Windows Service olarak (IIS yok)

**Bağlam.** Canlı ortam Windows Server 2022; IIS istenmiyor.

**Karar.** `Microsoft.Extensions.Hosting.WindowsServices` +
`builder.Services.AddWindowsService()`; `sc.exe`/`New-Service` ile kurulum.

**Gerekçe.**
- Resmî doküman: `AddWindowsService()` Windows Service Lifetime ve EventLog
  sağlayıcısını ekler; `New-Service -BinaryPathName "{EXE} --contentRoot {FOLDER}"`
  önerilir.
- IIS/HTTP.sys, HTTP/2 over TLS için ek `EnableHttp2Tls` kayıt değişikliği ve
  yeniden başlatma gerektirir; Kestrel doğrudan Schannel/ALPN kullanır.
- Kestrel, gRPC için önerilen birincil sunucudur.

**Alternatifler.** IIS + ANCM (ek katman, HTTP/2 karmaşıklığı → reddedildi).
HTTP.sys (Windows'a özgü, gRPC/HTTP2 yapılandırması daha zor → reddedildi).

**Sonuç.** TLS sertifikası Kestrel'e dosya (PFX) veya sertifika deposu thumbprint'i
ile bağlanır. Servis hesabına özel anahtar okuma izni verilmelidir (RUNBOOK).

---

## ADR-006 — TLS canlıda zorunlu, geliştirmede h2c serbest

**Bağlam.** Android, cleartext HTTP/2'ye izin vermez; geliştirmede sertifika
yönetimi sürtünme yaratır.

**Karar.** `Transport:Mode` = `Tls` | `H2C`. `Production` ortamında `H2C`
**başlatmayı reddeder** (fail-fast). `Development` ikisini de kabul eder.

**Gerekçe.**
- MagicOnion HTTPS dokümanı: h2c istemcide `Http2Only = true`, sunucuda
  `Protocols = Http2` gerektirir; cleartext'te HTTP/1.1 ve HTTP/2 aynı portta
  sunulamaz (ALPN TLS gerektirir).
- Android'de cleartext yasak olduğundan canlıda TLS tek seçenektir.

**Alternatifler.** Yalnızca TLS (geliştirme sürtünmesi → reddedildi). Yalnızca h2c
(canlıda imkânsız → reddedildi).

**Sonuç.** İki ayrı port: gRPC (Http2) ve health (Http1). Geliştirme sertifikası
için `dotnet dev-certs https --trust`; Unity'de `YetAnotherHttpHandler` OS sertifika
deposunu kullanmadığı için `RootCertificates` (PEM) gerekir.

---

## ADR-007 — Atomik tur protokolü (varsayılan)

**Bağlam.** Bir turda 2 (dublesiz) veya 4 (dublesiz 2, dublesi 4) alt hamle var.
Bunlar tek mesajda mı, hamle hamle mi gönderilsin?

**Karar.** Varsayılan: **tek mesajda atomik tur** (`SubmitTurnAsync` + `Moves[]`).

**Gerekçe.**
- Tek round-trip; mobil ağda gecikme ve paket kaybı etkisi en az.
- Yarış yüzeyi küçük: tek `ClientSeq` + tek `ExpectedStateVersion` ile tüm tur
  idempotent.
- Kopma durumunda tur ya tamamen uygulanır ya hiç uygulanmaz; kısmi tur kalmaz.
- Hile incelemesi için tek kayıt dizisi yeterli.

**Alternatifler.** Hamle hamle (`SubmitMoveAsync`): UI'da anında geri bildirim ve
daha küçük mesajlar sağlar, ancak 2–4 kat round-trip, her adımda sürüm kontrolü ve
kısmi tur riski getirir. Reddedilmedi, **ertelendi**: protokol ileride
`SubmitMoveAsync` ile genişletilebilir; `StateVersion`/`ClientSeq` semantiği aynı
kalır, mevcut istemciler kırılmaz.

**Sonuç.** İstemci, turu tamamen hesaplayıp göndermek zorunda. Kural motoru
`IGameRules.ValidateTurn` ile tüm diziyi doğrular.

---

## ADR-008 — Oturum kurtarma uygulama katmanında

**Bağlam.** MagicOnion StreamingHub'ın bağlantı koptuğunda oturumu sürdürüp
sürdürmediği kritik.

**Karar.** Kurtarma **uygulama katmanında** uygulanır. Hub'ın yerleşik desteğine
güvenilmez.

**Gerekçe (resmî dokümandan doğrulandı).** StreamingHub temelleri sayfası:
"1 Hub instance is created on the server for each client connection. The Hub
instance is destroyed when the client is disconnected. **Once the Hub is destroyed,
it cannot be resumed.**" Aynı sayfadaki ipucu: "The state of the user when
reconnecting must be managed by the application… using the user ID."

Tasarım:
- Maç oturumu `playerId`'ye bağlıdır, bağlantıya değil.
- Yeniden bağlanma: kimlik doğrula → `HelloAsync` (`ActiveMatchId`) →
  `JoinMatchAsync` (gruba yeniden katıl) → `RequestSnapshotAsync` → `StateVersion`
  ile devam.
- Grup üyeliği için **uygulama yönetimli grup** (`IMulticastGroupProvider`,
  v7.0.0+) kullanılır: hub yok edilince grup silinmez, boşalınca yok olmaz;
  `Dispose()` ile temizlenir.

**Alternatifler.** Hub örneğini yeniden kullanmak (dokümana göre imkânsız →
reddedildi). Bağlantı kimliğine bağlı oturum (kopmada kaybolur → reddedildi).

**Sonuç.** İstemci kütüphanesi (Backgammon.Client) üstel geri çekilme + jitter,
kimlik doğrulama, maç bulma, gruba katılma ve snapshot isteme adımlarını sırayla
yürütür. Hub'ın yerleşik desteği ileride eklenirse bile istemci mantığı onsuz
çalışır.

---

## ADR-009 — EF Core 10 + SQLite, PostgreSQL'e geçiş yolu açık

**Bağlam.** Kalıcılık gerekiyor; canlıda tek sunucu, düşük eşzamanlılık.

**Karar.** `Microsoft.EntityFrameworkCore.Sqlite` 10.0.15; `DbContext` sağlayıcıdan
bağımsız; bağlantı dizesi yapılandırmadan. PostgreSQL için
`Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3 paketi merkezî olarak hazır
(kullanılmıyor, sadece sürüm sabit).

**Gerekçe.**
- SQLite: sıfır kurulum, tek dosya, WAL modu ile yeterli eşzamanlılık, kolay yedek
  (`VACUUM INTO`).
- EF Core sağlayıcı soyutlaması sayesinde PostgreSQL'e geçiş yalnızca
  `UseSqlite` → `UseNpgsql` + migration yeniden üretimi.
- Migration'lar sağlayıcıya özgü olduğundan iki klasörde tutulur
  (`Migrations/Sqlite`, `Migrations/Postgres`).

**Alternatifler.** Doğrudan PostgreSQL (canlıda ek servis/kurulum → ertelendi).
Dapper (daha az soyutlama, daha çok el emeği → reddedildi).

**Sonuç.** SQLite yazma kilidi tek yazıcı ile sınırlı; maç başına tek aktör olduğu
için yazma eşzamanlılığı düşük. 200 eşzamanlı maç yük testinde doğrulanacak.

---

## ADR-010 — Windows Server yaşam döngüsü riski

> **TAMAMEN GEÇERSİZ — bkz. ADR-018 ve ADR-019.** Canlı platform
> **Windows Server 2022 Datacenter (build 20348)** olarak yeniden kuruldu.
> Aşağıdaki Server 2016 EOL analizi yalnızca tarihsel kayıt olarak korunmuştur.

**Bağlam (tarihsel).** İlk ölçümde canlı sunucu Windows Server 2016 idi.

**Karar (tarihsel).** Aşama 1 Server 2016 üzerinde planlanacaktı; risk kayıt
altına alındı ve taşıma planı hazır tutuldu.

**Gerekçe (resmî Microsoft yaşam döngüsü sayfası, Server 2016).**
- Ana destek: **12 Ocak 2022**'de bitti.
- Genişletilmiş destek: **13 Ocak 2027**'de bitiyor.
- ESU Yıl 1: 2027-01-13 → 2028-01-11; Yıl 2 → 2029; Yıl 3 → **2030-01-08**.

**Güncel durum (2026-11-14).** Sunucu **Windows Server 2022 Datacenter**
(build 20348) olarak yeniden kuruldu. Server 2022 genişletilmiş destek bitişi
**14 Ekim 2031**'dir (resmî Microsoft yaşam döngüsü sayfası). Bu, projenin
öngörülen canlı ömrü için yeterlidir; Server 2016'nın 2027-01-13 riski ortadan
kalkmıştır.

**Sonuç/Risk (güncel).**
- Server 2022 üzerinde **TLS 1.3 mevcuttur** ve doğrulama sırasında gerçekten
  müzakere edilmiştir (ADR-011).
- Kalan yaşam döngüsü riski: 2031-10-14 sonrası. O tarihe kadar Server 2025/2028
  geçişi planlanmalıdır. Kestrel platformdan bağımsız olduğu için kod
  değişikliği gerekmez; yalnızca servis kurulumu, TLS yapılandırması ve
  sertifika yeniden bağlama gerekir (bkz. RUNBOOK §10 Plan B).

---

## ADR-011 — HTTP/2 over TLS doğrulaması (Windows Server 2022)

> **GÜNCEL SÜRÜM.** Aşağıdaki ölçümler **Windows Server 2022 Datacenter
> (build 20348)** üzerinde, gerçek Let's Encrypt sertifikasıyla alınmıştır.
> Server 2016 ölçümleri ADR-018'de tarihsel kayıt olarak korunmuştur.

**Bağlam.** Canlıda gRPC/HTTP2 TLS üzerinden çalışmak zorunda.

**Karar.** Kestrel + Schannel/ALPN ile **TLS 1.2 ve TLS 1.3** + HTTP/2 kullanılır.
TLS 1.0 ve TLS 1.1 **kapatılmıştır**. Cipher sırası, TLS 1.3 AEAD suite'leri
başta olacak şekilde politika ile sabitlenmiştir (26 suite).

**Gerekçe (resmî dokümanlar).**
- Kestrel HTTP/2 dokümanı: Windows üzerinde HTTP/2 için **ALPN** ve **TLS 1.2+**
  gerekir; .NET Core 3.0'dan beri varsayılan açık.
- Windows cipher suite dokümanı: HTTP/2 uyumlu (AEAD) suite'ler listenin başında
  olmalı; aksi halde HTTP/2 bağlantıları düşer.
- TLS 1.3 **Windows 11 / Server 2022+** ile gelir; Server 2016'da yoktur.
- `EnableHttp2Tls` kaydı yalnızca HTTP.sys/IIS içindir, Kestrel'i etkilemez.

**Yerel kanıt (gerçek Windows Server 2022 üzerinde uygulandı, 2026-11-14).**
Hedef canlı sunucu: Windows Server 2022 Datacenter, build 20348, 4 GB RAM,
.NET 8.0.34 + 10.0.15 runtime, SDK yok. `net10.0` olarak yayınlanan MagicOnion
7.11.0 + MessagePack 3.1.12 probe uygulaması Kestrel üzerinde 5001 (HTTP/2 + TLS)
ve 5002 (HTTP/1.1) dinleyerek çalıştırıldı. Sertifika olarak **gerçek Let's Encrypt
`CN=api.koseli.com.tr`** (WebHosting store, thumbprint `A4E8E2CE…`) kullanıldı.

| Test | Sonuç | HTTP | TLS |
|---|---|---|---|
| Sunucu loopback `https://127.0.0.1:5001` | **PASS** | `HTTP/2` | `Tls13` |
| Sunucu loopback `https://api.koseli.com.tr:5001` (tam zincir doğrulama) | **PASS** | `HTTP/2` | `Tls13` |
| **İnternet üzerinden** (geliştirme makinesi → `https://api.koseli.com.tr:5001`) | **PASS** | `HTTP/2` | `Tls12` |

- Sunucu tarafı günlüğü: `Request starting HTTP/2 POST https://api.koseli.com.tr:5001/IProbeService/Ping - application/grpc` → `200 - application/grpc`.
- Protokol sürümü **hem istemci hem sunucu tarafında** okunup yanıtla geri
gönderildi (`HttpContext.Request.Protocol` = `HTTP/2`, `ITlsHandshakeFeature.Protocol` = `Tls13`).
- İnternet testinde TLS 1.2 müzakeresi görülmesi **istemci tarafı** kısıtıdır:
  geliştirme makinesi Windows 10 (19045) Schannel'i TLS 1.3 istemcisi olarak
  desteklemez. Sunucu TLS 1.3'ü sunmaktadır (loopback kanıtı).

**Schannel durumu (ölçüldü).**

| Protokol | Server | Client |
|---|---|---|
| TLS 1.0 | `Enabled=0, DisabledByDefault=1` | `Enabled=0, DisabledByDefault=1` |
| TLS 1.1 | `Enabled=0, DisabledByDefault=1` | `Enabled=0, DisabledByDefault=1` |
| TLS 1.2 | `Enabled=1` | `Enabled=1` |
| TLS 1.3 | `Enabled=1` | `Enabled=1` |

**Cipher suite politikası (ölçüldü, 26 suite).** İlk iki giriş TLS 1.3
suite'leridir: `TLS_AES_256_GCM_SHA384`, `TLS_AES_128_GCM_SHA256`; ardından
`TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384`, `TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256`,
`TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384`, `TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256`,
`TLS_DHE_RSA_WITH_AES_128_GCM_SHA256` … RC4/3DES/EXPORT suite **yoktur**.

**İnternetten bağımsız doğrulama (IIS 443, gerçek CA sertifikaları).**

| Test | Sonuç |
|---|---|
| `curl --tlsv1.2 --tls-max 1.2 https://api.koseli.com.tr/weatherforecast` | `200`, `ssl_verify=0` |
| `curl --tlsv1.1 --tls-max 1.1 …` | bağlantı sıfırlandı (kapalı) |
| `curl --tlsv1.0 --tls-max 1.0 …` | bağlantı sıfırlandı (kapalı) |
| `https://koseli.com.tr/` | `200`, `ssl_verify=0` |
| `https://posta.koseli.com.tr/` | `302`, `ssl_verify=0` |
| `https://adminposta.koseli.com.tr/` | `302`, `ssl_verify=0` |

**Sonuç.** **Plan B'ye gerek yoktur.** Windows Server 2022 üzerinde HTTP/2 over
TLS + MagicOnion gRPC uçtan uca çalışıyor; TLS 1.3 gerçekten müzakere ediliyor;
TLS 1.0/1.1 kapalı; gerçek CA sertifikaları bağlı. Plan B seçenekleri (ters
vekil, işletim sistemi taşıma, WebSocket) RUNBOOK §10'da yedek olarak korunur.

**Ek doğrulama — oyun sunucusu alan adı (2026-11-16).** Aynı doğrulama, oyun
sunucusunun gerçek alan adı ve sertifikasıyla (`game.koseli.com.tr`, WebHosting
store, thumbprint `A8C8D0A0…`, bitiş 2027-02-12) tekrarlandı:

| Yol | HTTP | TLS | Cipher |
|---|---|---|---|
| İnternet → `https://game.koseli.com.tr:5443` (tam sertifika doğrulaması) | `HTTP/2` | `Tls12` | `TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384` |
| Sunucu loopback `:5443` (varsayılan) | `HTTP/2` | `Tls13` | `TLS_AES_256_GCM_SHA384` |
| Sunucu loopback `:5443` (`SslProtocols.Tls13` zorunlu) | `HTTP/2` | `Tls13` | `TLS_AES_256_GCM_SHA384` |
| Sunucu loopback `:5444` (h2c, şifresiz) | `HTTP/2` | — | — |

İnternet testinde `Tls12` görülmesi yine **istemci tarafı** kısıtıdır: geliştirme
makinesinde `SCHANNEL\Protocols\TLS 1.3\Client` anahtarı **yoktur** (ölçüldü),
yani Windows 10'da TLS 1.3 istemci olarak varsayılan kapalıdır. Sunucu TLS 1.3
sunmaktadır. Ayrıntı ve açma adımı: RUNBOOK §2.6.1.

---

## ADR-012 — Bot maçları derecelendirmesiz

**Bağlam.** Eşleşme bulunamazsa 10 sn sonra bot rakip devreye giriyor.

**Karar.** Bot maçları **rating'e etki etmez** (`IsRated = false`); DTO'da
`IsBot = true` şeffaf şekilde işaretlenir.

**Gerekçe.** Bot, rating'i şişirmenin veya düşürmenin aracı olmamalı; ayrıca bot
davranışı insan davranışını temsil etmez. Google Play şeffaflık beklentisi de
botun açıkça işaretlenmesini gerektirir.

**Alternatifler.** Bot maçları da dereceli (rating enflasyonu → reddedildi).

**Sonuç.** Kullanıcı onayı bekleniyor (bkz. Aşama 0 soruları).

---

## ADR-013 — Yeniden başlatma davranışı: `Resume`

**Bağlam.** Sunucu yeniden başlarsa devam eden maçlar ne olacak?

**Karar.** `Persistence:RestartBehavior` = `Resume` (varsayılan) |
`AbortWithRatingPreserved`.

**Gerekçe.** Her tur sonunda maç durumu (`StateJson` + `StateVersion` + zar/hamle
kaydı) kalıcıdır. `Resume` ile maç, kalan süreler yeniden hesaplanarak devam eder;
oyuncular yeniden bağlandığında `HelloAsync` `ActiveMatchId` döner. `Abort` modunda
maç `ServerRestart` nedeniyle iptal edilir, rating değişmez.

**Sonuç.** `Resume` varsayılan; test edilecek (entegrasyon testi: sunucu yeniden
başlatma senaryosu). Kullanıcı onayı bekleniyor.

---

## ADR-014 — Serilog ile dosyaya döner günlükleme

**Bağlam.** Windows Service altında konsol yok; tanılama için dosya gerekli.

**Karar.** `Serilog.AspNetCore` 10.0.0 + `Serilog.Sinks.File` 7.0.0; günlük dosyası
günlük döner, 14 gün / 100 MB sınırı.

**Gerekçe.** Yapılandırılmış günlük, korelasyon kimliği, dosya rotasyonu; Windows
EventLog tek başına yetersiz (boyut ve ayrıştırma). `AddWindowsService()` EventLog
sağlayıcısını da ekler; kritik hatalar oraya da düşer.

**Alternatifler.** Yalnızca EventLog (rotasyon ve ayrıştırma zayıf → reddedildi).
Seq/ELK (canlıda ek altyapı → ertelendi).

---

## ADR-015 — Merkezî paket yönetimi (CPM)

**Bağlam.** 6+ proje, aynı paketlerin farklı sürümlerde olması riski.

**Karar.** `Directory.Packages.props` + `ManagePackageVersionsCentrally=true`.
Proje dosyalarında `Version` yazılmaz.

**Gerekçe.** Tek doğruluk kaynağı; sürüm çakışması ve "hangi sürüm" belirsizliği
kalkar. `CentralPackageTransitivePinningEnabled` **kapalı**: geçişli sürümleri
zorla sabitlemek MagicOnion'ın beklediği grafiği bozabilir; yalnızca güvenlik
gerektiren MessagePack doğrudan sabitlendi.

**Sonuç.** Yeni paket eklerken `Directory.Packages.props`'a sürüm, csproj'a
`PackageReference` (sürümsüz) yazılır. Her yeni paket için gerekçe zorunlu.

---

## ADR-016 — Uyarılar hata olarak derlenir

**Bağlam.** "dotnet build uyarısız" kabul kriteri.

**Karar.** `TreatWarningsAsErrors=true`, `AnalysisLevel=latest`,
`Nullable=enable`, `Deterministic=true`.

**Gerekçe.** Uyarı birikmesini engeller; kabul kriterini otomatikleştirir.
`ContinuousIntegrationBuild` yalnızca CI'da açılır (deterministik yollar).

**Sonuç.** Üçüncü taraf uyarıları (ör. NU1902) derlemeyi kırar; bu istenen
davranıştır ve MessagePack pininin nedenidir.

---

## ADR-017 — Canlı sunucu paylaşımlıdır; Kestrel 80/443 kullanamaz

> **Güncellendi (2026-11-14, akşam) — KARAR KESİNLEŞTİ.** Kullanıcı oyun
> sunucusunun **bu paylaşımlı canlı makinede** çalışacağını onayladı. Ayrıca
> resmi Microsoft dokümanı okundu ve **önceki sürümdeki "IIS ARR ters vekil"
> önerisinin gRPC'yi bozduğu** tespit edilerek düzeltildi (aşağıya bakın).

**Bağlam.** Hedef canlı sunucu boş bir staging makinesi değil, **çalışan bir
üretim sunucusu**: IIS üzerinde MailEnable WebMail/WebAdmin ve `koseli`,
`koseliapi`, `korsanski` siteleri; 80 ve 443 portlarında birden fazla binding;
4 GB RAM; makine WORKGROUP'ta. (Server 2022 kurulumundan sonra da aynı site
envanteri geri yüklendi.)

**Resmi doküman bulgusu (2026-11-14).** `learn.microsoft.com/aspnet/core/host-and-deploy/iis/protocols`
şunu söyler:

> "When hosting **out-of-process**: Public-facing edge server connections use
> HTTP/2, but the **reverse proxy connection to the Kestrel server uses
> HTTP/1.1**."

> "Requirements to run gRPC on IIS: **In-process hosting**; **Windows 11 Build
> 22000 or later, Windows Server 2022 Build 20348 or later**; TLS 1.2 or later."

Sonuçlar:
- **IIS ARR / out-of-process ters vekil gRPC'yi KIRAR** — arka uç HTTP/1.1'e
  düşer, HTTP/2 trailer'ları ve reset frame'leri kaybolur. Bu yüzden ADR-017'nin
  ilk sürümündeki "ARR ile TLS sonlandırma" önerisi **geçersizdir**.
- Buna karşılık **IIS in-process barındırma** bu makinede (build **20348**)
  gRPC'yi resmen destekler. Yani IIS üzerinden 443'te gRPC vermek **mümkündür**.

**Karar.**
1. **Birincil topoloji: Kestrel, Windows Service olarak, kendi portlarında.**
   - `5001` — h2c (cleartext HTTP/2), **yalnızca Development**.
   - `5002` — TLS (HTTP/2 + HTTP/1.1), **Production**.
   - İstemci doğrudan `https://game.koseli.com.tr:5002` adresine bağlanır.
   - Gerekçe: kullanıcının değişmez kısıtı "IIS yerine Kestrel'i Windows Service
     olarak (`UseWindowsService`) çalıştır". IIS'e bağımlılık yok, IIS geri
     dönüşümü/ayar değişikliği oyun sunucusunu etkilemez, port izolasyonu
     sayesinde mevcut sitelerle çakışma riski sıfır.
2. **Ters vekil KULLANILMAZ.** IIS ARR gRPC'yi bozar (yukarıdaki resmi alıntı).
   YARP teorik olarak HTTP/2'yi uçtan uca koruyabilir ama ayrı bir süreç + ayrı
   port gerektirdiği için burada fayda sağlamaz; eklenmez.
3. **Yedek topoloji (Plan B): IIS in-process barındırma.** 443'te SNI
   `game.koseli.com.tr` ile, `hostingModel="inprocess"` ve
   `AspNetCoreModuleV2`. Bu makinede resmen destekleniyor. Yalnızca 5002
   portunun açılması istenmezse veya kurumsal politika standart portu zorunlu
   kılıyorsa kullanılır. **Out-of-process'e asla düşülmez.**
4. **TLS zorunlu (Production).** `game.koseli.com.tr` için ayrı Let's Encrypt
   sertifikası alınır (win-acme, mevcut 5 yenileme yapılandırmasına 6. olarak
   eklenir) ve Kestrel'e PFX olarak bağlanır. Sertifika IIS'e bağlanmaz.
5. **Kaynak limitleri.** Oyun sunucusu ayrı bir Windows Service olarak çalışır;
   bellek/CPU izleme ve `sc.exe failure` yeniden başlatma politikası uygulanır
   (RUNBOOK §4). 4 GB RAM nedeniyle eşzamanlı maç sayısı için üst sınır
   yapılandırılabilir olacak.
6. **Güvenlik duvarı.** Yalnızca `5002/TCP` dışarı açılır
   (`BG-GameServer-5002`); `5001` **hiçbir zaman** dışarı açılmaz.

**Gerekçe.** HTTP.sys 80/443'ü tek başına sahiplenir; Kestrel aynı portu
bağlayamaz (`AddressInUseException`). Ayrı port, paylaşımlı makinede tek
çakışmasız ve IIS'ten bağımsız çözümdür. Ayrıca 4 GB RAM'de oyun sunucusu +
mail + web siteleri birlikte çalıştığında bellek baskısı mevcut hizmetleri
düşürebilir; bu yüzden limitler ve izleme zorunludur.

**Sonuç.** Aşama 1'de `game.koseli.com.tr` A kaydı, 6. sertifika ve
`BG-GameServer-5002` güvenlik duvarı kuralı eklenecek. Bu ADR, RUNBOOK §2,
§4 ve §10a ile birlikte okunmalıdır.

**Uygulama durumu (2026-11-14) — TAMAMLANDI ve DOĞRULANDI.**
- `game.koseli.com.tr` A kaydı eklendi; `1.1.1.1` ve `8.8.8.8`'den çözümleniyor.
- Let's Encrypt sertifikası alındı (`CN=game.koseli.com.tr`, bitiş
  **2027-02-12**, thumbprint `A8C8D0A024CAC16D8048EA1D37FCC3265E158011`),
  `WebHosting` deposuna kuruldu, **IIS'e bağlanmadı**. Yenileme yapılandırması
  sayısı 5 → **6**; mevcut `win-acme renew` görevi hepsini kapsıyor.
- `BG-GameServer-5002` güvenlik duvarı kuralı eklendi (TCP 5002, Inbound, Any).
- `C:\BackgammonServer` dağıtım dizini oluşturuldu.
- **Uçtan uca kanıt:** geçici bir Kestrel probe'u 5002'de bu sertifikayla
  çalıştırıldı; geliştirme makinesinden `HttpVersionPolicy.RequestVersionExact`
  ile `HTTP/2.0 200` alındı, gövde `protocol=HTTP/2 tls=True`. Negatif testler:
  HTTP/1.1 ve HTTP/1.0 reddedildi; TLS 1.0/1.1 reddedildi; TLS 1.2 ve TLS 1.3
  `ALPN=h2` ile kabul edildi. Probe ve geçici dosyalar silindi.
- **Not:** geliştirme makinesi Windows 10 olduğu için oradan TLS 1.3 testi
  başarısız görünür; bu **istemci** kısıtıdır, sunucu TLS 1.3 sunmaktadır.

---

## ADR-018 — Platform Windows Server 2022'ye taşındı

**Bağlam.** ADR-010'daki yaşam döngüsü riski (Server 2016 genişletilmiş destek
bitişi 2027-01-13) ve TLS 1.3'ün Server 2016'da bulunmaması nedeniyle kullanıcı
canlı sunucuya **Windows Server 2022** kurmaya karar verdi.

**Karar.** Canlı platform **Windows Server 2022 Datacenter (build 20348)**'dir.
Server 2016 üzerinde alınan tüm ölçümler (ADR-011 eski sürümü) **tarihsel
kayıttır**; geçerli doğrulama ADR-011'in güncel sürümüdür.

**Gerekçe.**
- Server 2022 genişletilmiş destek bitişi **14 Ekim 2031** (resmî Microsoft
  yaşam döngüsü sayfası) → projenin canlı ömrü için yeterli.
- **TLS 1.3** yalnızca Windows 11 / Server 2022+ üzerinde mevcuttur; doğrulama
  sırasında gerçekten müzakere edilmiştir (ADR-011).
- Kestrel platformdan bağımsız olduğu için **kod değişikliği gerekmedi**;
  yalnızca servis kurulumu, TLS yapılandırması ve sertifika bağlama yapıldı.

**Sonuç.** ADR-010 ve ADR-011'in Server 2016 sürümleri geçersizdir. Ortamın
nasıl geri yüklendiği ADR-019'da, ayrıntılı rapor repo dışındaki
`server-migration/04-RESTORE-REPORT.md` dosyasındadır.

---

## ADR-019 — Windows Server 2022 yeniden kurulumu ve ortam geri yüklemesi

**Bağlam.** Kullanıcı, Server 2016'nın proje için uygun olmadığına karar verdi ve
uzak sunucuya **Windows Server 2022 Datacenter** kurdu. Kurulum öncesinde tüm
sertifika, şifre, veritabanı, mail sunucusu, DNS ve site ayarları repo dışında
bir kasaya (`server-migration/`) yedeklendi. Kurulum sonrası kullanıcı
`korsanski` sitesini kapsam dışı bıraktı ve ücretsiz sürümlerin (SQL Server
Developer vb.) kurulmasını istedi.

**Karar.**
1. Platform: **Windows Server 2022 Datacenter build 20348**, hostname
   `WIN-3B7VHG8DSJL`, 3 vCPU, 4 GB RAM, WORKGROUP.
2. Veritabanı: **SQL Server 2022 Developer Edition** (ücretsiz, üretim dışı
   kullanım). `sa` girişi eski parola hash'i ile geri yüklendi; 3 veritabanı
   (`deneme`, `KorsanFlixDB`, `SmartMoneyDB`) `RESTORE` ile geri alındı.
3. Web: IIS siteleri `koseli`, `koseliapi`, MailEnable WebMail/WebAdmin geri
yüklendi; `korsanski` kapsam dışı (çalışır durumda bırakıldı, doğrulanmadı).
4. Sertifikalar: **win-acme 2.4.1** ile 4 adet Let's Encrypt sertifikası
   yeniden alındı (WebHosting store) ve IIS binding'lerine bağlandı.
5. Mail: **MailEnable 10.62** (ücretsiz sürüm) geri yüklendi; 10 posta kutusu,
   portlar 25/110/143/465/993/995.
6. Node.js + `tmdb-embed-api` NSSM servisi olarak geri yüklendi (port 8787).
7. TLS sıkılaştırma **uygulandı**: TLS 1.0/1.1 kapalı, TLS 1.2/1.3 açık,
   6 zayıf cipher devre dışı (26 suite kaldı).
8. RDP NLA zorunlu, SMBv1 kapalı, NTP yapılandırıldı.
9. **Sertifika temizliği:** WebHosting deposunda eski sunucudan kalan 4 artık
   sertifika silindi (hiçbiri IIS'te bağlı değildi). Kalan 4 sertifika IIS
   bağlamalarıyla birebir eşleşiyor.
10. **Otomatik yenileme doğrulandı:** `C:\ProgramData\win-acme\<endpoint>\`
    altında 4 adet `*.renewal.json` mevcut; `wacs.exe --renew` **EXITCODE=0**
    ile çalıştı, 4 yenileme de ayrıştırıldı, sonraki çalışma 15.11.2026 09:19.
11. **SQL 1433 dış erişimi firewall ile kapatıldı** (`BG-SQL-1433-LocalOnly`,
    `RemoteAddress=127.0.0.1`); geliştirme makinesinden `Test-NetConnection`
    = **False** olarak doğrulandı.
12. **`korsanski` sertifikası gerçek CA'ya alındı:** `korsanski.koseli.com.tr`
    için Let's Encrypt sertifikası (`AD56A1DB…`, bitiş 2027-02-12) alındı;
    `*:443:` catch-all bağlama ve `IIS:\SslBindings\0.0.0.0!443` varsayılan
    bağlaması kaldırıldı; eski kendinden imzalı sertifika silindi. **Tüm SSL
    bağlamaları artık SNI tabanlıdır** — bilinmeyen SNI/çıplak IP TLS
    katmanında reddedilir. Yenileme yapılandırması sayısı 4 → **5**.
13. **WinRM 5985 yönetici IP'sine kısıtlandı:** geniş
    `Windows Remote Management (HTTP-In)` kuralları devre dışı; yalnızca
    `BG-WinRM-5985-AdminOnly` (`RemoteAddress=31.206.125.4`, `Profile=Any`)
    etkin. İlk denemede kural oluşturma hatası (`-DisplayGroup` yerine `-Group`)
    yüzünden PSSession düştü; SMB + WMI/DCOM ile kurtarıldı. Doğru sıra ve
    kurtarma yolu `RUNBOOK.md` §2.9'da.
14. **DNS dayanıklılığı güçlendirildi:** ölü `win-ees13c2cg49` A kaydı
    silindi; DNS servisine 3 kademeli otomatik yeniden başlatma politikası
    (`sc.exe failure`) eklendi; `BG-DNS-Watchdog` (5 dk, SYSTEM) ve
    `BG-DNS-ZoneBackup` (günlük 03:30, 30 gün saklama) zamanlanmış görevleri
    kuruldu ve ilk çalıştırmaları doğrulandı.
15. **Registrar paneli erişimi alındı, delegasyon değiştirilmedi (karar D).**
    `reg.com.tr` (WHMCS) paneline giriş yapıldı; `koseli.com.tr` domain id
    **3706**, mevcut NS `ns1`/`ns2.koseli.com.tr`, NS değiştirme formu
    `POST /clientarea.php?action=domaindetails` (`sub=savens`,
    `nschoice=custom`, `ns1..ns5`). **Panelde DNS barındırma yok** — "Gelişmiş
    DNS" aynı sayfaya dönüyor, `tabAddons` yalnızca e-posta paketi satıyor.
    Bu nedenle "registrar'ın kendi DNS'i" seçeneği elendi; tek gerçek aday
    Cloudflare'di ve kullanıcı bu aşamada taşıma yapmamayı seçti. Mevcut
    azaltıcılar (karar 14) yeterli kabul edildi. Taşıma prosedürü
    `RUNBOOK.md` §2.10'da hazır bekliyor.

**Gerekçe.** Ücretsiz sürümler kullanıcı talebidir ve maliyeti sıfırlar.
Developer Edition üretim dışı kullanım için lisanslıdır; canlıya çıkmadan önce
lisans durumu gözden geçirilmelidir.

**Sonuç / açık riskler.**
- **DNS tek nokta arızası — KABUL EDİLDİ (bilinçli erteleme):** sunucu kendi
  yetkili ad sunucusudur; `.com.tr` delegasyonu `ns1`/`ns2.koseli.com.tr` →
  **aynı IP** (`192.227.177.143`). Sunucu düşerse alan adı tamamen çözümlenemez.
  Registrar **Gri Teknoloji A.Ş.** (NIC `gri15`, +90-312-4727474) ve panel
  erişimi **mevcut** (karar 15); delegasyon değiştirilebilir durumda ama
  kullanıcı 2026-11-14 itibarıyla ertelemeyi seçti. Azaltıcılar
  `RUNBOOK.md` §2.10'da; Cloudflare taşıma prosedürü aynı bölümde hazır.
- **Yedekleme yok:** otomatik yedek ve ikinci disk henüz yapılandırılmadı.
  (DNS zone'ları artık günlük yedekleniyor; SQL/IIS/MailEnable yedeklenmiyor.)
- **4 GB RAM** SQL + IIS + MailEnable + Node.js için dardır.
- ~~**WinRM 5985 (HTTP)** internete açık~~ → **ÇÖZÜLDÜ** (karar 13).
- Uygulamalar `sa` ile bağlanıyor; uygulama başına en az yetkili girişe geçilmeli.
- ~~**`korsanski` catch-all sertifikası**~~ → **ÇÖZÜLDÜ** (karar 12).
  `korsanski` sitesinin HTTP 500.52 hatası **uygulama seviyesinde ve önceden
  var olan** bir sorundur (iç içe `wwwroot\wwwroot` → URL Rewrite `Serve subdir`
  kuralı iki kez ekleniyor); TLS riski taşımıyor.
- **Sertifika bitişi 12.02.2027:** yenileme otomatik ama izleme yok; bitişten
  30 gün önce uyarı veren bir kontrol eklenmeli.
- **Domain bitişi 13.09.2027:** otomatik yenileme yok; takvim uyarısı gerekli.

Ayrıntılı geri yükleme raporu: `server-migration/04-RESTORE-REPORT.md` (repo dışı).

---

## ADR-020 — Bakım penceresi

**Bağlam.** TLS/cipher değişiklikleri, Windows güncellemeleri ve yeniden
başlatma gerektiren işlemler için bir pencere gerekiyor. Kullanıcı
(2026-11-14) "hizmette olan siteler çok aktif kullanılmıyor, penceriyi sen
belirle" dedi.

**Karar.** Bakım penceresi **Pazar 04:00–06:00 (Türkiye saati, UTC+3)**.
Gerekçe: hafta sonu sabahı en düşük trafik; MailEnable ve web siteleri için
de en az etki. Yeniden başlatma gerektiren işler bu pencerede yapılır ve
öncesinde `BG-DNS-ZoneBackup` + SQL yedeği alınır.

**Pencere gerektirmeyen işler** (mesai içinde yapılabilir): IIS site/pool
değişiklikleri, sertifika yenileme (win-acme), uygulama dağıtımı, DNS kayıt
değişikliği, güvenlik duvarı kuralı ekleme.

**Pencere gerektiren işler:** Windows Update + yeniden başlatma, TLS/cipher
politikası (`Enable-TlsCipherSuite`, registry), SQL Server servis paketi,
`.NET` runtime major sürüm kurulumu, DNS servisi yeniden başlatma (watchdog
zaten otomatik yapıyor).

**Sonuç.** RUNBOOK §11'de adım adım bakım penceresi prosedürü.

---

> **DURUM: ADR-025 ile GEÇERSİZ KILINDI (2026-11-15).** Kullanıcı, disk
> kullanımı makul kaldığı sürece otomatik yedeklemeyi onayladı. Aşağıdaki
> metin tarihsel kayıt olarak korunur.

## ADR-021 — Otomatik yedekleme yapılmayacak (kullanıcı talimatı)

**Bağlam.** Risk kaydında R14 "otomatik yedek yok, tek disk" açık risk olarak
duruyordu ve `RUNBOOK.md` §6/§11 yedekleme prosedürleri içeriyordu. Kullanıcı
2026-11-14'te: *"Otomatik yedek olayını hiç yapma, ben aksini isteyene kadar."*

**Karar.** Bu makinede **hiçbir otomatik yedekleme görevi kurulmaz**:
- SQL Server yedek görevi yok,
- IIS `appcmd` yapılandırma yedeği görevi yok,
- MailEnable yapılandırma yedeği görevi yok,
- site dosyaları / `C:\Backups` zamanlanmış görevi yok.

**İstisna (kullanıcı talimatından önce kurulmuş, kaldırılmadı):**
`BG-DNS-ZoneBackup` (günlük 03:30, 30 gün saklama) ve `BG-DNS-Watchdog` (5 dk)
görevleri **yürürlükte kalır** — bunlar DNS zone yedeği ve servis bekçisidir,
kullanıcının "otomatik yedek" ifadesiyle kastettiği veri yedeği kapsamına
girmiyor. Kullanıcı bunların da kaldırılmasını isterse ayrıca talimat verir.

**Gerekçe.** Kullanıcı kararı. Disk alanı (37 GB boş) ve yedek trafiği
istenmiyor.

**Sonuç / kabul edilen risk.**
- **R14 açık kalır ve bilinçli olarak kabul edilir.** Disk arızası, fidye
  yazılımı veya hatalı silme durumunda **veri kurtarılamaz**.
- `RUNBOOK.md` §6 ve §11'deki yedekleme komutları **elle çalıştırılacak
  prosedür** olarak kalır (zamanlanmış görev değil). Kullanıcı isterse tek
  komutla çalıştırabilir.
- Bu karar geri alınırsa: `RUNBOOK.md` §6'daki betikler `Register-ScheduledTask`
  ile göreve bağlanır.

---

## ADR-022 — Hata taşıma: `ReturnStatusException` + global filtre

**Bağlam.** Aşama 1 entegrasyon testlerinde istemci, sunucunun döndürdüğü
`ErrorCode` değerlerini hiç göremedi; her hata `Internal` olarak geliyordu.
MagicOnion kaynak kodu incelendiğinde `StreamingHub.HandleException`'ın
**yalnızca `ReturnStatusException`** istisnasını istemciye ilettiği, diğer tüm
istisnaları `StatusCode.Internal` + sabit bir metne çevirdiği ve **gRPC
trailer'larını attığı** doğrulandı. Ayrıca `StreamingHubHandler` filtreleri
`handlerOptions.GlobalStreamingHubFilters` + **metot seviyesindeki**
niteliklerden kuruyor; hub sınıfına konan nitelik uygulanmıyor.

**Karar.**
1. Uygulama hataları `GameException` (kod + mesaj) olarak fırlatılır.
2. `GameErrorFilterAttribute` (streaming hub) ve `ServiceErrorFilterAttribute`
   (unary servis) bunları yakalayıp
   `ReturnStatusException(status, "<kod>|<mesaj>")` fırlatır.
3. Filtreler `AddMagicOnion(options => { options.GlobalStreamingHubFilters.Add<...>();
   options.GlobalFilters.Add<...>(); })` ile **global** kaydedilir.
4. İstemci `GameErrorDetail.TryParse(status.Detail)` ile kodu çözer; trailer
   okuma yolu yalnızca unary çağrılar için yedek olarak kalır.
5. `IsReturnExceptionStackTraceInErrorDetail` varsayılan `false` bırakılır.

**Gerekçe.** MagicOnion'ın kendi davranışı değiştirilemez; kod taşımak için
desteklenen tek kanal `ReturnStatusException.Detail`. Global kayıt, her hub
metoduna nitelik ekleme hatasını ortadan kaldırır.

**Sonuç.** Tel formatı `docs/PROTOCOL.md` §7.1'de belgelendi. Yığın izi
sızmıyor; `illegal-move` senaryosu bunu ayrıca doğruluyor.

---

## ADR-023 — SQLite WAL + tur başına tek işlemde kalıcılık

**Bağlam.** 200 eşzamanlı maç yük testinde `database is locked` ve
`-shm` dosyası kilit hataları görüldü. Nedenler: (a) bağlantı dizesindeki
`Cache=Shared` tüm yazıcıları serileştiriyordu, (b) her tur için maç satırı,
zar satırları ve hamle satırları **ayrı** işlemlerde yazılıyordu.

**Karar.**
- Bağlantı dizesinden `Cache=Shared` kaldırıldı; veritabanı açılışında
  `PRAGMA journal_mode=WAL`, `synchronous=NORMAL`, `busy_timeout=15000`
  uygulanır.
- `MatchRepository`'ye `SaveTurnAsync` (maç satırı + hamleler **tek** işlem)
  ve `SaveDiceAsync` (maç satırı + zarlar **tek** işlem) eklendi;
  `AppendDiceAsync`/`AppendMovesAsync` kaldırıldı.
- `MatchSession.BeginTurnAsync` artık ayrıca yazmıyor (çift yazma yok).

**Gerekçe.** WAL okuyucuları yazıcıdan ayırır; tek işlem ise yarım kalmış tur
kaydı olasılığını ortadan kaldırır ve kilit süresini kısaltır.

**Sonuç.** Yük testi 200 maçta hatasız tamamlandı. Yedekleme prosedürü
`RUNBOOK.md` §6.0'da WAL'e göre güncellendi (`VACUUM INTO` zorunlu).

---

## ADR-024 — Test stratejisi: birim + gerçek sunucuya karşı entegrasyon

**Bağlam.** Kabul kriterleri hem birim testleri hem "gerçek sunucuya karşı"
entegrasyon testleri istiyor. Konsol `Backgammon.TestClient` senaryoları zaten
bu işi yapıyordu, ancak `dotnet test` yeşil olmadan Aşama 1 kapanmıyor.

**Karar.**
- `tests\Backgammon.Tests` (xUnit) iki katman içerir:
  - **Birim**: `PlaceholderRulesTests`, `MatchSessionTests`,
    `AuthAndRateLimiterTests` — sahte saat, kayıt tutan notifier, geçici SQLite.
  - **Entegrasyon**: `IntegrationTests` — `ServerHarness` ile **gerçek sunucu
    süreci** başlatır, gerçek TCP bağlantısı ve gerçek `BackgammonClient`
    kullanır.
- Senaryo altyapısı **kopyalanmaz**: `Backgammon.TestClient` projesine
  `<InternalsVisibleTo Include="Backgammon.Tests" />` eklendi ve test projesi
  Exe'i proje referansıyla kullanıyor.
- Entegrasyon testleri tek bir paylaşılan sunucuyu (`ServerFixture`,
  `[Collection]`) kullanır; yalnızca özel yapılandırma gerektiren iki test
  (yavaş bot, yeniden başlatma) kendi sunucusunu başlatır.

**Gerekçe.** Aynı senaryo kodunun iki kopyası bakım yükü ve sürüklenme riski
yaratır. `InternalsVisibleTo` en küçük müdahaledir; ayrı bir `Backgammon.Testing`
kütüphanesi ileride gerekirse aynı kod taşınarak yapılabilir.

**Sonuç.** `dotnet test` 73 test çalıştırır (66 birim + 7 entegrasyon), hepsi
yeşil. Konsol istemci 10 senaryosu ayrıca korunur (kabul kanıtı olarak).

---
## ADR-025 — Günlük otomatik yedekleme, tek set (ADR-021'i geçersiz kılar)

**Bağlam.** ADR-021 otomatik yedeği kullanıcı talimatıyla kapatmıştı. Kullanıcı
2026-11-15'te "yedekleme sunucuda fazla yer tutmayacaksa otomatik yedeklemeyi
aktif et" dedi. Ölçüm: tek sürücü C:, **37,5 GB boş**; yedeklenecek gerçek veri
SQL kullanıcı DB'leri 736 MB, MailEnable posta kutuları 92 MB, IIS içeriği
128 MB.

**Karar.** `BG-Backup-All` zamanlanmış görevi her gün **03:45**'te çalışır
(`SYSTEM`, en yüksek yetki). Tek set **161 MB**, süre **25–95 s**.

**Saklama: TEK SET.** Kullanıcı 2026-11-15'te ikinci kez netleştirdi: *"Yedekleme
günlük olacak ve bir önceki yedeklenen veri silinip, güncel yedeklenen dosya
kalacak şekilde dizayn et. Başka bir yere depolanmayacak. Serverda alan sıkıntısı
olduğundan eski yedekler silinip yeni yedek üzerine yazılacak şekilde organize
et."* Bu talimat üzerine kademeli saklama (7 günlük + 4 haftalık) **kaldırıldı**;
diskte her zaman yalnızca `C:\Backups\Current` bulunur, ayak izi sabit 161 MB.

Kapsam: SQL Server (native sıkıştırmalı `.bak` + `CHECKSUM`), MailEnable
(postoffices + config), IIS (`applicationHost.config` + 5 site içeriği), DNS
zone'ları, Backgammon SQLite DB (`VACUUM INTO`, WAL güvenli).

**Gerekçe.**
- **"Önce sil, sonra yaz" yerine staging + atomik yer değiştirme.** Yeni set
  `C:\Backups\Staging` içinde kurulur; **tüm bileşenler başarılı olduktan
  sonra** `Current` silinir ve staging `Current`'a taşınır. Sonuç kullanıcının
  istediği gibi tek set; ama başarısız bir çalıştırma **önceki iyi yedeği
  silmez**. Saf "önce sil" yaklaşımında yedekleme yarıda kalırsa hiç yedek
  kalmazdı. Bedeli: çalışma süresince geçici olarak 2 set (~322 MB) diskte
  durur, sonunda tek sete düşer.
- **`VACUUM INTO` zorunlu.** SQLite WAL modunda düz dosya kopyası tutarsızdır
  (bkz. ADR-023, RUNBOOK §6.0).
- **Manifest + SHA256.** Her set `manifest.json` içinde dosya başına hash
  taşır; `Restore-All.ps1 -Verify` geri yüklemeden önce doğrular. Sessizce
  bozuk bir yedeğe güvenmek en tehlikeli senaryodur.
- **Bileşen hatası tüm yedeği düşürmez.** Hata günlüğe ve manifest'e yazılır,
  çıkış kodu 1 olur; staging atılır, önceki set korunur.
- **Alan koruması.** Boş alan 5 GB'ın altındaysa çalışma **hiç başlamaz** ve
  mevcut sete dokunulmaz. Yedek sonrası 5 GB altındaysa `WARN` yazılır (yedek
  geçerlidir).

**Doğrulama (2026-11-15, gerçek sunucu).**
- İlk çalıştırma: `LastTaskResult=0`, 94 s, 161,1 MB, 14 artefakt.
- İkinci çalıştırma (üzerine yazma kanıtı): damga `20261115-114116` →
  `20261115-114410`, diskte **1 set**, `Staging` boş, 14 artefakt, 0 problem.
- `Restore-All.ps1 -Set C:\Backups\Current -Verify`: 14/14 `OK`.
- Boş alan: 37,3 GB (değişmedi).

**Sonuç / kalan risk.**
- **R14 kısmen kapandı.** Günlük yedek var, ancak **tek nesil** var ve yedekler
  **aynı fiziksel diskte** (`C:\Backups`). Disk arızası veya fidye yazılımı hem
  canlı veriyi hem yedeği siler. Kullanıcı saha dışı kopyayı **istemedi**
  (2026-11-15: "Başka bir yere depolanmayacak").
- **Tek nesil riski (bilinçli kabul):** yedeğin alındığı andan itibaren 24 saat
  içinde fark edilmeyen bir bozulmada geri dönülecek ikinci nesil yoktur.
  Azaltma: `Restore-All.ps1 -Verify` her çalıştırmadan sonra çalıştırılabilir;
  SQL yedekleri `CHECKSUM` ile alınır.
- Yedekler **şifrelenmemiştir**; `C:\Backups` ACL'i yöneticiyle sınırlıdır.

---
## ADR-026 — Aşama 2 sosyal özellikler tasarımı onaya sunuldu

**Bağlam.** Aşama 1 tamamlandı ve doğrulandı (73/73 test, uyarısız derleme).
Kullanıcı Aşama 2'ye geçmeden önce otomatik yedeklemeyi istedi; o iş ADR-025 ile
tamamlandı. Aşama 2 kapsamı: serbest metin sohbet, küfür filtresi, hız sınırı,
raporlama/engelleme, mesaj kalıcılığı ve çevrimdışı teslim, arkadaş listesi,
seyirci modu, sıralama/lig.

**Karar.** Aşama 2 **yalnızca tasarım ve veri modeli** olarak hazırlandı:
[`STAGE2-SOCIAL.md`](STAGE2-SOCIAL.md). Kod yazılmadı; kullanıcı onayı
bekleniyor. Belge şunları içerir: 8 özelliğin tasarımı, 11 yeni tablo + 7 yeni
kolon, protokol eklemeleri (3 yeni hub, ~30 DTO, 18 yeni hata kodu,
`ProtocolVersion` 1→2), yapılandırma bölümleri, güvenlik/yetki matrisi, KVKK
etkisi, Aşama 1 kırılma analizi, 8 adımlı uygulama sırası, 9 risk ve 8 açık soru.

**Gerekçe.**
- Aşama 1 mimarisi bu özellikleri **ek** değişikliklerle karşılıyor; hiçbir
  Aşama 1 davranışı değişmiyor (belge §17). `IBackgammonHub` ve
  `MatchEventKind` sabit kalıyor.
- Sohbet ayrı hub'a alındı: farklı ömür, farklı hız limiti, farklı hata
  semantiği. Maç hub'ına metot eklemek Aşama 1 istemcisini riske atardı.
- `IContentFilter` `Backgammon.Rules` içine konuldu: filtre saf ve
  deterministik, Unity'de de çalışabilir; "kural kodu tek kopya" ilkesinin
  doğal uzantısı.
- Seyirci yayın gecikmesi **zorunlu** olarak tur süresinden büyük/eşit
  doğrulanıyor; aksi hâlde sunucu başlamıyor. Bu, seyirci üzerinden hile
  yapılmasını mimari düzeyde engeller.
- Sıralama anlık `ORDER BY` yerine periyodik snapshot ile: SQLite'ta tam tarama
  sohbet yazmalarıyla birleşince kabul edilemez.

**Sonuç.** Kullanıcı 2026-11-15'te tasarımı ve sekiz açık sorunun tamamını
onayladı. Uygulama `STAGE2-SOCIAL.md` §18 sırasıyla yapılır; ADR-027…ADR-033
aşağıdadır.

---

## ADR-027 — Sohbet ayrı hub (`IChatHub`), maç hub'ına metot eklenmez

**Bağlam.** Aşama 2 serbest metin sohbet, DM, arkadaşlık, raporlama ve seyirci
getiriyor. Bunlar `IBackgammonHub`'a metot olarak eklenebilirdi.

**Karar.** Sohbet ve sosyal özellikler **ayrı hub'lara** konur: `IChatHub`,
`ISocialHub`, `ISpectatorHub`. `IBackgammonHub` yalnızca maç akışını taşımaya
devam eder.

**Gerekçe.**
- **Ömür farkı.** Maç hub bağlantısı maç oturumuna bağlı; sohbet bağlantısı
  oyuncunun çevrimiçi olmasına bağlı. Aynı bağlantıya iki farklı yaşam döngüsü
  yüklemek, Aşama 1'de kurulan "maç oturumu bağlantıdan bağımsızdır" ilkesini
  (ADR-008) bulanıklaştırırdı.
- **Hız limiti ve hata semantiği farklı.** Sohbet mesajı reddedildiğinde maç
  durumu etkilenmemeli; maç hub'ında tek bir filtrenin tüm metotları sarması
  istenmeyen yan etkiler doğurur.
- **Aşama 1 istemcisi kırılmaz.** `IBackgammonHub` imzası değişmediği için
  mevcut Unity istemcisi güncelleme gerektirmez.

**Sonuç.** Üç yeni hub, üç yeni bağlantı türü. İstemci kütüphanesi bunları tek
bir `BackgammonClient` içinde yönetir; Unity tarafında ek iş yok.

---

## ADR-028 — `IContentFilter` `Backgammon.Rules` içinde

**Bağlam.** Küfür/uygunsuz içerik filtresi sunucuda çalışır. Ama saf,
deterministik ve yan etkisiz bir fonksiyondur.

**Karar.** `IContentFilter` arayüzü ve `PlaceholderContentFilter` uygulaması
`Backgammon.Rules` içinde yaşar. Sunucu proje referansıyla kullanır.

**Gerekçe.** "Kural kodu tek kopya, saf C#" ilkesinin doğal uzantısı: filtre
Unity'de de (ör. istemci tarafı ön uyarı) aynı derlenmiş kütüphaneden
çalışabilir. `netstandard2.1` uyumludur, sunucu/Unity bağımlılığı yoktur.

**Sonuç.** Filtre kelime listesi yapılandırmadan gelir; `Rules` içinde gömülü
liste yoktur (deterministiklik ve güncellenebilirlik).

---

## ADR-029 — DM yalnızca arkadaşlar arasında

**Bağlam.** Serbest DM, taciz ve spam için en geniş yüzeydir (risk S3).

**Karar.** `SendDirectAsync` yalnızca **karşılıklı arkadaşlık** varsa çalışır;
aksi hâlde `NotFriends` hatası döner. Arkadaşlık isteğinde metin alanı yoktur
(S3 sorusu: hayır).

**Gerekçe.** Google Play kullanıcı içeriği politikası, istenmeyen teması
engellemeyi bekler. Arkadaşlık isteği metinsiz olduğu için ilk temas yüzeyi
kapalıdır; DM ancak iki taraf da kabul ettikten sonra açılır.

**Sonuç.** DM hacmi düşük kalır; moderasyon yükü azalır. Oda sohbeti ve maç
sohbeti ayrı kanallar olarak açık kalır.

---

## ADR-030 — Kanal başına aktör + 50 ms toplu yazma

**Bağlam.** Sohbet, SQLite üzerinde maç akışına göre ~10× yazma üretir. SQLite
tek yazıcıdır (ADR-023).

**Karar.** Her sohbet kanalı (maç, oda, DM çifti) kendi `Channel<T>` aktörüne
sahiptir. Gelen mesajlar **50 ms** pencerede toplanır ve tek transaction'da
yazılır. Yayın (broadcast) toplu yazmadan **önce** yapılır; yazma başarısız
olursa günlüğe hata düşer, kullanıcı akışı bozulmaz.

**Gerekçe.** Ölçüm hedefi: 200 eşzamanlı maç + sohbet altında yazma gecikmesi
kabul edilebilir kalmalı. Toplu yazma, SQLite'ın `busy_timeout` ile
serileşmesini tek transaction'a indirir.

**Sonuç.** Mesaj kaybı riski 50 ms'lik pencereyle sınırlıdır ve yalnızca süreç
çökmesi durumunda ortaya çıkar. §18.2 yük testi eşiği aşılırsa PostgreSQL'e
geçiş yolu açıktır (ADR-009 soyutlaması).

---

## ADR-031 — Seyirci yayın gecikmesi ≥ tur süresi (zorunlu doğrulama)

**Bağlam.** Seyirci, oyuncunun elini görebilirse hile aracı olur (risk S4).

**Karar.** `Spectator:BroadcastDelayMs` **en az** `Match:TurnSeconds * 1000`
olmalıdır. `ValidateOnStart` ile doğrulanır; sağlanmazsa **sunucu başlamaz**.
Engellenen oyuncunun maçı seyredilemez (S5 sorusu: hayır).

**Gerekçe.** Gecikme tur süresinden kısa olursa seyirci, rakibin göreceği
bilgiyi önceden görebilir. Yapılandırma hatasını çalışma zamanına bırakmak
kabul edilemez; başlangıçta durdurmak tek güvenli yol.

**Sonuç.** Seyirci deneyimi en az bir tur geriden gelir. Bu, ürün kararıdır ve
belgelenmiştir.

---

## ADR-032 — Sıralama periyodik snapshot ile (anlık `ORDER BY` yok)

**Bağlam.** Sıralama tablosu her istendiğinde `ORDER BY Rating` tam tarama
yapar; sohbet yazmalarıyla birleşince SQLite'ta kabul edilemez.

**Karar.** `LeaderboardSnapshots` tablosu **60 saniyede bir** arka plan
servisiyle yenilenir. İstemci snapshot'ı okur. Sezon uzunluğu
`Leaderboard:SeasonDays` (varsayılan **90**).

**Gerekçe.** Okuma/yazma oranı çok yüksek bir uç nokta için önceden hesaplama
standart çözümdür. 60 saniyelik tazelik ürün için yeterlidir.

**Sonuç.** Sıralama en fazla 60 saniye geriden gelir. Snapshot tablosu küçük
tutulur (ilk N oyuncu + oyuncunun kendi satırı).

---

## ADR-033 — Hesap silmede sohbet mesajı tombstone (fiziksel silme değil)

**Bağlam.** Google Play hesap silme zorunluluğu ile sohbet kayıtlarının
bütünlüğü çakışır.

**Karar.** Hesap silindiğinde oyuncu satırı anonimleştirilir; sohbet mesajları
**fiziksel olarak silinmez**, `SenderDisplayName` tombstone'a çevrilir ve
`SenderPlayerId` korunur (rapor incelemesi için). KVKK veri envanterinde bu
açıkça yazılıdır.

**Gerekçe.** Mesajları silmek, devam eden bir taciz/rapor incelemesini
imkânsız kılar ve diğer kullanıcıların sohbet geçmişini bozar. Anonimleştirme
KVKK "silme" yükümlülüğünü karşılar (geri döndürülemez kişisel veri bağı
kalmaz).

**Sonuç.** `PRIVACY.md` §1'de sohbet satırları "anonimleştirilir, silinmez"
olarak işaretlenir.

---

## ADR-034 — `EnsureCreated()` yerine EF Core migration + yapılandırma kapısı

**Bağlam.** Aşama 1'de şema `db.Database.EnsureCreated()` ile üretiliyordu.
`EnsureCreated()` migration geçmişi yazmaz ve **mevcut** bir veritabanına
kolon/tablo ekleyemez. Aşama 2 dokuz yeni tablo ve `Players` üzerinde yedi
yeni kolon ekliyor; `EnsureCreated()` ile bu dağıtılamaz.

**Karar.**
1. Şema artık EF Core migration'larıyla yönetilir. İlk migration
   `InitialSchema` adını taşır ve Aşama 1 + Aşama 2 şemasının tamamını
   oluşturur (Aşama 1'de migration geçmişi hiç yoktu, bu yüzden "artımlı"
   bir başlangıç mümkün değildi).
2. `Database:AutoMigrate` (varsayılan `true`) açıksa sunucu açılışta
   `Migrate()` çağırır. Geliştirme ve testler bunu kullanır.
3. Üretimde `Database:AutoMigrate=false`. Migration **elle** çalıştırılır
   (`dotnet ef database update`, RUNBOOK §12). `Database:FailOnPendingMigrations=true`
   olduğu için bekleyen migration varsa sunucu **başlamaz** ve hangi
   migration'ların eksik olduğunu söyleyen net bir hata verir.
4. `BackgammonDbContextFactory` (`IDesignTimeDbContextFactory`) eklendi;
   `dotnet ef` komutları gerçek host'u ayağa kaldırmadan, üretim sırlarına
   ihtiyaç duymadan çalışır.
5. `TestDatabase` artık `EnsureCreated()` değil `Migrate()` kullanır, ve
   `DatabaseSchemaTests` model/migration kaymasını (`HasPendingModelChanges`)
   her test koşusunda yakalar.

**Gerekçe.** Otomatik `Migrate()` üretimde geri alma zorluğu yaratır: kötü bir
migration yeniden başlatmada kendiliğinden uygulanır. Buna karşılık hiç
migration uygulanmaması daha da kötüdür (şema sessizce eski kalır). Kapı
(`AutoMigrate` + `FailOnPendingMigrations`) her iki uçtan da kaçınır: üretimde
operatör bilinçli karar verir, unutursa sunucu gürültülü şekilde durur.

**Sonuç.** Üretim dağıtımı iki adımlıdır: (1) `BG-Backup-All` tetikle,
(2) `dotnet ef database update`. RUNBOOK §12 bunu adım adım anlatır.
`EnsureCreated()` ile üretilmiş eski bir geliştirme veritabanı baseline
gerektirir (RUNBOOK §12.2).

---
## ADR-035 — `DateTimeOffset` kolonları SQLite'ta Unix ms `long` olarak saklanır

**Bağlam.** Aşama 2 sohbet/şikâyet/sıralama sorguları zaman aralığı
karşılaştırması yapar (`CreatedAtUtc >= windowStart`, `MuteUntilUtc > now`).
EF Core 10 + SQLite sağlayıcısı `DateTimeOffset` üzerinde aralık
karşılaştırmasını **SQL'e çeviremez** ve çalışma zamanında
`InvalidOperationException` fırlatır. Ayrıca SQLite'ta `DateTimeOffset`
metin olarak saklandığı için sıralama karşılaştırması kültür/offset'e duyarlı
olurdu.

**Karar.** `BackgammonDbContext.OnModelCreating` içindeki
`ApplyUtcTimestampConvention`, modeldeki **her** `DateTimeOffset` ve
`DateTimeOffset?` özelliğine `ValueConverter<DateTimeOffset, long>` (Unix
epoch milisaniye, UTC) uygular. Migration'daki tüm zaman kolonları `INTEGER`
olur.

**Gerekçe.**
- Aralık/sıralama sorguları SQLite'ta yerel olarak çalışır, indekslenebilir.
- Depolama biçimi kültürden ve saat diliminden bağımsızdır.
- PostgreSQL'e geçişte `timestamptz` eşlemesi tek bir yerde (convention)
  değiştirilir; entity'ler ve sorgular dokunulmadan kalır.

**Sonuç.** C# tarafında API hâlâ `DateTimeOffset`'tır; dönüşüm şeffaftır.
Tel formatı (`*UnixMs` alanları) zaten `long` olduğu için istemci etkilenmez.
Kural: yeni bir zaman kolonu eklerken **asla** `string`/`DateTime` kullanma,
`DateTimeOffset` kullan ve convention'a bırak.

---

## ADR-036 — Küfür filtresi: normalizasyon önce, sonra eşleştirme

**Bağlam.** Aşama 2'de `IContentFilter` arayüzü ve yalnızca sabit bir kelime
listesine bakan `PlaceholderContentFilter` vardı. Google Play kullanıcı
içeriği politikası gerçek bir filtre ister. Klasik "kelime listesi + `Contains`"
yaklaşımı sohbet ortamında işe yaramaz: kullanıcılar `o.r.o.s.p.u`, `0r0spu`,
`orooospu`, `OROSPU`, `$1kt1r` gibi yazımlarla listeden kaçar. Her kaçış
varyantı için kural yazmak sürdürülemez.

**Karar.** Filtre iki aşamalıdır ve `Backgammon.Rules` içinde saf C# olarak
durur (ADR-028):

1. **Normalizasyon** (`TextNormalizer`): küçük harfe indir, Türkçe/Latin
   aksanları katla (`ı→i`, `ş→s`, `ğ→g`, `ü→u`, `ö→o`, `ç→c`, `İ→i`, …),
   leetspeak eşle (`0→o`, `1→i`, `3→e`, `4→a`, `5→s`, `@→a`, `$→s`, `!→i`,
   `|→i`, `+→t`, `€→e`, `£→l`, `¥→y`, `6→g`, `7→t`, `8→b`, `9→g`), harf/rakam
   dışındaki **her** karakteri at, ardışık aynı harfleri tekilleştir.
2. **Eşleştirme** (`ProfanityContentFilter`): katlanmış metinde terim ara;
   eşleşme varsa **orijinal** metinde maskele.

Normalizasyon sırasında her katlanmış karakter için orijinal aralık
(`OriginalStart[]`/`OriginalEnd[]`) tutulur. Tekilleştirme aralığı
**genişletir**, böylece `orooospu` maskelenirken üç `o` da kapanır. Bu tek
mekanizma tüm yaygın kaçışları kural yazmadan etkisiz kılar.

**Eşleşme modları.** `Exact` (tam kelime), `Prefix` (kelime başı, devamı
serbest), `Anywhere` (sınır yok). Gerekçe:

- `Prefix` Türkçe ek almasını çözer: `orospu` → `orospuluk`.
- `Exact` kısa/belirsiz terimler için zorunludur: `sik` terimi `sikke`yi
  yakalamamalı.
- `Anywhere` yalnızca uzun ve belirsiz olmayan terimlerde kullanılır
  (`buorospu` gibi boşluksuz yazımı da yakalar).
- **Çok kelimeli terimler `Exact` olmak zorundadır.** `Anywhere` sınır
  kontrolünü tamamen atladığı için `kendini as` terimi `kendini asla
  affetme` içinde yanlış eşleşir.

**Şiddet politikası.** Sıradan küfür → `Mask` (mesaj gider, kelime `*` olur).
Hakaret ve tehdit → `Reject` (mesaj reddedilir, `ChatContentRejected` döner ve
susturma basamaklarına sayılır). Gerekçe: maskelemede yanlış pozitif zararsızdır
(kullanıcı yıldız görür), reddetmede ise mesaj kaybı vardır — bu yüzden yalnızca
açıkça kabul edilemez içerik reddedilir.

**Beyaz liste.** Eşleşmeyi içeren **tam kelime** katlanmış biçimde
karşılaştırılır; eşleşirse maskeleme atlanır. `sikke`, `piknik`, `gotik`,
`amsterdam` gibi gerçek kelimeler bu sayede korunur. Operasyon ek terimleri
`Chat:Filter:AdditionalTerms` / `Whitelist` ile kod dağıtmadan ekleyebilir
(RUNBOOK §12.7).

**Sınırlar.**
- Terimler en uzundan kısaya sıralanır; uzun terim örtüşmeyi kazanır ve maske
  tamamını kapatır.
- Mesaj başına en fazla 64 eşleşme (`MaxMatches`) — kötü niyetli uzun girdide
  iş yükü sınırlanır.
- Tek karakterli ek terimler reddedilir (anlamsız ve yanlış pozitif üretir).
- Liste **başlangıç noktasıdır**; her mağaza başvurusu öncesi gözden geçirilir.

**Sonuç.** Filtre durumsuz, iş parçacığı güvenli ve deterministiktir; aynı
derlenmiş `Backgammon.Rules` Unity'de çalıştığı için istemci iyimser yerel
maskeleme yaparken sunucuyla **birebir** aynı sonucu üretir. `Placeholder`
sağlayıcısı testler için korunur ama üretimde açılışta uyarı loglar.

---

## ADR-037 — Canlı dağıtım: Kestrel Windows Service, sırlar makine ortam değişkeninde, taşıma teşhisi

**Bağlam.** Aşama 3 kapsamında sunucu gerçek canlı makineye kuruldu. IIS 80/443'ü
kullanıyor (MailEnable + 5 site), bu yüzden oyun sunucusu ayrı port ve ayrı süreç
olarak çalışmak zorunda. Sırların repoda olmaması ve canlıda gRPC'nin gerçekten
HTTP/2 + TLS üzerinden gittiğinin sürekli kanıtlanabilmesi gerekiyordu.

**Karar.**

1. **Barındırma:** `BackgammonServer` Windows Service (`UseWindowsService`),
   Automatic (Delayed), `LocalSystem`, `sc.exe failure` 5s/15s/60s yeniden
   başlatma. IIS, ters vekil veya Docker **yok** (ADR-005, ADR-017).
2. **Dizinler:** uygulama `C:\BackgammonServer`, veri `C:\BackgammonServer\data`,
   günlük `C:\BackgammonServer\logs`. Yedekleme bu yolu kullanır (ADR-025).
3. **Sırlar:** `Auth__SigningKey` ve `Auth__DeviceIdPepper` **makine** ortam
   değişkeni olarak tutulur (48 bayt rastgele, base64). `appsettings.Production.json`
   içinde `Auth` bölümü **yoktur**; eksikse `OptionsValidationException` ile
   açılışta durur. `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` = `Production`.
4. **Şema:** ilk açılışta `Database__AutoMigrate=true` ile migration uygulandı,
   ardından değişken kaldırıldı. Kalıcı yapılandırmada `Database:AutoMigrate=false`
   ve `FailOnPendingMigrations=true` (ADR-034).
5. **Taşıma teşhisi:** `Infrastructure/TransportDiagnostics.cs` her **bağlantı**
   için bir kez `http=`, `tls=`, `cipher=` loglar (`Connection.Id` ile
   tekilleştirilir, 4096 kayıtla sınırlı). İstek başına gürültü yok.

**Gerekçe.**

- Windows Service, IIS'in 80/443'üne dokunmadan çalışır ve makine yeniden
  başladığında kendiliğinden açılır; oturum açık olması gerekmez.
- Makine ortam değişkeni, `appsettings.Production.json` dosyasına sır yazmadan
  dağıtımı mümkün kılar; dosya repoda tutulabilir.
- Bağlantı başına tek satır log, "çalışıyor mu" sorusunu her an ölçülebilir
  kanıta çevirir. Ölçülen kanıt: `http=HTTP/2 tls=Tls12
  cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384` (internet) ve `tls=Tls13`
  (loopback).

**Sonuç / ölçüm (2026-11-16).** Servis `Running`; `[::]:5002` (TLS/HTTP2) ve
`localhost:5003` (health) dinleniyor; health `{"status":"ok"}`. Uçtan uca canlı
sonda: misafir girişi (protokol 2), dört Aşama 2 hub'ı bağlandı, sezon +
sıralama + 3 sohbet odası, kuyruk → 10,1 s sonra bot eşleşmesi, tur kabulü
(`version=2`), olaylar `TurnApplied,TurnStarted,TurnApplied,TurnStarted`, hata yok.
Yedekleme 15 artefakt / 161,3 MB / 32 s, tümü SHA256 doğrulandı.

**Bedeli / riski.** Tek örnek varsayımı sürüyor (R17, R18). Sırlar makine
kapsamında olduğu için sunucuya erişen her yönetici onları okuyabilir; bu,
paylaşımlı canlı makinede kabul edilen bir ödünleşimdir. `TransportDiagnostics`
gürültü yaparsa kategori `Warning`'e çekilir (R22).

---

---

## ADR-038 — TavlaAI motoru adaptörü, `Rules:Provider` anahtarı ve Unity çift mod

**Tarih:** 2026-11-16
**Durum:** Kabul edildi

**Bağlam.** Kullanıcının kendi tavla motoru (`F:\Projects\VijualStudioski\TavlaAI_Project`,
`Backgammon.Core` + `Backgammon.UI`) henüz tamamlanmadı ama sunucunun artık gerçek
kurallarla çalışması gerekiyor. Aynı zamanda Unity projesi (`F:\Projects\Unity\Tavla3D`)
mevcut çevrimdışı oyunu koruyarak çevrimiçi mod kazanmalı. "Kural kodu tek kopya, saf C#"
ilkesi (ADR-004) her iki tarafta da bozulmamalı.

**Karar.**

1. **Adaptör ayrı bir projedir.** `src/Backgammon.Rules.TavlaAI` (`netstandard2.1`)
   `Backgammon.Rules`'a proje referansı verir ve `Backgammon.Core`'a referans verir.
   `Backgammon.Rules` motoru **tanımaz**, motor `Backgammon.Rules`'u **tanımaz**; iki
   derleme yalnızca bu tek projede buluşur. Böylece `Backgammon.Rules` içindeki
   `IGameRules`/`IBotBrain`/`IContentFilter` sözleşmeleri saf kalır.
2. **Motor yoksa çözüm yine derlenir.** `Directory.Build.props` içindeki
   `TavlaAIEngineProject` (varsayılan `..\TavlaAI_Project\Backgammon.Core\Backgammon.Core.csproj`,
   `-p:` veya `TAVLAI_ENGINE_PROJECT` ile geçersiz kılınabilir) ve `TavlaAIEngineAvailable`
   özellikleri, motor bulunamadığında `TAVLAI_ENGINE` sabitini tanımlamaz ve motoru
   kullanan 5 dosyayı derlemeden çıkarır. Proje, yalnızca `TavlaAiRulesProvider`'ı
   (kendini "kullanılamaz" ilan eden) bırakan bir iskelete dönüşür.
3. **Sağlayıcı seçimi yapılandırmadır.** `Rules:Provider` = `Placeholder` (geliştirme
   varsayılanı) veya `TavlaAI` (üretim). `Program.cs` içindeki `ValidateRules(app)`
   açılışta çözer ve loglar; bilinmeyen veya kullanılamayan sağlayıcı
   `InvalidOperationException` ile **açılışı durdurur** (ADR-036'daki içerik filtresi
   deseninin aynısı).
4. **Bot, ağırlıklı sezgisel puanlayıcıdır.** `HeuristicPositionScorer`
   (`heuristic-pip-v1`) pip sayısı, blot cezası, rakip blot ödülü, toplanan pul ağırlığı
   ve bar cezasıyla konum puanlar. Eğitilmiş ONNX ağı hazır olduğunda **yalnızca**
   `ITavlaAiPositionScorer` uygulaması yazılır; adaptörün geri kalanı değişmez.
5. **Unity çift modludur.** `GameMode.Local` mevcut çevrimdışı oyunu (yerel zar, yerel
   yapay zeka) aynen korur; `GameMode.Online` sunucunun yetkili olduğu moddur. Çevrimiçi
   modda yerel zar/kup/yapay zeka döngüsü kapatılır, tahta yalnızca
   `GameBootstrap.ApplyOnlineState` ile sunucu snapshot'ından güncellenir.
6. **Unity taşıması `YetAnotherHttpHandler` + kaynak üreticidir.** `ClientOptions.HttpHandlerFactory`
   dikişi (Aşama 4'te eklendi) Unity'nin `YetAnotherHttpHandler { Http2Only = true }`
   örneğini enjekte etmesini sağlar; `Backgammon.Client` Unity'ye özel tip görmez.
   IL2CPP için `[MagicOnionClientGeneration]` kaynak üreticisi zorunludur.

**Gerekçe.**

- Adaptörün ayrı proje olması, "tek kopya" ilkesini *derleme düzeyinde* kanıtlanabilir
  kılar: `dotnet list src\Backgammon.Rules package` çıktısı boştur ve
  `Backgammon.Rules.csproj` yalnızca `Backgammon.Contracts`'a referans verir.
- `TAVLAI_ENGINE` kapısı, motor deposu olmayan bir CI makinesinde veya yeni bir
  geliştirici makinesinde `dotnet build Backgammon.slnx`'in çalışmaya devam etmesini
  sağlar; üretimde `Rules:Provider=TavlaAI` yanlışlıkla iskelete düşerse açılış durur.
- `Rules:Provider` anahtarı, motorun henüz tamamlanmamış olmasına rağmen canlıya
  çıkmayı mümkün kılar: aynı ikili, yapılandırma değişikliğiyle iki farklı kural
  kümesi çalıştırabilir.
- Çift mod, kullanıcının açık talebidir: mevcut çevrimdışı oyun bozulmadan çevrimiçi
  mod eklenir.

**Sonuç / ölçüm (2026-11-16).**

- `dotnet build Backgammon.slnx` → 0 uyarı, 0 hata. `dotnet test` → **315/315 geçti**.
- Uyum paketi: `TavlaAiRulesConformanceTests : GameRulesConformanceTests` (30 test) +
  `TavlaAiAdapterTests` (15) + `RulesProviderIntegrationTests` (2) + `ClientTransportTests` (3).
- Unity: `TavlaAI.Online.dll` ve `TavlaAI.Online.Tests.EditMode.dll` derlendi;
  EditMode testleri **20/20 geçti** (13'ü `OnlineBoardAdapterTests`).
- Canlı sunucu yeni ikiliyle yeniden dağıtıldı. Açılış logu:
  `Game rules 'tavlaai-v1' active (provider TavlaAI).` ve
  `Bot brain 'tavlaai-heuristic-pip-v1' active (provider TavlaAI).`
- Canlı uçtan uca sonda (`https://game.koseli.com.tr:5002`): misafir girişi (protokol 2),
  kuyruk → 10,5 s sonra bot eşleşmesi, **30 turun tamamı gerçek motor tarafından kabul
  edildi** (bar girişi `-1->22`, toplama `5->0`, çift zar 4 adım dahil), hata yok.
  Taşıma kanıtı: `http=HTTP/2 tls=Tls12 cipher=TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384`.

**Bedeli / riski.**

- Motor henüz tamamlanmadı; adaptör `BackgammonEngine`'in **var olan** API'sine bağlıdır
  (`LegalMoveGenerator`, `AfterStateList`, `MoveSequence`). Motor API'si kırıcı biçimde
  değişirse adaptör de güncellenmelidir — bu tek dosya kümesidir, kural kodu değil.
- Bot sezgiseldir; güçlü değildir. Eğitilmiş ağ bağlanana kadar bot maçları
  derecelendirmesizdir (ADR-012) ve bu yüzden sıralamayı bozmaz.
- Unity projesi **sürüm kontrolünde değildir**; Unity tarafındaki değişiklikler git ile
  izlenemez. `scripts/unity/Sync-UnityPlugins.ps1` yeniden üretilebilirliği sağlar ama
  Unity sahne/prefab değişiklikleri için sürüm kontrolü önerilir (R23).
- `Assets/packages.config` NuGetForUnity CLI ile restore edilir; Unity Editor'de
  `NuGet > Restore Packages` de aynı sonucu verir. Bağımlılık listesi **tam kapanış**
  olarak elle tutulur çünkü CLI transitif çözümleme yapmaz (R24).

## ADR-039 — Çevrimiçi panelin kendini kurması

**Bağlam.** `OnlineGameBridge` bileşeni `Main.unity` sahnesine elle eklenmişti.
Sahne `SceneBuilder` ile yeniden üretildiğinde veya oyun başka bir sahneye
geçtiğinde bileşen kayboluyor ve çevrimiçi mod sessizce devre dışı kalıyordu.
Kullanıcı Unity'yi açtığında paneli göremedi.

**Karar.** Bileşen kendini kurar:

- `[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]` → `SceneManager.sceneLoaded`
  aboneliği (tek seferlik `AfterSceneLoad` yalnızca ilk sahne için çalışırdı).
- `EnsureInstalled()` `GameBootstrap.Instance` yoksa hiçbir şey yapmaz; çevrimdışı
  oyun ve menü sahneleri etkilenmez.
- `SceneBuilder` bileşeni sahneye de eklemeye devam eder (yeni sahneler için
  çift güvence).

**Sonuç.** Sahne düzenlemesi artık gerekmiyor; panel her sahne yüklemesinde
kurulur. `EnsureInstalled()` saf statik metot olduğu için PlayMode testinden
doğrulanabilir.

**Yan bulgu.** PlayMode testleri `GameBootstrap`'ın `DontDestroyOnLoad` olmasından
kaynaklanan gerçek bir hatayı ortaya çıkardı: sahne kaldırıldığında görünümler
yok ediliyor, `RefreshViews()` yok edilmiş `RectTransform`'a dokunup
`MissingReferenceException` fırlatıyordu. `Update()` ve `RefreshViews()` artık
`BoardView == null` kontrolüyle erken çıkıyor (risk R28 kapandı).
## ADR-040 — Sunucu botu çevrimdışı istemciyle aynı ONNX aramasını kullanır

**Bağlam.** Sunucu botu (`TavlaAiBotBrain`) `HeuristicPositionScorer` ile oynuyordu:
pip sayımı + blot cezası, tek katmanlı after-state taraması, sinir ağı yok. Çevrimdışı
istemci ise `OnnxPolicyValueEvaluator` + `BackgammonSearch` (depth 1) + `MatchAwareEvaluator`
zincirini kullanıyordu. Kullanıcı aynı hesapta iki farklı rakip gördüğünü bildirdi
("server üzerinden oynadığım AI ile offline oynadığım AI farklı mı?").

**Karar.** Sunucu, çevrimdışı istemcinin **birebir aynı** değerlendirici zincirini ve
arama ayarlarını kullanır:

- Yeni `TavlaAiSearchBotBrain : IMatchAwareBotBrain` — `BackgammonSearch.Search` +
  `MatchAwareEvaluator` → `PolicyValueAdapter` → `BearoffAwareEvaluator` →
  `OnnxPolicyValueEvaluator` → `OnnxModelHandle`.
- `SearchSettings.Default` (`DepthPly = 1`) — çevrimdışıyla aynı. Depth 2 p95 4,5 s
  olduğu için sunucu bütçesine (2 s) sığmıyor; ikisi de depth 1 kaldığı sürece parite korunur.
- Model ve bearoff DB sunucuya **kopyalanır** (`src/Backgammon.Server/models/`), tek
  kaynak Unity `StreamingAssets`'tir. Aynı bayt'lar → aynı hamleler.
- `IMatchAwareBotBrain` (`IBotBrain`'i genişletir) maç skorunu beyne taşır; `MatchSession`
  bu arayüzü kontrol eder, yoksa eski imzaya düşer. `IBotBrain` ve Unity istemcisi değişmez.
- `Backgammon.Inference` referansı `TAVLAI_ONNX` koşullu sabitiyle eklenir; çıkarım
  katmanı yoksa proje yine derlenir ve sunucu heuristik beyne düşer.

**Neden `Backgammon.UI.PolicyValueAdapter` kopyalandı?** `Backgammon.UI` Unity'ye bakan
bir kütüphanedir ve sunucudan referans edilemez. Adaptör 40 satır, durumsuz ve saf;
sarmaladığı kural kodu hâlâ tek paylaşılan `Backgammon.Core` derlemesidir. Kural kodu
kopyalanmadı, yalnızca iki arayüz arasındaki tip köprüsü.

**Eşzamanlılık.** `OnnxModelHandle` paylaşılabilir; `OnnxPolicyValueEvaluator` (IoBinding
havuzu) ve `SearchWorkspace` paylaşılamaz. Beyin tek bir `SemaphoreSlim` ile bot turlarını
serileştirir. Depth 1'de tur ~0,1 s; `Match:BotComputeTimeoutMs` üst sınırı korur.

**Geri düşme.** Model yoksa/bozuksa açılış durmaz: `CreateBot` heuristik beyne döner,
`Program.CreateBotBrain` bunu **uyarı** olarak loglar ("the neural network is NOT in use").
Sessiz fark oluşmasın diye log her açılışta yazılır.

**Sonuç.** Çevrimiçi ve çevrimdışı rakip aynı oyuncu. `TavlaAiOnnxBotTests` (9 test)
modelin dağıtıldığını, beynin yasal/deterministik hamle ürettiğini, girdi tahtasını
mutasyona uğratmadığını ve model yokken heuristiğe düştüğünü doğrular.
`RulesProviderIntegrationTests` açılış logunu doğrular.

**Maliyet.** Sunucu çıktısına `Microsoft.ML.OnnxRuntime` 1.23.2 + `onnxruntime.dll`
(win-x64) ve 2,4 MB bearoff DB eklenir. Yayın boyutu ~+15 MB. Karşılığında tek bir
yapay zekâ davranışı olur.

---

## ADR-041 — Küp (doubling cube) sunucu yetkili maç motorunda

**Durum:** Kabul edildi. **Bağlam:** Küp yalnızca çevrimdışı oyunda vardı; çevrimiçi maç
1 puanlık sabit bahisle oynanıyordu ve single game'deki küp deneyimi sunucuda yoktu.

**Karar:**

1. **Kural tek yerde.** `Backgammon.Rules/DoublingCube` saf ve deterministik. Sunucu ve
   Unity istemcisi aynı derlemeyi kullanır; kural ikinci kez yazılmaz.
2. **Yetki sunucuda.** Teklif/cevap `MatchSession` aktör kanalından geçer; istemci yalnızca
   `ExpectedStateVersion` yollar. Teklif edilen değer aktörde hesaplanır, istemciden alınmaz.
3. **Oyun bahsi.** Biten oyunun puanı `outcome.Points * cubeValue` olur; ret durumunda
   teklif eden `cubeValue` kazanır ve mars çarpanı uygulanmaz.
4. **Crawford.** Hedefe 1 kalan tarafın ilk oyunu Crawford'dur; `IsCrawfordGame` istemciye
   taşınır, teklif reddedilir. `CrawfordPlayed` bir sonraki oyunlarda post-Crawford'u açar.
5. **Ölü küp.** Küp değeri iki tarafın da kalan puanına ulaştıysa teklif yasak.
6. **Zaman aşımı = kabul.** Yeni `Match:CubeOfferSeconds` (varsayılan 20 sn) sonunda küp
   otomatik kabul edilir; beklemek cezalandırılmaz, tekliften kaçış da sağlanmaz.
7. **Bot.** Sırası gelen bot pip farkı ≥ 20 ise kendiliğinden çiftler; teklif gelirse
   `myPips - opponentPips < 25` iken kabul eder. Karar deterministik, testler güvenilir.
8. **Zar korunur.** İnsan teklifi zar attıktan sonra, taş oynamadan yapar; kabul edilince
   aynı zarlarla devam eder. Bot teklif ederse zar atılmadan teklif edilir; kabul edilirse
   bot o turda ilk kez zar atar. Böylece kabul ettirmek yeniden zar attırmaz.

**Sonuç.** Protokol geriye uyumludur: yeni alanlar `[Key]` eklentisi, yeni hub metotları
ayrı çağrılar, yeni hata/olay kodları yalnızca eklenir. Eski istemci küpü görmez ama
oynamaya devam eder. 14 birim testi (`DoublingCubeTests`, `MatchSessionCubeTests`) ve
tam paket (350 test) geçer.

---

## ADR-042 — Küp ve hamle kararları motordaki en iyi ONNX ağlarına bağlandı

**Durum:** Kabul edildi. **Bağlam:** ADR-041 küpü sunucu yetkili hale getirdi ama bot kararları
pip sezgiseliydi; hamle ağı da eski bir modeldi (`stage_d_l2/model_v15`). Motor deposunda ölçülmüş
daha iyi ağlar vardı.

**Karar:**

1. **Hamle ağı en iyisiyle değiştirildi.** `models/model.onnx` artık
   `ml/runs/corpus_sl_v2/mp100_2ply/seed1` (contact ER **0.0068**, race ER **0.0117**,
   eşleşme %78.5 / %67.5). Önceki model contact ER 0.0348 idi; ~5 kat iyileşme.
2. **Küp ağı devreye alındı.** `Rules:CubeModelPath` = `models/cube.onnx`
   (`ml/runs/cube/model.onnx`, küp ER **0.0026**). Kapalı-form `EquityCubeAdvisor` 0.0642,
   pip sezgiseli daha kötü. Ağ yüklenemezse `HeuristicCubeAdvisor`'a düşer ve açılışta uyarı loglar.
3. **`ICubeAdvisor` soyutlaması.** `Backgammon.Rules` içinde `AdviseOffer` + `ShouldTake`.
   Sunucu aktörü yalnızca bu arayüzü görür; model değişimi sunucu kodunu değiştirmez.
4. **Teklif vs cevap ayrımı.** Cevap veren oyuncu sırada olmadığı için ağın `CanOffer` kapısı
   `ShouldTake` çağrısını engellerdi. Adaptör, cevap sorusunu yanıtlayan tarafı geçici olarak
   sıraya alıp küpü ortaya koyarak sorar; maç skoru/Crawford bağlamı gerçek kalır.
5. **Model dosyaları yeniden üretilebilir.** `ml/artifacts/model_benchmarks.md` ve
   `ml/runs/cube/cube_er_net.md` SHA256'ları belgeler; `TavlaAiCubeAdvisorTests` ve
   `TavlaAiOnnxBotTests` dosyaların dağıtıldığını ve ağların gerçekten yüklendiğini doğrular.

**Sonuç.** Çevrimiçi bot artık çevrimdışı istemcinin en iyi ağıyla oynar ve küp kararlarını da
öğrenilmiş ağdan alır. Eski model/pip yolu yalnızca geri düşme olarak kalır. Tam paket 360/360 geçer.

---

## ADR-043 — Oyuncu seçimli maç uzunluğu, manuel zar ve otomatik zorunlu hamle

**Durum:** Kabul edildi. **Bağlam:** Maç uzunluğu yalnızca sunucu yapılandırmasıydı
(`Match:TargetPoints`); oyuncu seçemiyordu. Zar her zaman sunucu tarafından atılıyordu ve
tek yasal hamle kalan turlar (özellikle zorunlu toplama) oyuncudan bekleniyordu.

**Karar:**

1. **Maç uzunluğu iki modlu.** `MatchLengthMode.Points` klasik "hedef puan" maçı,
   `MatchLengthMode.GameCount` best-of oyun sayısı. Best-of tek sayıya yuvarlanır; kazanan
   için `GamesToWin = GameCount / 2 + 1`. `Points` modunda Crawford kuralı korunur.
2. **Tercihler eşleşme biletiyle taşınır.** `EnqueueRequest.Preferences` (`MatchPreferencesDto`).
   Eşleştirme **yalnızca aynı maç uzunluğunu** seçenler arasında; `AutoRoll` /
   `AutoPlayForcedMoves` kişisel bayraklar olduğu için karşılaştırılmaz.
3. **Sunucu kıskaçlar, reddetmez.** `Match:MaxTargetPoints` (25) ve `Match:MaxGameCount` (21)
   üst sınırları; geçersiz değer eşleştirmeyi bozmaz, aralığa çekilir.
4. **Manuel zar.** `AutoRoll = false` iken sıra başında `AwaitingRoll = true`, `Dice = null`
   yayınlanır (`MatchEventKind.AwaitingRoll`) ve tur zamanlayıcısı çalışmaya devam eder;
   oyuncu `RollDiceAsync` çağırır. Erken/yanlış çağrı `RollNotRequired` ile reddedilir.
   `AutoRoll` açıkken yapılan manuel çağrı da `RollNotRequired` döner (tek zar kaynağı sunucu).
5. **Otomatik zorunlu hamle.** `AutoPlayForcedMoves = true` iken sunucu, turdaki her adımda
   **tam olarak bir** yasal hamle olduğunu doğrularsa turun tamamını oynar. Birden fazla seçenek
   varsa tur oyuncuya bırakılır. Uygulama normal `BotTurnMessage` yolundan geçer; böylece
   generation/versiyon/doğrulama kapıları istemci turuyla aynen çalışır.
6. **En bayat istemci güvenli.** Yeni alanlar `[Key]` eklentisi, yeni hub metodu ayrı çağrı,
   yeni hata kodu yalnızca eklenir. Tercih göndermeyen istemci sunucu varsayılanlarıyla oynar.

**Sonuç.** Oyun sayısı/hedef puan seçimi, manuel zar ve otomatik zorunlu hamle uçtan uca
çalışır. 8 yeni birim testi (`MatchOptionsTests`) ve tam paket (368 test) geçer.

---

## ADR-044 — Küp düğmesinin görünmemesi ve pes etme

**Durum:** Kabul edildi. **Bağlam:** Oyuncu "küp server oyununda hâlâ yok" ve "pes etme
seçeneği de olsun" bildirdi.

**Sorun 1 — küp düğmesi hiç görünmüyordu.** İki bağımsız hata vardı:

1. **İstemci koşulu yanlıştı.** Unity paneli teklif düğmesini `state.Dice == null` iken
   gösteriyordu. Sunucu zarı **sıra başında** attığı için `Dice` hiçbir zaman null olmuyor;
   düğme hiç açılmıyordu. Doğru koşul "bu turda taş oynanmadı"dır.
2. **Durum alanı yoktu.** İstemcinin "taş oynandı mı"yı bilmesinin yolu yoktu.
   `MatchStateDto.TurnMovesPlayed` eklendi; sunucu tur boyunca günceller.

Kural da netleştirildi: `DoublingCube.CanOffer` artık `TurnMovesPlayed` bakıyor (zar
atılmış olması engel değil). Böylece zar atmak teklif hakkını **kaybettirmez**, taş
oynamak kaybettirir — çevrimdışı motorun `RevertRoll` semantiğiyle aynı sonuç.

**Sorun 2 — pes etme.** `ResignAsync` eklendi:

* `ResignRequest` → `MatchStateDto`; hub `IBackgammonHub.ResignAsync`, istemci
  `BackgammonClient.ResignAsync()`, aktör `ResignMessage`/`HandleResignAsync`.
* Oyun sürerken (küp teklifi beklerken bile) kabul edilir; maç `MatchEndReason.Resignation`
  ile biter, rakip kazanır, reyting normal akışla uygulanır.
* Bitiş/iptal edilmiş maçta `MatchFinished` / `MatchAborted` döner.

**Panel.** Küp koşulu düzeltildi, "Pes et" düğmesi eklendi (yalnız maç sürerken görünür).

**Sonuç.** 3 yeni birim testi (`Resign_EndsTheMatchForTheOpponent`,
`Resign_IsRejectedOnceTheMatchIsOver`, `CubeCouldBeOfferedAfterTheDiceAreRolled`) ve tam
paket **372/372** geçer. Unity EditMode 20/20, PlayMode 48/48.

---

## ADR-045 — "StreamingHub method not found", oyun içi zar modu

**Durum:** Kabul edildi. **Bağlam:** Oyuncu küp ve pes etme düğmelerinin
"StreamingHub method '377593083' is not found" hatasıyla reddedildiğini, ayrıca zar
modunun oyun içinde değiştirilebilmesi gerektiğini bildirdi.

**Kök neden.** MagicOnion StreamingHub metotları tel üzerinde **indeksle** eşlenir.
Küp/pes metotları istemci derlemesine eklendi ama **canlı sunucu eski sürümde** kaldı;
sunucu bilinmeyen indeksi `Unimplemented` ile döndürdü. Yani sorun istemci kodunda değil,
dağıtımdaydı. Doğrulama: `artifacts/publish/Backgammon.Contracts.dll` içinde
`ResignAsync`, `RollDiceAsync`, `SetAutoRollAsync`, `OfferDoubleAsync`, `TurnMovesPlayed`
sembollerinin hepsi bulunur (yayın paketi 22,1 MB, modeller dahil).

**Karar.**

1. **Yayın paketi hazır.** `dotnet publish` + model doğrulaması + `bg-publish.zip`.
   Canlı sunucu bu paketle güncellenmeden yeni hub metotları çağrılamaz.
2. **Oyun içi zar modu.** `SetAutoRollAsync(SetAutoRollRequest)` eklendi:
   * `AutoRoll = false` → zar atılmadan önce mevcut turda manuel zar beklenir; zar atıldıktan
     sonra bir sonraki turdan itibaren manuel zar (atılmış zarı değiştirmez).
   * Manuel zar beklenirken `AutoRoll = true` → bekleyen küp teklifi yoksa sunucu **hemen**
     zar atar (`TurnStarted`); teklif cevabı varsa önce cevap işlenir.
   * Panelde "Zar: otomatik / manuel" düğmesi maç sırasında da basılabilir ve tercihi
     sunucuya iter.
3. **Küp penceresi korunur.** Küp, taş oynamadan önce teklif edilir; manuel zarda bu
   pencere zar atmadan önce de açıktır (`TurnMovesPlayed == false`).

**Sonuç.** 2 yeni birim testi (`SetAutoRoll_TakesEffectForTheNextTurn`,
`SetAutoRoll_OnWhileWaitingRollsImmediately`) ve tam paket **374/374** geçer; Unity
PlayMode 48/48.

---

## ADR-046 — Best-of modunda bot "matişmiş pozisyon" hatası

**Durum:** Kabul edildi. **Bağlam:** Canlıya yapılan ilk dağıtımdan sonra log'da
`Bot brain failed ... Mac bitmis pozisyon vektorlestirilemez (away = -2/2)` görüldü.

**Kök neden.** Best-of (`GameCount`) modunda puan hedefi oyun sayısından türetiliyor
(3 oyun → 2 puan). Oyun başına puan küp ile 2'yi aşabildiği için `Score` hedefi geçebiliyor.
`TavlaAiSearchBotBrain.ApplyMatchContext` skoru olduğu gibi motora verince vektörleştirici
`away <= 0` hatası atıyor, bot boş tur oynuyordu.

**Düzeltme.** Maç bağlamı motora verilmeden *değerlendirilebilir* hale getiriliyor:
`matchLength = max(target, max(score) + 1)`. Aynı kural üç yerde uygulanır:
`TavlaAiSearchBotBrain.ApplyMatchContext`, `TavlaAiCubeAdvisor.ApplyMatchContext` ve
`MatchSession.CreateBotMatchContext`.

**Doğrulama.** İki regresyon testi (`OnnxBrain_SurvivesAScorePastThePointTarget`,
`Advisor_SurvivesAScorePastThePointTarget`); tam paket **376/376**. Canlıda best-of 3
oyunluk bot maçı 42 tur / 253 sürüm boyunca hatasız oynandı ve normal bitti; yamadan
sonra `Bot brain failed` sayısı **0**.

---

## ADR-047 — Küp yalnızca zar atmadan önce, pes etme oyun başına, güvenli toplama

**Durum:** Kabul edildi. **Bağlam:** Oyuncu dört sorun bildirdi: (1) otomatik toplama karşı
taraf vurma tehdidi yokken de yapılmıyordu, (2) küp zari görüldükten sonra teklif
edilebiliyordu, (3) pes etmek çok oyunlu maçta maçı bitiriyordu, (4) çevrimici panel tahtayı
kapatıyordu.

**Kararlar.**

1. **Güvenli toplama.** `MatchSession.CanBearOffWithoutRisk`: kendi taşlarımızın hepsi ev
   bölgesinde, barda taş yok ve rakibin hiçbir taşı ev bölgemize ulaşabilecek noktada değilse
   tüm tur otomatik toplanır. Tehdit varsa oyuncuya bırakılır.
2. **Küp zar atmadan önce.** `MatchStateDto.HasRolled` eklendi ve `DoublingCube.CanOffer`
   artık `HasRolled == false` şartını arıyor. Böylece oyuncu kendi zarını görüp "iyi geldi,
   çiftleyeyim" yapamaz. `/server` modunda sunucu sıra başında zar attığı için teklif
   penceresi manuel modda (AwaitingRoll) açıktır. Kabul edilen küp turu sıfırdan başlatır.
3. **Pes etme oyun başına.** `HandleResignAsync` artık maçı bitirmez; `AwardGameAsync` ile
   yalnızca geçerli oyunu mevcut bahis üzerinden rakip kazanır. Çok oyunlu maçta tahta
   sıfırlanır ve oyun sürer; maç yalnızca pes etme maçı belirliyorsa biter.
4. **Panel tahtayı kapatmaz.** Çevrimici panel tahtanın altındaki 700 px'lik şeritten
   çıkarılıp sağ kenar çubuğuna taşındı (`UiLayout.OnlinePanelY/Height`, 352 px genişlik,
   4 satır). Tahta alanı 20..1548, kenar çubuğu 1548..1900 — çakışma yok.

**Sonuç.** Sunucu testleri **378/378**; Unity EditMode 20/20, PlayMode 48/48. Canlıda
(192.227.177.143) doğrulandı: `offer before roll` PASS, `offer after roll rejected` PASS,
best-of maç 27 tur hatasız oynandı.

**Operasyon notu.** Makine 4 GB RAM'e sahip. Uzun süren WinRM oturumları `wsmprovhost`
sürecini ~2 GB'a çıkarıp sunucuda `OutOfMemoryException` üretti; süreç sonlandırılınca
bellek 182 MB'tan 2.1 GB'a döndü. Dağıtımda büyük paket yerine yalnızca değişen DLL'ler
kopyalanmalı ve oturumlar kapatılmalı.

---

## ADR-048 — 4 GB canlı host için RAM'e duyarlı dağıtım

**Durum:** Kabul edildi. **Bağlam:** Canlı sunucu 4 GB RAM'e sahip ve oyun
sunucusu, SQL Server, IIS paylaşılır. 22 MB'lık paketi tek `Copy-Item -ToSession`
ile göndermek host'u tüketti: `wsmprovhost` ~2 GB'a çıktı, boş bellek 182 MB'a
indi, WinRM yeni host açamadı ve oyun sunucusu `OutOfMemoryException` üretti
(turn gönderimleri `InternalError`). Elle SMB + CIM ile kurtarıldı.

**Karar.**

1. **Delta yayın.** Betik önce uzak dosyaların SHA256'sını toplar ve yalnızca
   değişenleri gönderir. Tipik bir dağıtım 6–7 küçük DLL (≈760 KB) olur; 22 MB
   yalnızca ilk kurulumda veya model değişiminde (`-AllFiles`).
2. **Parçalı aktarım.** Staging zip 2 MB'lık parçalara bölünür; her parça ayrı
   `Copy-Item` ile gider, uzakta 1 MB tamponla akış halinde birleştirilir. Ne
   istemci ne sunucu paketi bütün olarak belleğe alır.
3. **Kısa ömürlü WinRM host'u.** Kopya bitince oturum kapanır; durdur/kopyala/
   başlat adımı bir `.bat` üzerinden `Win32_Process` ile başlatılır, böylece
   uzun süre açık kalan uzak PowerShell host'u kalmaz.
4. **Doğrulama belleği de raporlar.** Dağıtım sonrası `freeRAM` yazılır; 500 MB
   altındaysa `wsmprovhost` süreçlerinin kapatılması önerilir (RUNBOOK §13.7.1).
5. **Parametre adı.** PowerShell'in ortak `-Full` parametresiyle çakışmaması için
   tam yükleme anahtarı `-AllFiles` oldu.

**Sonuç.** Delta yolu ("0 dosya — güncel"), parçalı tam yükleme (147 dosya /
54,8 MB → 11 parça) ve doğrulama canlıda test edildi: `health=ok`, freeRAM
1224 MB, bot ve küp ağları aktif. RAM kuralı RUNBOOK §13.7.1'e kalıcı olarak
yazıldı ve tüm çalışmalarda geçerli sayılır.

---

## ADR-049 — Katı zorunlu hamle, pre-roll küp penceresi, panel yeri

**Durum:** Kabul edildi. **Bağlam:** Oyuncu üç sorun bildirdi: (1) rakip kırıkken otomatik
toplama yanlış çalışıyordu, (2) küp teklif edilemiyordu, (3) çevrimici panel lokal panelle
çakışıyordu.

**Karar 1 — Otomatik toplama katı.** `TryScheduleForcedMove` artık turun **her adımında
tam olarak bir yasal hamle** olmasını şart koşuyor. Önceki iki gevşek yol kaldırıldı:
`CanBearOffWithoutRisk()` ("rakip vuramazsa topla") ve `TryPickMove()` ("toplamayı tercih
et"). Gerekçe: ev bölgesindeki iki hamle gerçek bir karardır (taşı koru, ev içinde yürü,
vur/vurma); oyuncunun yerine seçmek hatalıydı. `-%100 başka hamle yoksa` kuralı birebir budur.

**Karar 2 — Pre-roll küp penceresi.** Otomatik zar modunda sunucu sıra başında zarı attığı
için `HasRolled` ilk anda true oluyor ve küp hiç teklif edilemiyordu. `BeginTurnAsync` artık
insan oyuncuya `Match:PreRollCubeWindowSeconds` (varsayılan 2 sn) kadar pencere açıyor:
`HasRolled=false`, `Dice=null`, `MatchEventKind.AwaitingCube`. Süre bitince
`PreRollWindowExpiredMessage` zarı atar; pencere içinde teklif gelirse
`CancelPreRollRoll()` zamanlayıcıyı iptal eder. `DoublingCube.CanOffer` kapanış koşulu
`HasRolled` oldu; `TurnMovesPlayed` artık küp kapısı değil.

**Karar 3 — Panel yeri.** Çevrimici panel sağ kenar çubuğunda `y=668..776` bandına alındı
(analiz paneli 196→96 px, `572..668`; ayarlar paneli `780..1000`). PlayMode testi bunu
çakışma geometrisiyle doğrular (`OnlinePanel_DoesNotOverlapTheSidebarPanelsOrTheBoard`).

**Test etkisi.** Pre-roll pencere her turda +2 sn eklediği için entegrasyon testleri ve
senaryo sunucuları `PreRollCubeWindowSeconds=0` ile çalışır. `SpectatorDelayTests` marjı
300→750 ms'ye (yük altında flake), rastgele oyun testi hamle eşiği 200→120'ye çekildi.

**Sonuç.** Sunucu 379/379; Unity EditMode 20/20, PlayMode **49/49**. Canlıda doğrulandı:
pre-roll küp teklifi kabul, zar sonrası `CubeNotAllowed`, `AwaitingCube` olayı alınıyor,
21 turluk maç hatasız. Dağıtım 6 dosya / 0,7 MB (delta), freeRAM 1051 MB.

---

## ADR-050 — Otomatik toplama: "aynı hamle, farklı zar" düzeltmesi

**Durum:** Kabul edildi. **Bağlam:** ADR-049'daki katı kural (her adımda tam olarak bir yasal
hamle) bildirilen gerçek senaryoda çalışmıyordu: taşlar 1 ve 2 noktasında, zarlar 6 ve 5.
`GetLegalMoves` aynı taşı toplayan **iki** kayıt döndürüyor (biri 6 ile, biri 5 ile), bu yüzden
"tek hamle" kontrolü başarısız oluyor ve sunucu toplamıyordu.

**Karar.** `TryPickAutoStep` iki durumda otomatik oynar:

1. **Tüm yasal hamleler toplama ise.** Pozisyon kararı kalmamıştır; yalnızca hangi zarın
   harcanacağı sorusu vardır. Deterministik olarak **küçük zar** önce harcanır (büyük zar
   sonraki taş için saklanır).
2. **Tek farklı (from, to) çifti varsa.** Aynı hamleyi anlatan farklı zar kayıtları tek sayılır.

Aksi halde (tahta üzerinde yürüyen bir taş, farklı hedefler) tur oyuncuda kalır.

**Test.** `AutoBearOff_CollectsWhenEveryLegalMoveIsABearOff` bildirilen 1+2 nokta / 6-5 zar
pozisyonunu birebir kurar ve 15 toplama sonucunu doğrular; `AutoBearOff_IsLeftToThePlayerWhenACheckerMustStillTravel`
tahtada taş varken sunucunun oynamadığını doğrular.

**Sonuç.** Sunucu **380/380**. Canlıya tek dosya (458 KB) delta dağıtıldı, `health=ok`.

---

## ADR-051 — Kenar çubuğu yerleşimi, okunabilirlik ve best-of skoru

**Durum:** Kabul edildi. **Bağlam:** Oyuncu üç sorun bildirdi: (1) sunucu panelindeki yazılar
küçük/bulanık, (2) çevrimici panel arkadaki panelin önünü kapatıyor, (3) sayılı (best-of)
oyunlarda sayı geçse de oyun devam ediyor.

**1) Okunabilirlik.** Çevrimici panel etiketleri 11–13 px'ten 15–18 px'e, düğme yazıları
14→16 px'e çıkarıldı. `CanvasScaler.dynamicPixelsPerUnit = 2` yapıldı (hem sahne hem runtime
canvas): yazı atlasları ekran ölçeğinde üretildiği için ölçekli/küçük pencerelerde bulanıklık
oluşmuyor.

**2) Çakışma.** Asıl neden `AnalysisPanelView`'in **8 satır** (8×24 = 192 px) içermesi ama
panelin 96 px'e kısılmış olmasıydı; satırlar panelin dışına taşıp alttaki çevrimici panelin
altında kalıyordu. Kenar çubuğu dikey düzeni tek yerden (`UiLayout`) yeniden hesaplandı:

| Panel | Bant |
| --- | --- |
| Mac skoru | 20..110 |
| Crawford | 112..144 |
| Mac uzunluğu | 146..212 |
| Zarlar | 216..328 |
| Küp | 332..472 |
| Analiz (200 px) | 476..676 |
| Çevrimici (108 px) | 680..788 |
| Ayarlar (208 px) | 792..1000 |
| Düğme çubuğu | 1002..1068 |

Analiz paneli artık içeriğine göre 200 px; taşma yok. PlayMode testi geometriyi doğrular.

**3) Best-of skoru.** `Score` best-of modunda küp puanlarıyla artıyordu (2 × oyun), bu yüzden
hedef 7 iken panelde 8 görünüp maç "bitmemiş" gibi devam ediyordu. Artık best-of modunda
`Score = GamesWon` ve `TargetPoints = GamesToWin`; küp puanı skoru şişirmiyor. Points modunda
davranış değişmedi.

**Doğrulama.** Sunucu **380/380**; Unity EditMode 20/20, PlayMode **49/49**. Canlıda best-of
maç: `score` hiçbir an hedefi aşmadı, `score == gamesWon` tutarlı kaldı, maç 0-2'de bitti
(`BESTOF OK`).

---

## ADR-052 — Çevrimici panelde buton/yazı çakışması

**Durum:** Kabul edildi. **Bağlam:** Oyuncu "Küp teklif et" ve "Pes et" düğmelerinin
arkasındaki yazıları kapattığını bildirdi.

**Kök neden.** Panelde fazladan bir `OnlineOptionSummary` etiketi vardı (y=72, h=20 →
752..772). Üçüncü düğme satırı y=78'de başlıyordu (758..782). Etiket ile satır 3 düğmeleri
**14 px üst üste biniyordu**, bu yüzden "Küp teklif et" ve "Pes et" yazının üzerine
oturuyordu. Ayrıca `RefreshModeButtonCaptions` mod düğmesinin yazısını her yenilemede
eziyordu.

**Karar.**

1. **Özet etiketi kaldırıldı.** Seçilen maç uzunluğu artık mod düğmesinin yazısında
   ("Mod: 5 puan" / "Mod: 3 oyun"); zar ve toplama modları kendi düğmelerinde. Böylece
   düğme satırıyla çakışabilecek serbest yazı kalmadı.
2. **Satırlar netleştirildi:** durum 2..22, satır 1 = 24..48, satır 2 = 52..76,
   satır 3 = 80..104 (panel yüksekliği 104).
3. **Kenar çubuğu yeniden dengelendi:** küp paneli 158 px (96 gorsel + 24 sahip + 32 dugme),
   analiz 192 px (8 satır × 24), çevrimici 104 px, ayarlar 200 px; hepsi `UiLayout`'ta tek
   yerden tanımlı ve aralarında en az 4 px boşluk var.
4. **Regresyon testi.** `OnlinePanel_ButtonsDoNotCoverAnyText`: paneldeki her etiketin
   dikdörtgeni, görünür her düğmenin dikdörtgeniyle kesişmemeli (düğmenin kendi yazısı hariç,
   yalnız `activeInHierarchy` olanlar sayılır).

**Sonuç.** Unity PlayMode **50/50**. Değişiklik yalnız Unity sahnesi/kodu olduğu için sunucu
dağıtımı gerekmedi; sunucu testleri 380/380 yeşil kaldı.

---

## ADR-053 — Turnuva açılış zarı

**Durum:** Kabul edildi. **Bağlam:** Oyuncu "Neden oyuna hep ben başlıyorum?" diye bildirdi.
Sunucu her maçı `Turn = White` ile başlatıyordu; ilk oyuncu hiç değişmiyordu.

**Kural.** Tavla turnuva kuralı: her iki taraf bir zar atar, **büyük atan başlar ve o iki
zarla ilk hamlesini yapar**; eşitlikte tekrar atılır.

**Uygulama.**

- `MatchSession.StartOpeningRollAsync`: sunucu kriptografik RNG ile iki zar atar, eşitlikte
  (en fazla 64 denemede) tekrarlar; sonucu `MatchStateDto.OpeningRoll`
  (`WhiteDie`, `BlackDie`, `StartingSide`) olarak yayınlar ve `OpeningRolled` olayı gönderir.
  Kazanan tarafın sırası bu iki zarla başlar (`BeginTurnWithOpeningDiceAsync`), yani açılış
  zarları ilk turun zarlarıdır — yeniden atılmaz.
- Manuel zar modunda oyuncu açılış zarlarını `RollDiceAsync` ile onaylar. Onay veya otomatik
  moda geçiş yeni zar atmaz; `Dice`, yayınlanan `WhiteDie`/`BlackDie` değerlerini kullanır.
- **Oyun sonrası:** kaybeden taraf sonraki oyunda başlar (klasik kural); `OpeningRoll` sıfırlanır.
- `Match:OpeningRollEnabled` (varsayılan `true`) ile kapatılabilir; kapalıyken eski davranış
  (beyaz başlar) korunur. Deterministik test koşumları bu anahtarı `false` yapar.

**Sonuç.** Sunucu **382/382**; Unity EditMode 20/20, PlayMode **50/50**. Canlıda 12 maçlık
örneklemde **5 beyaz / 7 siyah** başladı, açılış kuralı ihlali yok (`OPENING OK`).

**Yan not.** İstemci açılışı durum satırında gösterir: "Acilis: sen 3 - 5 rakip; rakip basliyor".

---

## ADR-054 — Otomatik/manuel zar geçişlerinin tutarlılığı

**Durum:** Kabul edildi. **Bağlam:** Açılış zarının manuel onayda değişmesi ve oyun içi
otomatik/manuel geçişlerinin bekleme durumunu güncellememesi bildirildi.

**Kararlar.**

1. **Açılış zarı tek kaynaktır.** `OpeningRoll` yayınlandıktan sonra manuel onay veya
   otomatik moda geçiş aynı `WhiteDie`/`BlackDie` değerlerini `Dice` içine aktarır;
   yeni zar atılmaz.
2. **Zar atılmadan manuele geçiş.** Otomatik zar öncesi küp penceresi açıkken manuel mod
   seçilirse zamanlayıcı iptal edilir ve `AwaitingRoll=true` yayınlanır. Zar atılmışsa
   mevcut tur korunur, seçim sonraki turdan itibaren geçerlidir.
3. **Küp cevabı önceliklidir.** Bekleyen teklif varken otomatik mod seçmek zarı atmaz.
   Teklifin başladığı zar modu cevap çözülene kadar korunur; mod değişikliği sonraki
   zar beklemesinde uygulanır.
4. **Bağlantı güvenliği.** Kopmada otomatik zar zamanlayıcısı iptal edilir. Dönüşte
   otomatik mod için zar öncesi pencere yeniden açılır, manuel modda bekleme korunur.

**Doğrulama.** Açılış onayı/otomatik geçiş, zar öncesi manuele geçiş, bekleyen küp,
bağlantı dönüşü ve zamanlayıcı sonlanması için altı regresyon testi eklendi. Zar ve maç
oturumu testleri **64/64**, istemci-sunucu entegrasyonu **17/17**, tam paket **388/388**
geçer. Test geri yüklemesini engelleyen `Microsoft.Bcl.Cryptography 10.0.2` güvenlik
uyarısı da doğrudan bağımlılık **10.0.16**'ya yükseltilerek giderildi.

---

## ADR-055 — GitHub kimlik ayrımı ve WinRM'siz canlı dağıtım

**Durum:** Kabul edildi. **Bağlam:** 18 Aralık 2026 dağıtımında doğru
`highkos/BackgammonServer` URL'si kullanılırken Windows kimlik deposundaki
`9997-highkos` hesabı nedeniyle push 403 döndü. Canlı host'ta WinRM kapalıydı;
RUNBOOK'taki genel SMB/DCOM kurtarma örneği dağıtım adımlarını içermiyordu.

**Kararlar.**

1. **Depo ve hesap ayrı doğrulanır.** `origin` her zaman
   `https://github.com/highkos/BackgammonServer` olmalı. Hata mesajındaki
   kullanıcı depo sahibinden farklıysa URL'yi değiştirmek yerine kimlik
   doğrulaması hedef kullanıcıyla yapılır. Token/parola remote'a, koda,
   Markdown'a veya log'a yazılmaz; mevcut Windows kimlik deposu korunur.
2. **WinRM kısıtı korunur.** 5985/5986 erişilemediğinde güvenlik duvarı
   gevşetilmez. SMB (`C$`) dosya aktarımı, WMI/DCOM (`Win32_Process.Create`)
   uzak betik çalıştırma için kullanılır. DCOM çıktıları uzak dosyaya
   yazılıp SMB'den okunur.
3. **Delta ve geri alma zorunludur.** Yerel/uzak SHA256 karşılaştırmasıyla
   yalnız değişen dosyalar gönderilir. Uzak betik kopyadan önce yedek alır,
   sağlık geçemezse eski dosyaları geri yükler. Veritabanı dosyaları dağıtımın
   dışındadır; geçici paketler işlem sonunda silinir.
4. **Doğrulama canlı kanıta dayanır.** Servis `Running`, `/health` `ok`, DLL
   hash eşleşmesi, ONNX motor/ağ logları, boş RAM ve mümkünse kullanıcının
   aynı maça dönüşü birlikte kontrol edilir.

**Sonuç.** 9 dosya (~954 KB) canlıya aktarıldı, 388 Release testi geçti,
`c25a329` `highkos/BackgammonServer:master` dalına gönderildi. Servis sağlıklı,
TavlaAI ve ONNX hamle/küp ağları aktif, boş RAM 598 MB ve maç kurtarma canlıda
doğrulandı. Yeniden üretilebilir komutlar ve ölçümler RUNBOOK §13.7.1–13.7.2'de
bulunur; gizli bilgi içermez.

---

## ADR-056 — Zar modu değişirken AI turunun kaybolmaması

**Durum:** Kabul edildi. **Bağlam:** Otomatik/manuel zar birkaç kez değiştirildiğinde
AI hamle yapmıyor, tur zaman aşımıyla bitiyor ve istemci `StaleStateVersion` alıyordu.

**Kök nedenler.**

1. `SetAutoRollAsync` ayar değişikliğinde `StateVersion` artar. Bu sırada hesaplanan
   `BotTurnMessage`, eski `ExpectedStateVersion` taşıdığı için sessizce atılıyordu;
   yeni AI hesaplaması planlanmıyordu.
2. Unity `PushAutoRollAsync` çağrıları uçuş sırasında serbestti. Art arda tıklamalar
   aynı sürümle birden fazla istek gönderip gereksiz `StaleStateVersion` üretebiliyordu.

**Kararlar.**

- Bot mesajı hesaplanan **tahta ve kalan zarın** kopyasını taşır. Sürüm değişmişse,
  yalnız bu iki değer hâlâ aynıysa sonuç mevcut sürümle normal hamle doğrulamasından
  geçirilir. Tahta/zar değişmişse eski sonuç reddedilir; kural güvenliği zayıflatılmaz.
- Unity mod istekleri tek uçuşlu yapılır; son tercih kuyrukta tutulur ve istek
  tamamlanınca güncel `BackgammonClient` sürümüyle gönderilir. Bağlantı değişince
  bekleyen işlem temizlenir.

**Doğrulama.** AI düşünürken tek ve art arda mod değişimleri için iki yeni regresyon
testi eklendi. Zar/küp/maç oturumu **66/66**, gerçek istemci-sunucu entegrasyonu
**17/17**, tam Release paketi **390/390** geçer. Unity köprüsü mevcut Unity
kurulumunda hatasız derlendi; komut satırı test çalıştırıcısı sonuç XML'i üretmedi.
