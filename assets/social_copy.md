# OnlyWorkspace · Kit visivo e copy social

Revisione editoriale 23/10/2026. Il kit descrive le funzioni disponibili e la qualifica interna in corso; non costituisce una nuova prova della build installata.

## Inventario e provenienza

Set unico di **sette PNG 1080 × 1350 px (4:5)** in `assets/social/`, generato da `python scripts/assets/generate-social-assets.py` con Pillow e font Windows. Il generatore social non produce PDF. Deck e scheda prodotto, con i rispettivi PDF, appartengono al generatore completo separato. Dopo aver committato PDF rigenerati, `pwsh -NoProfile -File scripts/assets/update-sbcheck-pdf.ps1` segna in `.sbcheck-ignore` le sequenze dei flussi compressi che `sb check` scambia per indirizzi; si committa il file e poi si fa il push.

| File | Contenuto | Provenienza |
|---|---|---|
| [01-copertina.png](social/01-copertina.png) | Panoramica Outlook e assistente | Derivata dalla cattura installata del 15/11/2026 |
| [02-sintesi-email.png](social/02-sintesi-email.png) | Sintesi email | Derivata dalla cattura installata del 15/11/2026 |
| [03-verifica-sicurezza.png](social/03-verifica-sicurezza.png) | Evidenze tecniche e rischi | Derivata dalla cattura installata del 15/11/2026 |
| [04-tabella-dati.png](social/04-tabella-dati.png) | Tabella dati da più email | Derivata dal riquadro reso con messaggi sintetici del 15/12/2026, non da una build installata |
| [05-bozze-scrittura.png](social/05-bozze-scrittura.png) | Scrittura assistita | Illustrazione, non schermata dell'app |
| [06-ricostruisci-flusso.png](social/06-ricostruisci-flusso.png) | Cronologia della corrispondenza | Illustrazione, non schermata dell'app |
| [07-privacy-sovranita.png](social/07-privacy-sovranita.png) | Archivio, IA e destinazioni | Illustrazione, non schermata dell'app |

Le tre catture originali in `screenshots/installed/` mostrano Outlook classico su WS-DP01, PST sintetico con indirizzi `.example` e QwenCloud. La copertina usa la cattura Sintesi. Date ed evidenze sono in [Verifica e qualifica](../docs/tecnico/verifica.md). Le catture documentano quella build, non ogni modifica successiva; non sono prove su cassette clienti.

Catture aggiornate del **15/11/2026** (#235) in `screenshots/installed/`: [01-sintesi-20261115.png](screenshots/installed/01-sintesi-20261115.png), [02-verifica-sicurezza-20261115.png](screenshots/installed/02-verifica-sicurezza-20261115.png), [03-estrai-dati-20261115.png](screenshots/installed/03-estrai-dati-20261115.png). Build installata 1.0.0+cf66170, Outlook classico su WS-DP01 (monitor a 100%), cartella locale sintetica con indirizzi `.example` e `.example.test`, profilo QwenCloud (qwen3.8-flash, livello Esteso); nessuna ricerca web eseguita, nessun dato reale nelle immagini. README e panoramica IT puntano a queste. I PNG social 01–03 sono stati rigenerati con queste catture (#261, `generate-social-assets.py`, ritaglio adattato al nuovo riquadro); `generate-assets.py` (presentazione e stampa) usa le stesse catture datate (#280). La cattura di «Estrai dati» resta come storico della funzione rimossa il 14/12/2026 e non è più usata da social, presentazione o panoramica.

Catture in inglese del **14/12/2026** in `screenshots/en/`: [01-summary.png](screenshots/en/01-summary.png), [02-security-check.png](screenshots/en/02-security-check.png), [03-data-table.png](screenshots/en/03-data-table.png). Solo il riquadro, non Outlook: pagina TaskPane.html localizzata con TaskPane.en.json (PaneLanguage) e aperta in un browser a 440×860, tema scuro; i risultati sono messaggi sintetici iniettati nella pagina, con indirizzi `.example`, non risposte di un modello né una build installata. [03-data-table.png](screenshots/en/03-data-table.png) è stata rifatta il 15/12/2026: quella del 14/12 mostrava ancora il formato di «Estrai dati»; ora mostra Posta → Cerca e analizza → Tabella dati, con gli stessi messaggi della cattura italiana. Sempre il 15/12/2026 anche 01-summary e 02-security-check sono state rifatte da scenari ricostruiti, perché i messaggi del 14/12 non erano stati conservati: stesso contenuto sintetico, ora con data e ora accanto al mittente come nel componente.

Cattura in italiano del **15/12/2026** in `screenshots/it/`: [03-tabella-dati.png](screenshots/it/03-tabella-dati.png), Posta → Cerca e analizza → Tabella dati su tre email sintetiche. Stesso metodo delle catture in inglese (pagina TaskPane.html, 440×860 a scala 1,5, tema scuro emulato con DevTools, messaggi sintetici iniettati), senza localizzazione. La usano la social 04 e la slide 12 della presentazione, che lo dichiarano.

Le quattro catture del riquadro si rigenerano con `pwsh -NoProfile -File scripts/assets/capture-pane.ps1` (node, Microsoft Edge e build Release net48; `-Scenario` per sceglierne alcune). I messaggi sintetici sono in `scripts/assets/capture-pane.scenarios.json`; due esecuzioni danno gli stessi byte. Se cambia la cattura italiana, rilanciare `scripts/assets/generate-assets.py` per social e presentazione.

## Messaggio e condizioni sui dati

**La tua posta. Un contesto chiaro.** OnlyWorkspace affianca Outlook classico con sintesi, verifica sicurezza, tabelle, bozze e ricerca nell'archivio acquisito. I risultati IA vanno rivisti: la verifica sicurezza mostra indizi tecnici, senza garantire che un messaggio sia sicuro.

- L'archivio resta sul PC in un database cifrato; la chiave è protetta da DPAPI Windows. I file allegati originali non sono conservati nell'archivio, mentre il testo acquisito può esserlo.
- L'inferenza con Ollama su loopback può lavorare offline. Con Ollama le azioni non cercano sul web (le query generate dal modello sono bloccate; ollama.com riceve solo la verifica sintetica del ConfigTool); un endpoint su un'altra macchina non equivale a elaborazione sul proprio PC.
- Con un profilo cloud escono fatti locali a Minimo oppure anche originali ripuliti a Standard, con segnaposto; il testo degli allegati e la ricerca web delle azioni solo a Esteso, il primo con un permesso distinto. L'uscita dei dati Outlook richiede l'informativa accettata dal responsabile per le destinazioni. Le catture 01-04 sono storiche (2026-10-21) e possono mostrare comportamenti precedenti.
- Uso per addestramento, conservazione e condizioni del servizio dipendono dal provider e dal contratto/piano effettivo. Il prodotto non certifica i provider e non promette privacy assoluta. Vedere [Sicurezza e dati](../docs/admin/sicurezza.md), [Provider IA](../docs/admin/provider-ia.md) e, come esempio di condizioni differenti tra piani, [Gemini API](https://ai.google.dev/gemini-api/docs/pricing).
- Nessuna email viene inviata automaticamente: l'utente rivede le bozze e sceglie le azioni su Outlook.

## Post LinkedIn

Una decisione in una risposta, una scadenza in un allegato, un ordine da trasformare in tabella: OnlyWorkspace porta l'assistente IA in Microsoft Outlook classico.

Sintetizza le email, raccogli indizi su link e allegati sospetti, copia le tabelle o esportale in CSV e prepara bozze da rivedere prima dell'invio. L'archivio cifrato è sul PC; scegli il servizio IA e controlla le destinazioni autorizzate. Per lavorare offline usa un modello locale su loopback. Con cloud o web, verifica le condizioni del servizio scelto.

Le immagini 01–04 derivano da catture installate del 15/11/2026 su dati sintetici; 05–07 sono illustrazioni. Qualifica interna in corso.

OnlyWorkspace per Microsoft Outlook classico. Ti interessa una demo sul tuo flusso di lavoro? Scrivici in privato.

## Post breve Instagram / Facebook

La tua posta. Un contesto chiaro. Sintesi, tabelle e bozze dentro Outlook classico, con archivio cifrato sul PC e servizio IA configurabile. Cloud e ricerca web comportano invii esterni autorizzati; le condizioni sui dati dipendono dal servizio e dal piano scelto. Nessun invio automatico di email.

Catture storiche su dati sintetici e illustrazioni sono indicate in ogni immagine. Qualifica interna in corso. Per una demo, scrivici in privato.

## Prima della diffusione

Usare i sette PNG con le indicazioni di provenienza visibili. Non presentarli come collaudo corrente, non promettere certificazioni o garanzie sui provider e non aggiungere un PDF social all'inventario. Il [repository del codice](https://github.com/dennidalpos/OnlyWorkspace) è pubblico; la diffusione dei materiali promozionali richiede una richiesta specifica. Generazione e revisione locale non autorizzano la pubblicazione dei materiali.
