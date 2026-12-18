# Backgammon Server — Protokol

> Durum: **Aşama 1 + Aşama 2 uygulandı**. `Backgammon.Contracts` içindeki tel formatının
> tek doğruluk kaynağı bu belgedir. Sürüm: `ProtocolVersion.Current = 2`
> (`MinimumSupported = 1`).

Hub'lar:

| Hub | Aşama | Bölüm |
| --- | --- | --- |
| `IAuthService` (unary) | 1 | §3.1 |
| `IBackgammonHub` | 1 | §4 |
| `IChatHub` | 2 | §10 |
| `ISocialHub` | 2 | §11 |
| `ISpectatorHub` | 2 | §12 |
| `ILeaderboardHub` | 2 | §13 |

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

`EnqueueRequest`: `ProtocolVersion` (int), `Preferences` (`MatchPreferencesDto?`).

`MatchPreferencesDto`:

| Alan | Tip | Kural |
| --- | --- | --- |
| `Mode` | `MatchLengthMode` | `Points` (hedef puan) veya `GameCount` (best-of oyun) |
| `TargetPoints` | int | `Mode=Points` iken geçerli; sunucu `Match:MaxTargetPoints`e kıskaçlar |
| `GameCount` | int | `Mode=GameCount` iken geçerli; tek sayıya yuvarlanır, `Match:MaxGameCount`e kıskaçlanır |
| `AutoRoll` | bool | `false` ise oyuncu `RollDiceAsync` çağırana kadar sunucu zar atmaz |
| `AutoPlayForcedMoves` | bool | `true` ise tek yasal hamle kalan turu sunucu oynar (zorunlu toplama dahil) |

Eşleştirme yalnızca **aynı maç uzunluğunu** seçen oyuncular arasında yapılır
(`AutoRoll`/`AutoPlayForcedMoves` her oyuncunun kendi tercihidir). Sunucu, istemciden gelen
değerleri aralığa kıskaçlar; geçersiz istek eşleştirmeyi bozmaz.
`MatchStateDto.MatchMode`, `GameCount`, `GamesToWin`, `GamesWon`, `AutoRoll`,
`AutoPlayForcedMoves` ve `AwaitingRoll` istemciye taşınır.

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

### 4.4b Küp (doubling cube)

`OfferDoubleRequest`: `MatchId` (string), `ExpectedStateVersion` (int).
`RespondToDoubleRequest`: `MatchId` (string), `ExpectedStateVersion` (int),
`Accept` (bool).

Her iki çağrı da güncel `MatchStateDto` döner. Kurallar `Backgammon.Rules/DoublingCube`
içinde tanımlıdır; istemci aynı kodu kullanarak düğmeleri açıp kapatabilir.

| Durum | Kural |
| --- | --- |
| Teklif | Yalnız sırası olan taraf, taş oynamadan önce; küp ortadaysa veya onun sahipliğindeyse |
| Kabul | Küp `value * 2` olur ve kabul edenin sahipliğine geçer; teklif eden aynı zarlarla oynar |
| Ret | Teklif eden oyunu `value` üzerinden kazanır; mars çarpanı uygulanmaz (`MatchEndReason.CubeDeclined`) |
| Cevapsız | `Match:CubeOfferSeconds` sonunda otomatik kabul |
| Ölü küp | Küp değeri iki tarafın da kalan puanına ulaştıysa teklif `CubeNotAllowed` |
| Crawford | Hedefe 1 kalan tarafın ilk oyununda teklif `CubeNotAllowed` |
| Bekleyen teklif | Teklif yanıtlanana kadar `SubmitTurnAsync` `CubeNotAllowed` döner |

Yeni alanlar: `MatchStateDto.CubeValue`, `CubeOwner`, `CubeOffer`, `IsCrawfordGame`,
`CrawfordPlayed`, `HasRolled`, `TurnMovesPlayed`. Yeni olaylar: `CubeOffered`,
`CubeAccepted`, `CubeDeclined`, `AwaitingCube`.

**Teklif penceresi (kesin kural).** Küp yalnızca **zar atılmadan önce** teklif edilir:
kapanma koşulu `HasRolled == true`. Zarı görüp "iyi geldi, çiftleyeyim" yolu kapalıdır;
teklif eden `CubeNotAllowed` alır.

**Otomatik zar modunda pre-roll penceresi.** Sunucu sıra başında zar attığı için teklif
penceresi kaybolmasın diye insan oyuncuya `Match:PreRollCubeWindowSeconds` (varsayılan
2 sn) kadar bir pencere açılır: `HasRolled=false`, `Dice=null`, olay `AwaitingCube`.
Pencere içinde teklif gelirse zar atılmaz; gelmezse süre sonunda sunucu zarı atar
(`TurnStarted`). `0` verilirse pencere kapalıdır (testler/kısa maçlar).

### 4.4c Pes etme

`ResignRequest`: `MatchId` (string), `ExpectedStateVersion` (int). Güncel
`MatchStateDto` döner. **Yalnızca geçerli oyunu** bitirir: rakip oyunu mevcut bahis
üzerinden kazanır, çok oyunlu maçta tahta sıfırlanıp oyun sürer; maç ancak pes etme
maçı belirliyorsa biter. `MatchEndReason.Resignation` raporlanır. Bitiş/iptal edilmiş
maçta `MatchFinished` / `MatchAborted` döner.

### 4.4d Oyun içi zar modu

`SetAutoRollRequest`: `MatchId` (string), `ExpectedStateVersion` (int), `AutoRoll` (bool).
Güncel `MatchStateDto` döner. Zar henüz atılmadıysa `false` mevcut turda hemen manuel
zar bekler (`AwaitingRoll=true`) ve otomatik zar zamanlayıcısını iptal eder; zar atılmışsa
geçerli turu bozmaz ve sonraki turdan itibaren uygulanır. Manuel zar beklenirken `true`
yapılırsa, bekleyen küp teklifi yoksa sunucu hemen zar atar ve `TurnStarted` yayınlar;
bekleyen teklif yanıtlanana kadar zar atılmaz. Bekleyen küp cevabı sırasında mod değişimi,
teklifin hangi zar modunda yanıtlanacağını değiştirmez.

Mod değişimi AI'ın tur sürümünü artırabilir; sunucu AI sonucunu tahta ve kalan zar
değişmediyse mevcut sürümle kabul edip turu sürdürür. İstemci mod değiştirme
çağrılarını eşzamanlı göndermemeli; son tercihi sıradaki isteğe taşımalıdır.

**Tel sözleşmesi uyarısı.** StreamingHub metodu sunucuda yoksa çağrı
`Unimplemented: StreamingHub method '<id>' is not found` ile döner. Bu, istemcinin yeni
sunucuyu beklediği anlamına gelir; sunucu dağıtılmadan yeni metotlar kullanılamaz.

### 4.4e Turnuva açılış zarı

Maç başında her iki taraf bir zar atar; **büyük atan başlar ve o iki zarla ilk hamleyi
yapar**. Eşitlikte tekrar atılır. Sonuç `MatchStateDto.OpeningRoll`
(`WhiteDie`, `BlackDie`, `StartingSide`) alanında yayınlanır ve `OpeningRolled` olayı
gönderilir. Açılış zarları ilk turun zarlarıdır; ayrıca yeniden atılmaz. Sonraki oyunlarda
kaybeden taraf başlar.

`Match:OpeningRollEnabled` (varsayılan `true`) kapatılırsa sunucu eski davranışla beyazı
başlatır (deterministik test koşumları için).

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
| 1000 | `Unauthenticated` | Unauthenticated | Token yok |
| 1001 | `InvalidToken` | Unauthenticated | Token bozuk/süresi geçmiş/imza hatalı |
| 1002 | `AccountNotFound` | Unauthenticated | Token'daki hesap yok |
| 1003 | `AccountDisabled` | PermissionDenied | Hesap yasaklı/oyuna kapalı |
| 1004 | `InvalidDisplayName` | InvalidArgument | Görünen ad doğrulaması başarısız |
| 1005 | `DisplayNameTaken` | AlreadyExists | Görünen ad alınmış |
| 1006 | `InvalidDeviceId` | InvalidArgument | Cihaz kimliği yok/bozuk |
| 1007 | `SessionSuperseded` | Aborted | Aynı hesap başka cihazdan bağlandı |
| 2000 | `ProtocolVersionMismatch` | FailedPrecondition | Sürüm uyumsuz |
| 2001 | `InvalidRequest` | InvalidArgument | Alan/format hatası |
| 2002 | `MessageTooLarge` | ResourceExhausted | Boyut sınırı |
| 2003 | `RateLimited` | ResourceExhausted | Hız sınırı |
| 2004 | `NotAMatchParticipant` | PermissionDenied | Oyuncu maçta değil |
| 2005 | `NotInMatch` | FailedPrecondition | Oyuncu maça bağlı değil |
| 3000 | `AlreadyQueued` | AlreadyExists | Kuyrukta |
| 3001 | `NotQueued` | NotFound | Kuyrukta değil |
| 3002 | `AlreadyInMatch` | AlreadyExists | Zaten aktif maçta |
| 3003 | `MatchmakingDisabled` | FailedPrecondition | Eşleşme kapalı |
| 4000 | `MatchNotFound` | NotFound | Maç yok |
| 4001 | `MatchFinished` | FailedPrecondition | Maç bitti |
| 4002 | `MatchAborted` | FailedPrecondition | Maç iptal edildi |
| 4003 | `NotYourTurn` | FailedPrecondition | Sıra sende değil |
| 4004 | `IllegalMove` | InvalidArgument | Kurala aykırı hamle |
| 4005 | `StaleStateVersion` | FailedPrecondition | Eski sürüm; snapshot gönderildi |
| 4006 | `TurnTimedOut` | FailedPrecondition | Tur süresi doldu |
| 4007 | `TimePoolExhausted` | FailedPrecondition | Toplam süre havuzu bitti |
| 4008 | `OpponentDisconnected` | FailedPrecondition | Rakip kopuk; oyun beklemede |
| 4009 | `DiceMismatch` | InvalidArgument | İstemcinin zarları sunucununkiyle uyuşmuyor |
| 4010 | `CubeNotAllowed` | FailedPrecondition | Küp bu pozisyonda teklif edilemez |
| 4011 | `NoPendingCubeOffer` | FailedPrecondition | Yanıtlanacak bekleyen küp teklifi yok |
| 4012 | `RollNotRequired` | FailedPrecondition | Manuel zar beklenmiyor (otomatik zar açık veya zar zaten atıldı) |
| 5000 | `UnknownQuickChatId` | InvalidArgument | Tanımsız kısa mesaj kimliği |
| 5001 | `ChatNotAllowed` | FailedPrecondition | Kısa mesaj yalnızca aktif maçta |
| 6000 | `ChatChannelNotFound` | NotFound | Kanal yok veya erişim yetkisi yok |
| 6001 | `ChatRateLimited` | ResourceExhausted | Sohbet hız sınırı |
| 6002 | `ChatMuted` | PermissionDenied | Oyuncu susturulmuş |
| 6003 | `ChatContentInvalid` | InvalidArgument | Boş/uzun/kontrol karakterli gövde |
| 6004 | `ChatContentRejected` | InvalidArgument | İçerik filtresi reddetti |
| 6005 | `TermsNotAccepted` | FailedPrecondition | Kullanıcı içeriği koşulları kabul edilmemiş |
| 6006 | `ChatChannelFull` | ResourceExhausted | Oda kapasitesi dolu |
| 7000 | `FriendSelfNotAllowed` | InvalidArgument | Kendine arkadaşlık isteği |
| 7001 | `FriendBlocked` | PermissionDenied | Taraflardan biri diğerini engellemiş |
| 7002 | `FriendLimitReached` | ResourceExhausted | Arkadaş listesi dolu |
| 7003 | `FriendRequestLimitReached` | ResourceExhausted | Bekleyen istek sınırı |
| 7004 | `FriendRequestNotFound` | NotFound | İstek yok veya yanıtlanmış |
| 7005 | `NotFriends` | PermissionDenied | Doğrudan mesaj yalnızca arkadaşlar arasında |
| 8000 | `ReportDuplicate` | AlreadyExists | Aynı hedef için tekrar şikâyet |
| 8001 | `ReportRateLimited` | ResourceExhausted | Şikâyet hız sınırı |
| 8002 | `ReportTargetNotFound` | NotFound | Şikâyet hedefi yok |
| 8100 | `SpectatorDisabled` | FailedPrecondition | Seyirci modu kapalı |
| 8101 | `SpectatorMatchNotLive` | FailedPrecondition | Maç canlı değil |
| 8102 | `SpectatorLimitReached` | ResourceExhausted | Seyirci limiti aşıldı |
| 8103 | `SpectatorNotAllowed` | PermissionDenied | Bu maçı izleme yetkisi yok |
| 9000 | `InternalError` | Internal | Beklenmeyen hata; detay sızdırılmaz |
| 9001 | `ServerShuttingDown` | Unavailable | Sunucu kapanıyor |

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

## 9. Aşama 2 hub'ları — genel kurallar

Aşama 2 dört yeni `StreamingHub` ekler. Hepsi `IBackgammonHub`'dan **ayrıdır** ve aynı
gRPC bağlantısı üzerinde farklı hub tipleri olarak çalışır (MagicOnion her hub için ayrı
bir `Service` yolu üretir; istemci aynı `GrpcChannel`'ı paylaşabilir).

| Hub | Amaç | Neden ayrı |
| --- | --- | --- |
| `IChatHub` | Serbest metin sohbet | Farklı yaşam döngüsü, farklı hız sınırı; reddedilen sohbet maçı etkilememeli (ADR-027) |
| `ISocialHub` | Arkadaş/engel/şikâyet/koşullar | Nadir çağrılar; sohbetin hız bütçesini paylaşmamalı |
| `ISpectatorHub` | Gecikmeli izleme | Salt-okunur; oyuncu metotlarını çağıramaz (ADR-031) |
| `ILeaderboardHub` | Sıralama/lig | Periyodik snapshot'tan okur; yoklanması güvenli (ADR-032) |

Ortak davranış (`PlayerHubBase`):

- Kimlik **her çağrıda** JWT'den yeniden çözülür; istemci kendi `PlayerId`'sini gönderemez.
- Aynı hesabın ikinci bağlantısı eskisini `SessionSuperseded` (1007) ile düşürür.
- Bağlantı başına token-bucket hız sınırı: `Limits:CallsPerSecond` / `Limits:Burst`.
- Tüm hatalar §7.1 tel formatında döner; yığın izi sızmaz.

## 10. `IChatHub`

### 10.1 Kanal kimliği dilbilgisi

Kanal kimliği **yapısaldır**; sunucu üyeliği her çağrıda kimlikten yeniden türetir.
İstemci uydurduğu bir kimlikle yetkisini genişletemez.

| Tür | Biçim | Üyelik kuralı |
| --- | --- | --- |
| `Match` (0) | `match:{matchId}` | Yalnızca o maçta oturan iki oyuncu |
| `Room` (1) | `room:{roomId}` | Satır var ve `IsEnabled = true` |
| `Direct` (2) | `dm:{küçükPlayerId}:{büyükPlayerId}` | İki taraf da katılımcı **ve** kabul edilmiş arkadaş **ve** karşılıklı engel yok |

- Segmentler `[A-Za-z0-9_-]{1,64}`; toplam kimlik ≤ 160 karakter.
- DM kimliği **sıralı** normalize edilir (ordinal sort), böylece iki taraf aynı kanalı üretir.
- Biçime uymayan her kimlik `ChatChannelNotFound` (6000) döner — "yetkin yok" ile "yok"
  ayrımı yapılmaz, böylece kanal varlığı sızdırılmaz.

### 10.2 Metotlar

| Metot | İstek | Yanıt | Notlar |
| --- | --- | --- | --- |
| `HelloAsync` | — | `HelloResultDto` | Bağlandıktan sonra ilk çağrı; bekleyen sayaçlar + koşul durumu |
| `SendMessageAsync` | `SendMessageRequest` | `SendMessageResultDto` | `ClientMessageId` ile idempotent |
| `GetMessagesAsync` | `GetMessagesRequest` | `GetMessagesResultDto` | `AfterSequence`'dan sonrasını doldurur (gap backfill) |
| `JoinChannelAsync` | `JoinChannelRequest` | `ChannelMembersDto` | Oda kanalına katılır, üye listesini döner |
| `LeaveChannelAsync` | `LeaveChannelRequest` | — | Idempotent |
| `ListRoomsAsync` | — | `ChatRoomsDto` | Yapılandırılmış odalar + canlı üye sayısı |
| `GetPendingMessagesAsync` | `GetPendingMessagesRequest` | `PendingMessagesResultDto` | Çevrimdışıyken biriken DM'ler |

`SendMessageRequest` alanları: `ChannelId`, `ClientMessageId` (istemci GUID'i), `Content`.

`SendMessageResultDto` alanları: `Message` (`ChatMessageDto`), `WasDuplicate`,
`WasMasked` (içerik filtresi metni maskeleyerek kabul ettiyse `true`).

`ChatMessageDto` alanları: `MessageId`, `ChannelId`, `ChannelKind`, `Sequence`
(kanal başına boşluksuz artan), `SenderId`, `SenderDisplayName`, `Content` (filtrelenmiş
nihai metin, biçimlendirme yok), `ServerTimeUnixMs`, `IsMine`.

> **`IsMine` alıcıya göredir.** Sunucu fan-out kopyasını `viewerId = null` ile üretir;
> yalnızca gönderenin kendi yanıtı `IsMine = true` taşır.

### 10.3 Receiver (`IChatHubReceiver`)

| Callback | Anlamı |
| --- | --- |
| `OnChatMessage(ChatMessageDto)` | Üye olunan kanalda kabul edilmiş yeni mesaj |
| `OnChatMessageHidden(string channelId, string messageId)` | Moderasyon mesajı sonradan gizledi |
| `OnChannelMembersChanged(ChannelMembersDto)` | Odada biri katıldı/ayrıldı |

### 10.4 Gönderim hattı ve sıra numarası

- Her kanal için **tek aktör** döngüsü vardır; yazmalar `Chat:BatchWindowMs`
  (varsayılan 50 ms) penceresinde tek transaction'da birleştirilir (ADR-030).
- `Sequence` kanal başına **boşluksuz** artar; başlangıç değeri `MAX(Sequence)`'dan tohumlanır.
- Batch başarısız olursa sayaç sıfırlanır ve mesajlar istemciye hiç gönderilmemiş sayılır.
- İstemci `Sequence` atlaması görürse `GetMessagesAsync(afterSequence)` çağırır.

### 10.5 Yetki ve moderasyon

- Gönderim öncesi sıra: kanal yetkisi → susturma (`ChatMuted`) → koşul kabulü
  (`TermsNotAccepted`) → boyut/biçim (`ChatContentInvalid`) → içerik filtresi
  (`ChatContentRejected`) → hız sınırı (`ChatRateLimited`).
- Susturma: `Moderation:ViolationWindowMinutes` penceresindeki ihlal sayısı
  `Moderation:MuteEscalation` kurallarıyla eşleşirse `MuteUntilUtc` yazılır.
- Çevrimdışı DM: alıcı o anda `IChatHub`'a bağlı **değilse** `MessageDeliveryEntity`
  satırı yazılır; bağlıysa yalnızca canlı yayın yapılır.

## 11. `ISocialHub`

| Metot | İstek | Yanıt | Hata kodları |
| --- | --- | --- | --- |
| `GetFriendsAsync` | — | `FriendListDto` | — |
| `SendFriendRequestAsync` | `SendFriendRequest` | `FriendRequestDto` | 7000, 7001, 7002, 7003 |
| `RespondFriendRequestAsync` | `RespondFriendRequest` | `FriendRequestDto` | 7004 |
| `RemoveFriendAsync` | `RemoveFriendRequest` | — | Idempotent |
| `BlockPlayerAsync` | `BlockPlayerRequest` | — | Arkadaşlığı ve bekleyen istekleri de düşürür |
| `UnblockPlayerAsync` | `BlockPlayerRequest` | — | Arkadaşlığı geri getirmez |
| `GetBlockedPlayersAsync` | — | `BlockedPlayersDto` | — |
| `SubmitReportAsync` | `SubmitReportRequest` | `ReportResultDto` | 8000, 8001, 8002 |
| `AcceptTermsAsync` | `AcceptTermsRequest` | `AcceptTermsResultDto` | — |
| `SetPresenceVisibilityAsync` | `SetPresenceVisibilityRequest` | — | — |
| `FindPlayerAsync` | `string displayName` | `PlayerSummaryDto?` | Tam eşleşme; bulunamazsa `null` |

Receiver (`ISocialHubReceiver`): `OnFriendRequestReceived`, `OnFriendRequestAnswered`,
`OnFriendRemoved`, `OnPresenceChanged`. Presence yayını `Social:PresenceDebounceMs`
(varsayılan 1000 ms) ile geciktirilir ve taraflardan biri görünürlüğü kapattıysa hiç
gönderilmez.

`FriendListDto`: `Friends`, `PendingIncoming`, `PendingOutgoing` — hepsi `FriendRequestDto[]`.
`FriendRequestDto`: `FriendshipId`, `PlayerId`, `DisplayName`, `Rating`, `Direction`
(`Incoming`=0 / `Outgoing`=1), `Status` (`Pending`=0, `Accepted`=1, `Declined`=2,
`Removed`=3, `Blocked`=4), `CreatedAtUnixMs`, `IsOnline`.

`SubmitReportRequest`: `TargetType` (`Message`=0, `Player`=1, `Match`=2), `TargetId`,
`Reason` (`Spam`=0 … `Other`=7), `Note` (≤ 500 karakter, opsiyonel).
`Moderation:AutoHideReportThreshold` farklı şikâyetçiye ulaşınca mesaj otomatik gizlenir
ve `OnChatMessageHidden` yayınlanır.

## 12. `ISpectatorHub`

| Metot | İstek | Yanıt | Hata kodları |
| --- | --- | --- | --- |
| `ListLiveMatchesAsync` | `ListLiveMatchesRequest` | `LiveMatchesDto` | 8100 |
| `JoinAsync` | `SpectatorJoinRequest` | `SpectatorJoinResultDto` | 8100, 8101, 8102, 8103 |
| `LeaveAsync` | `LeaveSpectatorRequest` | — | Idempotent |

Receiver (`ISpectatorHubReceiver`): `OnSpectatorEvent(SpectatorEventDto)`,
`OnSpectatorMatchEnded(SpectatorMatchEndedDto)`,
`OnSpectatorCountChanged(string matchId, int spectatorCount)`.

Kurallar:

- Seyirci grubu maç grubundan **ayrıdır**; seyirci canlı olay almaz.
- Her olay `Spectator:BroadcastDelayMs` kadar geciktirilir (`Task.Delay`, thread bloklamaz).
  Doğrulayıcı `BroadcastDelayMs >= Match:TurnSeconds * 1000` şartını zorunlu kılar (ADR-031).
- `JoinAsync` şunları reddeder: maçta oturan oyuncu, karşılıklı engel, oyuncu başına
  `MaxWatchedMatchesPerPlayer` aşımı, maç başına `MaxSpectatorsPerMatch` aşımı,
  `JoinPerMinute` aşımı.
- `SpectatorSnapshotDto` bilinçli olarak `MatchSnapshotDto`'dan **dardır**: istemci sıra
  numarası, kopma zamanlayıcısı ve sohbet yoktur.
- `MatchFinished` / `MatchAborted` olayında akış `OnSpectatorMatchEnded` ile kapanır ve
  seyirci gruptan çıkarılır.

## 13. `ILeaderboardHub`

| Metot | İstek | Yanıt |
| --- | --- | --- |
| `GetLeaderboardAsync` | `LeaderboardRequest` | `LeaderboardDto` |
| `GetActiveSeasonAsync` | — | `SeasonInfoDto?` |

- `LeaderboardRequest`: `Scope` (`Global`=0 / `Season`=1), `Limit` (varsayılan 100).
- Yanıt **materyalize snapshot**'tan okunur; `LeaderboardSnapshotService` her
  `Leaderboard:SnapshotIntervalSeconds` (varsayılan 60) saniyede bir yeniler (ADR-032).
- `LeaderboardDto.Me` çağıranın kendi satırıdır ve sayfa dışında olsa bile doldurulur.
- Botlar sıralamaya **girmez**.
- `LeagueTier` `Backgammon.Rules.Social.LeagueTier` ile rating'ten türetilir; istemci
  aynı kütüphaneyi kullandığı için aynı sonucu üretir.
- Sezon: `Leaderboard:SeasonLengthDays` (varsayılan 90). Sezon kapanınca yumuşak sıfırlama
  `(rating + 1200) / 2` uygulanır ve `FinalRank` yazılır.

## 14. Limitler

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
| Sohbet mesaj uzunluğu | 500 karakter | `Chat:MaxContentLength` |
| Sohbet hızı (oyuncu+kanal) | 0.5/sn, burst 3 | `Chat:MaxMessagesPerChannelPerSecond`, `Chat:ChannelBurst` |
| Sohbet hızı (oyuncu, 60 sn) | 20 | `Chat:MaxMessagesPerMinute` |
| Sohbet batch penceresi | 50 ms | `Chat:BatchWindowMs` |
| Çevrimdışı DM kuyruğu | 100 | `Chat:MaxPendingMessages` |
| Arkadaş sayısı | 200 | `Social:MaxFriends` |
| Bekleyen giden istek | 50 | `Social:MaxPendingOutgoing` |
| Günlük arkadaşlık isteği | 20 | `Social:FriendRequestsPerDay` |
| Günlük şikâyet | 10 | `Moderation:ReportsPerDay` |
| Otomatik gizleme eşiği | 3 farklı şikâyetçi | `Moderation:AutoHideReportThreshold` |
| Seyirci yayın gecikmesi | 30 sn (≥ tur süresi) | `Spectator:BroadcastDelayMs` |
| Maç başına seyirci | 50 | `Spectator:MaxSpectatorsPerMatch` |
| Oyuncu başına izlenen maç | 3 | `Spectator:MaxWatchedMatchesPerPlayer` |
| Seyirci katılımı | 5/dk | `Spectator:JoinPerMinute` |
| Sıralama snapshot aralığı | 60 sn | `Leaderboard:SnapshotIntervalSeconds` |

Mobil ağlar (Wi-Fi/4G geçişi) için heartbeat aralığı 15 sn, timeout 5 sn seçildi;
bu, 60 sn kopma toleransından bağımsızdır. Heartbeat yalnızca bağlantı canlılığını
ölçer; maç toleransı sunucu saatiyle ayrı yönetilir.

## 15. Mesaj sırası ve tutarlılık

- Aynı hub bağlantısındaki istemci çağrıları MagicOnion tarafından sırayla işlenir.
- Farklı bağlantılar (rakip, bot, zamanlayıcı) eşzamanlıdır; maç aktörü sıraya sokar.
- Sunucu, her durum değişiminde `StateVersion`'ı artırır ve tam snapshot yayınlar.
- İstemci, `StateVersion` atlaması görürse `RequestSnapshotAsync` çağırır.
- Aynı `ClientSeq` iki kez uygulanmaz; sonuç önbellekten döner.
- Sohbette sıra `Sequence` ile, maçta `StateVersion` + `ClientSeq` ile izlenir; ikisi
  bağımsızdır ve birbirini kilitlemez.

## 16. Örnek: tek tur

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
