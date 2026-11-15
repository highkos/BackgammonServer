# Backgammon Server — Protokol

> Durum: **Aşama 0 taslağı**. Aşama 1'de `Backgammon.Contracts` içinde birebir
> uygulanacak tel formatı. Sürüm: `ProtocolVersion.Current = 1`.

## 1. Taşıma katmanı

| Öğe | Değer |
| --- | --- |
| Taşıma | gRPC over HTTP/2 (MagicOnion) |
| Serileştirme | MessagePack (MagicOnion varsayılanı) |
| Kimlik doğrulama | JWT Bearer (`Authorization: Bearer <access token>`) |
| Canlı TLS | Zorunlu (Android cleartext HTTP/2'ye izin vermez) |
| Geliştirme | TLS veya h2c (yapılandırmayla) |
| İstemci | Unity: `Grpc.Net.Client` + `YetAnotherHttpHandler`; .NET: `SocketsHttpHandler` |
| Sunucu | Kestrel, `HttpProtocols.Http2` |

- TLS kullanılırken ALPN `h2` pazarlığı yapılır; istemci `YetAnotherHttpHandler`'da
  `Http2Only` **ayarlamaz** (TLS'te ALPN yeterli).
- h2c kullanılırken istemci `YetAnotherHttpHandler { Http2Only = true }` kullanır.
- Aynı portta HTTP/1.1 + HTTP/2 (cleartext) birlikte sunulamaz; health endpoint ayrı
  portta HTTP/1.1'dir.

## 2. Sürümleme

- `Backgammon.Contracts.ProtocolVersion.Current` (int) tek doğruluk kaynağıdır.
- İstemci, `GuestLoginRequest.ProtocolVersion` ve `HelloRequest.ProtocolVersion`
  alanlarında sürümünü bildirir.
- Sunucu uyuşmazlığında `ProtocolVersionMismatch` döner ve bağlantıyı kapatır.
- JWT `ver` claim'i de aynı sürümü taşır; eski token ile yeni protokol karışmaz.
- Kırıcı değişiklikte `Current` artırılır; eski istemciler açık hata alır.

## 3. Kimlik doğrulama akışı

```mermaid
sequenceDiagram
	participant C as Client
	participant A as IAuthService (Unary)
	participant H as IBackgammonHub (StreamingHub)

	C->>A: GuestLoginAsync(deviceId, displayName, protocolVersion)
	A-->>C: playerId, accessToken, refreshToken, profile
	C->>H: Connect + Authorization: Bearer accessToken
	H-->>C: bağlantı kabul
	C->>H: HelloAsync(protocolVersion, clientVersion)
	H-->>C: serverTime, profile, activeMatchId?, serverConfig
	Note over C,A: Access token süresi dolunca
	C->>A: RefreshTokenAsync(refreshToken)
	A-->>C: yeni accessToken + yeni refreshToken (rotasyon)
```

### 3.1 `IAuthService` (Unary)

```csharp
public interface IAuthService : IService<IAuthService>
{
	UnaryResult<GuestLoginResponse> GuestLoginAsync(GuestLoginRequest request);
	UnaryResult<RefreshTokenResponse> RefreshTokenAsync(RefreshTokenRequest request);
	UnaryResult<DeleteAccountResponse> DeleteAccountAsync(DeleteAccountRequest request);
}
```

| Metot | Yetki | Açıklama |
| --- | --- | --- |
| `GuestLoginAsync` | Anonim | Cihaz kimliğinden hesap bulur/oluşturur; token çifti döner |
| `RefreshTokenAsync` | Anonim (refresh token ile) | Rotasyonlu yenileme; eski token iptal |
| `DeleteAccountAsync` | `[Authorize]` | Hesabı siler/anonimleştirir; Google Play zorunluluğu |

`GuestLoginRequest`:

| Alan | Tip | Kural |
| --- | --- | --- |
| `DeviceId` | string | 8–128 karakter, `[A-Za-z0-9_-]`; istemcide üretilmiş opak kimlik |
| `DisplayName` | string | 3–20 karakter; `\p{L}\p{N} _-`; baş/son boşluk yok |
| `ProtocolVersion` | int | `ProtocolVersion.Current` |
| `AppVersion` | string | 1–32 karakter; log/telemetri için |

`GuestLoginResponse`: `PlayerId`, `AccessToken`, `AccessTokenExpiresAtUnixMs`,
`RefreshToken`, `RefreshTokenExpiresAtUnixMs`, `PlayerProfileDto Profile`.

`RefreshTokenRequest`: `RefreshToken` (string), `DeviceId` (string).
`RefreshTokenResponse`: yeni `AccessToken`, `RefreshToken`, son kullanma zamanları.

`DeleteAccountRequest`: `Confirmation` (string; istemci `"DELETE"` gönderir).
`DeleteAccountResponse`: `Deleted` (bool).

> Google Play Games bağlama: Aşama 1'de uygulanmaz. `IAuthService`'e ileride
> `LinkGooglePlayGamesAsync` eklenebilir; mevcut metotlar değişmez.

## 4. `IBackgammonHub` (StreamingHub)

```csharp
public interface IBackgammonHub : IStreamingHub<IBackgammonHub, IBackgammonHubReceiver>
{
	ValueTask<HelloResponse> HelloAsync(HelloRequest request);

	ValueTask<EnqueueResult> EnqueueAsync(EnqueueRequest request);
	ValueTask<CancelEnqueueResult> CancelEnqueueAsync(CancelEnqueueRequest request);

	ValueTask<JoinMatchResult> JoinMatchAsync(JoinMatchRequest request);
	ValueTask<LeaveMatchResult> LeaveMatchAsync(LeaveMatchRequest request);

	ValueTask<SubmitTurnResult> SubmitTurnAsync(SubmitTurnRequest request);
	ValueTask<SnapshotResponse> RequestSnapshotAsync(RequestSnapshotRequest request);

	ValueTask<QuickChatResult> SendQuickChatAsync(QuickChatRequest request);
	ValueTask<ResignResult> ResignAsync(ResignRequest request);
}
```

Tüm metotlar `[Authorize]` hub üzerinde çalışır. Her metot:

1. `playerId` claim'ini alır.
2. `ProtocolVersion` kontrolü yapar.
3. Hız sınırı ve mesaj boyutu kontrolü yapar.
4. Maç metotlarında `playerId`'nin o maçın katılımcısı olduğunu doğrular.
5. İşi maç aktörüne mesaj olarak yazar; aktörü **beklemez** (deadlock yok).

### 4.1 `HelloAsync`

`HelloRequest`: `ProtocolVersion` (int), `ClientVersion` (string).

`HelloResponse`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `ProtocolVersion` | int | Sunucunun sürümü |
| `ServerTimeUnixMs` | long | UTC; istemci saat farkı için |
| `Player` | `PlayerProfileDto` | Profil |
| `ActiveMatchId` | string? | Devam eden maç (kurtarma) |
| `ActiveMatch` | `MatchSummaryDto?` | Özet |
| `Config` | `ServerConfigDto` | Süreler, limitler, heartbeat |

`ServerConfigDto`: `TurnTimeSeconds`, `ReserveTimeSeconds`, `DisconnectGraceSeconds`,
`QuickChatMinIntervalMs`, `MaxMessageSizeBytes`, `HeartbeatIntervalSeconds`,
`HeartbeatTimeoutSeconds`, `BotFallbackSeconds`, `ProtocolVersion`.

### 4.2 Eşleşme

`EnqueueRequest`: `ProtocolVersion` (int).

`EnqueueResult`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Status` | `EnqueueStatus` | `Enqueued`, `AlreadyEnqueued`, `AlreadyInMatch`, `ProtocolMismatch`, `RateLimited` |
| `QueuePosition` | int | 1 tabanlı; bilinmiyorsa 0 |
| `EstimatedWaitSeconds` | int | Kaba tahmin |
| `EnqueuedAtUnixMs` | long | Sunucu saati |

`CancelEnqueueRequest`: yok (boş DTO).
`CancelEnqueueResult`: `Status` (`Cancelled`, `NotInQueue`).

Eşleşme bulunduğunda sunucu, **her iki oyuncuya** `OnMatchFound` push eder.

### 4.3 Maça katılma / ayrılma

`JoinMatchRequest`: `MatchId` (string/GUID), `ProtocolVersion` (int).

`JoinMatchResult`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Status` | `JoinMatchStatus` | `Joined`, `NotFound`, `NotParticipant`, `MatchEnded`, `ProtocolMismatch` |
| `Snapshot` | `MatchSnapshotDto?` | Tam snapshot |

`JoinMatchAsync` hem ilk katılım hem de yeniden bağlanma sonrası gruba yeniden katılma
için kullanılır. Sunucu, aynı `playerId` için eski grup kaydını `Remove` edip yeniden
`Add` eder.

`LeaveMatchRequest`: `MatchId`.
`LeaveMatchResult`: `Status` (`Left`, `NotFound`, `NotParticipant`).
`LeaveMatchAsync` yalnızca maç **bittikten sonra** temizlik içindir; devam eden maçta
çağrılırsa hükmen yenilgi sayılır (`ResignAsync` ile aynı davranış).

### 4.4 Hamle gönderme (atomik tur)

`SubmitTurnRequest`:

| Alan | Tip | Kural |
| --- | --- | --- |
| `MatchId` | string | GUID |
| `ClientSeq` | long | Oyuncu başına monoton artan, > 0 |
| `ExpectedStateVersion` | int | İstemcinin gördüğü son sürüm |
| `Moves` | `MoveDto[]` | Sıralı alt hamleler; 1–4 eleman |

`MoveDto`:

| Alan | Tip | Kural |
| --- | --- | --- |
| `From` | sbyte | `-1` = bar, `0..23` = nokta |
| `To` | sbyte | `0..23` = nokta, `24` = toplama (off) |
| `Die` | byte | `1..6`; o turun zar değerlerinden biri |

`SubmitTurnResult`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Status` | `SubmitTurnStatus` | `Applied`, `Duplicate`, `Rejected` |
| `ClientSeq` | long | İşlenen/son işlenen sıra |
| `NewStateVersion` | int | Uygulandıysa yeni sürüm |
| `Snapshot` | `MatchSnapshotDto?` | Güncel tam snapshot |
| `ErrorCode` | `ErrorCode` | Reddedildiyse kod |
| `ErrorMessage` | string? | İstemciye gösterilebilir kısa mesaj |

**İdempotency kuralları**:

- `ClientSeq == LastProcessedClientSeq` ve sonuç önbellekte → `Duplicate` + önceki sonuç.
- `ClientSeq < LastProcessedClientSeq` ve önbellekte yok → `Rejected` +
  `TurnAlreadySubmitted` + güncel snapshot.
- `ClientSeq > LastProcessedClientSeq` → normal işleme.
- `ExpectedStateVersion != StateVersion` → `Rejected` + `StaleStateVersion` + snapshot.
- Aynı `ClientSeq` ile farklı içerik gelirse ilk sonuç döner; içerik yeniden uygulanmaz.

**Atomik tur vs hamle hamle**:

| Ölçüt | Atomik tur (varsayılan) | Hamle hamle |
| --- | --- | --- |
| Round-trip | 1 | 1–4 |
| Yarış yüzeyi | Düşük (tek mesaj) | Yüksek (her alt hamlede sürüm) |
| İstemci karmaşıklığı | Orta (tüm turu hesaplar) | Düşük (her hamle ayrı) |
| Sunucu doğrulaması | Tüm diziyi tek seferde | Her hamlede kısmi durum |
| Kopma etkisi | Tur ya uygulanır ya uygulanmaz | Kısmi tur kalabilir |
| UI geri bildirimi | Tur sonunda | Her hamlede |
| Hile incelemesi | Tek kayıt dizisi | Çok kayıt |

Varsayılan **atomik tur**'dur. İleride hamle hamle modu eklenmek istenirse protokol
`SubmitMoveAsync` ile genişletilebilir; `StateVersion` ve `ClientSeq` semantiği aynı
kalır. Bu, mevcut istemcileri kırmaz.

### 4.5 Snapshot

`RequestSnapshotRequest`: `MatchId` (string), `KnownStateVersion` (int?).

`SnapshotResponse`: `Snapshot` (`MatchSnapshotDto`), `IsFullSnapshot` (bool; şimdilik
her zaman `true`).

Snapshot tam durumdur; delta yoktur. Tavla durumu küçüktür (24 nokta + bar + toplama +
zar + skor), bu yüzden her turda tam snapshot göndermek basit ve güvenlidir. İleride
bant genişliği gerekirse delta eklenebilir; `StateVersion` bunu destekler.

### 4.6 Kısa mesaj

`QuickChatRequest`: `MatchId` (string), `QuickChatId` (int).

`QuickChatResult`: `Status` (`Sent`, `RateLimited`, `InvalidId`, `NotParticipant`,
`MatchEnded`).

`QuickChatId` izinli değerler (Aşama 1): `1..24` arası sabit kimlikler. Metinler
sunucuda tanımlıdır; istemci yalnızca kimlik gönderir. Sunucu, kimliği doğrular ve
maç grubuna `OnQuickChat` push eder.

### 4.7 Vazgeçme

`ResignRequest`: `MatchId`.
`ResignResult`: `Status` (`Resigned`, `NotFound`, `NotParticipant`, `MatchEnded`),
`Snapshot` (`MatchSnapshotDto?`).

Vazgeçme, maçı `Resignation` nedeniyle bitirir; rating güncellenir (bot maçı değilse).

## 5. `IBackgammonHubReceiver` (sunucudan istemciye)

```csharp
public interface IBackgammonHubReceiver
{
	void OnMatchFound(MatchFoundNotification notification);
	void OnMatchState(MatchStateNotification notification);
	void OnTurnStarted(TurnStartedNotification notification);
	void OnTurnRejected(TurnRejectedNotification notification);
	void OnMatchEnded(MatchEndedNotification notification);
	void OnOpponentConnectionChanged(OpponentConnectionNotification notification);
	void OnQuickChat(QuickChatNotification notification);
	void OnError(ErrorNotification notification);
}
```

Receiver metotları **void** döner (client results kullanılmaz). Sıra garantisi:
MagicOnion aynı hub bağlantısındaki çağrıları sırayla işler; yine de istemci
`StateVersion` ile sıra dışı/eksik mesajı tespit eder ve snapshot ister.

### 5.1 `OnMatchFound`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Match` | `MatchSummaryDto` | Maç özeti |
| `Snapshot` | `MatchSnapshotDto` | Başlangıç durumu |
| `Opponent` | `PlayerInfoDto` | Rakip; `IsBot` burada |
| `IsBot` | bool | Hızlı kontrol için |

### 5.2 `OnMatchState`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `Snapshot` | `MatchSnapshotDto` | Tam durum |
| `Reason` | `MatchStateChangeReason` | `TurnSubmitted`, `TurnTimedOut`, `OpponentDisconnected`, `OpponentReconnected`, `Resigned`, `MatchStarted`, `MatchEnded`, `ServerRecovered` |

### 5.3 `OnTurnStarted`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `StateVersion` | int | |
| `Player` | `PlayerSlot` | Sıra kimde |
| `Dice` | `DiceDto` | `Values` (2 veya 4), `UsedCount` |
| `DeadlineUnixMs` | long | Tur bitişi (UTC) |
| `ServerTimeUnixMs` | long | Saat farkı için |
| `ReserveTimeRemainingMs` | int | Kalan rezerv |

### 5.4 `OnTurnRejected`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `ClientSeq` | long | Reddedilen sıra |
| `ErrorCode` | `ErrorCode` | |
| `Message` | string | Kısa, PII içermez |
| `Snapshot` | `MatchSnapshotDto` | Yeniden senkron için |

### 5.5 `OnMatchEnded`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `Result` | `MatchResultDto` | Kazanan, neden, skor, rating değişimi |
| `FinalSnapshot` | `MatchSnapshotDto` | Son durum |

### 5.6 `OnOpponentConnectionChanged`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `PlayerId` | string | Kopan/dönen oyuncu |
| `Status` | `ConnectionStatus` | `Connected`, `Disconnected`, `Reconnected`, `Forfeited` |
| `GraceDeadlineUnixMs` | long | Tolerans bitişi (UTC) |
| `ServerTimeUnixMs` | long | |

### 5.7 `OnQuickChat`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `MatchId` | string | |
| `SenderPlayerId` | string | |
| `QuickChatId` | int | |
| `ServerTimeUnixMs` | long | |

### 5.8 `OnError`

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Code` | `ErrorCode` | |
| `Message` | string | Kısa; stack trace yok |
| `RequestId` | string? | Log korelasyonu |
| `CurrentStateVersion` | int? | Varsa |
| `Snapshot` | `MatchSnapshotDto?` | Yeniden senkron için opsiyonel |

## 6. DTO'lar

### 6.1 Oyun durumu

`GameStateDto`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Points` | `PointStateDto[24]` | 0..23; `Owner` + `Count` |
| `BarPlayer1` | byte | Bar'daki pul sayısı |
| `BarPlayer2` | byte | |
| `BorneOffPlayer1` | byte | Toplanan pul |
| `BorneOffPlayer2` | byte | |
| `CurrentTurn` | `PlayerSlot` | |
| `Phase` | `GamePhase` | `AwaitingTurn`, `Finished` |
| `Dice` | `DiceDto?` | Tur zarı; tur yoksa null |
| `TurnNumber` | int | 1 tabanlı |

`PointStateDto`: `Owner` (`PlayerSlot`), `Count` (byte).
`DiceDto`: `Values` (byte[]; 2 veya 4), `UsedCount` (byte).
`PlayerSlot`: `None=0`, `Player1=1`, `Player2=2`.
`GamePhase`: `AwaitingTurn=0`, `Finished=1`.

### 6.2 Maç

`MatchSummaryDto`: `MatchId`, `Player1` (`PlayerInfoDto`), `Player2`
(`PlayerInfoDto`), `TargetScore` (int), `Status` (`MatchStatus`), `CreatedAtUnixMs`.

`MatchSnapshotDto`:

| Alan | Tip | Açıklama |
| --- | --- | --- |
| `Match` | `MatchSummaryDto` | |
| `State` | `GameStateDto` | |
| `Turn` | `TurnStateDto?` | Aktif tur |
| `StateVersion` | int | |
| `ServerTimeUnixMs` | long | |
| `Status` | `MatchStatus` | |
| `Result` | `MatchResultDto?` | Bittiyse |

`TurnStateDto`: `Player` (`PlayerSlot`), `Dice` (`DiceDto`), `DeadlineUnixMs` (long),
`ReserveTimeRemainingMs` (int).

`PlayerInfoDto`: `PlayerId`, `DisplayName`, `Rating` (int), `IsBot` (bool),
`Slot` (`PlayerSlot`).

`PlayerProfileDto`: `PlayerId`, `DisplayName`, `Rating`, `GamesPlayed`, `GamesWon`,
`IsGuest`, `IsBot`.

`MatchResultDto`: `Winner` (`PlayerSlot`), `Reason` (`MatchEndReason`),
`Player1Score` (byte), `Player2Score` (byte), `Player1RatingDelta` (int),
`Player2RatingDelta` (int), `Player1NewRating` (int), `Player2NewRating` (int),
`IsRated` (bool).

`MatchStatus`: `WaitingForPlayers=0`, `InProgress=1`, `Finished=2`, `Aborted=3`.
`MatchEndReason`: `Normal=0`, `Resignation=1`, `TurnTimeout=2`, `DisconnectForfeit=3`,
`Abandoned=4`, `ServerRestart=5`.

## 7. Hata kodları

| Kod | Ad | HTTP/gRPC eşlemesi | Açıklama |
| --- | --- | --- | --- |
| 0 | `None` | OK | Hata yok |
| 1000 | `InvalidRequest` | InvalidArgument | Alan/format hatası |
| 1001 | `Unauthorized` | Unauthenticated | Token yok/geçersiz |
| 1002 | `Forbidden` | PermissionDenied | Yetki yok |
| 1003 | `NotFound` | NotFound | Kayıt yok |
| 1004 | `Conflict` | AlreadyExists | Çakışma |
| 1005 | `RateLimited` | ResourceExhausted | Hız sınırı |
| 1006 | `ProtocolVersionMismatch` | FailedPrecondition | Sürüm uyumsuz |
| 1007 | `MessageTooLarge` | ResourceExhausted | Boyut sınırı |
| 1008 | `SessionReplaced` | Aborted | Aynı hesap başka cihazdan bağlandı |
| 2000 | `MatchNotFound` | NotFound | Maç yok |
| 2001 | `MatchNotActive` | FailedPrecondition | Maç aktif değil |
| 2002 | `NotYourTurn` | FailedPrecondition | Sıra sende değil |
| 2003 | `StaleStateVersion` | FailedPrecondition | Eski sürüm; snapshot gönderildi |
| 2004 | `InvalidMove` | InvalidArgument | Kurala aykırı hamle |
| 2005 | `TurnAlreadySubmitted` | AlreadyExists | Sıra zaten işlendi |
| 2006 | `MatchFull` | ResourceExhausted | Maç dolu |
| 2007 | `AlreadyInQueue` | AlreadyExists | Kuyrukta |
| 2008 | `NotInQueue` | NotFound | Kuyrukta değil |
| 2009 | `OpponentDisconnected` | FailedPrecondition | Rakip kopuk |
| 2010 | `MatchEnded` | FailedPrecondition | Maç bitti |
| 2011 | `NotParticipant` | PermissionDenied | Oyuncu maçta değil |
| 3000 | `QuickChatRateLimited` | ResourceExhausted | Kısa mesaj hız sınırı |
| 3001 | `QuickChatInvalidId` | InvalidArgument | Tanımsız kimlik |
| 9000 | `InternalError` | Internal | Beklenmeyen hata; detay sızdırılmaz |

Kurallar:

- İstemciye **stack trace**, SQL, dosya yolu, iç IP veya sır gönderilmez.
- `Message` alanı kullanıcıya gösterilebilir, kısa ve PII içermez.
- Sunucu logunda `CorrelationId` ile eşleşen tam hata tutulur.

### 7.1 Hata kodunun tel formatı (uygulama detayı)

MagicOnion'ın `StreamingHub` hata işleyicisi **gRPC trailer'larını istemciye iletmez**; yalnızca
`ReturnStatusException` üzerinden gelen `StatusCode` + `Detail` metnini korur, diğer tüm
istisnaları `Internal` durumuna çevirir. Bu yüzden uygulama katmanındaki hata kodu, gRPC
`Detail` alanına şu biçimde yazılır:

```
<sayısal hata kodu>|<kullanıcıya gösterilebilir mesaj>
```

Örnek: `2003|Durum sürümü eskimiş; tam snapshot gönderildi.`

- Sunucu tarafı: `GameErrorFilterAttribute` (streaming hub) ve `ServiceErrorFilterAttribute`
  (unary servis) `GameException`'ı yakalar, `ReturnStatusException(status, GameErrorDetail.Format(code, message))`
  fırlatır. Filtreler `AddMagicOnion(options => options.GlobalStreamingHubFilters / GlobalFilters)`
  ile **global** kaydedilir; sınıf seviyesindeki nitelik MagicOnion tarafından uygulanmaz.
- İstemci tarafı: `BackgammonClient` önce `GameErrorDetail.TryParse(exception.Status.Detail)`
  dener, başarısız olursa eski yöntem olarak trailer'lara düşer (unary çağrılar için).
- `MagicOnionOptions.IsReturnExceptionStackTraceInErrorDetail` varsayılan `false` bırakılır;
  böylece yığın izi hiçbir koşulda istemciye sızmaz.

## 8. Yeniden bağlanma ve kurtarma akışı

```mermaid
sequenceDiagram
	participant C as Client
	participant A as IAuthService
	participant H as IBackgammonHub
	participant S as MatchSession

	Note over C: Bağlantı koptu
	C->>C: backoff + jitter (0.5s..30s)
	alt access token süresi doldu
		C->>A: RefreshTokenAsync
		A-->>C: yeni token çifti
	end
	C->>H: Connect + Bearer
	C->>H: HelloAsync(protocolVersion)
	H-->>C: ActiveMatchId, ServerConfig
	C->>H: JoinMatchAsync(matchId)
	H->>S: Reconnect(playerId)
	S-->>H: snapshot
	H-->>C: JoinMatchResult(snapshot)
	C->>C: StateVersion uygula
	C->>H: SubmitTurnAsync(ClientSeq, ExpectedStateVersion, moves)
```

Kurallar:

- Yeniden bağlanma sırasında istemci **yeni** `ClientSeq` üretmez; son gönderdiği
  `ClientSeq`'i korur. Aynı `ClientSeq` sunucuda idempotent işlenir.
- İstemci, snapshot'taki `StateVersion`'ı temel alır; eski sürümle gönderim yapmaz.
- Sunucu, tolerans süresi içinde dönen oyuncuyu kabul eder; süre dolduysa maç
  `DisconnectForfeit` ile biter ve snapshot `Finished` gelir.
- Kullanıcı oyundan ayrıldıysa istemci otomatik yeniden bağlanmayı durdurur ve
  `LeaveMatchAsync`/`ResignAsync` çağırır.

## 9. Seyirci protokolü (Aşama 2 için yer)

Aşama 1'de uygulanmaz; sözleşme yeri ayrılır. Ayrıntılı tasarım
(gecikmeli yayın, limitler, görünürlük matrisi): [STAGE2-SOCIAL.md](STAGE2-SOCIAL.md) §10.

```csharp
public interface ISpectatorHub : IStreamingHub<ISpectatorHub, ISpectatorReceiver>
{
	ValueTask<SpectatorJoinResult> JoinAsSpectatorAsync(SpectatorJoinRequest request);
	ValueTask LeaveSpectatorAsync(LeaveSpectatorRequest request);
}

public interface ISpectatorReceiver
{
	void OnSpectatorSnapshot(SpectatorSnapshotNotification notification);
	void OnSpectatorEvent(SpectatorEventNotification notification);
	void OnSpectatorMatchEnded(SpectatorMatchEndedNotification notification);
}
```

- Maç grubu `match:{matchId}`; seyirci ayrı bir `spectators:{matchId}` grubuna eklenir.
- Oyuncu olayları ile seyirci olayları ayrı yayınlanır.
- `Spectator:BroadcastDelayMs` kadar gecikmeli yayın; oyuncu mesajlarını etkilemez.
- Seyirci, oyuncu metotlarını çağıramaz; yalnızca read-only receiver alır.

## 10. Limitler

| Limit | Varsayılan | Yapılandırma |
| --- | --- | --- |
| gRPC max receive | 64 KB | `Grpc:MaxReceiveMessageSize` |
| gRPC max send | 256 KB | `Grpc:MaxSendMessageSize` |
| Hub genel hız | 20/s, burst 40 | `RateLimits:Hub` |
| Turn gönderimi | 5/s, burst 10 | `RateLimits:Turn` |
| Kısa mesaj | 1 / 2 sn | `QuickChat:MinIntervalMs` |
| Bağlantı başına eşzamanlı istek | 4 | `RateLimits:MaxConcurrentPerConnection` |
| IP başına bağlantı | 20 | `RateLimits:MaxConnectionsPerIp` |
| Heartbeat (server→client) | 15 sn / 5 sn timeout | `MagicOnion:StreamingHubHeartbeat*` |
| Heartbeat (client→server) | 15 sn / 5 sn timeout | `StreamingHubClientOptions` |

Mobil ağlar (Wi-Fi/4G geçişi) için heartbeat aralığı 15 sn, timeout 5 sn seçildi;
bu, 60 sn kopma toleransından bağımsızdır. Heartbeat yalnızca bağlantı canlılığını
ölçer; maç toleransı sunucu saatiyle ayrı yönetilir.

## 11. Mesaj sırası ve tutarlılık

- Aynı hub bağlantısındaki istemci çağrıları MagicOnion tarafından sırayla işlenir.
- Farklı bağlantılar (rakip, bot, zamanlayıcı) eşzamanlıdır; maç aktörü sıraya sokar.
- Sunucu, her durum değişiminde `StateVersion`'ı artırır ve tam snapshot yayınlar.
- İstemci, `StateVersion` atlaması görürse `RequestSnapshotAsync` çağırır.
- Aynı `ClientSeq` iki kez uygulanmaz; sonuç önbellekten döner.

## 12. Örnek: tek tur

```text
Client → Server: SubmitTurnAsync(matchId, clientSeq=7, expectedStateVersion=42,
								 moves=[{from:13,to:9,die:4},{from:9,to:4,die:5}])
Server → MatchSession: SubmitTurnMessage
MatchSession: doğrula (sıra, sürüm, kural) → uygula → StateVersion=43
MatchSession → DB: DiceRoll + Moves + Match.StateJson
MatchSession → Group: OnMatchState(snapshot v43, TurnSubmitted)
MatchSession → Group: OnTurnStarted(yeni zar, deadline)
Server → Client: SubmitTurnResult(Applied, clientSeq=7, newStateVersion=43, snapshot)
```

Aynı istek tekrar gelirse:

```text
Client → Server: SubmitTurnAsync(matchId, clientSeq=7, ...)
Server → Client: SubmitTurnResult(Duplicate, clientSeq=7, newStateVersion=43, snapshot)
```

Eski sürümle gelirse:

```text
Client → Server: SubmitTurnAsync(matchId, clientSeq=8, expectedStateVersion=41, ...)
Server → Client: SubmitTurnResult(Rejected, ErrorCode=StaleStateVersion, snapshot v43)
```
