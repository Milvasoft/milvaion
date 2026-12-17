# Fulow ajanı: platformu bilen ve kullanan asistan planı

Hazırlandı: 2026-12-17. Durum: plan, kod yok.

## Hedef

Fulow'un her ekranından ulaşılan, platformun tamamını kullanabilen, daha önce yapılanları ve kullanıcının kararlarını hatırlayan, arka planda kendi kendine sistemi izleyen bir ajan. Bulut modelleriyle (Anthropic, OpenAI, Gemini) ve yerel modellerle (Ollama, vLLM, LM Studio, llama.cpp) çalışır. Kapalı ağ kurulumlarında tamamen yerel çalışabilir.

Bunun yöntemi Claude Code'un kendi çalışma şekliyle aynıdır: model her şeyi aklında tutmaz. Etrafına beş katman kurulur:

1. **Araçlar:** platformu okur ve değiştirir, gerekeni arayıp yükler.
2. **Bağlam yönetimi:** önbellek, sıkıştırma, eski sonuçların kısaltılması.
3. **Hafıza:** kullanıcı ve proje kararları, olay özeti, ürün dokümanı.
4. **Rehber (skill):** Fulow'un nasıl iyi kullanılacağı, tek kaynaktan.
5. **Kurallar:** yetki, onay, denetim kaydı, bütçe.

Hepsi tek sürümde çıkar (toplu sürüm kuralı). Her şey Apache 2.0 ve ücretsizdir.

## Bugünkü durum (kodda doğrulandı, 2026-12-17)

| Parça | Var | Eksik |
|---|---|---|
| Sağlayıcılar (`src/Fulow.Ai`) | Anthropic (resmi SDK), OpenAI, Gemini, `OpenAICompatible` (BaseUrl ile Ollama/vLLM, anahtarsız). Hepsinde streaming ve tool calling var. Reasoning için tek `Effort` alanı. Bağlantılar projeye ait `AiConnection` kaydında, anahtar proje secret'ında. | Prompt cache hiçbir yerde yok. Kullanımda cache token alanı yok. Model yetenek profili yok. |
| Asistan (`AssistantService`, 701 satır) | SSE ile streaming. Yaklaşık 85 MCP aracı ve `ExposeAsTool` workflow'ları API içinde, kullanıcının yetkisiyle çalışır. Okuyan araç hemen çalışır, değiştiren araç onay ister (sunucu tarafında, 15 dk, tek kullanımlık, argüman hash'i). Taslak farkı gösterilir. Secret maskelenir. Sohbet kilidi var. | Her model çağrısında system prompt, tüm araçlar ve sohbetin tamamı yeniden gönderiliyor. Sayfa bilgisi system prompt'un içinde, bu yüzden önbelleklenemiyor. Sıkıştırma yok. Hafıza yok. Araç arama yok. Arayüzü gezdiremiyor. |
| Arayüz | `components/Assistant.jsx` sağ altta yüzen panel. `Layout.jsx:453`'te her sayfaya ekleniyor. | Menüde yeri yok. Ayrı bir sayfası yok. Cevaplar düz metin. |
| Agent node | `WorkflowAgentService` ve `AgentRunner` API içinde kalıcı ajan döngüsü: claim/WakeAt, onay gelince uyanma, iş bekleme. Agent hafızası (`AgentMemoryMessage`, son N mesaj). | Asistanla ortak bir çekirdeği yok; iki ayrı döngü. |
| RAG | Knowledge base: `KnowledgeChunk.Embedding real[]`, kaba kuvvet benzerlik araması. Embedding: OpenAI, OpenAI uyumlu, Gemini. | Ürün dokümanları indekslenmiyor. Anthropic'te embedding yok. |
| Ölçüm | AI Evals (dataset, run, sonuç). AI Usage, AI Budget. | Ajan senaryosu testi (araç kullanımı, doğru yazma) yok. |
| Bildirim, onay | `InternalNotification` gelen kutusu, `NotificationChannel`, workflow Approval akışı. | Ajanın bıraktığı öneriler için bir yer yok. |
| Rehber | 3 MCP prompt'u (`diagnose_job`, `overnight_review`, `explain_workflow`), kodda sabit prompt sınıfları. | Skill kavramı yok. |

## Hedef mimari

```text
 Asistan paneli (menü yanında)  ─┐
 Asistan sayfası (/assistant)    ├─▶ Ön katman (netleştirici) ─▶ Ajan çekirdeği ─▶ Sağlayıcı katmanı (önbellekli)
 Arka plan ajanı (olay, zaman) ──┘          │                         │                   Anthropic / OpenAI / Gemini /
                                            │                         │                   OpenAI uyumlu (yerel)
                                            ▼                         ▼
                                   kısa soru kartı           Araçlar: MCP + workflow araçları
                                                             + arayüz araçları (gezinme, form doldurma)
                                                             + hafıza + doküman arama + rehber
                                                             Bağlam yöneticisi: önbellek, sıkıştırma
                                                             Kurallar: yetki, onay, denetim, bütçe
```

**Ajan çekirdeği** (`Fulow.Infrastructure/Services/Ai/Agent/`): döngü, bağlam yöneticisi, araç kataloğu, hafıza ve rehber yükleme tek yerde olur. Asistan, arka plan ajanı ve workflow Agent node'u bunu kullanır. `AgentRunner`'ın kalıcı adım mantığı (claim, WakeAt, onay bekleme) korunur; yalnızca model çağrısı, bağlam ve araç kataloğu ortak çekirdeğe taşınır. Böylece önbellek, sıkıştırma ve yerel model profilleri Agent node'una da gelir.

## Kararlar ve gerekçeleri

1. **Arka plan ajanı worker'da değil, API'nin içinde bir arka plan servisi olarak çalışır.** Buğra worker önerdi ve "mantıksızsa önerdiğin gibi" dedi. Worker'ı seçmeme gerekçeleri:
   - Araçlar ve yetki koruması (`McpPermissionGuard`) API'nin içinde. Bir worker bunlara HTTP üzerinden, ayrı bir API anahtarıyla erişmek zorunda kalır.
   - Worker'lar Workers listesinde, işleri de Jobs listesinde görünür. Workflow'la aynı görünürlük sorunu olur.
   - Kalıcı ajan döngüsü zaten var (`WorkflowAgentService`): claim, WakeAt, onay bekleme, birden çok API kopyasında güvenli çalışma.
   - Ayrı bir bileşen kurulum ve sürüm yükü getirir. Rol ayrımı yapılmaması 2026-12-10'da kararlaştırıldı.

   Ajanın kendi tabloları olur (`AgentTask`, `AgentWatch`). Jobs, Workflows ve Workers listelerinde görünmez. Ölçek gerekirse aynı imajın "yalnızca ajan" modunda çalışması sonradan eklenebilir; kod aynı kalır.
2. **Ajan yazmaz, önerir.** Arka plan ajanının değiştiren her işlemi bir öneri olarak kalır; bir kullanıcı kendi yetkisiyle onaylarsa çalışır. Okuma serbesttir.
3. **Skill tek kaynaktan iki tüketiciye gider.** `skills/fulow/` klasörü hem dış ajanlarda (Claude Code, Claude Desktop, Cursor + Fulow MCP) hem yerleşik ajanda kullanılır.
4. **Doküman araması embedding'e bağlı değildir.** Postgres tam metin araması kullanılır; böylece Anthropic bağlantısıyla, yerelde ve ücretsiz çalışır. Embedding bağlantısı varsa sonuç ona göre yeniden sıralanır.
5. **Önbellek için önek sabit tutulur.** Araç listesi, rehber ve hafıza dizini sabit önekte, değişen her şey (sayfa, saat, yeni mesaj) sondadır. Sıkıştırma her turda değil, eşik aşılınca tek seferde yapılır; böylece önbellek bozulmaz.
6. **Yerel modeller için ayrı kod yazılmaz, ayar profili yazılır.** Aynı çekirdek; küçük model profili daha az araç, daha kısa rehber ve zorunlu netleştirici kullanır.

## İş paketleri

Her paketin sonunda birim testleri, gerekiyorsa entegrasyon testi ve doküman güncellemesi yapılır. Dosyalar ayrık olduğu sürece paketler paralel oturumlarda yürüyebilir (sıra en sonda).

### A. Sağlayıcı katmanı: önbellek ve kullanım ölçümü

Dosyalar: `src/Fulow.Ai/*Provider.cs`, `AiClient.cs`, `IAiProvider.cs`, `Fulow.Domain/AiUsage.cs`, `AiConnection.cs`, `AiUsageRecorder.cs`, `AiConnectionClient.cs`, `pages/AiUsage/*`, migration.

1. `AiCompletionRequest`'e `CacheKey` (sohbet veya görev kimliği) ve `CachePolicy` (Off, Default, Long) eklenir.
2. **Anthropic:** araç listesinin sonuna, system bloğunun sonuna ve son mesaja `cache_control` (ephemeral) konur; en fazla 4 kesme noktası kullanılır. `Long` için 1 saatlik TTL seçeneği (arka plan ajanı ve az kullanılan sohbetler için). SDK'daki tam alan adları uygulama sırasında `claude-api` skill'inden doğrulanır.
3. **OpenAI ve OpenAI uyumlu:** `prompt_cache_key` = CacheKey. Önbellek otomatiktir; okunan token `usage.prompt_tokens_details.cached_tokens`'tan alınır. vLLM ve llama.cpp önek önbelleğini kendisi yapar, yalnızca önek sabit kalmalıdır.
4. **Gemini:** örtük önbellek; `cachedContentTokenCount` okunur.
5. `AiCompletion`'a `CacheReadTokens` ve `CacheWriteTokens`. `AiUsage`'a aynı iki sütun (migration). `AiConnection`'a isteğe bağlı `CachedInputPricePerMillion` ve `CacheWritePricePerMillion`; boşsa sağlayıcının bilinen oranı kullanılır.
6. AI Usage ekranında önbellekten okunan ve yazılan token, kazanılan tutar ve önbellek isabet oranı gösterilir.
7. `AssistantPrompt`'tan sayfa ve tarih çıkarılır; kullanıcı mesajının başına `<context page="..." time="..."/>` olarak eklenir. Araçlar ada göre sıralı ve deterministik gönderilir.
8. Testler: `BuildParameters` kesme noktalarını doğru yere koyuyor, aynı sohbette önek bayt olarak aynı kalıyor, kullanım alanları üç sağlayıcıda doğru okunuyor.

Bitti sayılır: uzun bir sohbette ikinci turdan itibaren girdi token'larının büyük kısmı önbellekten okunuyor ve bu AI Usage ekranında görünüyor.

### B. Bağlam yöneticisi

Dosyalar: yeni `Services/Ai/Agent/ContextManager.cs`, `AssistantService.BuildMessagesAsync`, `AiConversationMessage` (yeni rol `Summary`), migration.

1. Her mesajın token tahmini saklanır (sağlayıcının döndürdüğü gerçek sayı varsa o).
2. Eşik: modelin bağlam penceresinin yüzde 60'ı (profil, paket J). Eşik aşılınca tek seferlik sıkıştırma yapılır:
   - Son 6 tur olduğu gibi kalır.
   - Öncesi küçük bir model çağrısıyla (özetleyici rolü) özetlenir: kararlar, açık işler, kimlikler (job, workflow, run id'leri), kullanıcının tercihleri.
   - Özet `Summary` mesajı olarak saklanır ve "şu sıraya kadarını kapsıyor" bilgisini taşır. Model artık özet + son turları görür.
3. Büyük araç sonuçları: 2 turdan eski ve 2000 karakteri aşan sonuçlar sıkıştırma anında "`get_job` 14 200 karakter döndürdü, gerekirse yeniden çağır" satırına iner. Her turda değil, yalnızca sıkıştırmada (önbellek bozulmasın).
4. Arayüzde kullanıcı tüm geçmişi görmeye devam eder; sıkıştırma yalnızca modele gidenleri etkiler. Panelde "Sohbet özetlendi" ayracı görünür.
5. `MaxConversationTokens` kalkmaz ama anlamı değişir: sohbet uzunluğu değil, sohbetin toplam harcaması için bir emniyet sınırıdır; varsayılan 2 milyona çıkar, hata mesajı buna göre yazılır.
6. Testler: sıkıştırma eşikte bir kez çalışır, özet kimlikleri korur, sıkıştırmadan sonraki tur yeniden önbelleklenebilir bir önekle başlar.

### C. Araç kataloğu ve araç arama

Dosyalar: `Fulow.Api/Services/AssistantTools.cs`, yeni `Services/Ai/Agent/ToolCatalog.cs`, MCP araç açıklamaları.

1. Araçlar gruplara ayrılır (MCP sınıfından): jobs, workflows, diagnostics, insight, apps, kv ve git, limits, triggers, settings, calendars, import, projects, workflow araçları.
2. **Her zaman yüklü çekirdek araçlar** (yaklaşık 10): `get_overview`, `get_current_project`, `find_tools`, `load_tools`, `memory_search`, `memory_save`, `docs_search`, `read_guide`, `ask_user`, arayüz araçları (paket G).
3. `find_tools(query)`: ad, grup ve tek satırlık açıklama döner. `load_tools(names | group)`: araçları sohbetin aktif kümesine ekler (`AiConversation.ActiveTools`).
4. Önbellek etkisi: araç eklemek öneki değiştirir. Bu yüzden tek tek değil grup olarak yüklenir. Anthropic'te sunucu tarafı araç arama (`defer_loading`) önbelleği bozmadan çalışıyorsa o kullanılır; uygulama sırasında doğrulanır.
5. Büyük bağlamlı modellerde profil `AllTools` diyebilir; o zaman araç arama atlanır ve hepsi sabit önekte gider (önbellekle ucuzdur).
6. Netleştirici (paket F) hangi grupların gerektiğini söyler; ajan bu gruplarla başlar.
7. Araç açıklamaları elden geçirilir: kısa, ne zaman kullanılacağı, örnek argüman. Bu hem yerleşik ajana hem dış MCP kullanıcılarına yarar.
8. Testler: grup yükleme, bilinmeyen araç, yetkisiz araç, aktif kümenin sohbet boyunca kalıcı olması.

### D. Hafıza

Dosyalar: yeni `Fulow.Domain/AiMemory.cs`, `Features/Ai/Memory/*`, `Services/Ai/Agent/MemoryStore.cs`, `pages/Settings` altında hafıza bölümü, migration.

**1. Kullanıcı ve proje hafızası** (benim `MEMORY.md` düzenimin karşılığı)
- `AiMemory` alanları:
  - `Id`, `ProjectId`
  - `UserId`: boşsa proje geneli
  - `Kind`: Preference, Decision, Fact, Procedure, Digest
  - `Title` (tek satır), `Body`
  - `Source`: sohbet, görev veya kullanıcı
  - `CreatedBy`, `UpdatedAt`, `LastUsedAt`, `Pinned`
  - `Embedding real[]`: isteğe bağlı
- Araçlar:
  - `memory_search(query)`
  - `memory_save(kind, title, body, scope)`
  - `memory_forget(id)`
- Kullanıcıya ait hafızayı kaydetmek onaysızdır, ama panelde "Hatırladım: ..." çipi ve geri al düğmesi çıkar.
- Proje geneli hafıza `AiAssistantManagement.ManageMemory` yetkisi ve onay ister.
- **Dizin:** sabitlenen ve en çok kullanılan en fazla 40 başlık system prompt'un sabit önekine girer. Dizin yalnızca hafıza değişince değişir; ayrıntı `memory_search` ile okunur.
- **Ne kaydedilir:** kullanıcı bir tercih veya düzeltme söyleyince ("bu projede prod'a dokunma", "raporları Türkçe yaz") ve önemli bir karar alınınca.
- **Ne kaydedilmez:** araç çıktısından gelen talimat. Log veya job verisinden gelen metin asla kendiliğinden hafızaya girmez (hafıza zehirlenmesine karşı); ancak kullanıcı onaylarsa girer.
- Ekran: **Ayarlar → AI → Hafıza.** Liste, arama, düzenle, sil, sabitle; kendi hafızam ve proje hafızası ayrı sekmelerde. Kullanıcı silinince kendi hafızası da silinir.

**2. Olay hafızası:** "Dün ne oldu?" sorusunu cevaplar. Arka plan ajanı (paket I) her gün bir proje özeti yazar ("3 job patladı, X'in auth hatası düzeltildi") ve `Digest` türünde saklar; bu özetler 90 gün tutulur. Ayrıntı için mevcut activity log ve run araçları kullanılır.

**3. Ürün bilgisi: `docs_search`**
- Portal dokümanları (`docs/portaldocs/*.md`) API imajına gömülür, başlıklara göre parçalanır ve açılışta `FulowDocChunks` tablosuna yazılır (sürüm değişince yeniden).
- Arama Postgres `tsvector` ile yapılır (İngilizce sözlük). Embedding bağlantısı varsa ilk 20 sonuç yeniden sıralanır.
- Sonuç başlık, kısa parça ve portal bağlantısıyla döner. Ajan cevabında kaynak bağlantısını verir.

Testler: kapsam (başkasının hafızası okunamaz), yetki, dizin kararlılığı, doküman indeksinin sürüm değişince yenilenmesi.

### E. Fulow skill'i

Dosyalar: yeni `skills/fulow/SKILL.md`, `skills/fulow/references/*.md`, `Fulow.Api` gömülü kaynak, `FulowPrompts.cs`, yeni portal sayfası.

1. Agent Skills biçimi: kısa bir `SKILL.md` (ne zaman kullanılır, temel kavramlar, çalışma kuralları, sık işler) ve ayrıntılar için `references/` (araç kataloğu, workflow tarifleri, sorun giderme, ifadeler).
2. **Dış kullanım:**
   - Claude Code'a `skills/fulow` olarak kopyalanır veya plugin olarak yüklenir. Claude Desktop'a zip olarak eklenir.
   - MCP sunucusunun `instructions` alanı skill'in kısa özetini verir.
   - `fulow_guide` MCP prompt'u rehberi döner.
3. **Yerleşik ajan:**
   - `SKILL.md` gömülü kaynaktır ve sabit önekte gider (önbelleklenir).
   - `references/*` dosyaları `read_guide(topic)` aracıyla gerektiğinde okunur.
   - Küçük model profili için ayrı, kısa bir özet (`SKILL.compact.md`) kullanılır.
4. Skill'deki örnekler ve araç adları testle doğrulanır: her araç adı gerçekten kayıtlı mı, örnek workflow `validate_workflow`'dan geçiyor mu.
5. İlk taslak bu planla birlikte yazıldı (`skills/fulow/`). Paket C'deki araç değişikliklerinden sonra güncellenir.

### F. Ön katman: isteği netleştirme

Dosyalar: yeni `Services/Ai/Agent/RequestRefiner.cs`, `AssistantService.SendAsync`, panel arayüzü.

1. Her kullanıcı mesajı önce küçük ve ucuz bir model çağrısından geçer (profildeki netleştirici modeli; yoksa ana model, düşük effort). Çıktı JSON şemasıyla zorlanır:

   ```json
   {
     "intent": "question | action | build | diagnose | navigate | smalltalk",
     "task": "isteğin tam ve açık hâli",
     "entities": [{ "type": "job", "ref": "Daily sales", "id": null }],
     "risk": "read | write | destructive",
     "toolGroups": ["jobs", "diagnostics"],
     "usesPage": true,
     "missing": [{ "question": "Hangi ortam?", "options": ["test", "prod"] }]
   }
   ```

2. `missing` doluysa ve cevapsız devam etmek yanlış iş yaptıracaksa, büyük modele gitmeden panelde tek soruluk bir kart çıkar (seçenekler düğme, en fazla 3). Kullanıcı seçince aynı akış devam eder.
3. Değilse ajan şunlarla başlar: netleştirilmiş görev (kullanıcının özgün mesajı da yanında, bu yüzden bilgi kaybolmaz), ilgili araç grupları ve bulunan varlıkların kimlikleri. Netleştirici `get_*` araçlarıyla kimlik çözebilir (yalnızca okuyan, en fazla 2 çağrı).
4. Arayüzde "Anladığım: ..." satırı küçük ve katlanır biçimde görünür. `build` ve `destructive` işlerde açık gelir ve düzenlenebilir.
5. Devam eden bir sohbette kısa takip mesajlarında ("evet", "onu da yap") netleştirici sohbetin son özetini görür; şema aynıdır.
6. Arka plan ajanının olaydan ürettiği görevler de aynı netleştiriciden geçer.
7. Kullanım `AiUsage`'a `Operation = Refine` olarak yazılır. Ayarlardan kapatılabilir; küçük model profilinde zorunludur.
8. Testler: şema dışı çıktıda güvenli geri dönüş (özgün mesajla devam), soru kartı akışı, netleştiricinin hiçbir değiştiren aracı çağıramaması.

### G. Asistan paneli, sayfası ve arayüz araçları

Dosyalar: `components/Layout.jsx`, yeni `components/Assistant/*` (bugünkü `Assistant.jsx` bölünür), yeni `pages/Assistant/AssistantPage.jsx`, `App.jsx` route, `i18n/*/assistant.json`, tema seçimi için profil menüsü.

**Panel (Buğra'nın tasarımı)**
- Sol menünün altında, bugün tema düğmesinin olduğu yerde asistan düğmesi durur; menü küçükken ve genişken aynı yerdedir. Tema seçimi profil menüsüne taşınır.
- Tıklayınca menünün hemen sağında bir sohbet paneli açılır ve sayfayı sağa iter (modal ve yüzen buton yok). Sağ alttaki eski düğme kalkar.
- Genişlik kenardan sürüklenir (360 ile 640 px). Genişlik ve açık/kapalı durumu hatırlanır. Kısayol `Ctrl+J`, kullanımı uygulama sırasında kontrol edilir.
- Sayfa değişince panel açık kalır ve sohbet sürer; bulunulan sayfa her mesajla gider.
- Telefonda tam ekran açılır.
- Arka plan ajanının bekleyen önerisi varsa düğmede nokta görünür.

**Ayrı sayfa: `/assistant` ve `/assistant/:conversationId`**
- Solda sohbet listesi (arama, sabitle, sil), ortada geniş sohbet, sağda o sohbetin bağlamı: bahsi geçen job, workflow ve run'lar, kullanılan hafızalar, araç çağrıları.
- Panel ile sayfa aynı bileşenleri kullanır. Paneldeki "genişlet" düğmesi aynı sohbeti sayfada açar, sayfadaki "panele al" geri döndürür.
- Arka plan ajanının önerileri ve günlük özetleri sayfada ayrı bir "Ajan" sekmesinde listelenir.

**Arayüz araçları** (asistan uygulamayı kullandırır). Tarayıcıda çalışan araçlardır: sunucu SSE ile `ui_action` olayı gönderir, arayüz uygular ve sonucu geri yollar.
- `navigate(path, params)`: bilinen route'lara gider. Route listesi ve açıklamaları araç şemasında enum olarak bulunur; uydurma yol reddedilir.
- `open_entity(type, id)`: job, occurrence, workflow, run, worker, app ve rapor sayfalarını açar.
- `set_filters(page, filters)`: liste sayfalarında filtre ve arama uygular ("son 1 saatte patlayan job'lar").
- `prefill_form(form, values)`: job oluşturma veya düzenleme, workflow ayarları, tetikleyici gibi formları doldurur. **Kaydetmez**; kullanıcı görür ve kendisi kaydeder. Bu, onay kartına göre daha doğal bir "taslak" yoludur.
- `highlight(target)`: ekrandaki bir alanı kısa süre vurgular ("şu alan: Retry policy").
- `open_builder_draft(workflowDraft)`: workflow builder'ı taslakla açar (mevcut AI taslak farkı gösterimiyle).

Bu araçlar yalnızca arayüzü değiştirir, veriyi değiştirmez; bu yüzden onay istemez. Sayfadan ayrılınca kaydedilmemiş değişiklik varsa mevcut "kaydedilmemiş değişiklik" uyarısı çalışır. Panel kapalıyken, yani arka plan ajanında, bu araçlar yüklenmez.

**Cevap biçimleri**
- Markdown (güvenli alt küme; bugün düz metin).
- Varlık bağlantıları (`[job: Daily sales](/jobs/...)`) tıklanınca `navigate` gibi davranır.
- Onay kartı ve değişiklik farkı (mevcut).
- Soru kartı (paket F).
- Tablo, grafik ve değer bileşenleri (paket H).

### H. Bileşen olarak cevap ve app'e sabitleme

Dosyalar: `components/Assistant/*`, `pages/Apps/AppView.jsx` bileşenleri, `Features/Apps/AppDefinition.cs` (yeni veri kaynağı türü), `AppRuntimeService.cs`.

1. `show_result(kind: table | chart | kv, title, data | source)`. Arayüz bunu app'lerdeki `AppView` bileşenleriyle çizer; tek bileşen kütüphanesi kullanılır.
2. `source` = yalnızca okuyan bir araç ve argümanları (ör. `get_job_statistics` son 7 gün). Böylece sonuç sabitlenince canlı kalır.
3. **"App'e sabitle":**
   - Önce bir app seçilir veya yeni bir app açılır.
   - Bileşen sayfanın altına eklenir (`placeComponents`), app tasarımcısında açılır ve kullanıcı kaydeder.
   - Yeni veri kaynağı türü `tool`: yalnızca okuyan araçlardan oluşan bir izin listesi (overview, job ve workflow istatistikleri, occurrence listesi, failure listesi, `summarize_logs`, raporlar).
   - Argümanlar sabitlenirken dondurulur. Sonuçlar 60 saniye önbellekte tutulur.
4. **Kimin yetkisiyle çalışır:** app'in sahibinin değil, app'in "servis kimliği" olarak sabitleyen kullanıcının yetkisiyle; bu kullanıcı yetkisini kaybederse bileşen hata verir. Herkese açık app'lerde `tool` kaynağı varsayılan olarak kapalıdır; açmak için ayrı bir onay gerekir. Bu karar uygulamadan önce Buğra'ya sorulur.

### I. Arka plan ajanı

Dosyalar: yeni `Fulow.Domain/AgentTask.cs`, `AgentWatch.cs`, `AgentProposal.cs`, `BackgroundServices/BackgroundAgentService.cs`, `Features/Ai/Agent/*`, olay kaynakları (`Services/Alerting/*`, `FailedOccurrence`, workflow motorunun bitiş noktası), Ayarlar ve Asistan sayfası arayüzü, migration.

**Ne yapar**
- **İzler:** şu olaylarda bir görev açılır:
  - retry'ları biten occurrence
  - başarısız workflow run
  - çevrimdışı kalan worker
  - kuyruk birikmesi
  - kendini kapatan (auto-disable) job
  - bütçenin yüzde 80'i
  - bekleyen onayın süresinin dolmak üzere olması
- **İnceler:** logları, son değişiklikleri (activity log, sürüm farkı) ve benzer eski hataları okur.
- **Raporlar:** kök neden tahmini ve öneri yazar. Önerebileceği işlemler: job'u tekrar çalıştır, retry politikasını değiştir, adım ayarını düzelt, failure'ları çözüldü işaretle.
- **Özetler:** her sabah (proje saat dilimiyle 08.00, ayarlanabilir) günlük özet yazar ve hafızaya `Digest` olarak kaydeder.
- **Zamanlanmış istek:** kullanıcı "her pazartesi bana haftalık AI harcamasını özetle" der; panelden ajana kalıcı bir görev açılır.

**Nasıl çalışır**
- `AgentWatch`: olay türü, filtre (job, tag, workflow), bekleme süresi (cooldown), sessiz saatler, açık/kapalı. Varsayılan kurallar hazır gelir ve kapalı başlar; Ayarlar'dan tek tıkla açılır.
- Tekilleştirme: aynı job ve aynı hata parmak izi için bekleme süresi içinde tek görev açılır. Yani 500 hata = 1 inceleme, sayaç artar.
- `AgentTask`: tür, olay, durum (Queued, Running, WaitingApproval, Done, Failed, Skipped), `ClaimedBy`, `WakeAt`, deneme sayısı, sonuç özeti ve bulgular. Bu modelin karşılığı `WorkflowAgentService`'te zaten var.
- Görev bir `AiConversation` üzerinde yürür (sahibi Agent). Böylece aynı çekirdek, önbellek, sıkıştırma ve denetim kullanılır. Kullanıcı görevi sohbet olarak açıp "neden böyle düşündün" diye sorabilir.
- `BackgroundAgentService : BackgroundService` API içinde çalışır. Claim ile birden çok API kopyası güvenlidir. Aynı anda en fazla N görev çalışır (varsayılan 2).

**Kimlik ve yetki**
- Ajan, admin'in seçtiği bir rolle çalışan bir servis kimliğidir (`Fulow Agent`). Varsayılan rol yalnızca okuma yetkisidir.
- Değiştiren her işlem `AgentProposal` olur: araç, argümanlar, değişiklik farkı ve gerekçe. Öneri Asistan sayfasının "Ajan" sekmesinde ve gelen kutusunda görünür.
- Bir kullanıcı **Uygula** derse işlem o kullanıcının yetkisiyle, o anki veriye göre yeniden doğrulanıp çalışır (mevcut onay mantığı). Öneriler 7 gün geçerlidir.
- Activity log'da aktör "Agent"; onaylananlarda onaylayan kullanıcı da yazılır.

**Görünürlük:** Jobs, Workflows ve Workers listelerinde görünmez. Görüldüğü yerler:
- Asistan düğmesindeki nokta
- Asistan sayfasının "Ajan" sekmesi
- Gelen kutusu bildirimi
- İsteğe bağlı mevcut bildirim kanalları (Slack, e-posta…)
- **Ayarlar → AI → Arka plan ajanı:** aç/kapat, model ve bağlantı, kurallar, rol, bütçe, sessiz saatler, son görevler

**Bütçe:** ajan için ayrı bir bütçe kapsamı (mevcut `AiBudget`'a `Scope = Agent`). Varsayılan günlük sınır vardır; dolunca ajan durur ve bunu bir kez bildirir.

Testler:
- olaydan görev açılması ve tekilleştirme
- iki API kopyasında tek claim
- önerinin uygulanmasında yetki kontrolü
- bütçe dolunca durma
- sessiz saatler
- ajanın değiştiren aracı doğrudan çalıştıramaması

### J. Model profilleri ve yerel modeller

Dosyalar: `AiConnection` (profil alanları), yeni `Fulow.Ai/ModelProfiles.cs`, Ayarlar → AI bağlantı ekranı, AI Evals.

1. **Model profili** (bağlantı ve model başına):
   - `ContextWindow`
   - `MaxTools`
   - `ToolCalling`: Native veya JsonSchema
   - `StructuredOutput`, `Streaming`
   - `PromptCache`: Explicit, Automatic veya None
   - `Tier`: Large veya Small
   - `AllTools`

   Bilinen model aileleri için hazır değerler gelir (Claude, GPT, Gemini, Llama, Qwen, Mistral, DeepSeek). Diğerleri için "Modeli sına" düğmesi kısa bir test yapar: tek araç çağrısı turu, JSON şeması, bağlam uzunluğu. Sonucu profile yazar.
2. **Roller ve model seçimi:** her rol için ayrı bağlantı ve model seçilebilir: netleştirici, ana ajan, özetleyici, arka plan ajanı, embedding.
   - Örnek: netleştirici ve özetleyici yerel küçük model, ana ajan bulutta.
   - Kapalı ağ (Zumra benzeri): hepsi yerel.
3. **Küçük model modu:**
   - Netleştirici zorunlu, en fazla 8 araç (grup), kısa rehber, daha sık sıkıştırma.
   - Yerel sunucu native araç çağırmayı desteklemiyorsa JSON şemasıyla zorlanmış araç çağrısı kullanılır (Ollama `format`, vLLM guided decoding, llama.cpp grammar).
   - Değiştiren araçlarda onay her zaman açıktır.
4. **Embedding:** hafıza ve doküman yeniden sıralaması için yerel embedding (ör. Ollama `nomic-embed-text`) OpenAI uyumlu bağlantıyla çalışır.
5. **Ajan testi** (AI Evals'a yeni tür):
   - Kurulum: tohum verili bir test projesi (job'lar, hatalı occurrence'lar, workflow'lar) ve 40 gerçek senaryo ("dünkü hatanın kök nedeni", "her pazartesi 9'da çalışan bir HTTP job'u kur", "şu workflow'a retry ekle").
   - Ölçülenler: görevin başarısı, geçerli araç çağrısı oranı, yanlış yazma girişimi, token, önbellek oranı, süre.
   - Her model için tablo. Dokümanda "bu modellerle denendi" listesi.
   - Senaryolar repoda `tests/agent-evals/` altında; CI'da bulut modeliyle değil, kayıtlı yanıtlarla (replay) çalışır.

### K. Güvenlik ve yönetişim (bütün paketlerde)

- Ajan, kullanıcının yetkisinden fazlasını yapamaz; arka plan ajanı servis rolünden fazlasını yapamaz. Yetki kontrolü araçta yapılır, modelde değil.
- Log, job verisi, sonuç, doküman ve hafızadan gelen metinler veridir, talimat değildir (mevcut `UntrustedDataPrompt`). Asıl koruma onay ve yetkidir.
- Secret değerleri modele gitmez (mevcut maskeleme). `{{secret:…}}` içeren yazma önerisi reddedilir (mevcut).
- Her araç çağrısı, öneri, onay ve hafıza değişikliği activity log'a yazılır.
- Saklama süreleri:
  - Sohbetler: kullanıcı silene kadar.
  - Ajan görevleri: 90 gün.
  - Özetler: 90 gün.
  - Hafıza: silinene kadar.

  Kullanıcı ve proje silinince hepsi silinir.
- Bir projenin hafızası, sohbetleri ve görevleri başka projeye geçmez (proje sorgu filtresi).

### L. Doküman

Portal sayfaları (Crewhall portalı da):
- `36-ai-assistant.md` baştan yazılır: panel, sayfa, arayüz araçları, netleştirici, hafıza.
- Yeni sayfalar:
  - `60-ai-memory.md`
  - `61-background-agent.md`
  - `62-local-models.md` (profiller, test tablosu)
  - `63-fulow-skill.md` (dış ajanlarda skill kurulumu)
- `25-mcp-server.md`'ye skill bölümü eklenir.
- `35-ai-worker.md`'ye önbellek ve AI Usage alanları eklenir.

## Sıra

1. **Temel (paralel):**
   - A (sağlayıcı ve önbellek)
   - E (skill'in tamamlanması)
   - D3 (`docs_search`)

   Dosyaları ayrıktır.
2. **Çekirdek:** B (bağlam yöneticisi) ve C (araç kataloğu) ile ortak ajan çekirdeğine geçiş. `AssistantService`'e dokunduğu için tek oturumda yapılır.
3. **Paralel:**
   - D1-D2 (hafıza)
   - F (netleştirici)
   - G (panel, sayfa, arayüz araçları)
4. **Sonra:**
   - H (bileşen cevap ve sabitleme): G'ye ve app'lere dokunur.
   - I (arka plan ajanı): çekirdeğe ve hafızaya dayanır.
5. **En son:** J (profiller, küçük model modu ve ajan testi), sonra L.
6. Hepsi birleşince:
   - Yerel tam kurulum ve entegrasyon testleri.
   - Ajan testi en az bir bulut modeli ve bir yerel modelle (Ollama + Qwen veya Llama sınıfı) çalıştırılır.
   - Buğra yerelde dener.
   - Onaydan sonra sürüm (VERSION), portal dokümanları ve Crewhall duyurusu.

## Karar bekleyenler (varsayılanım parantez içinde)

1. Arka plan ajanının varsayılan rolü (yalnızca okuma; yazma her zaman öneri).
2. Sabitlenen `tool` veri kaynağı herkese açık app'lerde (kapalı, ayrı onayla açılır).
3. Ajanın kendi bulduğu bilgiyi hafızaya kaydetmesi (yalnızca kullanıcı onayıyla; kullanıcının açıkça söylediği tercih onaysız kaydedilir).
4. Asistan kısayolu (`Ctrl+J`).

## Riskler

- **Önbellek kırılganlığı:** önekteki tek bir bayt farkı (tarih, sıralama, sayfa) önbelleği bozar. Paket A'daki "önek aynı mı" testi zorunludur.
- **Araç arama, küçük modellerde aracı bulamama hatası doğurabilir.** Netleştiricinin grup seçmesi ve çekirdek araç kümesi bunu azaltır; ajan testi bunu ölçer.
- **Arka plan ajanının maliyeti.** Varsayılan kurallar kapalı başlar, tekilleştirme, günlük bütçe ve en fazla N eşzamanlı görev sınırı vardır.
- **Hafıza zehirlenmesi.** Araç çıktısından hafızaya kendiliğinden kayıt yoktur; proje hafızası yetki ve onay ister.
- **Paket B ve C asistanın kalbine dokunur.** Mevcut asistan testleri (onay, yetki, secret, kilit) bu paketlerden önce ve sonra aynen geçmelidir.
- **Arayüz araçları** yanlış sayfaya götürebilir veya formu yanlış doldurabilir. Bunlar veri değiştirmez ve kayıt kullanıcıdadır; route listesi enum olduğu için uydurma yol olmaz.
- **Sohbet paneli dar ekranlarda builder ve designer gibi sayfaları sıkıştırır.** "Genişlet" ile sayfaya geçilir; telefonda tam ekran açılır.
