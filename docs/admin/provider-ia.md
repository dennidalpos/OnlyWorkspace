# Provider IA: cosa acquistare

Riferimenti principali ricontrollati il **21 ottobre 2026**; tariffe, crediti e condizioni dipendono dal contratto effettivo. OnlyWorkspace usa **API key** inserite nel ConfigTool. La posta viene letta da Outlook: non servono piani IA né client OAuth per raccoglierla. Ollama locale richiede un PC adeguato, senza un servizio IA cloud obbligatorio.

## Provider principali

| Provider | Da attivare | Distinzione da verificare | Riferimenti |
| --- | --- | --- | --- |
| QwenCloud | Workspace **Pay-As-You-Go**, relativo endpoint e API key per l'integrazione applicativa | Token Plan Individual è limitato agli strumenti interattivi ammessi; esclude backend personalizzati, automazioni e batch non interattivi | [Piani](https://docs.qwencloud.com/resources/faq-billing), [chiavi](https://docs.qwencloud.com/api-reference/preparation/api-key), [condizioni Token Plan](https://docs.qwencloud.com/token-plan/personal/token-plan-personal-overview#terms-of-use), [FAQ](https://docs.qwencloud.com/token-plan/personal/token-plan-personal-faq#what-does-no-automated-api-calls-mean) |
| OpenAI | API Platform con fatturazione API e API key | Questo add-in non integra l'autorizzazione per usare un piano ChatGPT; il solo abbonamento non configura la chiave API | [Prezzi API](https://developers.openai.com/api/docs/pricing), [distinzione dalle integrazioni ChatGPT](https://developers.openai.com/siwc/quickstart) |
| Anthropic | Accesso alla Console e API key; controllare credito e fatturazione API | I piani chat e l'API sono distinti; alcuni piani includono crediti API, ma serve comunque l'accesso Console | [Abbonamento e API](https://support.claude.com/en/articles/9876003-i-have-a-paid-claude-subscription-pro-max-team-or-enterprise-plans-why-is-claude-api-usage-billed-separately-from-my-paid-claude-plan) |
| Google Gemini | Gemini API in un progetto AI Studio con fatturazione adeguata; per posta reale valutare il livello a pagamento | Google AI Pro/Ultra | [Fatturazione](https://ai.google.dev/gemini-api/docs/billing/), [prezzi e dati](https://ai.google.dev/gemini-api/docs/pricing) |

Nel listino Gemini verificato, il grounding con Google Search per i modelli Gemini 3 e successivi consultati non è disponibile nel livello gratuito. Le condizioni sull'uso dei dati differiscono tra livelli: controllare il piano esatto prima di inviare posta reale, senza dedurre la disponibilità dalla sola risposta a **Verifica connessione**.

## Preset disponibili

Il ConfigTool e la procedura guidata propongono sei preset, sulle quattro famiglie di protocollo Ollama, compatibile OpenAI, Anthropic e Gemini:

| Preset | Tipo | Collegamento | Prova con servizio reale |
| --- | --- | --- | --- |
| Ollama | `ollama` | Server Ollama locale su loopback | sì (12/11/2026) |
| Gemini | `gemini` | Gemini API | sì |
| Anthropic | `anthropic` | Anthropic Messages | sì |
| OpenAI | `openai` | OpenAI, con ricerca web specifica quando autorizzata | sì |
| QwenCloud | `qwen` | Endpoint compatibile OpenAI e ricerca web specifica quando autorizzata | sì (11/11/2026) |
| Compatibile OpenAI | `openai-compatible` | Indirizzo e modello da compilare; nessuna autenticazione oppure token bearer | non provato |

Nella scelta del servizio e nelle note del ConfigTool e della procedura guidata i servizi senza prova con un account reale sono contrassegnati «non provato»: il collegamento è verificato solo con risposte simulate. Vale per Compatibile OpenAI (e quindi per i preset cloud sotto); l'elenco è nel catalogo (`LiveProven`).

Per il generico, la procedura guidata e il ConfigTool offrono la riga **Preset cloud**: compila solo l'indirizzo di Mistral AI, IONOS, OVHcloud, Scaleway o STACKIT (dati dichiarati nell'UE dai fornitori, non attestazione di conformità; schede in [provider IA europei](../tecnico/provider-ia-ue.md)) e segna il profilo come cloud. Non aggiunge tipi di provider né ripristina i preset ritirati. Senza Ollama sul loopback la procedura guidata lo segnala e indica questi preset; non cambia il profilo e non invia nulla prima dello sblocco nell'informativa. Il profilo predefinito resta una scelta dell'amministratore.

Il generico usa chat completions e non offre lettura delle capacità proprietarie né ricerca web specifica. «Scegli modello…» può comunque interrogare l'elenco standard dei modelli. Il servizio può essere locale su loopback oppure esterno: vale sempre l'indirizzo effettivo, oltre al flag esterno del profilo. Un [template dedicato](../../deployment/config.compatible.template.json) mostra i campi da adattare, senza una chiave reale.

I tipi fuori da questo elenco (per esempio LM Studio, vLLM, OpenRouter, Azure OpenAI o Perplexity delle prime versioni) non vengono più convertiti: la configurazione è rifiutata con un errore che nomina il tipo e il file resta intatto. Per usare uno di quei servizi impostare `openai-compatible` con indirizzo, modello e autenticazione del servizio, poi autorizzare gli invii.

Il [catalogo applicativo](../../src/OnlyWorkspace.Core/Models/ProviderCatalog.cs) definisce i comportamenti del candidato; la [qualifica](../tecnico/verifica.md#non-qualificato) distingue le fixture dai servizi realmente provati. Per Qwen il default tecnico Token Plan non autorizza usi esclusi dal contratto: acquisire dal portale endpoint e chiave del piano consentito. Le prove precedenti non attestano l'idoneità contrattuale del piano.

Per fornitori europei (Mistral AI, Scaleway, OVHcloud, IONOS, STACKIT) vedere il [censimento con fonti primarie](../tecnico/provider-ia-ue.md): sono dichiarazioni dei fornitori, non ancora qualificate con una chiamata autenticata.

## Prima dell'attivazione

1. Il cliente sceglie provider, modello, titolare dell'account e chi paga; chiavi separate per cliente.
2. Controllare nel listino input, output, ragionamento e strumenti. Stima: `(token input / unità del listino) × tariffa input + (token output / unità) × tariffa output + strumenti`, con eventuali costi di cache. Usare un campione reale: QwenCloud il 20/10/2026 ha usato circa 9.400 token per scheda in media e fino a circa 22.000 per una sola scheda; non è una tariffa né una previsione per ogni modello.
3. Creare la chiave nell'account del cliente e inserirla solo nel ConfigTool (vault cifrato); mai per email o nel repository.
4. Provare la connessione con un prompt sintetico, poi autorizzare i dati reali ([Modelli IA](../utente/modelli-web.md)).
5. Controllare consumi e limiti nel portale del provider: l'app non impone un tetto monetario alle azioni IA avviate dall'utente.

Una chiave funzionante non prova che il piano consenta l'uso previsto: verificare le condizioni del servizio e del piano effettivamente sottoscritto.
