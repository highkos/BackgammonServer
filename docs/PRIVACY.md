# Kişisel Veri Envanteri ve Saklama (KVKK Taslağı)

> **Bu bir hukukî görüş değildir.** KVKK (6698) ve Google Play kullanıcı verisi
> politikasına uyum için veri envanteri ve saklama süresi taslağıdır. Yayına
> çıkmadan önce hukuk danışmanı ile gözden geçirilmelidir.

İlke: **veri en aza indirme**. Zorunlu olmayan hiçbir kişisel veri toplanmaz.

---

## 1. Veri envanteri

| # | Veri | Kategori | Kaynak | Amaç | Hukukî temel (taslak) | Saklama |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `PlayerId` (GUID) | Takma adlı | Sunucu üretir | Hesap kimliği | Sözleşmenin ifası | Hesap silinene kadar |
| 2 | `DeviceIdHash` (SHA-256 + pepper) | Takma adlı | İstemci | Misafir girişi, hesap eşleme | Sözleşmenin ifası | Hesap silinene kadar |
| 3 | `DisplayName` | Kişisel (kullanıcı seçimi) | Kullanıcı | Oyun içi görünen ad | Sözleşmenin ifası | Hesap silinene kadar |
| 4 | `Rating`, `GamesPlayed`, `GamesWon` | Türetilmiş | Sunucu | Eşleştirme, sıralama | Meşru menfaat | Hesap silinene kadar |
| 5 | Maç kaydı (`MatchId`, oyuncular, sonuç, süre) | Takma adlı | Sunucu | Maç geçmişi, hile incelemesi | Meşru menfaat | **2 yıl** |
| 6 | Zar/hamle kaydı (`DiceRolls`, `Moves`) | Takma adlı | Sunucu | Denetim, hile incelemesi, hata ayıklama | Meşru menfaat | **1 yıl** |
| 7 | Kısa mesaj kaydı (`QuickChatLogs`) | Takma adlı | Sunucu | Kötüye kullanım incelemesi | Meşru menfaat | **90 gün** |
| 8 | Erişim/güvenlik günlükleri (IP, zaman, hata) | Kişisel (IP) | Sunucu | Güvenlik, tanılama | Meşru menfaat | **30 gün** |
| 9 | JWT yenileme token'ı (hash) | Takma adlı | Sunucu | Oturum sürdürme | Sözleşmenin ifası | Token ömrü (30 gün) |
| 10 | Hesap silme talebi kaydı | Takma adlı | Sunucu | Yasal ispat | Yasal yükümlülük | **3 yıl** |
| 11 | Sohbet mesajı — maç kanalı | Kişisel (içerik) | Kullanıcı | İletişim, şikâyet incelemesi | Sözleşmenin ifası | **90 gün** |
| 12 | Sohbet mesajı — özel (DM) | Kişisel (içerik) | Kullanıcı | İletişim, çevrimdışı teslim | Sözleşmenin ifası | **90 gün** |
| 13 | Sohbet mesajı — oda | Kişisel (içerik) | Kullanıcı | Topluluk, moderasyon | Meşru menfaat | **7 gün** |
| 14 | Arkadaş ilişkisi | Takma adlı | Kullanıcı | Sosyal graf | Sözleşmenin ifası | İlişki bitince **30 gün** |
| 15 | Engel listesi | Takma adlı | Kullanıcı | Güvenlik, taciz önleme | Meşru menfaat | Engel kalkana kadar |
| 16 | Şikâyet (rapor) kaydı | Takma adlı | Kullanıcı | Moderasyon, yasal ispat | Yasal yükümlülük | **3 yıl** |
| 17 | Susturma / ban kaydı | Takma adlı | Sunucu | Moderasyon | Meşru menfaat | **1 yıl** |
| 18 | Kullanım şartları kabulü (sürüm + zaman) | Takma adlı | Kullanıcı | Yasal ispat | Yasal yükümlülük | Hesap silinene kadar + **3 yıl** |

> **11–18 satırları Aşama 2 kapsamındadır ve sunucu tarafında UYGULANMIŞTIR**
> (2026-11-15). Tablolar: `ChatMessages`, `MessageDeliveries`, `Friendships`,
> `Blocks`, `Reports`, `PlayerEntity.ChatViolationCount/MuteUntilUtc/TermsAccepted*`.
> Saklama süreleri `Chat:Retention` yapılandırmasından gelir ve
> `ChatRetentionService` tarafından 6 saatte bir uygulanır. Tasarım:
> [`STAGE2-SOCIAL.md`](STAGE2-SOCIAL.md) §16.

### Toplanmayan veriler

- Ad, soyad, e-posta, telefon, adres — **toplanmaz** (misafir girişi).
- Reklam kimliği (GAID/IDFA) — **toplanmaz**.
- Konum — **toplanmaz**.
- Kişi listesi, fotoğraf, mikrofon — **toplanmaz**.
- Ödeme bilgisi — **toplanmaz** (Aşama 1'de yok).

> Google Play Games ile hesap bağlama ileride eklenirse, o zaman yalnızca
> `PlayerId` (Play Games) eşlemesi saklanır; ek kişisel veri alınmaz.

---

## 2. Saklama ve silme

| Olay | Davranış |
| --- | --- |
| Hesap silme (`DeleteAccountAsync`) | `DisplayName` anonimleştirilir (`deleted-<hash>`), `DeviceIdHash` silinir, token'lar iptal edilir. Maç/hamle kayıtları **takma adlı** olarak saklanır (hile incelemesi). |
| Saklama süresi dolan kayıt | Günlük temizlik görevi (Aşama 1.9) siler. |
| Yedekler | Diskte **tek günlük set** tutulur (`C:\Backups\Current`); her çalıştırma öncekinin üzerine yazar. Silme talebi bu yüzden en geç **24 saat** içinde yedeklerde de etkili olur. |
| Sunucu kapanışı | Veri ihracı için `scripts/export-player-data.ps1` (Aşama 2). |

---

## 3. Veri sahibi hakları (KVKK m.11)

| Hak | Uygulama |
| --- | --- |
| Bilgi talep etme | `docs/PRIVACY.md` (bu belge) + uygulama içi bağlantı |
| Veriye erişim | Aşama 2: `export-player-data` uç noktası |
| Düzeltme | `DisplayName` değiştirme |
| Silme | `DeleteAccountAsync` |
| İtiraz | Destek kanalı |

İletişim: `privacy@<alan-adı>` (yayın öncesi doldurulacak).

---

## 4. Veri işleyenler ve aktarım

| Taraf | Veri | Amaç | Konum |
| --- | --- | --- | --- |
| Barındırma sağlayıcısı | Tüm sunucu verisi | Sunucu işletimi | Türkiye/AB (seçilecek) |
| (Yok) | — | — | — |

Yurt dışına aktarım yapılmaz. Üçüncü taraf analitik/CRASH raporlama Aşama 1'de
**yok**; eklenirse bu tablo güncellenir.

---

## 5. Güvenlik önlemleri

| Önlem | Uygulama |
| --- | --- |
| Aktarım şifreleme | TLS 1.2+ (zorunlu, canlı) |
| Parola | Yok (misafir girişi); token tabanlı |
| Cihaz kimliği | Tek yönlü hash + sunucu tarafı pepper (sır) |
| Token | Kısa ömürlü access (15 dk) + rotasyonlu refresh (30 gün) |
| Erişim kontrolü | Her hub metodunda `playerId` yetki kontrolü |
| Günlük | PII maskelenir; token/parola asla loglanmaz |
| Yedek | Erişim kısıtlı dizin, ACL |
| Sır yönetimi | user-secrets / makine ortam değişkeni; repoda yok |

---

## 6. Google Play uyum kontrol listesi

- [ ] Gizlilik politikası URL'si (bu belgenin yayınlanmış hâli).
- [ ] Veri güvenliği formu: toplanan veriler §1 ile eşleşiyor.
- [ ] Hesap silme: uygulama içi + web üzerinden erişilebilir.
- [ ] Kullanıcı içeriği (Aşama 2 chat): raporlama, engelleme, moderasyon.
- [ ] Çocuklara yönelik değilse yaş sınıflandırması doğru.
- [ ] Reklam kimliği kullanılmıyorsa beyan edilir.
