# Changelog

Changes that administrators should know before updating. The version is in [Directory.Build.props](Directory.Build.props); the repository has no release tags yet.

## Unreleased

### Retired AI service types are no longer converted

- A profile whose `type` is not one of `ollama`, `gemini`, `anthropic`, `openai`, `qwen` or `openai-compatible` is now refused on load, import and restore. Earlier builds converted Azure OpenAI, Perplexity Sonar, Ollama Cloud, LM Studio, llama.cpp, vLLM, LocalAI, Jan, Mistral, xAI, DeepSeek, OpenRouter, Groq, Together and Fireworks to `openai-compatible`.
- **Before updating**, open and save the configuration once in the installed ConfigTool: that save writes the converted type. Otherwise set `"type": "openai-compatible"` by hand. The refused file is not changed. Old backups with those types need the same edit.

### Setup no longer cleans up after early versions

- Setup and uninstall no longer remove an OnlyApps certificate that early versions put in the machine **Root** store, nor the Start menu shortcut they created for the current user. If a PC still has that certificate, remove it as administrator with `certutil -delstore Root "OnlyApps Code Signing"`.
- The archive no longer deletes `*.copy-*` files left by an interrupted backup of an early version.

### «Estrai dati» removed

- The **Extract data** action (Estrai dati) is gone from the pane, the ribbon, the prompts and the ConfigTool. For tables from mail use **Mail → Search and analyze → Data table** (Posta → Cerca e analizza → Tabella dati), which keeps the copy and CSV export with formula neutralization.
- **Re-confirm the external data authorization.** A cloud profile that had web search enabled for Extract data now permits a different set of web actions, so the authorization of its service no longer matches. Until it is accepted again in the ConfigTool under **Privacy and data** (Privacy e dati), that service receives nothing. Profiles that did not enable web search for that action are not affected.
- A leftover `"extract"` in a profile's `WebSearchActions` in `config.json` has no effect and can stay; it disappears when that profile is edited and saved in the ConfigTool.
