# Backgammon Server — Karar Kayıtları (ADR)

Her karar: bağlam, karar, gerekçe, alternatifler, sonuç/risk. Tarih: 2026-11.

---

## ADR-001 — .NET 10 LTS hedefi

**Bağlam.** Sunucu Windows Server 2016 üzerinde canlı çalışacak. En yeni .NET LTS
isteniyor, ancak işletim sistemi desteği resmî dokümandan doğrulanmalı.

**Karar.** `net10.0` (SDK `10.0.403`, `global.json` ile sabit; `rollForward: latestPatch`).

**Gerekçe.**
- .NET destek politikası sayfası: .NET 10 **LTS**, destek bitişi **14 Kasım 2028**.
  .NET 8 ve .NET 9 destek dışı (10 Kasım 2026 itibarıyla). .NET 11 STS'tir.
- .NET 10 desteklenen işletim sistemleri listesinde **Windows Server 2016** açıkça
  listelenmiştir (ayrıca 2012/2012 R2 yalnızca ESU ile).
- MagicOnion 7.11.0 sunucu paketi `net10.0` ve `net8.0` hedefler; `net10.0` ile
  birinci sınıf destek.

**Alternatifler.** .NET 8 (destek dışı → reddedildi). .NET 9 (STS + destek dışı →
reddedildi). .NET 11 (STS → reddedildi).

**Sonuç/Risk.** Sunucu 2016'nın genişletilmiş desteği **13 Ocak 2027**'de bitiyor
(ESU ile 2030'a kadar). Bu bir yazılım değil **işletim sistemi** riskidir; ADR-010'a
bakın.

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

**Bağlam.** Canlı ortam Windows Server 2016; IIS istenmiyor.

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

## ADR-010 — Windows Server 2016 yaşam döngüsü riski

> **Kısmen geçersiz — bkz. ADR-018.** Canlı platform Windows Server 2022'ye
> taşınmaktadır. Aşağıdaki EOL analizi tarihsel kayıt olarak korunmuştur.

**Bağlam.** Canlı sunucu Windows Server 2016.

**Karar.** Aşama 1 Server 2016 üzerinde planlanır; risk kayıt altına alınır ve
taşıma planı hazır tutulur.

**Gerekçe (resmî Microsoft yaşam döngüsü sayfası).**
- Ana destek: **12 Ocak 2022**'de bitti.
- Genişletilmiş destek: **13 Ocak 2027**'de bitiyor.
- ESU Yıl 1: 2027-01-13 → 2028-01-11; Yıl 2 → 2029; Yıl 3 → **2030-01-08**.

**Sonuç/Risk.** 2027-01-13 sonrası güvenlik güncellemesi yok (ESU hariç). TLS/HTTP2
tarafı bugün çalışıyor (ADR-011), ancak:
- TLS 1.3 Server 2016'da **yok** (Windows 11 / Server 2022+).
- Yeni cipher suite'ler ve sertifika politikaları zamanla uyumsuzlaşabilir.
- Öneri: 2027 öncesi **Windows Server 2022/2025**'e geçiş. Kestrel platformdan
  bağımsız olduğu için kod değişikliği gerekmez; yalnızca servis kurulumu, TLS
  yapılandırması ve sertifika yeniden bağlama gerekir (bkz. RUNBOOK Plan B).

---

## ADR-011 — Server 2016 + HTTP/2 over TLS doğrulaması

> **Kanıtlar arşivlendi — bkz. ADR-018.** Aşağıdaki ölçümler Windows Server 2016
> üzerinde alınmıştır. Windows Server 2022 kurulumundan sonra doğrulama
> **tekrarlanacaktır** (TLS 1.3 mevcut olacak).

**Bağlam.** Canlıda gRPC/HTTP2 TLS üzerinden çalışmak zorunda.

**Karar.** Kestrel + Schannel/ALPN ile TLS 1.2 + HTTP/2 kullanılır. Cipher sırası
**varsayılan** bırakılır (Server 2016 varsayılanı HTTP/2 uyumludur).

**Gerekçe (resmî dokümanlar).**
- Kestrel HTTP/2 dokümanı: Windows Server 2016 / Windows 10+ üzerinde HTTP/2
  desteklenir; **ALPN** ve **TLS 1.2+** gerekir; .NET Core 3.0'dan beri varsayılan
  açık.
- Windows 10 v1607 / Server 2016 cipher suite dokümanı: varsayılan sıra
  HTTP/2 uyumludur ve "HTTP/2 web services fail with non-HTTP/2-compatible cipher
  suites" uyarısını içerir. Varsayılan liste
  `TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384` ile başlar.
- KB4032720: HTTP/2 uyumlu suite'ler önce gelmeli; Server 2016 varsayılanı zaten
  uyumlu. `EnableHttp2Tls` kaydı yalnızca HTTP.sys/IIS içindir, Kestrel'i etkilemez.
- TLS 1.3 Server 2016'da **desteklenmiyor** (Windows 11 / Server 2022+).

**Yerel kanıt (gerçek Windows Server 2016 üzerinde uygulandı).** Doğrulama,
hedef canlı sunucuda (Windows Server 2016 Datacenter, build 14393, 4 GB RAM,
.NET 10.0.0 runtime, SDK yok) yapıldı. `net10.0` olarak yayınlanan MagicOnion
7.11.0 + MessagePack 3.1.12 probe uygulaması bu makinede çalıştırıldı:

- **Loopback (sunucunun kendisinden):** `ALPN=h2`, `Tls12`,
  `TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384`, HTTP `2.0`, gRPC yanıtı
  `pong:stage0|http=HTTP/2|tls=Tls12` → **PASS**.
- **İnternet üzerinden (geliştirme makinesinden):** aynı sonuçlar → **PASS**.
- **h2c (cleartext HTTP/2, geliştirme modu):** `pong:h2c|http=HTTP/2` → **PASS**.
- Sunucu tarafında `HttpContext.Request.Protocol` = `HTTP/2` olarak okundu ve
  yanıtla geri gönderildi; protokol hem istemci hem sunucu tarafından doğrulandı.

**Ölçülen varsayılan cipher sırası (ilk 6):** `TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384`,
`..._AES_128_GCM_SHA256`, `TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384`,
`..._AES_128_GCM_SHA256`, `TLS_DHE_RSA_WITH_AES_256_GCM_SHA384`,
`..._AES_128_GCM_SHA256` (toplam 38 suite). İlk 6'sı HTTP/2 uyumlu AEAD
suite'lerdir → **cipher sırası değişikliği zorunlu değil**.

**Ölçülen olumsuz bulgu.** Aynı makinede TLS 1.0 ve TLS 1.1 **kabul
edilmektedir** (Schannel protokol kayıt anahtarları yok = varsayılan etkin).
HTTP/2 için engel değil, ancak güvenlik açığıdır. Kapatma **yeniden başlatma
gerektirdiği** ve makine canlı üretim siteleri barındırdığı için onay alınmadan
uygulanmadı (RUNBOOK §2.2, §2.7).

**Uygulanmayan adımlar.** (a) TLS 1.0/1.1 kapatma — yeniden başlatma + canlı
sunucu riski; (b) cipher sırası/GPO — varsayılan zaten uyumlu, makine
WORKGROUP'ta; (c) Schannel EventLogging — yalnızca tanılama; (d) gerçek CA
sertifikası — makinede yalnızca self-signed `CN=<IP>` var. Hepsi RUNBOOK §2.7'de
gerekçesiyle listelendi.

**Sonuç.** **Plan B'ye gerek yoktur.** Windows Server 2016 üzerinde HTTP/2 over
TLS + MagicOnion gRPC uçtan uca çalışıyor. Yine de (a) TLS 1.0/1.1 kapatma,
(b) gerçek CA sertifikası, (c) 2027 öncesi Server 2022/2025'e geçiş (ADR-010)
canlıya çıkmadan önce tamamlanmalıdır. Plan B seçenekleri (ters vekil, işletim
sistemi taşıma, WebSocket) RUNBOOK §10'da yedek olarak korunur.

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

**Bağlam.** Doğrulama sırasında hedef canlı sunucunun boş bir staging makinesi
değil, **çalışan bir üretim sunucusu** olduğu ölçüldü: IIS üzerinde MailEnable
WebMail/WebAdmin ve `koseli`, `koseliapi`, `korsanski` siteleri; 80 ve 443
portlarında birden fazla binding; yalnızca self-signed `CN=<IP>` sertifikası;
4 GB RAM; makine WORKGROUP'ta.

**Karar.**
1. Kestrel **80/443 portlarını kullanmaz**. Oyun sunucusu varsayılan olarak
   **5001 (gRPC/HTTP2)** ve **5002 (health/HTTP1)** portlarında çalışır.
2. Canlıda istemcilerin `https://<alan-adı>:5001` gibi bir porta doğrudan
   bağlanması istenmez. Önerilen topoloji: oyun için ayrı bir alt alan adı
   (ör. `game.example.com`) ve **IIS ARR / YARP ters vekil** ile TLS
   sonlandırma; ters vekil HTTP/2'yi uçtan uca korumalıdır (bkz. RUNBOOK §10a).
3. Oyun sunucusu bu makinede çalıştırılacaksa **ayrı bir Windows Service**
   olarak, kaynak limitleriyle çalıştırılır ve mevcut sitelerle çakışmayacak
   şekilde izlenir. Tercih edilen: ayrı makine.
4. Canlı TLS için **gerçek CA sertifikası** zorunludur; mevcut self-signed
   sertifika Android istemcide reddedilir.

**Gerekçe.** HTTP.sys 80/443'ü tek başına sahiplenir; Kestrel aynı portu
bağlayamaz (`AddressInUseException`). Ayrıca 4 GB RAM'de oyun sunucusu + mail +
web siteleri birlikte çalıştığında bellek baskısı mevcut hizmetleri düşürebilir.

**Sonuç.** Aşama 1'de port/alan adı topolojisi ve ters vekil kararı netleştirilmeli.
Bu ADR, RUNBOOK §2.8 ve §10a ile birlikte okunmalıdır.
