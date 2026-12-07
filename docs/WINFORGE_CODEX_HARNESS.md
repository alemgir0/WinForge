# WinForge Codex düzeni ve Harness²

## Agent işlevleri

| İş | Model ve reasoning |
|---|---|
| Lead, mimari, kritik güvenlik kararı, entegrasyon, release hazırlığı | GPT-6.2 Sol · Max |
| Dar kapsamlı Apps, Network, System, Windows, WPF, Logs ve legacy implementasyonu | GPT-6.1 Terra · Medium |
| Bağımsız kod incelemesi | GPT-6.1 Terra · Medium |
| Bağımsız güvenlik incelemesi | GPT-6.1 Terra · High |
| TRX özeti, test seçimi, envanter ve küçük test işleri | GPT-6 Luna · Low |

Normal hız seçili. Aynı anda iki child agent açılabilir. Lead son kararları ve ortak dosyaları yönetir. Child agent’lar başka agent açmaz. İsimler işlevi ifade eder.

İlk incelemeyi `Review` modunda başlat. Review rollerinin shell izinleri ana oturumdan gelir. Her iki inceleme aynı diff ve kaynak durumu üzerinde bağımsız çalışır. Sonradan değişen diff, etkilenen kontrolü yeniden gerektirir. Kod değişikliği için `Development` açılır. İlk temiz development checkpoint’ine kadar tek yazan kullanılır. Daha sonra eşzamanlı yazarlara ayrık sahiplik ve ayrı worktree verilir.

Git push, publish, release, deployment ve gerçek VM kabulü mevcut operatör talimatlarına bağlı. WinForge lifecycle hook şablonları Antigravity tarafında olduğu gibi öneri statüsünde kalır. `-DocsMcp` yalnızca açıkça seçilirse Microsoft Learn ve Context7 doküman sunucularını oturuma ekler. Bu sunucular açık belgeler için kullanılmalı. Repo kodu, test logları ve gizli değerler sorguya eklenmemeli.

## Harness² entegrasyonu

WinForge, Harness²’nin baseline, aday ve kanıtla iyileştirme yöntemini `$winforge-harness-iteration` ile kullanır. Agent bir sorunu gözlemlediğinde mevcut örneği kaydeder, aynı koşullarda tek bir aday dener ve yalnızca kanıtla desteklenen değişiklik için öneri bırakır. Mevcut `docs/SKILLOPT_EVAL_CORPUS.md` ve `docs/LESSONS.md` kullanılır. Agent’ın kendi tool izinlerini ve korumaları değiştirme yetkisi yoktur.

Upstream kaynak `google-research/harness2` commit `6868817518876de8fd170c6a8354daca273b6191`, Apache-2.0. Upstream Linux model destekli Codex executor’ı bir Responses API endpoint’i ister ve sandbox kapalı çalışır. Model destekli benchmark ile bağımlılıkları, YAVUZ’daki çalışma ağacından ve hesaplarından izole bir pilotun konusudur. WinForge’ın geliştirme, build ve güvenlik doğrulama akışı stock Codex ve mevcut repo komutlarıyla yürür. [Harness²](https://github.com/google-research/harness2) · [Upstream kurulum](https://github.com/google-research/harness2/blob/main/docs/SETUP.md)

Aralık 2026 paket kontrolünde upstream’in sentetik muhasebe demosu Linux ve Python 3.12 üzerinde iki görevi tamamladı, sıfır hata verdi. Demo hem seri hem paralel iyileştirme yollarını deterministik yerel örneklerle denedi. Bu çıktı WinForge test sonucu, model performansı veya güvenlik kabul kanıtı değildir.

Aynı modeli çağırmayan demoyu yeni bir Linux test dizininde tekrarlamak için aşağıdaki komutlar kullanılabilir. Python 3.12 ve Git yeterli.

```bash
git clone https://github.com/google-research/harness2.git harness2-demo
cd harness2-demo
git checkout --detach 6868817518876de8fd170c6a8354daca273b6191
python3.12 -B -m harness2.cli.demo --k 1 --output runs/winforge-pilot
```

- [Codex subagent yapılandırması](https://learn.chatgpt.com/docs/agent-configuration/subagents)
- [Codex model kataloğu](https://learn.chatgpt.com/docs/models)
- [Codex MCP yapılandırması](https://learn.chatgpt.com/docs/extend/mcp)
