// Captures pane scenarios from capture-pane.scenarios.json with headless Edge (called by capture-pane.ps1).
// Usage: node capture-pane.mjs <msedge.exe> <scenarios.json> <repo root> <work dir> <it html> <en html> [scenario names...]
// Headless Edge keeps a viewport of about 500 px whatever the window size: the 440x860 pane size, the 1.5 scale
// and the dark theme are set through the DevTools protocol instead.
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const [edge, scenariosFile, repo, work, itHtml, enHtml, ...only] = process.argv.slice(2);
const sleep = ms => new Promise(r => setTimeout(r, ms));
const pages = { it: readFileSync(itHtml, 'utf8'), en: readFileSync(enHtml, 'utf8') };
const scenarios = JSON.parse(readFileSync(scenariosFile, 'utf8')).scenarios.filter(s => !only.length || only.includes(s.name));
if (only.length && scenarios.length !== only.length) throw new Error('Unknown scenario in: ' + only.join(', '));

// The page talks to a chrome.webview mock; the feed replays the messages, then sets the title to «ready».
function page(html, messages) {
  const mock = '<script>\nwindow.chrome = { webview: { postMessage: function () {}, addEventListener: function (type, fn) { if (type === \'message\') window.__host = fn; } } };\n</script>\n';
  const feed = '<script>\n(function(){ var m = ' + JSON.stringify(messages).replace(/</g, '\\u003c') + '; var i = 0;' +
    ' function next(){ if (i >= m.length) { document.title = \'ready\'; return; } var s = m[i++];' +
    ' if (s.click) { document.querySelector(s.click).click(); } else { window.__host({ data: s }); } setTimeout(next, 60); }' +
    ' setTimeout(next, 200); })();\n</script>\n';
  const i = html.indexOf('<script>');
  const j = html.lastIndexOf('</body>');
  if (i < 0 || j < i) throw new Error('Unexpected TaskPane.html layout');
  return html.slice(0, i) + mock + html.slice(i, j) + feed + html.slice(j);
}

async function capture(url, out, profile) {
  const browser = spawn(edge, ['--headless=new', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
  try {
    let port, target;
    for (let i = 0; i < 100 && !target; i++) {
      await sleep(200);
      const file = path.join(profile, 'DevToolsActivePort');
      if (!port && existsSync(file)) port = readFileSync(file, 'utf8').split('\n')[0].trim();
      if (port) { try { target = (await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()).find(t => t.type === 'page'); } catch { /* not up yet */ } }
    }
    if (!target) throw new Error('No DevTools target from Edge');
    const ws = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
    let id = 0;
    const waiting = new Map();
    ws.onmessage = e => { const m = JSON.parse(e.data); if (m.id && waiting.has(m.id)) { waiting.get(m.id)(m); waiting.delete(m.id); } };
    const send = (method, params = {}) => new Promise(resolve => { const n = ++id; waiting.set(n, resolve); ws.send(JSON.stringify({ id: n, method, params })); });

    await send('Emulation.setDeviceMetricsOverride', { width: 440, height: 860, deviceScaleFactor: 1.5, mobile: false });
    await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'dark' }] });
    await send('Page.enable');
    await send('Runtime.enable');
    await send('Page.navigate', { url });
    let ready = false;
    for (let i = 0; i < 150 && !ready; i++) {
      await sleep(100);
      ready = (await send('Runtime.evaluate', { expression: 'document.title' })).result?.result?.value === 'ready';
    }
    if (!ready) throw new Error('The scenario did not finish: ' + url);
    await sleep(500);
    const shot = await send('Page.captureScreenshot', { format: 'png' });
    writeFileSync(out, Buffer.from(shot.result.data, 'base64'));
    ws.close();
  } finally {
    // Edge keeps the profile open until all its processes have gone.
    const exited = new Promise(resolve => browser.once('exit', resolve));
    browser.kill();
    await Promise.race([exited, sleep(5000)]);
  }
}

for (const s of scenarios) {
  const html = path.join(work, s.name + '.html');
  writeFileSync(html, page(pages[s.language], s.messages));
  const out = path.join(repo, s.out);
  mkdirSync(path.dirname(out), { recursive: true });
  const profile = path.join(work, 'profile-' + s.name);
  await capture(pathToFileURL(html).href, out, profile);
  try { rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }); } catch { /* capture-pane.ps1 removes the work folder */ }
  console.log('saved', s.out);
}
