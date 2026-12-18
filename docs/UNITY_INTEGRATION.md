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

**Tercih edilen yol (UPM, sürüm sabitli):** `Packages/manifest.json` içine
`com.github-glitchenzo.nugetforunity` satırını ekleyin (§3.2.1). Unity paketi
kendisi indirir.

**Alternatif:** `https://github.com/GlitchEnzo/NuGetForUnity/releases` → `.unitypackage`
indirip `Assets → Import Package → Custom Package`.

**Restore — iki yol:**

```powershell
# A) komut satırı (CI / betik) — Unity kapalıyken
dotnet tool install --global NuGetForUnity.Cli
nugetforunity restore F:\Projects\Unity\Tavla3D
```

```
B) Unity Editor:  NuGet > Restore Packages
```

> CLI **transitif bağımlılıkları çözmez**; `Assets/packages.config` bu yüzden tam
> kapanış olarak tutulur (§3.2).

### 3.2 Gerekli NuGet paketleri

Unity'de `Assets/packages.config` **tek doğru kaynaktır**; NuGetForUnity CLI veya
Editor menüsü (`NuGet > Restore Packages`) bu dosyayı okur.

> **Önemli:** `nugetforunity` **komut satırı** aracı transitif bağımlılıkları
> çözmez (yalnızca Editor çözer). Bu yüzden `packages.config` **tam kapanış**
> olarak tutulur. Kapanışı yeniden üretmek için:

```powershell
# geçici bir netstandard2.1 projesinde
dotnet list package --include-transitive
```

Doğrulanmış liste (2026-11-16, MagicOnion 7.11.0):

| Paket | Sürüm | Neden |
| --- | --- | --- |
| `MagicOnion.Client` | 7.11.0 | Hub istemcisi |
| `MagicOnion.Abstractions` | 7.11.0 | `IStreamingHub`, filtreler |
| `MagicOnion.Shared` | 7.11.0 | Ortak yardımcılar |
| `MagicOnion.Serialization.MessagePack` | 7.11.0 | Tel serileştirme |
| `MessagePack` | **3.1.12** | Serileştirme — güvenlik pin'i (GHSA-qhrr-8q5h-9q3h) |
| `MessagePack.Annotations` | 3.1.12 | `[MessagePackObject]` |
| `Grpc.Net.Client` | 2.57.0 | gRPC taşıma |
| `Grpc.Net.Common` | 2.57.0 | gRPC ortak |
| `Grpc.Core.Api` | 2.57.0 | gRPC API |
| `System.IO.Pipelines` | 8.0.0 | `YetAnotherHttpHandler` çalışma zamanı bağımlılığı |
| `Microsoft.NET.StringTools` | 17.11.4 | `MessagePack` çalışma zamanı bağımlılığı — **eksikse `MessagePack.dll` yüklenmez** |
| `Microsoft.Bcl.AsyncInterfaces` | 8.0.0 | `IAsyncEnumerable` |
| `Microsoft.Bcl.TimeProvider` | 8.0.1 | `TimeProvider` (netstandard2.1) |
| `Microsoft.Extensions.Logging.Abstractions` | 6.0.0 | `Grpc.Net.Client` bağımlılığı |
| `System.Collections.Immutable` | 8.0.0 | `Grpc.Net.Client` bağımlılığı |
| `System.Diagnostics.DiagnosticSource` | 8.0.0 | `Grpc.Net.Client` bağımlılığı |
| `System.Threading.Channels` | 8.0.0 | MagicOnion kanal aktörleri |

**Bilinçli olarak listelenmeyenler** (Unity'nin netstandard2.1 profili zaten
sağlıyor; ikinci kopya "multiple precompiled assemblies" hatası verir):
`System.Buffers`, `System.Memory`, `System.Numerics.Vectors`,
`System.Runtime.CompilerServices.Unsafe`, `System.Threading.Tasks.Extensions`.

> **Sürüm uyumu:** `Directory.Packages.props` ile aynı sürümleri kullanın.
> MessagePack 3.1.12 zorunlu (GHSA-qhrr-8q5h-9q3h).

### 3.2.1 Doğrulanmış UPM paketleri

`Packages/manifest.json` (hepsi Git URL'i, sürüm etiketiyle sabitlenmiş):

```json
{
  "dependencies": {
	"com.cysharp.magiconion.client.unity": "https://github.com/Cysharp/MagicOnion.git?path=src/MagicOnion.Client.Unity/Assets/Scripts/MagicOnion.Client.Unity#7.11.0",
	"com.cysharp.yetanotherhttphandler": "https://github.com/Cysharp/YetAnotherHttpHandler.git?path=src/YetAnotherHttpHandler#1.10.0",
	"com.cysharp.unitask": "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask#2.5.11",
	"com.github-glitchenzo.nugetforunity": "https://github.com/GlitchEnzo/NuGetForUnity.git?path=/src/NuGetForUnity"
  }
}
```

| Paket | Sürüm | Not |
| --- | --- | --- |
| `com.cysharp.magiconion.client.unity` | 7.11.0 | `GrpcChannelx`, `GrpcChannelProviderHost`; asmdef adı **`MagicOnion.Unity`** |
| `com.cysharp.yetanotherhttphandler` | 1.10.0 | HTTP/2 taşıması; `Http2Only = true` |
| `com.cysharp.unitask` | 2.5.11 | **Zorunlu** — `MagicOnion.Unity.asmdef` buna referans verir |
| `com.github-glitchenzo.nugetforunity` | 4.5.0 | NuGet paket yöneticisi |

**Unity sürümü:** 2022.3+ veya Unity 6 **6000.0.34f1 ve üzeri** (daha eski Unity 6
sürümlerinde kaynak üretici hatalı). Bu proje **6000.3.8f1** ile doğrulandı.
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

### 5.3 Kural motoru adaptör noktası — **uygulandı**

`Backgammon.Rules.dll` Unity'de **sunucudakiyle aynı** derlemedir. Gerçek tavla
motoru (`Backgammon.Core`) bu arayüzlere **adaptörle** bağlanmıştır — çeviri
veya ikinci kopya **yoktur**. Adaptör `src/Backgammon.Rules.TavlaAI` projesindedir
ve sunucu ile Unity **aynı** `TavlaAiGameRules` / `TavlaAiBotBrain` kodunu kullanır.

| Arayüz | Dosya | Amaç |
| --- | --- | --- |
| `IGameRules` | `src/Backgammon.Rules/IGameRules.cs` | Başlangıç durumu, geçerli hamleler, hamle uygulama, maç bitişi/kazanan |
| `IBotBrain` | `src/Backgammon.Rules/IBotBrain.cs` | Durum + zar + kural → hamle |
| `IContentFilter` | `src/Backgammon.Rules/Social/IContentFilter.cs` | Küfür filtresi (istemci de aynı sonucu üretmeli) |

| Adaptör tipi | Görev |
| --- | --- |
| `TavlaAiBoardMapper` | DTO ↔ motor tahtası. **Ayna kuralı:** `dtoIndex = 24 - tavlaPoint`. Bar DTO `-1` ↔ motor `0`/`25`; toplama DTO `24` ↔ motor `25`/`0` |
| `TavlaAiGameRules` | `IGameRules` — `LegalMoveGenerator` + `BackgammonEngine` |
| `TavlaAiBotBrain` | `IBotBrain` — `GenerateAfterStates` + puanlayıcı |
| `ITavlaAiPositionScorer` | Eğitilmiş ONNX ağı için dikiş; bugün `HeuristicPositionScorer` (`heuristic-pip-v1`) |
| `TavlaAiRulesProvider` | Sunucu fabrikası; `Rules:Provider` = `TavlaAI` |

**Sertifikasyon.** `tests/Backgammon.Tests/TavlaAiRulesConformanceTests.cs` içindeki
tek alt sınıf, 30 testlik uyum paketini gerçek motora karşı çalıştırır:

```csharp
public sealed class TavlaAiRulesConformanceTests : GameRulesConformanceTests
{
	protected override IGameRules CreateRules() => new TavlaAiGameRules();
	protected override IBotBrain CreateBot() => new TavlaAiBotBrain();
}
```

**Derlemeleri Unity'ye kopyalama.** Elle kopyalamayın:

```powershell
pwsh -File scripts/unity/Sync-UnityPlugins.ps1
```

Betik `Backgammon.Contracts.dll`, `Backgammon.Rules.dll`,
`Backgammon.Rules.TavlaAI.dll` ve `Backgammon.Client.dll` dosyalarını
`Assets/Plugins/Managed` altına kopyalar ve motor deposunun kendi eklenti
senkron betiğini çağırır. İdempotenttir.

### 5.4 Unity çevrimiçi mod — **uygulandı**

Oyun **çift modludur**; mevcut çevrimdışı oyun korunur.

| Mod | Davranış |
| --- | --- |
| `GameMode.Local` | Mevcut çevrimdışı oyun: zar, sıra ve yapay zeka tamamen istemcide |
| `GameMode.Online` | Sunucu yetkili: zar sunucuda atılır, hamle sunucuda doğrulanır, tahta yalnızca sunucu snapshot'ından güncellenir |

**Dosyalar** (`Assets/Backgammon.Online/`, asmdef `TavlaAI.Online`):

| Dosya | Görev |
| --- | --- |
| `MagicOnionBootstrap.cs` | `[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]`; `GrpcChannelProviderHost.Initialize` + `YetAnotherHttpHandler { Http2Only = true }` |
| `MagicOnionGeneratedClientInitializer.cs` | `[MagicOnionClientGeneration]` — IL2CPP için zorunlu |
| `UnityDispatcher.cs` | `IDispatcher` → `UnityMainThreadDispatcher.Enqueue` |
| `OnlineBoardAdapter.cs` | Saf C#: `BoardStateDto`/`MoveDto` ↔ `BackgammonState`/`MoveSequence` (EditMode'da test edilir) |
| `OnlineGameBridge.cs` | `IOnlineGame` uygulaması; `BackgammonClient` + `Stage2Clients` sahibi, "Çevrimiçi" düğmesi ve durum paneli |

**Akış.**

```
GameBootstrap.SetGameMode(Online)
   └─► OnlineGameBridge.ConnectAsync()
         └─► BackgammonClient.ConnectAsync()  (misafir girişi, JWT)
               └─► EnqueueAsync()  → bot/insan eşleşmesi
                     └─► OnMatchStarted(snapshot)
                           └─► OnlineBoardAdapter.FromSnapshot(...) → BackgammonState
                                 └─► GameBootstrap.ApplyOnlineState(state)
                                       └─► GameOrchestrator.LoadState(state)
                                             └─► BoardView / DiceView / CubeView güncellenir

oyuncu taşı oynatır → BoardInputController.MoveCompleted
   └─► GameBootstrap.OnlineMoveCommitted(MoveSequence)
         └─► OnlineBoardAdapter.ToMoves(sequence) → MoveDto[]
               └─► BackgammonClient.SubmitTurnAsync(moves)
                     └─► sunucu doğrular (aynı TavlaAiGameRules) → TurnApplied
```

**Taşıma dikişi.** `ClientOptions.HttpHandlerFactory` Unity'nin
`YetAnotherHttpHandler` örneğini enjekte etmesini sağlar; `Backgammon.Client`
Unity'ye özel hiçbir tip görmez. `ConfigureHttpHandler` fabrikadan **sonra** çalışır.

**Çevrimiçi modda kapatılanlar:** yerel zar atma, yerel yapay zeka döngüsü,
"Geri al" ve "Yeni oyun" düğmeleri. Tahta girişi yalnızca sıra
oyuncudayken ve zar sunucudan geldiğinde açılır.

### 5.4.0 Küp (doubling cube) — **uygulandı**

Küp artık çevrimiçi maçta da oynanır; kurallar tek bir yerde, `Backgammon.Rules`
içindeki `DoublingCube` sınıfında tanımlıdır ve istemci ile sunucu **aynı** kodu
kullanır.

| Kural | Davranış |
| --- | --- |
| Başlangıç | Her oyun küp 1'de ve ortada başlar; oyun bitince sıfırlanır |
| Teklif hakkı | Yalnızca sırası olan taraf, taş oynamadan **önce** teklif edebilir |
| Sahiplik | Küp bir taraftaysa yalnızca sahibi yeniden teklif edebilir |
| Kabul | Küp ikiye katlanır ve **kabul edenin** olur; teklif eden aynı zarlarla oynamaya devam eder |
| Ret | Teklif eden oyunu **mevcut değer** üzerinden kazanır (mars çarpanı yok) |
| Ölü küp | Küp değeri iki tarafın da ihtiyaç duyduğu puana ulaştıysa teklif yasak |
| Crawford | Hedefe 1 kalan tarafın ilk oyununda küp kullanılamaz (`IsCrawfordGame`) |
| Zaman aşımı | Cevap gelmezse küp otomatik **kabul** edilir (`Match:CubeOfferSeconds`, varsayılan 20 sn) |
| Bot | Bot, sırası gelince **eğitilmiş küp ağını** (`TavlaAiCubeAdvisor`) kullanır; model yoksa pip sezgiseline düşer. Teklif edilirse kabul/ret kararı da aynı ağdan gelir |

**Ağ.** Küp kararları sunucudaki `models/cube.onnx` ağından gelir (`Rules:CubeModelPath`).
Ölçülen küp ER'si **0.0026**; kapalı-form `EquityCubeAdvisor` 0.0642, pip sezgiseli daha
kötüdür. Ağ yüklenemezse sunucu `HeuristicCubeAdvisor`'a düşer ve açılışta uyarı loglar.
Hamle ağı da en iyi oyun ağıyla güncellendi: `models/model.onnx` artık
`corpus_sl_v2/mp100_2ply/seed1` (contact ER **0.0068**, race ER **0.0117**).

**Sözleşme.** `MatchStateDto` şu küp alanlarını taşır: `CubeValue`, `CubeOwner`,
`CubeOffer` (`CubeOfferDto`), `IsCrawfordGame`, `CrawfordPlayed`. Yeni hub metotları:

```csharp
Task<MatchStateDto> OfferDoubleAsync(CubeOfferRequest request);
Task<MatchStateDto> RespondToDoubleAsync(CubeResponseRequest request);
```

`BackgammonClient` bunları `OfferDoubleAsync()` ve `RespondToDoubleAsync(bool accept)`
olarak sarmalar. Yeni olaylar: `MatchEventKind.CubeOffered`, `CubeAccepted`,
`CubeDeclined`. Yeni hata kodları: `CubeNotAllowed` (4010),
`NoPendingCubeOffer` (4011). Ret nedeniyle biten maçta `MatchEndReason.CubeDeclined`
raporlanır.

**Teklif penceresi.** Küp **zar atılmadan önce** teklif edilir; kapanma koşulu
`MatchStateDto.HasRolled == true`. Otomatik zar modunda sunucu bir **pre-roll penceresi**
açar (`Match:PreRollCubeWindowSeconds`, varsayılan 2 sn): `HasRolled=false`, `Dice=null`,
`AwaitingCube` olayı gelir. İstemci teklif düğmesini yalnızca bu pencerede gösterir
(`!state.HasRolled`); pencere kapanınca sunucu zarı atar ve teklif reddedilir.

**Pes etme.** `ResignAsync(ResignRequest)` yalnızca **geçerli oyunu** bitirir: rakip oyunu
mevcut bahis üzerinden kazanır; çok oyunlu maçta tahta sıfırlanıp oyun sürer, maç ancak
pes etme maçı belirliyorsa biter.

**Oyun içi zar modu.** `SetAutoRollAsync(SetAutoRollRequest)` maç sürerken zar modunu
değiştirir. Zar atılmadan `AutoRoll = false` yapılırsa mevcut tur hemen manuel zar bekler;
zar atıldıktan sonraki değişiklik sonraki turdan itibaren geçerlidir. Manuel zar beklenirken
`AutoRoll = true` yapılırsa, bekleyen küp teklifi yoksa sunucu **hemen** zar atar. Küp cevabı
beklenirken zar atılmaz; cevap, teklif sırasındaki zar moduna göre işlenir. Panelde
"Zar: otomatik / manuel" düğmesi bu çağrıyı yapar (eşleşme öncesi seçim de aynı bayrağı taşır).

**Önemli — dağıtım.** Hub metodları tel üzerinde sıra numarasıyla eşlenir. Sunucu
güncellenmeden yeni istemci çağrı yaparsa `StreamingHub method '<id>' is not found`
(`Unimplemented`) döner. Küp/pes/zar modu metotlarını kullanmak için canlı sunucuya
`scripts/deploy/Deploy-Live.ps1` çalıştırılmalıdır.

**İstemci tarafı.** `CubeView` görünümü `CubeViewModel`'e ek olarak artık
`snapshot.State.CubeOffer` durumunu da okumalıdır:
* `CubeOffer != null` ve `OfferedBy` rakip → "Kabul / Ret" düğmeleri,
* `CubeOffer != null` ve `OfferedBy` biz → "Teklif bekleniyor" göstergesi,
* aksi hâlde `DoublingCube.CanOffer(state, myColor)` **ve** `state.HasRolled == false`
  sonucu teklif düğmesini açar (pencere: `AwaitingCube` olayı → `Dice = null`).

### 5.4.0b Maç seçenekleri: oyun sayısı, manuel zar, otomatik zorunlu hamle — **uygulandı**

Eşleşmeye girmeden önce oyuncu üç seçim yapar. Hepsi `MatchPreferencesDto` ile
`EnqueueAsync(preferences)` çağrısına eklenir; sunucu değerleri aralığa kıskaçlar.

| Seçenek | Alan | Davranış |
| --- | --- | --- |
| Maç uzunluğu | `Mode` = `Points` / `GameCount` | `Points`: hedef puana kadar (klasik). `GameCount`: seçilen oyun sayısının çoğunluğu (best-of, tek sayı) |
| Oyun sayısı | `TargetPoints` veya `GameCount` | Sunucu `Match:MaxTargetPoints` / `Match:MaxGameCount` ile sınırlar |
| Otomatik zar at | `AutoRoll` | `true`: sunucu sıra başında atar. `false`: oyuncu **Zar At** düğmesine basmalı; sunucu `RollDiceAsync` bekler |
| Otomatik taş toplama | `AutoPlayForcedMoves` | `true`: **(a)** turdaki tüm yasal hamleler toplama ise (aynı taşı farklı zarlarla toplamak dahil) sunucu hepsini toplar; **(b)** tek farklı hamle varsa oynar. Tahta üzerinde yürüyen taş / farklı hedef varsa tur oyuncuda kalır. `false`: oyuncu oynar |

**Akış (`AutoRoll = false`):**

```
Sunucu: OnMatchEvent(AwaitingRoll, state.AwaitingRoll = true, Dice = null)
İstemci: "Zar At" düğmesi → BackgammonClient.RollDiceAsync()
Sunucu: zar atılır → OnMatchEvent(TurnStarted) → normal hamle akışı
```

`AwaitingRoll = true` iken `SubmitTurnAsync` `RollNotRequired` ile reddedilir. Eşleştirme
yalnızca **aynı maç uzunluğunu** seçenler arasında olur; otomasyon bayrakları kişiye özeldir.

**Sıra akışı.** `MatchStateDto.MatchMode`, `GameCount`, `GamesToWin`, `GamesWon`,
`AutoRoll`, `AutoPlayForcedMoves`, `AwaitingRoll` snapshot'ta istemciye gelir; `CubeView`
ve zar paneli bu alanlara bakmalıdır.


**Doğrulama.** `Assets/Backgammon.Online/Tests/EditMode/OnlineBoardAdapterTests.cs`
— 13 test: ayna numaralandırma, bar/toplama sayaçları, zar yükleme, tur rengi,
maç skoru, `MoveSequence` ↔ `MoveDto` gidiş-dönüşü, `Hit` bayrağının konumdan
türetilmesi. Unity batchmode: **20/20 EditMode testi geçti**.

#### 5.4.1 Panelin kendini kurması — **uygulandı**

Bileşenin sahneye elle eklenmesi kırılgandı: `Main.unity` `SceneBuilder` ile
yeniden üretildiğinde veya oyun başka bir sahneye geçtiğinde çevrimiçi panel
sessizce kayboluyordu. Bu yüzden `OnlineGameBridge` kendini kendisi kurar:

```csharp
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
private static void RegisterAutoInstall()
{
    SceneManager.sceneLoaded -= OnSceneLoaded;   // domain reload kapalıyken çift aboneliği önler
    SceneManager.sceneLoaded += OnSceneLoaded;
}

private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => EnsureInstalled();
```

`EnsureInstalled()` `GameBootstrap.Instance` yoksa hiçbir şey yapmaz; böylece
çevrimdışı oyun ve menü sahneleri etkilenmez. `SceneBuilder` ayrıca bileşeni
sahneye de ekler (yeni üretilen sahneler için çift güvence).

**Nasıl denenir.**

1. Unity'de `Assets/Scenes/Main.unity` açılır.
2. **Play**'e basılır. Sol altta panel görünür:
   `Cevrimdisi` / `[Cevrimici oyna] [Vazgec] [Cevrimdisi]`
3. **Cevrimici oyna** → `https://game.koseli.com.tr:5002` (canlı, `Rules:Provider=TavlaAI`).
4. Durum: `Baglaniyor...` → `Baglandi` → `Rakip araniyor...`
5. `Matchmaking:BotFallbackSeconds` (10 s) sonra rakip bulunamazsa
   `Rakip bulunamadi, bot ile oynuyorsun` ve maç başlar.
6. **Cevrimdisi** → yerel moda döner.

**Doğrulama.** `Assets/Backgammon.Online/Tests/PlayMode/OnlineBridgeInstallTests.cs`
— 3 test: sahne yüklendiğinde köprünün kurulması, panelin ve üç düğmenin
varlığı, `EnsureInstalled()`'ın tekrar çağrıldığında ikinci bir köprü
kurmaması. Unity batchmode: **46/46 PlayMode testi geçti**.

> **Not.** Bu testler, `GameBootstrap`'ın `DontDestroyOnLoad` olmasından
> kaynaklanan gerçek bir hatayı ortaya çıkardı: sahne kaldırıldığında görünümler
> yok ediliyor ama `GameBootstrap` yaşamaya devam ediyor ve `RefreshViews()`
> yok edilmiş `RectTransform`'a dokunup `MissingReferenceException` fırlatıyordu.
> `Update()` ve `RefreshViews()` artık `BoardView == null` kontrolüyle erken
> çıkıyor.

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
| C# dili | latest | **9.0** (Unity 2022.3+) |
| Unity | — | **6000.3.8f1** (doğrulandı; en az 6000.0.34f1) |
| MagicOnion | 7.11.0 | 7.11.0 |
| MessagePack | 3.1.12 | 3.1.12 |
| Grpc.Net.Client | 2.85.0 | 2.57.0 (MagicOnion 7.11.0 ile gelir) |
| YetAnotherHttpHandler | — | 1.10.0 |
| UniTask | — | 2.5.11 |
| Protokol sürümü | **2** | **2** (en az 1) |
| Kural sağlayıcısı | `Rules:Provider` = `TavlaAI` | aynı `TavlaAiGameRules` derlemesi |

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
| `Assembly 'MessagePack.dll' will not be loaded ... Unable to resolve reference 'Microsoft.NET.StringTools'` | `Microsoft.NET.StringTools` `packages.config`'te yok | `Microsoft.NET.StringTools` 17.11.4 ekleyip restore edin (§3.2) |
| `Assembly 'MagicOnion.Unity.dll' will not be loaded ... Reference has errors 'MagicOnion.Client'` | NuGet paketleri restore edilmemiş | `nugetforunity restore <proje>` veya `NuGet > Restore Packages` |
| `error CS1061: 'GameOrchestrator' does not contain a definition for 'LoadState'` | `Assets/Plugins/Managed/Backgammon.UI.dll` eski | `pwsh -File scripts/unity/Sync-UnityPlugins.ps1` |
| `Unable to resolve reference 'Microsoft.CodeAnalysis'` (yalnızca uyarı) | Roslyn analyzer'ları Editor'de yüklenemez | Zararsız; derlemeyi etkilemez |
