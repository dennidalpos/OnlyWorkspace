# Configurazione

## File

| File | Contenuto | Protezione |
| --- | --- | --- |
| `%ProgramData%\OnlyWorkspace\config.json` | Profili IA, limiti, storico, archivio, logging (schema 1) | Scrittura solo amministratori e SYSTEM |
| `%LOCALAPPDATA%\OnlyWorkspace\secrets.bin` (per utente) | Chiavi API dei profili di quell'utente | DPAPI CurrentUser: un altro utente non le decifra |
| `%ProgramData%\OnlyWorkspace\admin-password.json` | Verificatore della password amministrativa facoltativa | Non è nel backup |
| `%APPDATA%\OnlyWorkspace\preferences.json` | Procedura guidata vista, `archiveOff` | Utente |

Archivio, storico, log e copie temporanee sono descritti in [Sicurezza e privacy](sicurezza.md). Il riquadro controlla le modifiche a `config.json` e `secrets.bin` quando riceve un messaggio dalla pagina; l’indicizzatore rilegge le impostazioni periodicamente, normalmente entro 5 secondi.

Riferimento dei campi: [WorkspaceConfig.cs](../../src/OnlyWorkspace.Core/Models/WorkspaceConfig.cs), [LlmProfileConfig.cs](../../src/OnlyWorkspace.Core/Models/LlmProfileConfig.cs); file per il primo import: [config.template.json](../../deployment/config.template.json); validazione: [ConfigurationValidator.cs](../../src/OnlyWorkspace.Core/Validation/ConfigurationValidator.cs) o `ConfigTool validate`.

## Impostazioni e default

| Campo | Default | Note |
| --- | --- | --- |
| `defaultProfile` | `ollama-lan` | Profilo usato da tutti gli utenti nel riquadro; il riquadro non ha una scelta del profilo |
| `attachmentOcr` | `true` | OCR di Windows su PDF scansionati e immagini allegate, nell'archivio e nel riquadro; spento, restano non letti (`ocr-off`) e i testi già riconosciuti restano; dopo l'installazione di una lingua OCR di Windows, al successivo avvio della tray si rileggono gli allegati rimasti «OCR non disponibile»; riacceso, la tray rimette in coda una volta le email rimaste non lette |
| `limits.maxSearchItems` | 50 | Risultati di agenda e contatti |
| `limits.followUpDays` | 5 | Email senza risposta, 1-30 |
| `limits.maxAnalysisEmails` | 300 | Email più recenti analizzate da Cerca e analizza e dalla chat; la ricerca copre tutto l'ambito e il risultato dichiara quante altre ne ha trovate |
| `history` | attivo, 90 giorni, 200 conversazioni | |
| `archive.enabled` | `false` nel codice, `true` nel modello installato | Permesso amministrativo; ogni utente restringe o spegne in Le mie cassette |
| `archive.indexAttachmentText` | `true` | Indice locale del testo degli allegati, per tutti i profili |
| `dataEgress` | nessuna accettazione | Informativa sull'uscita dei dati: `consent` (autorizzazione tecnica, data, ora, utente Windows, PC, versione e hash del testo, profili e server coperti) e `history` di accettazioni e revoche; senza, profili cloud e ricerca web esterna sono bloccati |
| `logging.level` | `Information` | |

L'archivio non ha un tetto di dimensione: la tray avvisa sotto 5 GiB liberi e sospende le acquisizioni sotto 1 GiB.

## Profili IA

`type` identifica il servizio. I sei preset per nuovi profili sono `ollama`, `gemini`, `anthropic`, `openai`, `qwen` e `openai-compatible`, sulle quattro famiglie di protocollo del [catalogo](../../src/OnlyWorkspace.Core/Models/ProviderCatalog.cs). Il generico richiede `baseUrl` e modello scelti dall'amministratore; ammette `none` o `bearer` e non espone ricerca web o lettura delle capacità proprietarie. Vedere [preset e migrazione](provider-ia.md#preset-disponibili) per i tipi ritirati e le tre eccezioni legacy. La lettura migra in memoria senza scrivere config o vault; salvataggio, importazione e ripristino applicano la conversione, conservando indirizzo, modello e riferimenti alle chiavi.

| Campo | Significato |
| --- | --- |
| `baseUrl`, `authType`, `secretRef`, `model` | Endpoint (HTTPS, HTTP solo su loopback), autenticazione (Azure: header `api-key`), riferimento al vault, modello |
| `external`, `allowAttachmentUpload` | Il flag può rendere più prudente la classificazione: provider cloud ed endpoint non loopback sono sempre esterni, anche con `external: false`. Il testo degli allegati richiede un permesso distinto; i profili esterni non inviano testo degli allegati ai livelli 0–2; Esteso lo permette solo con `allowAttachmentUpload: true` |
| `webSearchEnabled`, `webSearchActions`, `webSearchSecretRef` | Web Search per azione; chiave ollama.com separata per Ollama |
| `modelCapabilities` | Capacità lette dall'endpoint dei modelli (strumenti, ragionamento, Web Search, visione) dove il servizio le pubblica |
| `firstTokenTimeoutSeconds`, `idleTimeoutSeconds` | 120 s fino alla prima risposta, inclusa la lettura di un corpo HTTP d'errore; poi 60 s di inattività del flusso. Interrompi resta attivo anche dopo gli header |
| `useSystemProxy` | Proxy di sistema |
| Solo Ollama: `numCtx`, `contextBudgetTokens`, `maxOutputTokens`, `keepAlive` | Contesto fisso e budget; preset 8K, 16K, 32K, 64K, 128K, 256K (dai 32K 4096 token di risposta), mostrati entro il contesto dichiarato dal modello |
| `disableThinking` (Ollama, Qwen) | Predefinito `true`: invia `think: false` a Ollama e `enable_thinking: false` al connettore Qwen. L'effetto dipende dal modello; il riscontro sul QwenCloud configurato è datato in Verifica e qualifica |

Per i cloud il client non applica budget di contesto o output; Anthropic richiede `max_tokens` e il client lo adatta dopo un rifiuto riconoscibile; le particolarità note dei modelli (temperatura rifiutata, formato di output, tetto di output) sono nel catalogo (`ModelTraits`) e le richieste non le inviano; per un modello sconosciuto un parametro rifiutato con HTTP 400 (per esempio la temperatura) viene ritentato senza e il modello è scritto nel registro. La temperatura del profilo vale per bozze, riscritture e chat libera; le richieste con schema strutturato usano sempre 0 (o nessuna temperatura per i modelli che la rifiutano), e la Diagnosi prova con gli stessi valori. Il profilo attivo non viene mai sostituito in silenzio.

I redirect HTTP sono bloccati, anche verso lo stesso server: impostare direttamente l'URL finale del servizio. Un connettore locale su HTTPS remoto richiede le stesse autorizzazioni di invio degli altri servizi esterni. Nel ConfigTool l'indicatore esterno è obbligatorio per questi endpoint, senza riscrivere il flag esplicito nel JSON.

Per Ollama il budget viene controllato sull'intera richiesta: istruzioni, messaggi e storico scelti, schema JSON, strumenti e riscontri web. La stima resta quella del progetto (3,5 caratteri per token con i margini del profilo), non una tokenizzazione del modello. Un superamento interrompe quella richiesta prima del trasporto; la verifica precede anche la ricerca web e si ripete dopo i riscontri.

Il budget Ollama deve essere positivo e non superare `numCtx − maxOutputTokens − max(512, numCtx / 10)`. Salvataggio, import e caricamento rifiutano valori incoerenti; anche il dispatch diretto li blocca. Il programma non aumenta il contesto né taglia i dati per farli entrare.

## Segreti e password

- Il file sorgente del provisioning può contenere `auth: {"type":"bearer","secret":"…"}`: `ConfigTool import` salva il segreto nel `secrets.bin` dell'utente che lancia il comando (non in quello degli altri utenti) e lascia in `config.json` solo `authType` e `secretRef`. Il file sorgente va protetto e rimosso a parte.
- Il vault DPAPI è per utente e per PC: non si porta su un altro PC né su un altro utente, e ognuno inserisce le proprie chiavi nella Configurazione. Il `secrets.bin` in `%ProgramData%\OnlyWorkspace` di versioni precedenti (DPAPI LocalMachine, leggibile da ogni utente locale) non viene più letto né convertito: le chiavi si reinseriscono e un amministratore elimina il file; la Configurazione lo segnala nel log di Manutenzione e backup.
- Se `secrets.bin` scompare, il reload revoca le chiavi caricate e i client che le avevano catturate. Un file presente ma illeggibile fa invece fallire il caricamento, conservando la copia in memoria senza autorizzarne il riuso tramite la configurazione fallita; un vault valido ripristinato può essere ricaricato.
- La password amministrativa blocca le modifiche nella GUI e chiede un prompt per `import` e `restore`; un amministratore Windows la reimposta via UAC. Non protegge i file da chi ne controlla le ACL.

## Aggiornamento esposizione e archivio

Sono disponibili i livelli 0–2 e **3 · Esteso**. Il valore JSON è `"Extended"` (valore enum 3, lo stesso numero mostrato nell'interfaccia). Il livello ritirato `Full` viene rifiutato durante il caricamento; il numero 4 non è definito e viene rifiutato. Il livello è salvato per nome: autorizzazioni e informativa accettata non cambiano e non richiedono rinnovo. Il file resta disponibile per il recupero e per la scelta esplicita di un livello corrente. I campi `archive.cardsEnabled`, `cardsProfile`, `allowExternalCards`, `cardsDailyTokens` e `cardsBudgetResetUtc` non sono più impostazioni attive e non vengono riscritti al successivo salvataggio esplicito. L'informativa corrente è la versione 8 e richiede nuova accettazione per gli invii esterni. Il campo di profilo `serviceRegion` (`Unspecified`, `Eu`, `NonEu`) dichiara l'area del servizio. La policy dello storico è alla revisione 9 e include livello, area, permesso allegati e riconoscimento locale: il testo precedente resta consultabile e non viene riutilizzato come contesto di nuove richieste.

Il motore apre il formato 13. Gli archivi precedenti e i backup già esistenti restano disponibili per il recupero con una build compatibile. [Motore dell'archivio](../tecnico/archivio-motore.md#formato-conservazione-e-ricostruzione)
