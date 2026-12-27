// Start Vite on port 5183, then run: node tests/run-model-tooltip-browser.mjs
import { spawn } from 'node:child_process';
import { access, mkdir, readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { randomUUID } from 'node:crypto';
import path from 'node:path';

const candidates = ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'];
let browser;
for (const candidate of candidates) { try { await access(candidate); browser = candidate; break; } catch {} }
if (!browser) throw new Error('A Chromium browser is required for these checks.');
const workspace = fileURLToPath(new URL('../../', import.meta.url));
const profile = path.join(workspace, '.codex-build/verify/test-data', randomUUID().replaceAll('-', ''));
await mkdir(profile, { recursive: true });
const child = spawn(browser, ['--headless=new', '--disable-gpu', '--disable-extensions', '--disable-background-networking',
  '--no-first-run', '--no-default-browser-check', '--user-data-dir=' + profile, '--remote-debugging-port=0',
  'about:blank'], { windowsHide: true, stdio: 'ignore' });
const pause = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));
let socket, nextId = 0;
const calls = new Map();
async function call(method, params = {}) {
  const id = ++nextId;
  const response = new Promise((resolve, reject) => calls.set(id, { resolve, reject }));
  socket.send(JSON.stringify({ id, method, params }));
  return response;
}
const watchdog = setTimeout(() => child.kill(), 30_000);
try {
  let port;
  for (let attempt = 0; attempt < 100; attempt++) {
    try { port = Number((await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); break; } catch { await pause(100); }
  }
  if (!port) throw new Error('The isolated browser did not start its test connection.');
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const page = targets.find(target => target.type === 'page');
  socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }); });
  socket.addEventListener('message', event => {
    const message = JSON.parse(event.data), pendingCall = calls.get(message.id);
    if (pendingCall) { calls.delete(message.id); message.error ? pendingCall.reject(new Error(message.error.message)) : pendingCall.resolve(message.result); }
  });
  const navigation = await call('Page.navigate', { url: 'http://127.0.0.1:5183/tests/model-tooltip.html' });
  if (navigation.errorText) throw new Error('Test page navigation failed: ' + navigation.errorText);
  let result;
  for (let attempt = 0; attempt < 100; attempt++) {
    const response = await call('Runtime.evaluate', { expression: "document.querySelector('#result')?.textContent", returnByValue: true });
    result = response.result.value;
    if (result?.startsWith('PASS:') || result?.startsWith('FAIL:')) break;
    await pause(100);
  }
  console.log(result ?? 'FAIL: browser did not finish tooltip checks');
  if (!result) {
    const diagnostic = await call('Runtime.evaluate', { expression: 'JSON.stringify({title:document.title,body:document.body?.innerText.slice(0,600)})', returnByValue: true });
    console.log(diagnostic.result.value);
  }
  if (!result?.startsWith('PASS:')) process.exitCode = 1;
} finally {
  if (socket?.readyState === WebSocket.OPEN) { socket.send(JSON.stringify({ id: ++nextId, method: 'Browser.close' })); socket.close(); }
  clearTimeout(watchdog);
  child.kill();
}
