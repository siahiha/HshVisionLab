import { spawn } from 'node:child_process'
import { access, mkdir, readFile, writeFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { randomUUID } from 'node:crypto'
import path from 'node:path'

const ui = fileURLToPath(new URL('../', import.meta.url)), workspace = path.dirname(ui.replace(/[\\/]$/, ''))
const reports = path.join(workspace, 'artifacts/reports')
const profile = path.join(workspace, '.codex-build/verify/test-data', randomUUID().replaceAll('-', ''))
await mkdir(profile, { recursive: true }); await mkdir(reports, { recursive: true })
let browserPath
for (const candidate of ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe']) {
  try { await access(candidate); browserPath = candidate; break } catch {}
}
if (!browserPath) throw new Error('Chromium is required for the browser checks.')
const server = spawn(process.execPath, ['node_modules/vite/bin/vite.js', '--host', '127.0.0.1', '--port', '5184', '--strictPort'], { cwd: ui, windowsHide: true, stdio: 'ignore' })
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--disable-extensions', '--disable-background-networking', '--no-first-run',
  '--no-default-browser-check', '--user-data-dir=' + profile, '--remote-debugging-port=0', 'about:blank'], { windowsHide: true, stdio: 'ignore' })
const pause = ms => new Promise(resolve => setTimeout(resolve, ms))
let socket, nextId = 0
const pending = new Map()
async function call(method, params = {}) {
  const id = ++nextId, promise = new Promise((resolve, reject) => {
    const deadline = setTimeout(() => { pending.delete(id); reject(new Error('Browser command timed out: ' + method)) }, method === 'Page.navigate' ? 15000 : 5000)
    pending.set(id, { resolve: value => { clearTimeout(deadline); resolve(value) }, reject: error => { clearTimeout(deadline); reject(error) } })
  })
  socket.send(JSON.stringify({ id, method, params })); return promise
}
const watchdog = setTimeout(() => { browser.kill(); server.kill() }, 30_000)
try {
  let port
  for (let i = 0; i < 100; i++) {
    try { port = Number((await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); await fetch('http://127.0.0.1:5184'); break } catch { await pause(100) }
  }
  if (!port) throw new Error('Browser test connection unavailable.')
  const pages = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json()
  socket = new WebSocket(pages.find(p => p.type === 'page').webSocketDebuggerUrl)
  await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }) })
  socket.addEventListener('message', event => {
    const response = JSON.parse(event.data), task = pending.get(response.id)
    if (task) { pending.delete(response.id); response.error ? task.reject(new Error(response.error.message)) : task.resolve(response.result) }
  })
  socket.addEventListener('close', () => { for (const task of pending.values()) task.reject(new Error('Test browser disconnected')); pending.clear() })
  await call('Emulation.setDeviceMetricsOverride', { width: 1280, height: 900, deviceScaleFactor: 1, mobile: false })
  await call('Page.navigate', { url: 'http://127.0.0.1:5184/tests/parking-discovery.html' })
  let result
  let capturedLive = false
  let capturedSupport = false
  let capturedDialog = false
  let capturedCamera = false
  for (let i = 0; i < 150; i++) {
    const value = await call('Runtime.evaluate', { expression: "document.querySelector('#result')?.textContent", returnByValue: true })
    result = value.result.value
    if (!capturedLive) {
      const stage = await call('Runtime.evaluate', { expression: 'document.documentElement.dataset.stage', returnByValue: true })
      if (stage.result.value === 'streaming') {
        capturedLive = true
        const shot = await call('Page.captureScreenshot', { format: 'png' })
        await writeFile(path.join(reports, 'parking-discovery-live.png'), Buffer.from(shot.data, 'base64'))
      }
    }
    if (!capturedSupport) {
      const stage = await call('Runtime.evaluate', { expression: 'document.documentElement.dataset.stage', returnByValue: true })
      if (stage.result.value === 'support-actions') {
        capturedSupport = true
        const shot = await call('Page.captureScreenshot', { format: 'png' })
        await writeFile(path.join(reports, 'parking-support-actions-fa.png'), Buffer.from(shot.data, 'base64'))
      }
    }
    if (!capturedDialog) {
      const stage = await call('Runtime.evaluate', { expression: 'document.documentElement.dataset.stage', returnByValue: true })
      if (stage.result.value === 'discovery-dialog') {
        capturedDialog = true
        const shot = await call('Page.captureScreenshot', { format: 'png' })
        await writeFile(path.join(reports, 'parking-discovery-dialog-fa.png'), Buffer.from(shot.data, 'base64'))
      }
    }
    if (!capturedCamera) {
      const stage = await call('Runtime.evaluate', { expression: 'document.documentElement.dataset.stage', returnByValue: true })
      if (stage.result.value === 'camera-actions') {
        capturedCamera = true
        const shot = await call('Page.captureScreenshot', { format: 'png' })
        await writeFile(path.join(reports, 'parking-camera-actions-fa.png'), Buffer.from(shot.data, 'base64'))
      }
    }
    if (result?.startsWith('PASS:') || result?.startsWith('FAIL:')) break
    await pause(100)
  }
  console.log(result || 'FAIL: browser checks did not finish')
  if (!capturedSupport) {
    const shot = await call('Page.captureScreenshot', { format: 'png' })
    await writeFile(path.join(reports, 'parking-discovery-fa.png'), Buffer.from(shot.data, 'base64'))
  }
  if (!result?.startsWith('PASS:')) {
    const diagnostic = await call('Runtime.evaluate', { expression: 'document.body.innerText.slice(0,2000)', returnByValue: true })
    console.log(diagnostic.result.value); process.exitCode = 1
  }
} catch (error) {
  console.error(error.message); process.exitCode = 1
} finally {
  if (socket?.readyState === WebSocket.OPEN) {
    const closed = new Promise(resolve => {
      const deadline = setTimeout(resolve, 1000)
      socket.addEventListener('close', () => { clearTimeout(deadline); resolve() }, { once: true })
    })
    socket.send(JSON.stringify({ id: ++nextId, method: 'Browser.close' }))
    await closed
    if (socket.readyState === WebSocket.OPEN) socket.close()
  }
  clearTimeout(watchdog)
  async function stop(child) {
    if (!child.pid || child.exitCode !== null) return
    await new Promise(resolve => {
      const cleanup = spawn('taskkill.exe', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' })
      cleanup.once('close', resolve)
      cleanup.once('error', () => { child.kill(); resolve() })
    })
  }
  await stop(browser); await stop(server)
}
// Some Node WebSocket versions retain their close timer after the browser exits.
// All checks, file writes and owned process cleanup have finished at this point.
process.exit(process.exitCode ?? 0)
