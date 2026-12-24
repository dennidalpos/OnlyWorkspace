# Dipendenze

Versioni da `Directory.Packages.props` (versioni dirette) e dai `packages.lock.json` di ogni progetto (dipendenze transitive); non attestano cosa è installato su un altro PC. Licenze: [THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt). Manifest: [Outlook](../../src/OnlyWorkspace.Outlook/OnlyWorkspace.Outlook.csproj), [AttachmentExtractor](../../src/OnlyWorkspace.AttachmentExtractor/OnlyWorkspace.AttachmentExtractor.csproj), [Infrastructure](../../src/OnlyWorkspace.Infrastructure/OnlyWorkspace.Infrastructure.csproj), [Core](../../src/OnlyWorkspace.Core/OnlyWorkspace.Core.csproj).

## Sul PC

| Componente | Uso | Se manca |
| --- | --- | --- |
| Outlook classico 2016+, x86 o x64 | Posta, agenda, contatti, bozze | Niente raccolta né originali; resta la ricerca nell'indice dalla tray |
| .NET Framework 4.8 | Add-in, ConfigTool, estrattore | Il setup si ferma |
| WebView2 Runtime (SDK 1.0.4370.26) | Riquadro; PDF dell'informativa nel ConfigTool | Il setup lo scarica; senza, il riquadro non si apre e l'export PDF fallisce con un messaggio |
| Microsoft Defender (`MpCmdRun.exe`) | Scansione degli allegati in Verifica sicurezza | Il rapporto dichiara la scansione assente |
| DPAPI | Chiave dell'archivio, storico, vault | Dati protetti non leggibili; mai sovrascritti |
| Ollama (facoltativo) | Profili locali | Le azioni di quel profilo falliscono con l'errore |

Le interop Office 15.0.4797.1004 servono alla compilazione per leggere Outlook e scrivere nell'editor Word; non indicano la versione di Office installata. I tipi sono incorporati applicando `EmbedInteropTypes` a `ReferencePath`, come documentato da [NuGet](https://learn.microsoft.com/en-us/nuget/create-packages/author-packages-with-com-interop-assemblies). Il packaging controlla i riferimenti runtime prima di escludere le due DLL. I pacchetti community non dichiarano una licenza: firma e strong name attestano l'autenticità, non i diritti di redistribuzione separata; le DLL non vengono distribuite.

## Librerie incluse

| Libreria | Uso |
| --- | --- |
| PdfPig 0.1.16 | Testo dei PDF |
| DocumentFormat.OpenXml 3.5.1 | Word, Excel, PowerPoint OOXML e parti VBA |
| OpenMcdf 3.4.0 | `.msg`, testo dei DOC e macro dei file Office binari |
| ExcelDataReader 3.9.0 | Celle dei fogli XLS binari |
| MimeKitLite 4.18.1 | `.eml` e MIME |
| Microsoft.Windows.SDK.Contracts 10.0.28000.3231 | Solo compilazione: metadati di Windows.Media.Ocr e Windows.Data.Pdf per l'OCR (E8); nessun file distribuito. Licenza del Windows SDK con accettazione richiesta dal pacchetto ([termini](https://aka.ms/WinSDKLicenseURL)) |
| Microsoft.Data.Sqlite.Core 10.0.16, SQLite3MC.PCLRaw 2.7.1 | Database cifrato e FTS5 |
| Nager.PublicSuffix 3.8.0 | Domini nei controlli di sicurezza (lista locale) |
| Serilog 4.4.2, Serilog.Sinks.File 8.0.0 | Log |
| System.Text.Json e pacchetti .NET 11.0.1 | JSON, canali, DPAPI su .NET Framework |

OpenDocument, RTF e `.p7m` usano le API standard .NET/Windows. I provider cloud sono chiamati via HTTP, senza SDK.

## Aggiornare un pacchetto

Le versioni si cambiano solo in `Directory.Packages.props`. Il restore è bloccato (`dotnet restore --locked-mode` in `scripts/build/check-code.ps1`, che la CI esegue), quindi ogni `packages.lock.json` deve seguire.

1. Dopo la modifica, o sul branch di una PR Dependabot NuGet, eseguire dalla radice `dotnet restore OnlyWorkspace.sln --force-evaluate`. Dependabot aggiorna di solito solo il lockfile del progetto che cita il pacchetto: i progetti che lo ricevono in modo transitivo restano indietro e la CI fallisce con NU1004.
2. Annullare i file che cambiano solo nelle fine riga (`git diff --ignore-cr-at-eol --stat` li mostra vuoti) e controllare che nessuna sezione di runtime sparisca dai lockfile, per esempio `.NETFramework,Version=v4.8/win-x86` dell'estrattore.
3. Allineare a mano le versioni scritte in `CREDITS.md`, in questa pagina, in [allegati.md](allegati.md) (SDK Contracts) e in `src/OnlyWorkspace.Core/ThirdPartyComponents.cs`. I test `StatusAndCreditsTests` falliscono se una di queste liste diverge dalle versioni dei pacchetti.

## Servizi esterni (facoltativi)

| Servizio | Quando | Dati |
| --- | --- | --- |
| Provider IA del profilo | Azioni IA esplicite, test e rilevamento modelli | Quelli della funzione, secondo le autorizzazioni |
| Web Search del provider | Verifica di capacità del ConfigTool; azioni abilitate di un profilo a Esteso | Verifica: richiesta sintetica fissa. Azioni: l'intera richiesta pseudonimizzata, ultimi 6000 caratteri |
| ollama.com Web Search | Solo verifica di capacità, con Ollama; le query generate dal modello sono bloccate | Richiesta sintetica fissa |
| Browser | Clic su una fonte | Normale navigazione |
| Download WebView2 | Setup, se manca il runtime | Nessun dato dell'utente |
