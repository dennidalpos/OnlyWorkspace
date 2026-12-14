const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');

const html = fs.readFileSync(path.join(__dirname, '../../src/OnlyWorkspace.Outlook/UI/TaskPane.html'), 'utf8');
// Three labelled sections.
for (const [id, title] of [['btnChatPage', 'Chat'], ['btnSearchPage', 'Posta'], ['btnHistory', 'Storico']]) {
  assert.match(html, new RegExp('id="' + id + '"[^>]*aria-label="' + title + '"[^>]*title="[^"]+"'));
}
assert.match(html, /<header class="topbar">[\s\S]*<nav class="primary-nav"[\s\S]*<\/nav>[\s\S]*<\/header>/);
// The conversation scroller paints its own background, so a theme switch with the pane open repaints it.
assert.match(html, /\.conversation \{[^}]*background: var\(--bg\);/);
// Contrast themes drop the current section's tint: a Highlight frame keeps it visible.
assert.match(html, /@media \(forced-colors: active\) \{[\s\S]*?\.primary-nav button\[aria-current='page'\] \{ border: 2px solid Highlight;/);
// Narrow pane or zoom 125%: the pages go two by two and the drawers start under the taller bar.
assert.match(html, /@media \(max-width: 339px\) \{\s*:root \{ --topbar-h: 108px; \}\s*\.primary-nav \{ display: grid; grid-template-columns: 1fr 1fr;/);
// No brand in the bar: the pages come first, then one status dot; the profile is chosen only in the ConfigTool (Danny, 26/10/2026).
assert.match(html, /<header class="topbar">\s*<nav class="primary-nav"/);
assert.doesNotMatch(html, /id="brand"|class="brand|brand-logo/);
assert.equal((html.match(/class="indicator"/g) || []).length, 1, 'One status dot, not one per service.');
assert.match(html, /id="btnState" class="indicator"[^>]*title="[^"]+"[^>]*aria-label="Stato: [^"]+"/);
assert.doesNotMatch(html, /btnArchiveState|btnAiState|ind-dest|ind-label/);
assert.doesNotMatch(html, /profileSelect|set_profile|profile_changed|userCanSwitchProfile/);
// Riprova marks the operation as a retry: the host may reuse the emails and web results already read (A150).
assert.match(html, /post\(Object\.assign\(\{\}, op, \{ retry: true \}\)\);/);
assert.match(html, /if \(result\.retryable && result\.op\) addRetry\(c, result\.op\);/);
// An empty answer offers the same Riprova instead of a dead end.
assert.match(html, /Il modello non ha restituito testo\.[^\n]*\n\s*if \(result\.op\) addRetry\(c, result\.op\);/);
assert.doesNotMatch(html, /id="modelBadge"/);
assert.match(html, /id="btnFollowUp"/);
assert.match(html, /body\[data-page='analysisDrawer'\]/);
assert.match(html, /role="region" aria-labelledby="analysisTitle"/);
assert.doesNotMatch(html, /aria-modal="true" aria-labelledby="analysisTitle"/);
assert.match(html, /webSources: data\.webSources, webNotice: data\.webNotice, mailSources: data\.mailSources/);
// A web search that sent only the end of a longer request is declared under the answer (A44).
assert.match(html, /if \(result\.webNotice\) c\.assistant\.appendChild\(el\('div', 'msg-note', result\.webNotice\)\);/);
assert.match(html, /body:not\(\[data-page='chat'\]\) \.conversation/);

function section(start, end) {
  const from = html.indexOf(start);
  const to = html.indexOf(end, from);
  assert.ok(from >= 0 && to > from);
  return html.slice(from, to);
}

const sent = [];
const ctx = vm.createContext({
  window: { chrome: { webview: { postMessage: msg => sent.push(msg) } } },
  document: { getElementById: () => null },
});
new vm.Script(section('  var webview =', '  function el(tag, cls, text)')).runInContext(ctx);
// Web Search is decided per action in the ConfigTool: the pane sends no per-action choice.
ctx.post({ type: 'chat', prompt: 'ciao' });
assert.equal(sent[0].useWebSearch, undefined);
assert.doesNotMatch(html, /useWebSearch|confirm_external/);

const nodes = new Map();
for (const id of ['btnChatPage', 'btnSearchPage', 'btnHistory', 'btnInfo', 'btnState', 'btnHelp']) nodes.set(id, { setAttribute(k, v) { this[k] = v; }, scrollIntoView() {} });
ctx.$ = id => nodes.get(id);
ctx.document.body = { dataset: {} };
new vm.Script(section('  var drawerToggles =', '  function openDrawerId()')).runInContext(ctx);
ctx.showPage('historyDrawer');
assert.equal(ctx.document.body.dataset.page, 'historyDrawer');
assert.equal(nodes.get('btnHistory')['aria-current'], 'page');
ctx.showPage('analysisDrawer');
assert.equal(nodes.get('btnSearchPage')['aria-current'], 'page');
ctx.showPage('chat');
assert.equal(nodes.get('btnHistory')['aria-current'], 'false');
// Stato and Guida are highlighted while their panel is in front, and no screen tab is.
ctx.showPage('helpDrawer');
assert.equal(nodes.get('btnHelp')['aria-expanded'], 'true');
assert.equal(nodes.get('btnState')['aria-expanded'], 'false');
assert.equal(nodes.get('btnChatPage')['aria-current'], 'false');
ctx.showPage('infoDrawer');
assert.equal(nodes.get('btnState')['aria-expanded'], 'true');
assert.equal(nodes.get('btnHelp')['aria-expanded'], 'false');
ctx.showPage('chat');
assert.equal(nodes.get('btnState')['aria-expanded'], 'false');
assert.equal(nodes.get('btnChatPage')['aria-current'], 'page');
assert.match(html, /\.primary-nav button\[aria-current='page'\] \{[^}]*font-weight: 600;[^}]*inset 0 -3px 0 var\(--accent\)/);
assert.match(html, /\.icon-btn\[aria-expanded='true'\], \.indicator\[aria-expanded='true'\] \{[^}]*inset 0 -3px 0 var\(--accent\)/);

// The model, the server and the area reach the status dot's tooltip; «web» shows when some actions search the web.
const badgeNodes = { webFlag: { hidden: true, title: '', setAttribute(k, v) { this[k] = v; } } };
const badgeBar = { info: null }; let dotRenders = 0;
const badgeCtx = vm.createContext({ state: {}, bar: badgeBar, renderStateDot: () => { dotRenders++; }, $: id => badgeNodes[id] });
new vm.Script(section('  // Which model receives the data', '  // A cloud profile not covered')).runInContext(badgeCtx);
badgeCtx.updateModelBadge({ model: 'qwen3.5:9b', host: '127.0.0.1', webHosts: '', webActions: [] }, false, 'Ollama locale');
assert.deepEqual({ ...badgeBar.info }, { model: 'qwen3.5:9b', host: '127.0.0.1', region: '', web: '', webActions: [], cloud: false, name: 'Ollama locale' });
assert.equal(badgeNodes.webFlag.hidden, true);
badgeCtx.updateModelBadge({ model: 'gpt-x', host: 'api.openai.com', region: 'UE', webHosts: 'api.openai.com', webActions: ['Chat', 'Follow-up'] }, true, 'OpenAI');
assert.equal(badgeBar.info.region, 'UE');
assert.equal(badgeBar.info.cloud, true);
assert.match(badgeNodes.webFlag.title, /Ricerca web \(api\.openai\.com\) per: Chat, Follow-up/);
assert.equal(badgeNodes.webFlag.hidden, false);
badgeCtx.updateModelBadge(null, false, '');
assert.equal(badgeNodes.webFlag.hidden, true);
assert.equal(dotRenders, 3, 'Every badge update repaints the status dot.');

console.log('PASS no per-action web choice, fixed page navigation, status dot without brand, model label');

// Clear is a fresh conversation request, never a history deletion, and is refused while the job works.
const clearNodes = new Map(); let hasContent = false;
const clearContext = vm.createContext({
  state: { busy: false }, hasTurns: () => hasContent,
  post: m => sent.push(m), runTool: () => {},
  $: id => { if (!clearNodes.has(id)) clearNodes.set(id, { addEventListener: (_, cb) => clearNodes.get(id).click = cb }); return clearNodes.get(id); }
});
new vm.Script(section("  $('btnClearChat').addEventListener", "  conv.addEventListener('click'")).runInContext(clearContext);
const sendCount = sent.length;
clearNodes.get('btnClearChat').click(); assert.equal(sent.length, sendCount);
hasContent = true; clearContext.state.busy = true;
clearNodes.get('btnClearChat').click(); assert.equal(sent.length, sendCount);
clearContext.state.busy = false; clearNodes.get('btnClearChat').click();
assert.equal(sent.at(-1).type, 'new_chat'); assert.equal(sent.length, sendCount + 1);
console.log('PASS clear chat: no empty reset, no reset during work, fresh conversation preserves separate history deletion');
