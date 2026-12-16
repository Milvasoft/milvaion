# Windmill ve Hatchet farklarını kapatma planı (2.9.0)

Hazırlandı: 2026-12-16. Uygulama: bu gece 22.00'den sonra.

Hedef: Windmill'in önde olduğu beş alanı (flow editörü, uygulama oluşturucu, tetikleyiciler, Kubernetes, AI ile oluşturma) ve Hatchet'in önde olduğu üç alanı (anahtar bazlı eşzamanlılık, rate limit, kod içinde durable execution) kapatmak ya da geçmek. Hepsi tek sürümde, **2.9.0** olarak çıkar (toplu sürüm kuralı). Her şey Apache 2.0 ve ücretsiz kalır; Windmill'in Enterprise'a kilitlediği şeyler bizde ücretsiz olacak, bunu açıkça vurgulayacağız.

## Bugünkü durum (2.8.0, kodda doğrulandı)

| Alan | Var | Eksik |
|---|---|---|
| Flow editörü | xyflow tuvali, palet, sağ tık menüsü, Condition/Switch/Merge, ForEach (ayrı workflow çağırır), SubWorkflow, Approval, WaitForEvent, adım testi, son çalıştırma tuvalde, undo/redo, versiyon geçmişi ve diff | YAML/kod görünümü, satır içi döngü gövdesi, try/catch bloğu, adım çıktısını sabitleme (pin/mock), çoklu seçimle kopyala-yapıştır |
| Uygulama/form | Form (6), Chat (7), Endpoint (8) tetikleyicileri, `/f/:token`, `/c/:token`, embed, chat widget | Uygulama oluşturucu yok; formda düzen, dosya yükleme, koşullu alan, çok adımlı form, sonucu gösterme yok |
| Tetikleyiciler | Webhook (+Meta/Stripe/GitHub/Jira), Flow, Polling, IMAP, Queue (RabbitMQ, Kafka, SQS, Service Bus), File (SFTP, S3), Form, Chat, Endpoint | Postgres CDC, MQTT, NATS, Redis Streams, Google Pub/Sub, WebSocket, Azure Blob/GCS dosya kaynakları; Git sync ve MCP tetikleyicileri kapsamıyor |
| Kubernetes | Helm (API HPA, worker Deployment'ları), Container worker (K8s Job, kubectl apply, rollout restart) | Operator/CRD yok, worker'lar için KEDA/kuyruk derinliğine göre ölçekleme yok |
| AI | Asistan iş ve workflow taslağı yazıyor (diff + onay), Agent node, MCP'de ~77 araç | Asistan tuvalde değil, "başarısız adımı AI ile düzelt" yok, form/uygulama üretmiyor |

## Tasarım

HTML taslak yok (Buğra, 2026-12-16): ekranlar mevcut tasarım diliyle doğrudan yazılır, Buğra yerelde dener.

## İş paketleri

Paketler dosya bazında ayrık, bu yüzden paralel oturumlarda yürüyebilir. Ekranlar taslak olmadan doğrudan yazılır. Sıra önceliği gösterir.

### P1. Tetikleyiciler (backend, tasarım gerektirmez)
Dosyalar: `src/Milvaion.Infrastructure/Services/Triggers/Sources/`, `EventTriggerConfigs.cs`, `WorkflowTriggers.jsx` içindeki kaynak alanları, `GitSync/`, `Api/Mcp/`.
1. Postgres CDC: logical replication (pgoutput) ile tablo/işlem filtresi, slot yönetimi, kaldığı LSN'den devam.
2. MQTT (MQTTnet), NATS (JetStream dahil), Redis Streams (consumer group), Google Pub/Sub: Queue tetikleyicisine yeni broker olarak.
3. WebSocket tetikleyici: dış bir WS'e bağlanıp her mesajda çalıştırma, yeniden bağlanma.
4. Dosya kaynakları: Azure Blob ve GCS.
5. Git sync ve CLI tetikleyicileri de kapsasın (`Trigger` türü, gizli alanlar `secret://` olarak).
6. MCP: `list_triggers`, `create_trigger`, `update_trigger`, `delete_trigger`.
7. Testler: her kaynak için Testcontainers ile entegrasyon testi.

Windmill'de Kafka/NATS/SQS/GCP/Azure tetikleyicileri Enterprise; bizde hepsi ücretsiz.

### P2. Flow editörü
Dosyalar: `src/MilvaionUI/src/pages/Workflows/WorkflowBuilder/`, planlayıcı (`WorkflowRunPlanner.cs`, `WorkflowDefinitionRules.cs`).
1. YAML görünümü: tuval ile YAML arasında sekme, CodeMirror ile düzenleme, iki yönlü senkron, CLI'ın `milvaion/v1` formatıyla aynı. Hata satırında işaret.
2. Satır içi döngü: ForEach adımının içinde gövde adımları (ayrı workflow gerekmez), tuvalde grup kutusu olarak. Mevcut "workflow çağır" modu kalır.
3. Try/Catch bloğu: bir grup adımı sarıp hata olursa catch dalına giden yeni node türü (enum'a yeni değer, mevcutlarla çakışmasın).
4. Adım çıktısını sabitleme: bir adımın çıktısını pinle, test çalıştırmasında o adım çalışmadan pinlenen veri kullanılsın.
5. Çoklu seçim: kutu ile seçme, birden çok adımı kopyala/yapıştır/sil/taşı.

### P3. Formlar ve uygulama oluşturucu
Dosyalar: `src/MilvaionUI/src/pages/PublicPages/`, `PageTriggerFields.jsx`, yeni `pages/Apps/`, backend `Features/Apps/`.
1. Form tasarlayıcı: bölümler, sütunlar, sıralama; dosya yükleme alanı (file store'a `milvaion://` ref olarak); koşullu alanlar; çok adımlı form; "sonucu bekle ve göster" seçeneği (endpoint'in senkron yolunu kullanır).
2. Uygulama oluşturucu v1: sürükle-bırak sayfa, bileşenler: metin, form, buton, tablo, grafik, KV değeri, run listesi. Bileşenler workflow endpoint'lerine ve run sonuçlarına bağlanır. Yayın `/a/:token`, rol bazlı erişim, embed.
3. MCP ve Git sync uygulamaları da kapsasın.

### P4. Kubernetes
Dosyalar: `deploy/helm/milvaion/`, yeni `src/Milvaion.Operator/`.
1. Helm'de worker başına KEDA `ScaledObject` (RabbitMQ kuyruk derinliği; Redis/Postgres kuyruğu kullanan standalone mod için de) ve KEDA yoksa worker HPA'sı.
2. Operator MVP (.NET, KubeOps): CRD'ler `MilvaionJob`, `MilvaionWorkflow`, `MilvaionCalendar`. Mevcut GitOps planlayıcısını kullanarak API'ye uygular; durum (status) alanına sürüm ve son hata yazar. Helm'de isteğe bağlı.
3. Doküman: `28-kubernetes-helm.md` güncellemesi + yeni operator sayfası.

### P5. AI ile oluşturma (P2 ve P3'ten sonra, onların dosyalarına dokunur)
1. Tuvalde AI: "ne yapmak istiyorsun" kutusu, asistan workflow'u tuvale taslak olarak çizer; değişiklikler tuvalde yeşil/kırmızı gösterilir, onayla ya da geri al.
2. "AI ile düzelt": başarısız çalıştırmada adımın hatasını, girdisini ve ayarını okuyup düzeltme önerisi.
3. Form ve uygulama üretimi: "müşteri kayıt formu yap" gibi istekten form/uygulama taslağı.
4. Provider yine kullanıcının kendi anahtarı; model gömülü değil.

### P6. Eşzamanlılık kuralları, rate limit ve durable execution (Hatchet farkı)
Dosyalar: `src/Sdk/` (.NET SDK ve dil SDK'ları), iş dağıtımı ve occurrence durumları (API dispatcher, `ConcurrentExecutionPolicy`), iş/workflow ayar ekranlarının ilgili alanları, migration'lar. Hepsi aynı dağıtım koduna dokunduğu için tek oturumda, bu sırayla yapılır.

**a) Anahtar bazlı eşzamanlılık**
1. İş ve workflow'a `concurrencyKey` (ifade, ör. `{{ input.customerId }}`) ve `maxRuns`.
2. Stratejiler: mevcut Skip ve Queue'ya ek olarak GroupRoundRobin (anahtarlar arasında adil sıra), CancelInProgress (yeni gelince çalışanı iptal et), CancelNewest. Mevcut iş ayarları aynen çalışmaya devam eder.
3. Workflow'lar arası paylaşılan limit grupları (ör. "erp-api" grubu en fazla 5).

**b) Rate limit**
1. Statik limitler: adı olan bir limit (ör. `stripe-api`: saniyede 25), iş, adım ve worker job'ı birim harcayarak kullanır. Pencere: saniye, dakika, saat, gün.
2. Anahtar bazlı limitler: ifadeyle (ör. kullanıcı başı dakikada 10).
3. Limit dolunca çalıştırma kuyrukta bekler, retry'lar da birim harcar. Sayaçlar Redis'te (standalone modda Postgres'te).
4. Ekran: Ayarlar altında rate limit listesi ve anlık doluluk; MCP araçları ve Git sync kapsamı.

**c) Durable execution (SDK içinde)**
1. SDK API'si (.NET önce):
   - `await ctx.SleepAsync(TimeSpan / DateTimeOffset)`
   - `await ctx.WaitForEventAsync("anahtar", timeout)` (olay `POST /workflows/events` ile, aynı olay altyapısı)
   - `await ctx.StepAsync("ad", () => ...)`: sonucu checkpoint'e yazılır, tekrar çalıştırmada yeniden çalışmaz.
2. Çalışma modeli: bekleme anında worker checkpoint'i (adım sonuçları + bekleme durumu) API'ye yazar, slotu bırakır; occurrence `Suspended` olur. Süre dolunca ya da olay gelince API işi yeniden kuyruğa atar; job baştan çalışır, tamamlanmış `StepAsync`'ler ve geçmiş beklemeler kayıttan anında döner (replay). Worker çökse de kaldığı yerden devam eder.
3. Deterministiklik kuralı dokümanda: yan etkiler `StepAsync` içinde olmalı. Uyumsuz değişiklik (adım adı değişti) açık bir hata verir.
4. Dashboard: occurrence detayında checkpoint zaman çizelgesi (adımlar, beklemeler, gelen olay), bekleyen occurrence'ı iptal etme ya da olayı elle gönderme.
5. Dil SDK'ları (Python, TS, Go, Java, PHP…): aynı üç API, aynı checkpoint protokolü.
6. Testler: çökme ve yeniden başlama, timeout, aynı olayın iki kez gelmesi, eski worker sürümünün suspend'li occurrence'ı alması.

## Bu gecenin akışı

1. **22.00:** P1, P2, P3, P4 ve P6 paralel başlar. Her paket ayrı oturumda, ayrı worktree'de.
2. P2 ve P3 bitince P5.
3. Hepsi birleşince: yerelde tam kurulum (`MILVAION_VERSION=local-dev`, `/api/v1/version` kontrolü), entegrasyon testleri, Buğra yerelde dener.
4. Onaydan sonra: VERSION 2.9.0, worker ve SDK sürümleri, portal dokümanları (yeni tetikleyiciler, YAML görünümü, formlar, uygulamalar, operator, tuvalde AI), tag'ler tek tek, Crewhall duyurusu, kullanım videosu hatırlatması.
5. Test ve prod kurulumu DevOpsçu üzerinden, prod için Buğra'nın onayıyla.

## Riskler

- P5, P2 ve P3'ün dosyalarına dokunuyor; paralel başlatılmamalı.
- Uygulama oluşturucu en büyük parça. Gece yetişmezse 2.9.0 diğerleriyle çıkar, uygulama oluşturucu 2.10.0'a kalır. Bu karar sürüm öncesi Buğra'ya sorulur.
- Postgres CDC sunucuda `wal_level=logical` ister; dokümanda ve hata mesajında açıkça yazılmalı.
- P6 SDK'ya dokunuyor: SDK değişince bütün worker imajları yeniden derlenir, tüm worker VERSION'ları birlikte artırılır; .NET SDK ve dil SDK paket sürümleri de artar.
- Durable execution'da replay deterministik olmalı; bu kural ihlal edildiğinde sessiz yanlış sonuç yerine açık hata verilmeli.
- Yeni node türleri planlayıcıda ve eski sürüm API'de "not supported" verir; yerel kurulumda imaj sürümü mutlaka kontrol edilmeli.
