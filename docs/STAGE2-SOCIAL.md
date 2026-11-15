# Aşama 2 — Sosyal Özellikler: Tasarım ve Veri Modeli

> **Durum: TASARIM.** Bu belge yalnızca tasarım ve veri modelidir; **kod
> içermez**. Onay alınmadan Aşama 2 uygulamasına başlanmaz.
> Aşama 1 kodu (`src/`, `tests/`) bu belgeden etkilenmez.

İçindekiler: [1 Kapsam](#1-kapsam-ve-kapsam-dışı) ·
[2 Aşama 1 hazırlığı](#2-aşama-1-mimarisinin-hazırlığı-kanıt) ·
[3 İlkeler](#3-tasarım-ilkeleri) · [4 Sohbet](#4-sohbet-chat) ·
[5 İçerik filtresi](#5-küfüruygunsuz-içerik-filtresi) ·
[6 Hız sınırlama](#6-hız-sınırlama-ve-moderasyon) ·
[7 Raporlama/engelleme](#7-raporlama-ve-engelleme-google-play-ugc) ·
[8 Kalıcılık/çevrimdışı](#8-mesaj-kalıcılığı-ve-çevrimdışı-teslim) ·
[9 Arkadaş listesi](#9-arkadaş-listesi) ·
[10 Seyirci](#10-seyirci-modu-gecikmeli-yayın) ·
[11 Sıralama/lig](#11-sıralama--lig) ·
[12 Veri modeli](#12-veri-modeli) ·
[13 Protokol](#13-protokol-eklemeleri) ·
[14 Yapılandırma](#14-yapılandırma-eklemeleri) ·
[15 Güvenlik](#15-güvenlik-ve-kötüye-kullanım) ·
[16 KVKK](#16-kvkk--gizlilik-etkisi) ·
[17 Kırılma analizi](#17-aşama-1e-etkisi-kırılma-analizi) ·
[18 Uygulama sırası](#18-uygulama-sırası-onay-sonrası) ·
[19 Riskler](#19-riskler-ve-açık-sorular)

---

## 1. Kapsam ve kapsam dışı

### Kapsam (tasarım)

| # | Özellik | Bu belgede |
| --- | --- | --- |
| 1 | Serbest metin sohbet — maç / oda / özel | §4 |
| 2 | Küfür filtresi arayüzü | §5 |
| 3 | Hız sınırı ve otomatik susturma | §6 |
| 4 | Raporlama ve engelleme (Google Play UGC) | §7 |
| 5 | Mesaj kalıcılığı ve çevrimdışı mesaj bırakma | §8 |
| 6 | Arkadaş listesi | §9 |
| 7 | Seyirci modu (gecikmeli yayın) | §10 |
| 8 | Sıralama / lig | §11 |

### Kapsam dışı (bilinçli)

- **Kod.** Onaydan sonra §18'deki sırayla yazılır.
- **Yönetim arayüzü (web panel).** Aşama 2'de moderasyon işlemleri
  `RUNBOOK.md`'deki belgelenmiş SQL/CLI prosedürleriyle yapılır. Panel ayrı bir
  aşamadır.
- **Push bildirim (FCM/APNs).** Çevrimdışı mesaj *sunucuda kuyruklanır*; cihaza
  itilmez. İstemci açıldığında çeker. Push ayrı bir aşamadır (Google Play
  izinleri, Firebase bağımlılığı).
- **Turnuva, ödeme, reklam, hediye.** Kapsam dışı.
- **Sesli sohbet.** Kapsam dışı (KVKK ve moderasyon yükü çok yüksek).
- **Unity UI.** `docs/UNITY_INTEGRATION.md` kapsamı; bu belge yalnızca
  sözleşmeyi tanımlar.

---

## 2. Aşama 1 mimarisinin hazırlığı (kanıt)

Aşama 1'de bu özellikler için **bilinçli olarak** yer bırakıldı. Aşağıdaki
tablo, her özelliğin hangi mevcut genişleme noktasına oturduğunu ve neyin
**eklenmesi** gerektiğini gösterir. Hiçbir satırda Aşama 1 kodunun yeniden
yazılması gerekmiyor; tümü **ek** (additive) değişiklik.

| Özellik | Aşama 1'deki hazır nokta | Eklenecek | Kırılma |
| --- | --- | --- | --- |
| Serbest metin sohbet | `MatchGroupRegistry` (uygulama yönetimli MagicOnion grupları), `IMatchNotifier` soyutlaması, `ChatOptions` | `IChatHub`, `ChatMessageEntity`, `IChatService` | Yok |
| Küfür filtresi | `ChatOptions` bölümü, DI ile değiştirilebilir servis deseni (`IGameRules`/`IBotBrain` ile aynı) | `IContentFilter` + yer tutucu | Yok |
| Hız sınırı | `LimitsOptions`, `QuickChatRateLimiter` (Aşama 1'de tek maç için çalışıyor) | Genelleştirilmiş `IRateLimiter` + susturma tablosu | Yok |
| Raporlama/engelleme | `ErrorCode` genişletilebilir enum, `PlayerEntity` | `ReportEntity`, `BlockEntity` | Yok |
| Kalıcılık | `BackgammonDbContext` + EF Core migration altyapısı | 9 yeni tablo, 7 yeni kolon | Migration |
| Çevrimdışı mesaj | `MatchGroupRegistry.SendToPlayer` (oyuncu çevrimdışıysa sessizce düşüyor) | `MessageDeliveryEntity` + `HelloAsync` | Yok |
| Arkadaş listesi | `PlayerEntity`, `players` grubu (çevrimiçilik için hazır) | `FriendshipEntity`, `ISocialHub` | Yok |
| Seyirci | `MatchGroupRegistry` maç grubu, `SpectatorOptions` (şimdiden var), `MatchSnapshotDto.IsSpectator` (şimdiden var), `PROTOCOL.md` §9 sözleşme taslağı | `ISpectatorHub`, gecikmeli yayın kuyruğu | Yok |
| Sıralama/lig | `RatingHistoryEntity`, `MatchmakingOptions.EloKFactor`, `MatchEntity.RatingApplied` | `SeasonEntity`, `PlayerSeasonStatsEntity`, `LeaderboardSnapshotEntity` | Yok |

**Kanıt niteliğinde not:** `MatchSnapshotDto` zaten `IsSpectator` alanını
taşıyor ve `SpectatorOptions` zaten `appsettings`'te doğrulanıyor; yani seyirci
modu Aşama 1'de sözleşme düzeyinde yer aldı, yalnızca uç noktaları yok.

---

## 3. Tasarım ilkeleri

1. **Sohbet maç hub'ından ayrıdır.** `IBackgammonHub` maç durum makinesidir;
   sohbetin ömrü, hız limiti ve hata semantiği farklıdır. Ayrı hub = ayrı
   bağlantı ömrü ve ayrı yetki kontrolü. Maç hub'ına metot **eklenmez**.
2. **Tek boru hattı.** Her sohbet mesajı aynı sıradan geçer:
   `doğrula → yetki → hız → filtre → kalıcılaştır → dağıt`. Hiçbir yol bu
   sırayı atlamaz.
3. **Sunucu saati ve sunucu kimliği.** `MessageId` ve `Sequence` sunucu
   üretir; istemci yalnızca `ClientMessageId` (idempotency) gönderir.
4. **Engelleme dağıtım anında uygulanır, gönderim anında değil.** Gönderen
   engellendiğini öğrenemez (taciz vektörü kapanır).
5. **Rapor değişmezdir.** Rapor içeriği yazıldıktan sonra değişmez; yalnızca
   durumu değişir. Denetim izi bozulmaz.
6. **Seyirci maç aktörünü bloke etmez.** Yayın kuyruğu `TryWrite` ile
   yazılır; kuyruk doluysa olay düşer ve sayılır, maç beklemez.
7. **Filtre ağ çağrısı yapmaz.** Sıcak yolda deterministik, yerel, <1 ms.
   Harici servis gerekirse asenkron varyant ayrı arayüz olur.
8. **Veri en aza indirilir.** Mesaj içeriği dışında hiçbir kişisel veri
   toplanmaz; IP yalnızca güvenlik günlüğünde 30 gün.

---

## 4. Sohbet (chat)

### 4.1 Kanallar

Kanal kimliği **yapısal bir dizedir**; ayrı bir "kanal" tablosu yoktur (odalar
hariç, bkz. §12.11).

| Tür | Kanal kimliği | Kimler yazabilir | Kimler okur | Kalıcılık |
| --- | --- | --- | --- | --- |
| Maç | `match:{matchId}` | Yalnızca iki oyuncu | İki oyuncu (+ seyirci **okuyamaz**, §10) | 90 gün |
| Oda | `room:{roomId}` | Üye olan herkes | Üyeler | 7 gün |
| Özel (DM) | `dm:{lowPlayerId}:{highPlayerId}` | İki taraf, **arkadaşsa** | İki taraf | 90 gün |

**Karar: DM yalnızca arkadaşlar arasında.** Gerekçe: rastgele DM, mobil
oyunlarda en yaygın taciz vektörüdür ve Google Play UGC politikası yükünü
artırır. Arkadaş olmayan bir oyuncuya ilk temas **arkadaşlık isteği** ile
kurulur (isteğe mesaj eklenemez — ayrı karar, §19 S3).

**Oda listesi** yapılandırmadan gelir (`Chat:Rooms`), kullanıcı oda açamaz.
Aşama 2'de 3 oda yeterli: `tr-general`, `en-general`, `tr-beginners`.

### 4.2 Mesaj boru hattı

```
IChatHub.SendMessageAsync(SendMessageRequest)
  │
  ├─1 Doğrulama      : kanal kimliği biçimi, içerik uzunluğu (1..500),
  │                    kontrol karakteri yok, NFC normalize, boşluk sadeleştir
  ├─2 Yetki          : çağıran bu kanalın üyesi mi? (maç: koltuk sahibi mi?)
  │                    engel var mı? (gönderen→hedef veya hedef→gönderen)
  ├─3 Hız            : oyuncu+kanal token bucket, oyuncu global, IP
  │                    susturma aktifse → 2003 ChatMuted
  ├─4 Filtre         : IContentFilter → Allow / Mask / Reject
  ├─5 Kalıcılaştır   : ChatMessageEntity + (DM ise) MessageDeliveryEntity
  ├─6 Dağıt         : kanal grubuna OnChatMessage; çevrimdışı alıcıya kuyruk
  └─  Yanıt         : ChatMessageDto (MessageId, Sequence, ServerTimeUnixMs)
```

Adım 2'de engel kontrolü **sessiz** davranır: engellenmiş gönderen mesajı
göndermiş gibi `ChatMessageDto` alır ama `MessageId` gerçek değildir ve mesaj
hiçbir yere yazılmaz/dağıtılmaz. (Alternatif — açık hata dönmek — engelleyeni
ifşa eder; reddedildi.)

### 4.3 Idempotency

- İstemci her mesaja `ClientMessageId` (GUID v4, dize) koyar.
- Benzersiz indeks: `(SenderId, ClientMessageId)`.
- Aynı `ClientMessageId` tekrar gelirse **önceki sonuç** döner
  (`WasDuplicate = true`), yeni satır yazılmaz. Aşama 1'deki `ClientSeq`
  idempotency deseninin aynısı.

### 4.4 Sıralama ve boşluk tespiti

- Her kanalda monoton artan `Sequence` (kanal başına `long`).
- İstemci `(ChannelId, Sequence)` ile boşluk görürse
  `GetMessagesAsync(channelId, afterSequence, limit)` ile çeker.
- `Sequence` üretimi kanal başına tek bir sayaçtır; SQLite'ta
  `MAX(Sequence)+1` **kullanılmaz** (yarış koşulu). Bunun yerine kanal başına
  bellek içi `Interlocked.Increment` + başlangıçta DB'den okunan taban değer;
  sunucu yeniden başlarsa taban yeniden okunur. Ayrıntı §12.2.

### 4.5 İçerik kuralları

| Kural | Değer | Neden |
| --- | --- | --- |
| Uzunluk | 1–500 karakter (Unicode scalar) | Mobil klavye, kötüye kullanım |
| Biçimlendirme | Yok (markdown/HTML yorumlanmaz) | XSS yüzeyi sıfır |
| Bağlantı | `http://`, `https://`, `www.` içeren mesaj **reddedilir** (2004) | Kimlik avı, reklam |
| Kontrol karakteri | Reddedilir (satır sonu hariç; satır sonu boşluğa çevrilir) | Görsel kaos |
| Emoji | Serbest (Unicode) | — |
| Tekrar | Aynı karakter 8'den fazla tekrarlanırsa 3'e indirilir | Flood |
| Normalizasyon | NFC + boşluk sadeleştirme | Filtre atlatmayı zorlaştırır |

---

## 5. Küfür/uygunsuz içerik filtresi

### 5.1 Arayüz

```csharp
namespace Backgammon.Rules.Social   // saf C#, Unity ile paylaşılabilir
{
    public enum ContentFilterVerdict : byte
    {
        Allow = 0,
        Mask  = 1,   // metin *** ile maskelenir, mesaj yine gider
        Reject = 2,  // mesaj reddedilir, istemciye 2005 ContentRejected
    }

    public sealed class ContentFilterRequest
    {
        public string Text { get; set; }
        public string ChannelKind { get; set; }   // "match" | "room" | "dm"
        public string SenderPlayerId { get; set; }
    }

    public sealed class ContentFilterResult
    {
        public ContentFilterVerdict Verdict { get; set; }
        public string? SanitizedText { get; set; }  // Mask/Allow için nihai metin
        public string? MatchedRule { get; set; }    // günlüğe yazılır, istemciye GİTMEZ
    }

    public interface IContentFilter
    {
        ContentFilterResult Evaluate(ContentFilterRequest request);
    }
}
```

**Neden `Backgammon.Rules` içinde?** Filtre saf, deterministik ve Unity'de de
çalışabilir (istemcide ön kontrol için). Sunucu ve istemci **aynı** kelime
listesini ve aynı normalizasyonu kullanır; iki kopya olmaz. Bu, "kural kodu tek
kopya" ilkesinin doğal uzantısıdır.

### 5.2 Yer tutucu uygulama (tarihsel)

`PlaceholderContentFilter` — sınıf adında ve XML doc'unda **Placeholder**
olarak işaretli (Aşama 1'deki `PlaceholderGameRules` ile aynı desen):

- Kelime listesi `appsettings`'ten (`Chat:Filter:BlockedWords`) okunur, repoda
  **gerçek küfür listesi tutulmaz** (kültürel ve hukukî risk).
- Normalizasyon: küçük harf (Türkçe `I/ı/İ/i` dahil), diakritik sadeleştirme,
  leetspeak (`0→o, 1→i/l, 3→e, 4→a, 5→s, 7→t, @→a, $→s`), tekrar sadeleştirme,
  aradaki noktalama temizliği.
- Eşleşme: kelime sınırı + alt dize (kısa kelimeler için yalnızca tam kelime).
- Varsayılan davranış: `Mask`.

> **Durum:** Bu sınıf yalnızca testlerde ve davranış karşılaştırmasında
> kullanılır. Üretimde `ProfanityContentFilter` çalışır (§5.2.1).

### 5.2.1 Gerçek filtre — `ProfanityContentFilter` ✅ UYGULANDI

`Chat:Filter:Provider` varsayılanı `Profanity`'dir (ADR-036). Tasarım:

- **Normalizasyon önce** (`TextNormalizer`): küçük harf, Türkçe/Latin aksan
  katlama, leetspeak, ayırıcı atma, ardışık harf tekilleştirme. Her katlanmış
  karakter için orijinal aralık tutulur, böylece maskeleme orijinal metinde
  doğru yerde olur.
- **Üç eşleşme modu:** `Exact` (tam kelime), `Prefix` (kelime başı — Türkçe ek
  alması), `Anywhere` (sınır yok — yalnızca uzun terimler). Çok kelimeli
  terimler **zorunlu** olarak `Exact`.
- **Şiddet politikası:** sıradan küfür → `Mask`; hakaret/tehdit → `Reject`
  (susturma basamaklarına sayılır).
- **Beyaz liste:** eşleşmeyi içeren tam kelime katlanmış biçimde korunur
  (`sikke`, `piknik`, `gotik`, `amsterdam`).
- **Operasyon:** `Chat:Filter:AdditionalTerms` / `Whitelist` ile kod
  dağıtmadan terim eklenir (RUNBOOK §12.7).
- Kabul: `ProfanityFilterTests` + `TextNormalizerTests` (kaçış varyantları,
  indeks haritası, determinizm, iş parçacığı güvenliği, terim listesi
  tutarlılığı).

### 5.3 Gerçek sağlayıcıya geçiş

`IContentFilter` DI ile değiştirilir (tek satır). Harici servis gerekirse
`IAsyncContentFilter` ayrı arayüz olarak eklenir ve boru hattı adım 4 asenkron
olur; **sıcak yolda ağ çağrısı yapılmaz** kuralı korunur (sonuç önbelleklenir).

---

## 6. Hız sınırlama ve moderasyon

### 6.1 Katmanlar

| Katman | Anahtar | Varsayılan | Aşama |
| --- | --- | --- | --- |
| Bağlantı | bağlantı | 20 çağrı/sn, burst 40 | Aşama 1'de var (`LimitsOptions`) |
| Oyuncu + kanal | `(playerId, channelId)` | 1 mesaj / 2 sn, burst 3 | Yeni |
| Oyuncu global | `playerId` | 20 mesaj / 60 sn | Yeni |
| IP | `remoteIp` | 60 mesaj / 60 sn (yalnızca oda) | Yeni |
| Rapor | `playerId` | 10 rapor / 24 saat | Yeni |
| Arkadaşlık isteği | `playerId` | 20 istek / 24 saat | Yeni |

Uygulama: Aşama 1'deki `QuickChatRateLimiter` deseninin genelleştirilmiş hâli —
bellek içi token bucket, `TimeProvider` enjekte edilir (test edilebilirlik).

### 6.2 Otomatik susturma (escalation)

| İhlal sayısı (10 dk içinde) | Sonuç |
| --- | --- |
| 1–2 | Yalnızca hız sınırı hatası (2002) |
| 3 | **5 dakika** susturma |
| 4 | **1 saat** susturma |
| 5+ | **24 saat** susturma |

- Susturma `Players.MuteUntilUtc` alanında tutulur (kalıcı, yeniden başlatmaya
  dayanır).
- Susturma sırasında sohbet çağrıları `2003 ChatMuted` döner; **maç oynamayı
  engellemez** (yalnızca sohbet).
- Susturma sayacı `Players.ChatViolationCount` + `ChatViolationWindowStartUtc`.
- Yönetici susturmayı kaldırabilir (RUNBOOK prosedürü).

### 6.3 Neden susturma, neden ban değil

Otomatik **ban** yanlış pozitifte oyuncuyu tamamen kaybettirir. Susturma
kademeli ve geri alınabilir; gerçek ban yalnızca insan incelemesiyle
(`Reports` üzerinden) verilir.

---

## 7. Raporlama ve engelleme (Google Play UGC)

Google Play'in *Kullanıcı Tarafından Oluşturulan İçerik* politikası, UGC
barındıran uygulamalarda şunları **zorunlu** kılar:

1. Kullanıcıların uygunsuz içeriği ve kullanıcıları **bildirebilmesi**,
2. Kullanıcıları **engelleyebilmesi**,
3. İçeriğin **filtrelenmesi/moderasyonu**,
4. Kullanım şartlarının **kabulü** ve belgelenmesi.

Aşağıdaki tasarım dördünü de karşılar.

### 7.1 Raporlama

```csharp
public enum ReportTargetType : byte { Message = 0, Player = 1, Match = 2 }

public enum ReportReason : byte
{
    Spam = 0, Harassment = 1, HateSpeech = 2, SexualContent = 3,
    Violence = 4, Cheating = 5, Impersonation = 6, Other = 7,
}
```

- `ReportEntity`: hedef türü + hedef kimliği + sebep + isteğe bağlı not (≤500) +
  durum + zaman damgaları. **Değişmez** (yalnızca `Status`/`ReviewerNote`
  güncellenir).
- Aynı oyuncu aynı hedefi **bir kez** raporlayabilir (benzersiz indeks).
- Rapor hız limiti: 10 / 24 saat.
- **Otomatik gizleme:** bir mesaj **3 farklı** oyuncu tarafından raporlanırsa
  `ChatMessages.IsHidden = true` yapılır ve yeni okuyuculara gösterilmez
  (gönderen ve moderatör görmeye devam eder). İnsan incelemesi geri alabilir.
- Rapor edilen mesajın **anlık kopyası** (`ContentSnapshot`) saklanır; mesaj
  sonradan silinse bile inceleme yapılabilir.

### 7.2 Engelleme

- `BlockEntity(BlockerId, BlockedId, CreatedAtUtc)` — tek yönlü saklanır,
  **iki yönlü** uygulanır.
- Engelin etkileri:
  | Alan | Etki |
  | --- | --- |
  | DM | Her iki yönde de gönderim engellenir (sessiz) |
  | Oda mesajları | Engellenen kişinin mesajları engelleyene **gösterilmez** (dağıtımda filtre) |
  | Eşleştirme | Aynı anda kuyrukta olsalar bile **eşleştirilmezler** |
  | Arkadaşlık | İstek gönderilemez; mevcut arkadaşlık `Removed` olur |
  | Seyirci | Engellenen kişinin maçını seyredemez (opsiyonel, §19 S5) |
- Engel listesi istemciye `GetBlockedPlayersAsync` ile verilir (kendi listesi).
- Engelleme **sınırsızdır** (adet limiti yok); performans için `(BlockerId)`
  indeksi.

### 7.3 Kullanım şartları kabulü

- `Players.TermsAcceptedVersion` (int) + `TermsAcceptedAtUtc`.
- Sohbet uç noktaları, `TermsAcceptedVersion >= Chat:RequiredTermsVersion`
  değilse `2006 TermsNotAccepted` döner.
- Maç oynamak için şart kabulü **gerekmez** (Aşama 1 davranışı korunur);
  yalnızca UGC üreten uç noktalar için gerekir. Bu, mevcut oyuncuları
  kırmamak için bilinçli bir tercihtir.

### 7.4 Moderasyon işlemleri (Aşama 2'de panel yok)

`RUNBOOK.md`'ye eklenecek belgelenmiş prosedürler:

- Açık raporları listeleme (SQL).
- Mesajı gizleme / geri alma (SQL + `IsHidden`).
- Oyuncuyu susturma / susturmayı kaldırma (SQL + `MuteUntilUtc`).
- Oyuncuyu banlama (`Players.IsBanned` + JWT reddi).
- Her işlem Serilog denetim günlüğüne yazılır (`Audit` kategori, 1 yıl).

---

## 8. Mesaj kalıcılığı ve çevrimdışı teslim

### 8.1 Ne saklanır

| Kanal | Saklanır | Saklama süresi | Gerekçe |
| --- | --- | --- | --- |
| Maç | Evet | 90 gün | Şikâyet incelemesi |
| Özel (DM) | Evet | 90 gün | Şikâyet incelemesi, çevrimdışı teslim |
| Oda | Evet | 7 gün | Moderasyon; sonra toplu silme |

Silme işi `BG-DataRetention` adlı günlük zamanlanmış görevle yapılır (Aşama 2
uygulamasında eklenir; `BG-Backup-All` ile aynı desen).

### 8.2 Çevrimdışı teslim

- Yalnızca **DM** için gereklidir (maç mesajı maç bitince anlamsız, oda mesajı
  zaten geçmişe dönük okunur).
- `MessageDeliveryEntity(MessageId, RecipientId, DeliveredAtUtc?, ReadAtUtc?)`.
- Oyuncu çevrimdışıyken gelen DM için satır `DeliveredAtUtc = null` olarak
  yazılır.
- Oyuncu bağlanınca `IChatHub.HelloAsync()` çağırır; yanıt
  `HelloResultDto { PendingMessageCount, PendingFriendRequestCount,
  UnreadReportOutcomeCount, ServerTimeUnixMs }`.
- İstemci `GetPendingMessagesAsync(limit)` ile çeker; sunucu teslim edilenleri
  `DeliveredAtUtc` ile işaretler.
- **Üst sınır:** oyuncu başına en fazla **100** bekleyen mesaj. Aşılırsa en
  eski mesajlar teslim edilmeden silinir ve istemciye
  `PendingMessagesTruncated = true` bildirilir.
- **Sıra:** `(CreatedAtUtc, MessageId)`.

### 8.3 Neden ayrı `MessageDelivery` tablosu

`ChatMessages`'a `RecipientId`/`DeliveredAtUtc` kolonu eklemek DM'i
"tek alıcılı" varsayar; ileride grup DM veya oda üyeliği bazlı teslim
gerekirse şema kırılır. Ayrı tablo, teslimi **mesajdan bağımsız** tutar ve
Aşama 1'deki "maç oturumu bağlantıdan bağımsızdır" ilkesinin sohbet
karşılığıdır.

---

## 9. Arkadaş listesi

### 9.1 Model

`FriendshipEntity`:

| Kolon | Tip | Not |
| --- | --- | --- |
| `Id` | string(64) | GUID |
| `RequesterId` | string(64) | İsteği gönderen |
| `AddresseeId` | string(64) | İsteği alan |
| `PairKey` | string(129) | `min(id)+":"+max(id)` — **benzersiz** |
| `Status` | byte | `Pending=0, Accepted=1, Declined=2, Removed=3, Blocked=4` |
| `CreatedAtUtc` | datetime | |
| `RespondedAtUtc` | datetime? | |

`PairKey` benzersiz indeksi, aynı iki oyuncu arasında ikinci bir satırı
(çift yönlü istek) engeller. `RequesterId` yönü korur.

### 9.2 Kurallar

| Kural | Değer |
| --- | --- |
| Maksimum arkadaş | 200 |
| Maksimum bekleyen giden istek | 50 |
| İstek hız limiti | 20 / 24 saat |
| Kendine istek | Reddedilir (3001) |
| Engellenmiş tarafla istek | Reddedilir (3002) |
| İstek geri çekme | `Pending` → satır silinir |
| Reddetme | `Declined` (7 gün sonra silinir, tekrar denenebilir) |
| Arkadaşlıktan çıkarma | `Removed` (tekrar istek 24 saat sonra) |

### 9.3 Çevrimiçilik (presence)

- Aşama 1'deki `players` grubu zaten tüm bağlı oyuncuları tutuyor.
- `ISocialHub` bağlanınca oyuncunun arkadaşlarına `OnFriendPresenceChanged`
  yayınlanır (yalnızca **arkadaşlara**, herkese değil).
- Yayın hızı: oyuncu başına saniyede en fazla 1 presence olayı (debounce).
- **Gizlilik:** oyuncu `Players.HidePresence` ile çevrimiçiliğini
  gizleyebilir (varsayılan `false`).

### 9.4 Neden ayrı `ISocialHub`

`IChatHub` mesaj taşır; arkadaş/engel/rapor işlemleri **durum değiştiren**
CRUD çağrılarıdır ve farklı hız limitlerine tabidir. Ayrı hub, hız limitini ve
yetki kontrolünü sadeleştirir. Üç hub (maç, sohbet, sosyal) aynı bağlantı
üzerinde çalışabilir; MagicOnion aynı `GrpcChannel` üzerinde birden fazla hub'a
izin verir.

---

## 10. Seyirci modu (gecikmeli yayın)

### 10.1 Sözleşme

`PROTOCOL.md` §9'daki taslak korunur, ayrıntılandırılır:

```csharp
public interface ISpectatorHub : IStreamingHub<ISpectatorHub, ISpectatorReceiver>
{
    Task<SpectatorJoinResultDto> JoinAsSpectatorAsync(SpectatorJoinRequest request);
    Task LeaveSpectatorAsync(LeaveSpectatorRequest request);
    Task<SpectatorSnapshotDto> RequestSpectatorSnapshotAsync(RequestSnapshotRequest request);
    Task<SpectatorListDto> ListLiveMatchesAsync(ListLiveMatchesRequest request);
}

public interface ISpectatorReceiver
{
    void OnSpectatorSnapshot(SpectatorSnapshotDto snapshot);
    void OnSpectatorEvent(SpectatorEventDto spectatorEvent);
    void OnSpectatorMatchEnded(SpectatorMatchEndedDto ended);
}
```

### 10.2 Gecikmeli yayın — neden ve nasıl

**Neden zorunlu:** seyirci, zarı oyuncudan önce görürse Discord/Telegram
üzerinden rakibe iletir. Bu, oyunun bütün güvenilirliğini yok eder.

**Kural:** `Spectator:BroadcastDelayMs` **en az** `Match:TurnSeconds * 1000`
olmalıdır. Yapılandırma doğrulaması bunu zorunlu kılar (aksi hâlde sunucu
başlamaz). Varsayılan: 30 000 ms (30 sn), `TurnSeconds = 30` ile eşit.

**Uygulama deseni (maç aktörünü bloke etmez):**

```
MatchSession (aktör döngüsü)
   └─ spectatorQueue.TryWrite(new SpectatorEvent { EmitAtUnixMs = now + delay })
        └─ (dolu ise: sayaç artır, olay düşer — maç beklemez)

SpectatorBroadcastPump (maç başına tek arka plan görevi)
   └─ await Task.Delay(untilEmitAt, ct)  →  spectators:{matchId} grubuna yayın
```

- Kuyruk: `Channel<SpectatorEvent>` (bounded, kapasite 256, `DropOldest`).
- Pomp başına tek `Task`; maç bitince `CancellationToken` ile iptal.
- **Thread uyutma yok** (`Thread.Sleep` yasak) — Aşama 1'deki bot zamanlama
  kuralıyla aynı ilke.
- Seyirci sayısı 0 ise kuyruğa **hiç yazılmaz** (hızlı çıkış).

### 10.3 Seyircinin gördüğü / görmediği

| Görür | Görmez |
| --- | --- |
| Tahta, zarlar, hamleler, skor, hedef puan | Kısa mesajlar (`QuickChat`) |
| Oyuncu görünen adı + reytingi | Serbest metin sohbet |
| "Oyuncu ayrıldı" / "döndü" olayı | Kopma süresi, IP, cihaz bilgisi |
| Maç sonucu ve bitiş nedeni | `ClientSeq`, `StateVersion` geçmişi |

### 10.4 Limitler

| Limit | Varsayılan |
| --- | --- |
| Maç başına eşzamanlı seyirci | 50 |
| Oyuncu başına aynı anda izlenen maç | 3 |
| Seyirci katılma hızı | 5 / 60 sn |
| Yalnızca canlı maç | Evet (`Phase = Playing`) |

### 10.5 Grup yapısı

- `match:{matchId}` — oyuncular (yazma yetkili).
- `spectators:{matchId}` — seyirciler (yalnızca okuma).
- İki grup **ayrı**; seyirci `IBackgammonHub`'a erişemez (ayrı hub arayüzü,
  ayrı yetki filtresi).
- `MatchGroupRegistry`'ye `AddSpectator` / `RemoveSpectator` /
  `RemoveSpectatorGroup` eklenir.

---

## 11. Sıralama / lig

### 11.1 Lig kademeleri (türetilmiş, tablo yok)

| Kademe | Reyting |
| --- | --- |
| Bronz | < 1100 |
| Gümüş | 1100–1299 |
| Altın | 1300–1499 |
| Platin | 1500–1699 |
| Elmas | ≥ 1700 |

Saf fonksiyon (`LeagueTier.FromRating(int)`), `Backgammon.Rules` içinde —
istemci de aynı sonucu hesaplar, sunucudan gelmesi beklenmez.

### 11.2 Sezon

- `SeasonEntity(Id, Name, StartsAtUtc, EndsAtUtc, IsActive)`.
- Varsayılan sezon uzunluğu **90 gün**; sezon başında reyting
  `(rating + 1200) / 2` ile yumuşak sıfırlanır (soft reset).
- Sezon kapanışında `PlayerSeasonStats` dondurulur (değişmez).

### 11.3 Sorgular

| Sorgu | Kaynak | Önbellek |
| --- | --- | --- |
| Global ilk 100 | `LeaderboardSnapshots` (60 sn'de bir yenilenir) | Bellek, 60 sn |
| Arkadaşlar arası sıralama | `Players` + `Friendships` (canlı) | 30 sn |
| Oyuncunun kendi sırası | `LeaderboardSnapshots` | 60 sn |
| Sezon geçmişi | `PlayerSeasonStats` | 5 dk |

**Neden anlık hesaplama değil:** SQLite'ta `ORDER BY Rating` her istekte
tam tarama yapar. 10 000 oyuncuda bu, sohbet yazmalarıyla birleşince kabul
edilemez. Periyodik snapshot + bellek önbelleği, yazma yolunu hiç etkilemez.

### 11.4 Bot maçları

ADR-012 gereği bot maçları **reytinge sayılmaz**; `MatchEntity.RatingApplied`
zaten bunu garanti ediyor. Sıralamada botlar **görünmez**
(`Players.IsBot = true` filtrelenir).

---

## 12. Veri modeli

### 12.1 Genel bakış

```
Players ──┬──< Friendships >── Players
          ├──< Blocks >── Players
          ├──< ChatMessages >── ChatRooms
          ├──< MessageDeliveries >── ChatMessages
          ├──< Reports
          ├──< PlayerSeasonStats >── Seasons
          └──< RatingHistory (Aşama 1)

Matches ──< MatchDiceRolls (Aşama 1)
        ──< MatchMoves     (Aşama 1)
        ──< ChatMessages   (channel = match:{id})
```

**9 yeni tablo**, **7 yeni kolon** (mevcut `Players` üzerinde). Aşama 1
tabloları **değişmez** (yalnızca `Players`'a nullable/varsayılanlı kolon eklenir).

### 12.2 `ChatMessages`

| Kolon | Tip | Kısıt | Not |
| --- | --- | --- | --- |
| `Id` | string(64) | PK | Sunucu üretir (GUID) |
| `ChannelId` | string(160) | NOT NULL | `match:{id}` / `room:{id}` / `dm:{a}:{b}` |
| `ChannelKind` | byte | NOT NULL | `Match=0, Room=1, Direct=2` |
| `Sequence` | long | NOT NULL | Kanal içinde monoton |
| `SenderId` | string(64) | NOT NULL | |
| `SenderDisplayName` | string(32) | NOT NULL | O anki ad (donmuş kopya) |
| `Content` | string(2000) | NOT NULL | Filtrelenmiş nihai metin |
| `OriginalContent` | string(2000) | NULL | Yalnızca `Mask`/`Reject` durumunda, moderasyon için |
| `ClientMessageId` | string(64) | NOT NULL | Idempotency |
| `IsHidden` | bool | NOT NULL | Otomatik/elle gizleme |
| `CreatedAtUtc` | datetime | NOT NULL | Sunucu saati |

İndeksler:
- `UNIQUE (SenderId, ClientMessageId)` — idempotency
- `UNIQUE (ChannelId, Sequence)` — sıra bütünlüğü
- `(ChannelId, CreatedAtUtc DESC)` — sayfalama
- `(CreatedAtUtc)` — saklama süresi temizliği

**`Sequence` üretimi:** kanal başına bellek içi sayaç
(`ConcurrentDictionary<string, StrongBox<long>>`), ilk erişimde
`SELECT MAX(Sequence) FROM ChatMessages WHERE ChannelId = @id` ile tohumlanır,
sonra `Interlocked.Increment`. Kanal başına yazma zaten tek bir aktör
tarafından serileştirilir (§12.12), bu yüzden çakışma yoktur.

### 12.3 `MessageDeliveries`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | long | PK, autoincrement |
| `MessageId` | string(64) | NOT NULL, FK → `ChatMessages.Id` |
| `RecipientId` | string(64) | NOT NULL |
| `DeliveredAtUtc` | datetime | NULL |
| `ReadAtUtc` | datetime | NULL |

İndeksler: `UNIQUE (MessageId, RecipientId)`,
`(RecipientId, DeliveredAtUtc)` — bekleyen mesaj sorgusu.

### 12.4 `ChatRooms`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | string(32) | PK (`tr-general`) |
| `DisplayName` | string(64) | NOT NULL |
| `Language` | string(8) | NOT NULL |
| `IsEnabled` | bool | NOT NULL |
| `MaxMembers` | int | NOT NULL, varsayılan 200 |
| `CreatedAtUtc` | datetime | NOT NULL |

Odalar **yapılandırmadan** tohumlanır (`Chat:Rooms`), kullanıcı oda açamaz.
Üyelik **kalıcı değildir** (bellek içi); oda sohbeti geçmişe dönük okunabilir.

### 12.5 `Friendships`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | string(64) | PK |
| `RequesterId` | string(64) | NOT NULL |
| `AddresseeId` | string(64) | NOT NULL |
| `PairKey` | string(129) | NOT NULL, **UNIQUE** |
| `Status` | byte | NOT NULL |
| `CreatedAtUtc` | datetime | NOT NULL |
| `RespondedAtUtc` | datetime | NULL |

İndeksler: `UNIQUE (PairKey)`, `(RequesterId, Status)`,
`(AddresseeId, Status)`.

### 12.6 `Blocks`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | long | PK |
| `BlockerId` | string(64) | NOT NULL |
| `BlockedId` | string(64) | NOT NULL |
| `CreatedAtUtc` | datetime | NOT NULL |

İndeksler: `UNIQUE (BlockerId, BlockedId)`, `(BlockedId)` — ters yön kontrolü.

### 12.7 `Reports`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | string(64) | PK |
| `ReporterId` | string(64) | NOT NULL |
| `TargetType` | byte | NOT NULL |
| `TargetId` | string(64) | NOT NULL |
| `TargetPlayerId` | string(64) | NULL | Hızlı sorgu için türetilmiş |
| `Reason` | byte | NOT NULL |
| `Note` | string(500) | NULL |
| `ContentSnapshot` | string(2000) | NULL | Rapor anındaki mesaj metni |
| `Status` | byte | NOT NULL | `Open=0, Reviewing=1, Actioned=2, Dismissed=3` |
| `CreatedAtUtc` | datetime | NOT NULL |
| `ReviewedAtUtc` | datetime | NULL |
| `ReviewerNote` | string(500) | NULL |

İndeksler: `UNIQUE (ReporterId, TargetType, TargetId)`,
`(Status, CreatedAtUtc)`, `(TargetId)` — "kaç kişi raporladı" sayımı.

### 12.8 `Seasons`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | string(32) | PK (`2026-Q1`) |
| `Name` | string(64) | NOT NULL |
| `StartsAtUtc` | datetime | NOT NULL |
| `EndsAtUtc` | datetime | NOT NULL |
| `IsActive` | bool | NOT NULL |

İndeks: `UNIQUE (IsActive)` filtrelenmiş (tek aktif sezon).

### 12.9 `PlayerSeasonStats`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | long | PK |
| `SeasonId` | string(32) | NOT NULL |
| `PlayerId` | string(64) | NOT NULL |
| `Rating` | int | NOT NULL |
| `PeakRating` | int | NOT NULL |
| `GamesPlayed` | int | NOT NULL |
| `GamesWon` | int | NOT NULL |
| `FinalRank` | int | NULL | Sezon kapanışında doldurulur |

İndeksler: `UNIQUE (SeasonId, PlayerId)`, `(SeasonId, Rating DESC)`.

### 12.10 `LeaderboardSnapshots`

| Kolon | Tip | Kısıt |
| --- | --- | --- |
| `Id` | long | PK |
| `Scope` | byte | NOT NULL | `Global=0, Season=1` |
| `SeasonId` | string(32) | NULL |
| `Rank` | int | NOT NULL |
| `PlayerId` | string(64) | NOT NULL |
| `DisplayName` | string(32) | NOT NULL |
| `Rating` | int | NOT NULL |
| `GamesPlayed` | int | NOT NULL |
| `GeneratedAtUtc` | datetime | NOT NULL |

İndeksler: `(Scope, SeasonId, Rank)`, `(GeneratedAtUtc)` — eski nesil temizliği.

### 12.11 `Players` üzerindeki yeni kolonlar

| Kolon | Tip | Varsayılan | Amaç |
| --- | --- | --- | --- |
| `MuteUntilUtc` | datetime? | NULL | Sohbet susturma |
| `ChatViolationCount` | int | 0 | Escalation sayacı |
| `ChatViolationWindowStartUtc` | datetime? | NULL | 10 dk penceresi |
| `TermsAcceptedVersion` | int | 0 | UGC şart kabulü |
| `TermsAcceptedAtUtc` | datetime? | NULL | |
| `HidePresence` | bool | false | Çevrimiçilik gizleme |
| `IsBanned` | bool | false | İnsan kararıyla ban |

> **Not:** `IsBanned` Aşama 1'de yoktu. Ban, JWT üretiminde ve hub bağlantı
> doğrulamasında kontrol edilir; mevcut oyuncular için varsayılan `false`
> olduğundan davranış değişmez.

### 12.12 Yazma serileştirmesi (SQLite için kritik)

SQLite tek yazıcı destekler. Sohbet, Aşama 1'e göre **~10× daha fazla yazma**
üretir. Bu yüzden:

- **Kanal başına tek aktör.** Her `ChannelId` için bir `Channel<ChatWrite>`
  ve tek bir tüketici görevi. Aynı kanala yazma serileştirilir, `Sequence`
  üretimi güvenli olur.
- **Toplu yazma (batching).** Aktör, kuyruktaki mesajları **50 ms** pencerede
  toplayıp tek `SaveChanges` ile yazar. 20 mesaj/sn'lik bir odada bu, saniyede
  20 işlem yerine ~20 işlem/50 ms → **~1 işlem** demektir.
- **WAL modu** zaten açık (ADR-023), `busy_timeout=15000`.
- **Eşik:** sohbet yükü ölçümü Aşama 2 kabul kriteridir (§18.2). Ölçüm
  sonucu SQLite'ın yetmediğini gösterirse **PostgreSQL'e geçiş** tetiklenir
  (ADR-009'daki soyutlama bunu zaten mümkün kılıyor; bağlantı dizesi +
  `UseNpgsql` değişikliği).

### 12.13 Migration stratejisi

- **Tek EF Core migration: `InitialSchema`.** Aşama 1'de şema `EnsureCreated()`
  ile üretiliyordu, yani hiç migration geçmişi yoktu. Bu yüzden ilk migration
  Aşama 1 + Aşama 2 şemasının **tamamını** oluşturur; sonraki değişiklikler
  artımlı migration olarak eklenir.
- Tüm yeni tablolar **ek**; mevcut tablolarda yalnızca nullable/varsayılanlı
  kolon eklenir → geriye dönük uyumlu, veri kaybı yok.
- Üretimde migration **elle** çalıştırılır (`dotnet ef database update`),
  otomatik `Migrate()` **kullanılmaz** (geri alma zorluğu). Bu,
  `Database:AutoMigrate=false` ile yapılandırılır; `Database:FailOnPendingMigrations=true`
  olduğu için bekleyen migration varsa sunucu **başlamaz** ve net hata verir.
  Geliştirmede `AutoMigrate=true` olduğundan sunucu açılışta uygular.
- Migration öncesi `BG-Backup-All` elle tetiklenir (RUNBOOK §11.1).
- `EnsureCreated()` ile üretilmiş **eski bir geliştirme veritabanı** varsa
  baseline gerekir: `__EFMigrationsHistory` tablosuna `InitialSchema` satırı
  elle eklenir (RUNBOOK §12.2). Üretimde böyle bir veritabanı yok — oyun
  sunucusu canlıya hiç kurulmadı.

---

## 13. Protokol eklemeleri

### 13.1 Sürüm

`ProtocolVersion.Current` **1 → 2**. İstemci `HelloAsync` yanıtındaki
`ServerProtocolVersion` ile karşılaştırır; uyumsuzsa kullanıcıya "güncelle"
ekranı gösterilir. Aşama 1'deki sürüm anlaşması mekanizması aynen kullanılır.

### 13.2 Yeni hub'lar

| Hub | Amaç | Yetki |
| --- | --- | --- |
| `IChatHub` | Mesaj gönder/al, kanala katıl/ayrıl, bekleyen mesajlar | JWT + kanal üyeliği |
| `ISocialHub` | Arkadaş, engel, rapor, şart kabulü, presence | JWT |
| `ISpectatorHub` | Canlı maç listesi, seyirci katılımı, snapshot | JWT (opsiyonel misafir) |

`IBackgammonHub` **değişmez** (yeni metot eklenmez).

### 13.3 Yeni DTO'lar (özet)

```
ChatMessageDto            { MessageId, ChannelId, ChannelKind, Sequence,
                            SenderId, SenderDisplayName, Content,
                            ServerTimeUnixMs, IsMine }
SendMessageRequest        { ChannelId, ClientMessageId, Content }
SendMessageResultDto      { Message, WasDuplicate, WasMasked }
GetMessagesRequest        { ChannelId, AfterSequence, Limit }
GetMessagesResultDto      { Messages[], HasMore }
JoinChannelRequest        { ChannelId }
ChannelMemberDto          { PlayerId, DisplayName, Rating, IsOnline }
HelloResultDto            { PendingMessageCount, PendingFriendRequestCount,
                            ServerProtocolVersion, ServerTimeUnixMs }
GetPendingMessagesRequest { Limit }
PendingMessagesResultDto  { Messages[], Truncated }

FriendRequestDto          { FriendshipId, PlayerId, DisplayName, Rating,
                            Direction, Status, CreatedAtUnixMs }
SendFriendRequest         { TargetPlayerId }
RespondFriendRequest      { FriendshipId, Accept }
FriendListDto             { Friends[], PendingIncoming[], PendingOutgoing[] }
PresenceChangedDto        { PlayerId, IsOnline }

BlockPlayerRequest        { TargetPlayerId }
BlockedPlayerDto          { PlayerId, DisplayName, BlockedAtUnixMs }

SubmitReportRequest       { TargetType, TargetId, Reason, Note }
ReportResultDto           { ReportId, Status }

AcceptTermsRequest        { TermsVersion }

SpectatorJoinRequest      { MatchId }
SpectatorJoinResultDto    { MatchId, SpectatorCount, DelayMs, Snapshot }
SpectatorSnapshotDto      { State, White, Black, DelayMs, SpectatorCount }
SpectatorEventDto         { MatchId, Kind, StateVersion, State, EmitAtUnixMs }
SpectatorMatchEndedDto    { MatchId, Winner, EndReason, Score }
LiveMatchDto              { MatchId, WhiteName, BlackName, WhiteRating,
                            BlackRating, Score, SpectatorCount, StartedAtUnixMs }
```

### 13.4 Yeni hata kodları

| Kod | Ad | Anlam |
| --- | --- | --- |
| 2001 | `ChatChannelNotFound` | Kanal yok / erişilemez |
| 2002 | `ChatRateLimited` | Hız sınırı aşıldı |
| 2003 | `ChatMuted` | Susturma aktif |
| 2004 | `ChatContentInvalid` | Uzunluk/bağlantı/kontrol karakteri |
| 2005 | `ChatContentRejected` | Filtre reddetti |
| 2006 | `TermsNotAccepted` | UGC şartları kabul edilmemiş |
| 2007 | `ChatChannelFull` | Oda kapasitesi dolu |
| 3001 | `FriendSelfNotAllowed` | Kendine istek |
| 3002 | `FriendBlocked` | Engel nedeniyle imkânsız |
| 3003 | `FriendLimitReached` | 200 sınırı |
| 3004 | `FriendRequestLimitReached` | 50 bekleyen istek |
| 3005 | `FriendRequestNotFound` | İstek yok / süresi geçmiş |
| 4001 | `ReportDuplicate` | Aynı hedef zaten raporlandı |
| 4002 | `ReportRateLimited` | 10/24 saat aşıldı |
| 4003 | `ReportTargetNotFound` | Hedef yok |
| 5001 | `SpectatorDisabled` | `Spectator:Enabled = false` |
| 5002 | `SpectatorMatchNotLive` | Maç canlı değil |
| 5003 | `SpectatorLimitReached` | 50 seyirci / 3 maç sınırı |
| 5004 | `SpectatorNotAllowed` | Engel veya yetki |

Mevcut `1xxx` aralığı (Aşama 1) korunur; yeni kodlar çakışmaz.

### 13.5 `MatchEventKind` değişmez

Sohbet olayları maç grubuna **gönderilmez**; `IChatHub` üzerinden gider.
Böylece Aşama 1 istemcisi hiç etkilenmez.

---

## 14. Yapılandırma eklemeleri

```jsonc
{
  "Chat": {
    "Enabled": true,
    "RequiredTermsVersion": 1,
    "MaxContentLength": 500,
    "MaxMessagesPerChannelPerSecond": 0.5,   // 1 mesaj / 2 sn
    "ChannelBurst": 3,
    "MaxMessagesPerMinute": 20,
    "MaxPendingMessages": 100,
    "BatchWindowMs": 50,
    "Retention": { "MatchDays": 90, "DirectDays": 90, "RoomDays": 7 },
    "Rooms": [
      { "Id": "tr-general",   "DisplayName": "Genel",     "Language": "tr", "MaxMembers": 200 },
      { "Id": "tr-beginners", "DisplayName": "Yeni Oyuncular", "Language": "tr", "MaxMembers": 100 },
      { "Id": "en-general",   "DisplayName": "General",   "Language": "en", "MaxMembers": 200 }
    ],
    "Filter": {
      "Provider": "Placeholder",
      "DefaultVerdict": "Mask",
      "BlockedWords": []          // repoda tutulmaz; ortam değişkeni/user-secrets
    }
  },
  "Social": {
    "MaxFriends": 200,
    "MaxPendingOutgoing": 50,
    "FriendRequestsPerDay": 20,
    "PresenceDebounceMs": 1000
  },
  "Moderation": {
    "ReportsPerDay": 10,
    "AutoHideReportThreshold": 3,
    "MuteEscalation": [
      { "Violations": 3, "Minutes": 5 },
      { "Violations": 4, "Minutes": 60 },
      { "Violations": 5, "Minutes": 1440 }
    ]
  },
  "Spectator": {
    "Enabled": false,
    "BroadcastDelayMs": 30000,
    "MaxSpectatorsPerMatch": 50,
    "MaxWatchedMatchesPerPlayer": 3,
    "JoinPerMinute": 5
  },
  "Leaderboard": {
    "SnapshotIntervalSeconds": 60,
    "TopCount": 100,
    "SeasonLengthDays": 90
  }
}
```

**Doğrulama kuralı (zorunlu):** `Spectator:BroadcastDelayMs >= Match:TurnSeconds * 1000`.
Aksi hâlde `ValidateOnStart` ile sunucu **başlamaz** ve net hata verir.

---

## 15. Güvenlik ve kötüye kullanım

| Tehdit | Önlem |
| --- | --- |
| Başkasının kanalına yazma | Her hub metodunda kanal üyeliği kontrolü; kanal kimliği istemciden gelse de **sunucu** doğrular |
| Mesaj flood | 4 katmanlı hız sınırı + otomatik susturma (§6) |
| Küfür/nefret | `IContentFilter` + rapor + otomatik gizleme |
| Kimlik avı bağlantısı | Bağlantı içeren mesaj reddi (§4.5) |
| Taciz (engel atlatma) | Engel iki yönlü; engellenen taraf sessizce yok sayılır |
| Rapor bombardımanı | 10/24 saat + hedef başına tek rapor |
| Seyirci ile hile | Zorunlu yayın gecikmesi ≥ tur süresi (§10.2) |
| Mesaj boyutu | `Limits:MaxMessageBytes` (64 KB) + `MaxContentLength` (500) |
| Yığın izi sızıntısı | Aşama 1'deki `GameErrorFilter` + `IsReturnExceptionStackTraceInErrorDetail=false` aynen geçerli |
| SQL enjeksiyonu | EF Core parametreli sorgular; ham SQL yalnızca sabit metin |
| XSS | Sunucu HTML üretmez; istemci metni düz gösterir (Unity `Text`, zengin metin kapalı) |
| İkinci cihaz | Aşama 1 davranışı korunur (eski bağlantı düşürülür) |

**Yetki matrisi (her hub metodu için):**

| Metot | Gerekli |
| --- | --- |
| `SendMessageAsync` | JWT + kanal üyeliği + şart kabulü + susturma yok |
| `GetMessagesAsync` | JWT + kanal üyeliği |
| `JoinChannelAsync` | JWT + kanal var + kapasite + engel yok |
| `SendFriendRequestAsync` | JWT + hedef var + engel yok + limit |
| `SubmitReportAsync` | JWT + hedef var + tekrar yok + limit |
| `JoinAsSpectatorAsync` | JWT + maç canlı + limit + engel yok |

---

## 16. KVKK / gizlilik etkisi

`docs/PRIVACY.md` §1 veri envanterine **eklenecek** satırlar:

| # | Veri | Kategori | Kaynak | Amaç | Hukukî temel | Saklama |
| --- | --- | --- | --- | --- | --- | --- |
| 11 | Sohbet mesajı (maç) | Kişisel (içerik) | Kullanıcı | İletişim, şikâyet incelemesi | Sözleşmenin ifası | 90 gün |
| 12 | Sohbet mesajı (özel) | Kişisel (içerik) | Kullanıcı | İletişim, çevrimdışı teslim | Sözleşmenin ifası | 90 gün |
| 13 | Sohbet mesajı (oda) | Kişisel (içerik) | Kullanıcı | Topluluk, moderasyon | Meşru menfaat | 7 gün |
| 14 | Arkadaş ilişkisi | Takma adlı | Kullanıcı | Sosyal graf | Sözleşmenin ifası | İlişki bitince 30 gün |
| 15 | Engel listesi | Takma adlı | Kullanıcı | Güvenlik | Meşru menfaat | Engel kalkana kadar |
| 16 | Şikâyet kaydı | Takma adlı | Kullanıcı | Moderasyon, yasal ispat | Yasal yükümlülük | **3 yıl** |
| 17 | Susturma/ban kaydı | Takma adlı | Sunucu | Moderasyon | Meşru menfaat | **1 yıl** |
| 18 | Şart kabulü (sürüm + zaman) | Takma adlı | Kullanıcı | Yasal ispat | Yasal yükümlülük | Hesap silinene kadar + 3 yıl |

**Hesap silme davranışı (Aşama 2):**

- `ChatMessages.SenderId` → `deleted-player` sentinel, `SenderDisplayName` →
  `"Silinmiş oyuncu"`, `Content` → `"[silindi]"`. **Satır silinmez** —
  karşı tarafın konuşma bütünlüğü korunur, kişisel veri kalmaz.
- `Friendships`, `Blocks`, `MessageDeliveries` → **fiziksel silme**.
- `Reports` → `ReporterId` sentinel'e çevrilir, **3 yıl** saklanır (yasal).
- `PlayerSeasonStats` → `PlayerId` sentinel, reyting geçmişi korunur
  (sıralama bütünlüğü).

**Veri işleyen:** yok (harici servis kullanılmıyor). Filtre sağlayıcısı
ileride harici olursa `PRIVACY.md` §4 güncellenir.

---

## 17. Aşama 1'e etkisi (kırılma analizi)

| Aşama 1 dosyası | Değişiklik | Tür |
| --- | --- | --- |
| `Contracts/Hubs/IBackgammonHub.cs` | **Yok** | — |
| `Contracts/Dto/MatchDtos.cs` | **Yok** (`MatchEventKind` sabit) | — |
| `Contracts/Protocol/ProtocolVersion.cs` | `1 → 2` | Tek satır |
| `Contracts/Protocol/ErrorCode.cs` | Yeni kodlar | Ek |
| `Contracts/Dto/ChatDtos.cs` | `QuickChatCatalog` korunur; yeni DTO'lar **ayrı dosyalara** | Ek |
| `Rules/` | `Social/IContentFilter.cs`, `Social/LeagueTier.cs` | Ek |
| `Server/Matches/MatchSession.cs` | Seyirci kuyruğuna `TryWrite` (tek çağrı) | Ek |
| `Server/Matches/MatchGroupRegistry.cs` | `AddSpectator`/`RemoveSpectator` | Ek |
| `Server/Data/BackgammonDbContext.cs` | 11 `DbSet` + konfigürasyon | Ek |
| `Server/Configuration/ServerOptions.cs` | 5 yeni bölüm | Ek |
| `Server/Program.cs` | Yeni hub ve servis kayıtları | Ek |
| `Client/BackgammonClient.cs` | Sohbet/sosyal/seyirci istemcileri **ayrı sınıflar**; `BackgammonClient` dokunulmaz | Ek |
| `TestClient/` | Yeni senaryolar | Ek |
| `Tests/` | Yeni test dosyaları | Ek |

**Sonuç:** Aşama 1'in hiçbir davranışı değişmez. `ProtocolVersion` artışı
tek istisnadır ve Aşama 1 istemcisi zaten sürüm kontrolü yapıyor.

---

## 18. Uygulama sırası (onay sonrası)

Her adım kendi kabul kriteriyle biter; her adım sonunda **DUR** ve onay.

> **Durum (2026-11-15):** 18.1 – 18.7 sunucu tarafında **uygulandı** ve test edildi
> (144/144 test yeşil, 0 uyarı). 18.8 kısmen tamamlandı: `PROTOCOL.md` §9–§13 yazıldı,
> `ARCHITECTURE.md` §11/§11.1/§15 güncellendi, `RUNBOOK.md` §12.6 eklendi.
> `UNITY_INTEGRATION.md` sohbet/seyirci bölümü ve `PRIVACY.md` §1 güncellemesi
> **açık**. `Backgammon.Client` sarmalayıcıları bilinçli olarak ertelendi.

### 18.1 Veri modeli + migration — ✅ UYGULANDI
- 9 yeni tablo, `PlayerEntity` üzerinde 7 yeni kolon, tek `InitialSchema` migration
  (Aşama 1 `EnsureCreated()` kullandığı için `__EFMigrationsHistory` boştu; bu yüzden
  artımlı migration yerine tam şema baseline'ı üretildi — ADR-034).
- `DateTimeOffset` → Unix ms `long` dönüşümü zorunlu oldu: SQLite `DateTimeOffset`
  aralık karşılaştırmasını çeviremiyor (`ApplyUtcTimestampConvention`).
- Kabul: `DatabaseSchemaTests` (5 test) şema sürüklenmesini ve tablo varlığını doğrular.

### 18.2 Sohbet çekirdeği — ✅ UYGULANDI
- `IChatHub`, `ChatService`, `ChatWritePipeline` (kanal aktörü + 50 ms toplu yazma),
  `ChatRateLimiter`, `ChatGroupRegistry`, `ProfanityContentFilter`, susturma
  yükseltmesi.
- Kabul: `ChatPipelineTests` (hız sınırı, idempotency, boşluksuz sıra, batch hata
  davranışı) + `Stage2IntegrationTests` (iki istemci maç içi ve odada mesajlaşır).
- **Açık:** 200 eşzamanlı oda kullanıcısı yük testi (Aşama 1 yük testi altyapısı
  `LoadScenarios` üzerine kurulacak). Bu ölçüm PostgreSQL kararını verir.

### 18.3 Çevrimdışı teslim — ✅ UYGULANDI
- `MessageDeliveryEntity`, `HelloAsync` sayaçları, `GetPendingMessagesAsync`,
  `Chat:MaxPendingMessages` (100) sınırı ve `Truncated` bayrağı.

### 18.4 Arkadaş + engel — ✅ UYGULANDI
- `ISocialHub`, `FriendshipEntity`, `BlockEntity`, `PresenceService`
  (`Social:PresenceDebounceMs`), `Social:MaxFriends` / `MaxPendingOutgoing` /
  `FriendRequestsPerDay` limitleri.
- Engel eşleştirmeyi, DM'i ve seyirciyi kapatır (`IsBlockedEitherWayAsync`).

### 18.5 Rapor + moderasyon — ✅ UYGULANDI
- `ReportEntity`, `Moderation:AutoHideReportThreshold` (3 farklı şikâyetçi),
  `ReportsPerDay` (10), `MuteEscalation` kuralları, `ChatRetentionService`.
- Kabul: `Stage2ServiceTests.ReportServiceTests`.

### 18.6 Seyirci — ✅ UYGULANDI
- `ISpectatorHub`, `SpectatorBroadcastService` (gecikmeli pompa),
  `SpectatorGroupRegistry`, canlı maç listesi.
- Kabul: `SpectatorDelayTests` gecikmenin `BroadcastDelayMs`'e uyduğunu ve maç
  aktörünü bloklamadığını doğrular; `SpectatorOptionsValidator` yanlış
  yapılandırmada sunucuyu **başlatmaz**.

### 18.7 Sıralama / lig — ✅ UYGULANDI
- `SeasonEntity`, `PlayerSeasonStatEntity`, `LeaderboardSnapshotEntity`,
  `LeagueTier` (Rules içinde), `LeaderboardSnapshotService` (60 sn),
  `SeasonService` (yumuşak sıfırlama + `FinalRank`).
- Kabul: `Stage2RulesTests.LeagueTierTests` + `Stage2IntegrationTests` sıralama
  okuması; botlar listede yok.

### 18.8 Dokümanlar + Unity — ⏳ KISMEN
- ✅ `PROTOCOL.md` §9–§13 (dört hub'ın tam sözleşmesi + yeni hata kodları).
- ✅ `ARCHITECTURE.md` §11, §11.1 (bileşen haritası), §15, R17–R21.
- ✅ `RUNBOOK.md` §12.6 (migration), §6 (yedekleme).
- ⏳ `UNITY_INTEGRATION.md` sohbet/seyirci bölümü.
- ⏳ `PRIVACY.md` §1 veri envanterine sohbet/şikâyet/arkadaşlık satırları.
- ⏳ `Backgammon.Client` Stage 2 sarmalayıcıları (bilinçli erteleme).

---

## 19. Riskler ve açık sorular

### Riskler

| # | Risk | Etki | Olasılık | Azaltma |
| --- | --- | --- | --- | --- |
| S1 | SQLite yazma darboğazı (sohbet 10× yazma) | Yüksek | Orta | Kanal aktörü + 50 ms toplu yazma; §18.2 yük testi eşiği; gerekirse PostgreSQL |
| S2 | Türkçe küfür filtresinde yanlış pozitif | Orta | Yüksek | Varsayılan `Mask` (reddetme değil); kelime listesi yapılandırmada; kullanıcı raporu ile geri bildirim |
| S3 | DM taciz | Yüksek | Orta | DM yalnızca arkadaşlar arasında; istek hız limiti; engel |
| S4 | Seyirci gecikmesi yanlış yapılandırılır → hile | Kritik | Düşük | `ValidateOnStart` ile zorunlu alt sınır; test |
| S5 | Seyirci üzerinden hedef gösterme (stream sniping) | Orta | Orta | Engel kontrolü; seyirci listesi oyuncuya gösterilmez |
| S6 | Rapor bombardımanı ile masum oyuncunun gizlenmesi | Orta | Orta | 3 farklı rapor eşiği + insan incelemesi + itiraz yolu |
| S7 | Mesaj saklama süresi temizliği çalışmazsa disk büyür | Orta | Orta | `BG-DataRetention` görevi + `BG-Backup-All` disk koruması + izleme |
| S8 | `ProtocolVersion` 2'ye çıkış eski istemcileri kırar | Düşük | Düşük | Sürüm kontrolü zaten var; mağaza güncellemesi zorunlu kılınır |
| S9 | Oda sohbeti moderasyonsuz kalır (7 gün sonra siliniyor) | Orta | Orta | Rapor anında `ContentSnapshot` saklanır; silme sonrası da inceleme mümkün |

### Açık sorular — **KAPANDI (2026-11-15, kullanıcı onayı)**

Kullanıcı 2026-11-15'te "önerilerini gerçekleştir" talimatıyla aşağıdaki
sekiz maddenin tamamını onayladı. Uygulama bu kararlara göre yapılır.

| # | Soru | Karar (onaylandı) |
| --- | --- | --- |
| S1 | Oda sohbeti Aşama 2'de olsun mu? | **Evet**, 3 oda ile sınırlı: `tr-general`, `tr-beginners`, `en-general` |
| S2 | DM yalnızca arkadaşlar arasında mı? | **Evet** — arkadaş olmayan hedefe DM reddedilir (`NotFriends`) |
| S3 | Arkadaşlık isteğine mesaj eklenebilsin mi? | **Hayır** — istek gövdesinde metin alanı yok |
| S4 | Sezon uzunluğu 90 gün uygun mu? | **Evet**, `Leaderboard:SeasonDays` ile yapılandırılabilir |
| S5 | Engellenen oyuncunun maçı seyredilebilsin mi? | **Hayır** — engel varsa seyirci katılımı reddedilir |
| S6 | Yönetim paneli Aşama 2'de gerekli mi? | **Hayır** — RUNBOOK §12 SQL prosedürleri yeterli; panel Aşama 3 |
| S7 | Yaş doğrulaması gerekli mi? | **Hayır** — mağaza beyanı 13+; yaş kapısı yok |
| S8 | Uçtan uca şifreleme gerekli mi? | **Hayır** — moderasyonu imkânsız kılar; TLS yeterli |

---

## 20. Kararlar (ADR adayları)

`DECISIONS.md`'ye eklendi (ADR-027 … ADR-033):

- **ADR-027** — Sohbet ayrı hub (`IChatHub`), maç hub'ına metot eklenmez.
- **ADR-028** — `IContentFilter` `Backgammon.Rules` içinde (tek kopya ilkesi).
- **ADR-029** — DM yalnızca arkadaşlar arasında.
- **ADR-030** — Kanal başına aktör + 50 ms toplu yazma (SQLite yazma serileştirmesi).
- **ADR-031** — Seyirci yayın gecikmesi ≥ tur süresi (zorunlu doğrulama).
- **ADR-032** — Sıralama periyodik snapshot ile (anlık `ORDER BY` yok).
- **ADR-033** — Hesap silmede sohbet mesajı tombstone (fiziksel silme değil).

---

*Tasarım onaylandı (2026-11-15). Uygulama §18 sırasıyla yapılıyor.*