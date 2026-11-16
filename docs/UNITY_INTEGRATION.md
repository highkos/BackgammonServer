# Unity Entegrasyonu

> **Aşama 1'de Unity projesi OLUŞTURULMAZ.** Bu belge yalnızca nasıl
> yapılacağını tanımlar. Unity projesine ve mevcut tavla oyununa dokunulmaz.

Hedef: Unity 2022.3 LTS veya üzeri, Android (IL2CPP, arm64 + armv7), Google Play.

---

## 1. Paylaşılacak derlemeler

| Derleme | TFM | İçerik | Unity'de kullanım |
| --- | --- | --- | --- |
| `Backgammon.Contracts.dll` | netstandard2.1 | Hub arayüzleri, DTO'lar, hata kodları, protokol sürümü | Ortak sözleşme |
| `Backgammon.Rules.dll` | netstandard2.1 | `IGameRules`, `IBotBrain`, `IContentFilter`, `LeagueTier`, yer tutucu uygulamalar | İstemci tarafı ön doğrulama / offline |
| `Backgammon.Client.dll` | netstandard2.1 | Bağlantı, eşleşme, maç mesajları, yeniden bağlanma | Ağ katmanı |

**Kritik:** Bu üç DLL **sunucuda kullanılanın aynısıdır**. Kural kodu hiçbir dile
çevrilmez, ikinci kopya tutulmaz. Sunucu `Backgammon.Rules`'u proje referansıyla
kullanır; Unity aynı kaynaktan derlenmiş DLL'i kullanır.

### 1.1 Aşama 2 hub'ları — istemci sarmalayıcıları hazır

`Backgammon.Client.dll` Aşama 2 hub'larını **sarmalar**; Unity tarafında MagicOnion
API'sini doğrudan görmeniz gerekmez.

| Hub | Receiver | Sarmalayıcı | Not |
| --- | --- | --- | --- |
| `IChatHub` | `IChatHubReceiver` | `ChatClient` | `HelloAsync` → `AcceptTermsAsync` (gerekliyse) → `SendMessageAsync` |
| `ISocialHub` | `ISocialHubReceiver` | `SocialClient` | Arkadaş/engel/şikâyet; `AcceptTermsAsync` burada |
| `ISpectatorHub` | `ISpectatorHubReceiver` | `SpectatorClient` | Salt-okunur; olaylar `Spectator:BroadcastDelayMs` gecikmeli |
| `ILeaderboardHub` | `ILeaderboardHubReceiver` | `LeaderboardClient` | Boş receiver; yoklanabilir |

Hepsi `Stage2HubClient<THub, TReceiver>` tabanından türer ve `Stage2Clients` paketiyle
birlikte kullanılır:

```csharp
// BackgammonClient oturumu kurduğunda Stage2Clients otomatik bağlanır.
await using var stage2 = new Stage2Clients(client);

// WhenAttached bir Task ÖZELLİĞİDİR (metot değil).
await stage2.WhenAttached.WaitAsync(TimeSpan.FromSeconds(10));

stage2.Chat.MessageReceived += m => dispatcher.Post(() => ui.AddMessage(m));
stage2.Social.FriendRequestReceived += r => dispatcher.Post(() => ui.ShowRequest(r));
stage2.Spectator.SpectatorEvent += e => dispatcher.Post(() => ui.ApplySpectatorEvent(e));

await stage2.Chat.SendMessageAsync(new SendMessageRequest
{
	ChannelId = "room:tr-general",
	Content = "selam",
	ClientMessageId = Guid.NewGuid().ToString("N"),
});
```

**Davranış sözleşmesi:**

- `Stage2Clients` `BackgammonClient.SessionEstablished` olayına abone olur; oturum
  kurulunca dört hub'ı **en iyi çaba** ile bağlar. Bir hub bağlanamazsa diğerleri
  çalışmaya devam eder ve hata `Stage2Clients` üzerinden loglanır.
- Yeniden bağlanmada (`BackgammonClient` otomatik yeniden bağlanır) hub'lar
  **kendiliğinden** yeniden bağlanır; uygulama kodu bir şey yapmak zorunda değildir.
- Tüm hatalar `GameErrorException` olarak gelir (`ErrorCode` + kullanıcıya
  gösterilebilir `Message`). `GameErrorTranslator` `"<kod>|<mesaj>"` tel formatını
  tek yerde çözer; bilinmeyen kodda `ErrorCode.InternalError` döner.
- `Stage2Clients` yalnızca `IAsyncDisposable` uygular → `await using` kullanın.

**AOT notu:** Yeni DTO'lar (`ChatMessageDto`, `FriendRequestDto`, `SpectatorEventDto`,
`LeaderboardDto`, …) MessagePack `[MessagePackObject]` ile işaretlidir; §4'teki
`MessagePackInitializer` bunları **otomatik** kapsar çünkü initializer assembly
taramasıyla üretilir. Elle bir şey eklemeniz gerekmez, ancak `link.xml`'e
`Backgammon.Contracts` zaten ekli olmalıdır (§6.1).

---

## 2. Paketleme: DLL mi, UPM mi?

### 2.1 Seçenek A — DLL (önerilen, ilk aşama)

`dotnet publish`/`build` çıktısından üç DLL'i Unity'ye kopyalayın:

```text
Assets/Plugins/Backgammon/
├── Backgammon.Contracts.dll
├── Backgammon.Rules.dll
└── Backgammon.Client.dll
```

Inspector'da her DLL için:
- **Platform**: Any Platform (veya Android'e özel)
- **Auto Reference**: ✅
- **Validate References**: ✅

Artı: basit, sürüm kontrolü kolay. Eksi: her güncellemede elle kopyalama.

### 2.2 Seçenek B — UPM paketi (önerilen, olgunlaşınca)

Yerel paket (`file:` bağımlılığı) veya git URL'i:

```json
{
  "dependencies": {
	"com.vijualstudioski.backgammon": "file:../../BackgammonServer/unity-package",
	"com.cysharp.magiconion.client.unity": "https://github.com/Cysharp/MagicOnion.git?path=src/MagicOnion.Client.Unity/Assets/Scripts/MagicOnion.Client.Unity#7.11.0"
  }
}
```

`unity-package/package.json`:

```json
{
  "name": "com.vijualstudioski.backgammon",
  "version": "0.1.0",
  "displayName": "Backgammon Shared",
  "unity": "2022.3",
  "dependencies": {}
}
```

DLL'ler `unity-package/Runtime/` altına konur; `.meta` dosyaları Unity tarafından
üretilir.

Artı: sürümleme, bağımlılık yönetimi. Eksi: ilk kurulum daha uzun.

**Öneri:** Aşama 1'de **A**, Unity entegrasyonu başladığında **B**.

---

## 3. MagicOnion Unity kurulumu (resmî dokümandan)

### 3.1 NuGetForUnity

1. `https://github.com/GlitchEnzo/NuGetForUnity/releases` → `.unitypackage` indir.
2. `Assets → Import Package → Custom Package`.
3. `NuGet → Manage NuGet Packages` menüsü açılır.

### 3.2 Gerekli NuGet paketleri

| Paket | Sürüm | Neden |
| --- | --- | --- |
| `MagicOnion.Client` | 7.11.0 | Hub istemcisi |
| `MagicOnion.Abstractions` | 7.11.0 | Arayüzler, `IStreamingHub` |
| `MessagePack` | 3.1.12 | Serileştirme (güvenlik pin'i) |
| `Grpc.Net.Client` | 2.57.0+ | gRPC taşıma |
| `Grpc.Core.Api` | 2.57.0+ | gRPC API |
| `YetAnotherHttpHandler` | güncel | Unity'de HTTP/2 taşıması |

> **Sürüm uyumu:** `Directory.Packages.props` ile aynı sürümleri kullanın.
> MessagePack 3.1.12 zorunlu (GHSA-qhrr-8q5h-9q3h).

### 3.3 MagicOnion.Client.Unity (UPM)

`Packages/manifest.json`:

```json
{
  "dependencies": {
	"com.cysharp.magiconion.client.unity": "https://github.com/Cysharp/MagicOnion.git?path=src/MagicOnion.Client.Unity/Assets/Scripts/MagicOnion.Client.Unity#7.11.0"
  }
}
```

Bu paket `GrpcChannelx` / `GrpcChannelProviderHost` yardımcılarını ve Unity'ye özel
`YetAnotherHttpHandler` entegrasyonunu sağlar.

---

## 4. Kod üretimi (AOT / IL2CPP)

IL2CPP'de reflection ile formatter bulunamaz; **source generator zorunludur**.

### 4.1 Initializer

```csharp
using MagicOnion;
using MagicOnion.Client;
using MessagePack;
using MessagePack.Resolvers;
using UnityEngine;

[MagicOnionClientGeneration(typeof(Backgammon.Contracts.IBackgammonHub))]
partial class MagicOnionGeneratedClientInitializer
{
}

public static class Startup
{
	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
	public static void Initialize()
	{
		var resolver = MessagePack.Resolvers.CompositeResolver.Create(
			MagicOnionGeneratedClientInitializer.Resolver,
			StandardResolver.Instance);

		StaticCompositeResolver.Instance.Register(resolver);
		MessagePackSerializer.DefaultOptions =
			MessagePackSerializer.DefaultOptions.WithResolver(StaticCompositeResolver.Instance);
	}
}
```

`[MagicOnionClientGeneration]` birden fazla servis alabilir:

```csharp
[MagicOnionClientGeneration(
	typeof(IBackgammonHub),
	typeof(IAuthService),
	typeof(ISpectatorHub))]
partial class MagicOnionGeneratedClientInitializer { }
```

### 4.2 Seçenekler

| Seçenek | Kullanım |
| --- | --- |
| `DisableAutoRegistration = true` | Resolver'ı elle kaydetmek isterseniz |
| `Serializer = typeof(MyResolver)` | Özel MessagePack resolver |
| `MessagePack.FormatterNamespace = "..."` | Üretilen formatter'ların namespace'i |
| `MessagePack.GenerateResolverForCustomFormatter = true` | Özel formatter'lar için resolver üret |

### 4.3 Önemli AOT kısıtları

- **Sunucu Native AOT desteklemez** (MagicOnion v7.0.0 notu). İstemci destekler.
- `UnsafeDirectBlit` formatter'ları 7.11.0'da **kullanımdan kaldırıldı** (güvenli
  olmayan deserialization). Kullanmayın.
- Generic tiplerde `where T : ...` kısıtları AOT'ta sorun çıkarabilir; DTO'ları
  somut tipler olarak tutun.
- `System.Text.Json` yerine MessagePack kullanın (AOT dostu).

---

## 5. İstemci bağlantısı

```csharp
using Cysharp.Net.Http;
using Grpc.Net.Client;
using MagicOnion.Client;

public sealed class BackgammonConnection : IAsyncDisposable
{
	private GrpcChannel _channel = null!;
	private IBackgammonHub _hub = null!;

	public async Task ConnectAsync(string baseUrl, string accessToken, bool useTls)
	{
		var handler = new YetAnotherHttpHandler
		{
			// TLS'te ALPN h2 pazarlığı yeterli; h2c'de zorunlu
			Http2Only = !useTls,
			Http2KeepAliveInterval = TimeSpan.FromSeconds(30),
			PoolIdleTimeout = TimeSpan.FromSeconds(90),
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		// Geliştirme sertifikası: OS deposu kullanılmaz
		if (useTls && IsDevelopment)
		{
			handler.RootCertificates = LoadPem("dev-cert.pem");
			// veya yalnızca geliştirmede:
			// handler.SkipCertificateVerification = true;
		}

		_channel = GrpcChannel.ForAddress(baseUrl, new GrpcChannelOptions
		{
			HttpHandler = handler,
			DisposeHttpClient = true,
		});

		_hub = await StreamingHubClient.ConnectAsync<IBackgammonHub, IBackgammonHubReceiver>(
			_channel,
			receiver: new HubReceiver(),
			options: StreamingHubClientOptions.CreateWithDefault()
				.WithClientHeartbeatInterval(TimeSpan.FromSeconds(15))
				.WithClientHeartbeatTimeout(TimeSpan.FromSeconds(5)),
			headers: new Metadata { { "authorization", $"Bearer {accessToken}" } });
	}

	public async ValueTask DisposeAsync()
	{
		if (_hub is not null) await _hub.DisposeAsync();
		await _channel.DisposeAsync();
	}
}
```

### 5.1 Unity ana iş parçacığına geçiş

`Backgammon.Client` Unity'ye özel tip içermez. Dispatcher soyutlaması:

```csharp
public interface IMainThreadDispatcher
{
	void Post(Action action);
}
```

Unity tarafında uygulama:

```csharp
public sealed class UnityMainThreadDispatcher : MonoBehaviour, IMainThreadDispatcher
{
	private static readonly ConcurrentQueue<Action> Queue = new();

	public void Post(Action action) => Queue.Enqueue(action);

	private void Update()
	{
		while (Queue.TryDequeue(out var a)) a();
	}
}
```

`Backgammon.Client` tüm receiver olaylarını bu arayüz üzerinden iletir; böylece
Unity API'lerine yalnızca ana iş parçacığında dokunulur.

### 5.2 Oyunla bağlantı noktası

`Backgammon.Client` oyunu **tanımaz**; yalnızca şu arayüzü çağırır:

```csharp
public interface IOnlineGame
{
	void OnConnectionStateChanged(ConnectionState state);
	void OnMatchmakingUpdate(MatchmakingTicketDto ticket);
	void OnMatchStarted(MatchSnapshotDto snapshot);
	void OnMatchEvent(MatchEventDto matchEvent, MatchSnapshotDto snapshot);
	void OnQuickChat(QuickChatMessageDto message);
	void OnError(ErrorInfo error);
}
```

Mevcut tavla oyunu bu arayüzü uygular. **Dikkat:** `OnMatchEvent`'e verilen
`MatchSnapshotDto` **canlı ve değişkendir**; olay işleyicisi döndükten sonra
mutasyona uğrayabilir. Saklamanız gereken skaler değerleri hemen kopyalayın.

### 5.3 Kural motoru adaptör noktası

`Backgammon.Rules.dll` Unity'de **sunucudakiyle aynı** derlemedir. Gerçek tavla
motorunuz ve bot yapay zekânız bu iki arayüze **adaptörle** bağlanır — çeviri
veya ikinci kopya **yoktur**:

| Arayüz | Dosya | Amaç |
| --- | --- | --- |
| `IGameRules` | `src/Backgammon.Rules/IGameRules.cs` | Başlangıç durumu, geçerli hamleler, hamle uygulama, maç bitişi/kazanan |
| `IBotBrain` | `src/Backgammon.Rules/IBotBrain.cs` | Durum + zar + kural → hamle |
| `IContentFilter` | `src/Backgammon.Rules/Social/IContentFilter.cs` | Küfür filtresi (istemci de aynı sonucu üretmeli) |

```csharp
// Backgammon.Rules/Adapters/MyEngineGameRules.cs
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

**Sertifikasyon.** Gerçek motor bağlanınca `tests/Backgammon.Tests/RulesConformanceTests.cs`
içindeki soyut `GameRulesConformanceTests` tabanından **tek bir alt sınıf** türetin;
30 testlik uyum paketi motorunuzu doğrular:

```csharp
public sealed class RealEngineConformanceTests : GameRulesConformanceTests
{
	protected override IGameRules CreateRules() => new MyEngineGameRules();
	protected override IBotBrain CreateBot() => new MyBotBrain();
}
```

Aynı paket Unity tarafında da çalıştırılabilir (EditMode testleri), böylece
sunucu ve istemcinin **aynı** kural sonucunu ürettiği kanıtlanır.

---

## 6. Android kontrol listesi

- [ ] **TLS zorunlu.** Cleartext HTTP/2 Android'de çalışmaz. `http://` yok.
- [ ] `AndroidManifest.xml`'de `android:usesCleartextTraffic="false"`.
- [ ] Network Security Config'te cleartext muafiyeti **yok**.
- [ ] `Internet` izni: `<uses-permission android:name="android.permission.INTERNET" />`.
- [ ] **IL2CPP** + **ARM64** (zorunlu, Google Play) + **ARMv7** (önerilen).
- [ ] `Api Compatibility Level`: **.NET Standard 2.1**.
- [ ] `Managed Stripping Level`: **Low** veya **Minimal** (MessagePack formatter'ları
	  için); `link.xml` ile koruma gerekebilir.
- [ ] `[MagicOnionClientGeneration]` initializer mevcut ve resolver kayıtlı.
- [ ] `RuntimeInitializeOnLoadMethod(BeforeSceneLoad)` ile resolver **sahne
	  yüklenmeden** kayıtlı.
- [ ] Geliştirme sertifikası için `RootCertificates` (PEM) veya
	  `SkipCertificateVerification` (yalnızca dev build).
- [ ] `Http2KeepAliveInterval` mobil ağlar için 30 sn.
- [ ] Wi-Fi ↔ 4G geçişinde yeniden bağlanma testi.
- [ ] Uygulama arka plana atılıp dönünce snapshot senkronu testi.
- [ ] **WebGL desteklenmiyor** (YetAnotherHttpHandler ve MagicOnion kısıtı).
- [ ] Konsol platformları desteklenmiyor.

### 6.1 `link.xml` örneği

```xml
<linker>
  <assembly fullname="Backgammon.Contracts" preserve="all" />
  <assembly fullname="Backgammon.Rules" preserve="all" />
  <assembly fullname="Backgammon.Client" preserve="all" />
  <assembly fullname="MessagePack" preserve="all" />
</linker>
```

---

## 7. Sürüm uyumluluk matrisi

| Bileşen | Sunucu | Unity istemcisi |
| --- | --- | --- |
| .NET | 10.0 | .NET Standard 2.1 |
| C# dili | latest | **9.0** (Unity 2022.3) |
| MagicOnion | 7.11.0 | 7.11.0 |
| MessagePack | 3.1.12 | 3.1.12 |
| Protokol sürümü | 1 | 1 |

> Paylaşılan projelerde C# 9 sınırı **zorunludur**. `file` scoped namespace,
> `required`, primary constructor kullanılamaz.

---

## 8. Sık karşılaşılan hatalar

| Hata | Neden | Çözüm |
| --- | --- | --- |
| `FormatterNotRegisteredException` | Resolver kayıtlı değil | §4.1 initializer + `StaticCompositeResolver` |
| `NotSupportedException: HTTP/2 is not supported` | h2c'de `Http2Only` yok | `Http2Only = true` |
| `AuthenticationException` (dev) | YetAnotherHttpHandler OS deposunu kullanmaz | `RootCertificates` veya `SkipCertificateVerification` |
| `InvalidOperationException: IL2CPP ...` | Stripping formatter'ı attı | `link.xml` + Stripping Level Low |
| Bağlantı 90 sn sonra kopuyor | `PoolIdleTimeout` | `Http2KeepAliveInterval` ayarla |
| `ProtocolVersionMismatch` | Sunucu/istemci sürümü farklı | Contracts DLL'ini güncelle |
