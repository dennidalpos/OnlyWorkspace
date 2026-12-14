# Changelog

Changes that administrators should know before updating. The version is in [Directory.Build.props](Directory.Build.props); the repository has no release tags yet.

## Unreleased

### «Estrai dati» removed

- The **Extract data** action (Estrai dati) is gone from the pane, the ribbon, the prompts and the ConfigTool. For tables from mail use **Mail → Search and analyze → Data table** (Posta → Cerca e analizza → Tabella dati), which keeps the copy and CSV export with formula neutralization.
- **Re-confirm the external data authorization.** A cloud profile that had web search enabled for Extract data now permits a different set of web actions, so the authorization of its service no longer matches. Until it is accepted again in the ConfigTool under **Privacy and data** (Privacy e dati), that service receives nothing. Profiles that did not enable web search for that action are not affected.
- A leftover `"extract"` in a profile's `WebSearchActions` in `config.json` has no effect and can stay; it disappears when that profile is edited and saved in the ConfigTool.
