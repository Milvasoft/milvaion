# Milvaion için yeni isim adayları

Hazırlandı: 2026-12-16. Kontroller o günkü kamu kayıtlarından (RDAP, GitHub, npm, PyPI, NuGet, Docker Hub) ve web aramasından. Hiçbiri tescil ya da rezervasyon değil; alınana kadar başkası alabilir.

## Genel bulgu

Kısa, anlamlı İngilizce kelimelerin `.com` alan adlarının hepsi kayıtlı. 80'e yakın isim denendi ve `.com`'u boş olan çıkmadı; uydurma isimler bile (`cronvo.com` 2014'ten, `stepvo.com` 2022'den beri kayıtlı) çoğunlukla park edilmiş, satın alınabilir durumda. Rakipler de `.com` kullanmıyor: windmill.dev, hatchet.run, kestra.io, n8n.io. Bu yüzden hedef `.dev` (yoksa `.io` veya `.run`), GitHub org ve paket isimleri.

GitHub'da düz kelime org'ları hep dolu; rakipler de ek kullanıyor (`windmill-labs`, `hatchet-dev`, `kestra-io`).

## Elenenler (özet)

| İsim | Neden elendi |
|---|---|
| Baton, Spool, Gantry, Hoist, Ferry, Tether, Trellis, Kiln, Pylon, Shuttle, Tackle | Bütün alan adları ve paket isimleri dolu |
| Cairn, Keelson, Tessel, Plexo, Lumo, Nexo | Alan adı ve paket isimleri dolu, çoğunda başka yazılım ürünü var |
| Runlet, Flowlet, Flowlane, Tasklane | `.dev`/`.io` dolu, npm ve PyPI dolu |
| Runwire, Stepwire, Loomwork, Ovyn, Tavlo, Ostrel, Relayo, Cueflow, Torvo | `.dev` dolu (yalnızca `.io`/`.run` boş) |
| Cronvo | Boş ama "cron"a bağlı, ürünü yalnızca zamanlayıcıya indiriyor; npm'de benzer `cronivo` zamanlayıcı paketi var |
| Runvo, Stepvo | Boş ama anlam taşımıyor, akılda kalmıyor |

## Kısa liste

| | Flowkeel | Flowyard | Taskhop | Runwire |
|---|---|---|---|---|
| Okunuş | FLOW-keel | FLOW-yard | TASK-hop | RUN-wire |
| Anlam | Omurga: iş yükünü dengede tutan sağlam taban | Demiryolu manevra sahası: işlerin ayrılıp doğru hatta gönderildiği yer | Görevlerin worker'dan worker'a atlaması | Çalıştırmaları birbirine bağlayan tel |
| .com | dolu | dolu | dolu | dolu |
| .dev | **boş** | **boş** | **boş** | dolu |
| .app / .io / .run | **boş / boş / boş** | dolu / **boş** / **boş** | dolu / **boş** / **boş** | dolu / **boş** / **boş** |
| GitHub `isim` | **boş** | dolu | **boş** | dolu |
| npm / PyPI / NuGet | **boş / boş / boş** | **boş / boş / boş** | dolu / **boş** / **boş** | **boş / boş / boş** |
| Docker Hub | **boş** | **boş** | **boş** | **boş** |
| Aynı adla ürün (web araması) | bulunamadı | bulunamadı | bulunamadı | bulunamadı |

### Öneri sırası

1. **Flowkeel** — kontrol edilen her şey boş (`.dev`, `.app`, `.io`, GitHub, bütün paket kayıtları). Benzersiz, aranınca tek sonuç çıkar. "Sağlam omurga" anlamı, "altında gerçek bir zamanlayıcı var" mesajıyla örtüşüyor. Zayıf yanı: "keel" kelimesini herkes bilmiyor.
2. **Flowyard** — en kolay okunan ve anlaşılan isim; "işlerin dağıtıldığı saha" metaforu mimariyi anlatıyor. GitHub'da `flowyard` dolu, `flowyard-dev` gibi bir org gerekir.
3. **Taskhop** — eğlenceli ve akılda kalıcı, ama "task" kelimesi to-do uygulaması çağrıştırıyor ve npm'de isim dolu.
4. **Runwire** — kulağa en "geliştirici aracı" gibi gelen isim, ama `.dev` dolu; `runwire.io` ile gidilebilir.

## Karar vermeden önce senin yapman gerekenler

- **Marka tescili araması**, 9. sınıf (yazılım) ve 42. sınıf (SaaS/yazılım hizmetleri):
  - TÜRKPATENT: https://www.turkpatent.gov.tr/arastirma-yap
  - EUIPO: https://euipo.europa.eu/eSearch/
  - USPTO: https://tmsearch.uspto.gov/
  Kesin sonucu bir marka vekili verir.
- Alan adını ve GitHub org'unu **hemen al**: isim konuşulmaya başlandığında kapılabilir.
- Sosyal hesaplar (X, LinkedIn sayfası, YouTube, Reddit kullanıcı adı) kontrol edilmedi.

## Türkçe okunuşlu isimler (Ooshak, Pidief, Sousial tarzı)

Buğra'nın önerisiyle (2026-12-16): Türkçe kelime, İngilizce okununca Türkçe sesi verecek şekilde yazılıyor.

| İsim | Türkçe | Anlam | .com | .dev | .io | GitHub | npm / PyPI / NuGet / Docker |
|---|---|---|---|---|---|---|---|
| **Oostah** | usta | İşi bilen, işleri yapan usta; worker'lar ustalar | **boş** (DNS'te kayıt yok) | **boş** | **boş** | dolu (`oostahq` boş) | hepsi boş |
| **Kooyrook** | kuyruk | İş kuyruğu | **boş** | **boş** | **boş** | **boş** | hepsi boş |
| **Tickir** | tıkır (tıkır tıkır işler) | Saat gibi aksamadan çalışır | dolu | **boş** | **boş** | dolu | hepsi boş |
| **Hamaal** | hamal | Yükü taşıyan; Arapça/Hintçe'de de aynı anlam | dolu | **boş** | **boş** | dolu | hepsi boş |
| **Akeesh** | akış | Workflow | dolu | **boş** | **boş** | dolu | hepsi boş |
| **Doozen** | düzen | Düzen, sıra | dolu | **boş** | **boş** | dolu | hepsi boş |
| Oosta | usta | | dolu | **boş** | dolu | dolu | Docker dolu |
| Hallet | hallet | "Hallederiz" | dolu | **boş** | dolu | dolu | Docker dolu |
| Tamaam | tamam | İş bitti | dolu | — | dolu | dolu | Docker dolu |

Web aramasında Oosta, Tickir, Kooyrook ve Hamaal adında bir yazılım ürünü çıkmadı (yalnızca benzer adlar: Oosto, Osta, Tickyt).

### İkinci tur (2026-12-16)

| İsim | Türkçe | Hikâye | .com | .dev | .io | GitHub | npm / PyPI / NuGet / Docker |
|---|---|---|---|---|---|---|---|
| **Oolak** | ulak | Osmanlı'da haber taşıyan atlı; Milvaion da işleri mesajla worker'lara taşıyor | dolu | **boş** | **boş** | dolu | Docker dolu, gerisi boş |
| **Kahyah** | kâhya | Konağın bütün işlerini yöneten, kimin ne yapacağını bilen kişi | dolu | **boş** | **boş** | dolu | hepsi boş |
| **Imedje** | imece | Köylünün birlikte iş görmesi; açık kaynak ve dağıtık worker'lar | **boş** | — | **boş** | **boş** | hepsi boş |
| Imeje | imece | aynı | dolu | **boş** | **boş** | dolu | hepsi boş |
| **Deyirmen** | değirmen | Windmill'e Türkçe göz kırpma | **boş** | — | **boş** | **boş** | hepsi boş |
| Chikrik | çıkrık | Kuyudan su çeken çark | dolu | **boş** | **boş** | **boş** | hepsi boş |
| Bekchi | bekçi | Her şeyi gözleyen | dolu | **boş** | **boş** | dolu | hepsi boş |
| Menzil | menzil | Ulakların at değiştirdiği durak | dolu | dolu | **boş** | dolu | Docker dolu |

Web aramasında Oolak, Kahyah ve Imeje adında ürün çıkmadı.

## Chark (çark) — ayrıntılı kontrol (2026-12-16)

Okunuş: İngilizcede "chark", Türkçe "çark" ile birebir aynı. Tek hece. Anlam: dönen, işi hiç durmadan döndüren çark; döngü ve motor.

| Kayıt | Durum |
|---|---|
| chark.com | dolu: 2005'ten beri kayıtlı, sitesi yok (boş yanıt), 2032'ye kadar uzatılmış. Satın almak için sahibine teklif gerekir. |
| **chark.dev** | **boş** |
| chark.run / chark.sh | **boş** |
| chark.io / chark.app | dolu |
| getchark.com, charkhq.com, usechark.com | **boş** |
| GitHub `chark` | dolu: "CHARK Studio", oyun ve simülasyon stüdyosu. **`charkhq` ve `charkdev` boş** |
| npm `chark`, NuGet `chark` | **boş** |
| PyPI `chark` | dolu (ilgisiz: Hark Pro için bir Python SDK). Python paketi `chark-worker` olur. |
| Docker Hub `chark` | dolu. İmajlar `charkhq/...` ya da `milvasoft/chark-...` altında olur. |
| Aynı adla yazılım ürünü (web araması) | bulunamadı; yakın isimler Clark, Hark |

## Fulow ("flow"un Türkçe söylenişi, Pidief/Sousial tarzı) — kontrol (2026-12-16)

| Kayıt | Durum |
|---|---|
| fulow.com | dolu: 2019'dan beri kayıtlı, Cloudflare arkasında, 2027'ye kadar |
| **fulow.dev**, **fulow.io**, fulow.run, fulow.sh | **boş** |
| fulow.app | dolu |
| getfulow.com, fulowhq.com | **boş** |
| **GitHub `fulow`** | **boş** |
| **npm, PyPI, NuGet, Docker Hub `fulow`** | **hepsi boş** |
| Aynı adla ürün | bulunamadı; en yakın: Fuluflow (iPhone muhasebe uygulaması, farklı alan) |
