// Raw ACP probe: spawn a command, do initialize + session/new (+ optional prompt), print what happened as JSON.
// Usage: node acp-probe.mjs [--prompt "text"] [--auth methodId] [--timeout 60] [--cwd dir] [--no-auth-terminal] -- <command> [args...]
import { spawn } from 'node:child_process';
import { mkdtempSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const argv = process.argv.slice(2);
const sep = argv.indexOf('--');
const opts = sep >= 0 ? argv.slice(0, sep) : [];
const cmd = sep >= 0 ? argv.slice(sep + 1) : argv;
const get = (name, def) => { const i = opts.indexOf(name); return i >= 0 ? opts[i + 1] : def; };
const prompt = get('--prompt', null);
const timeoutMs = Number(get('--timeout', '60')) * 1000;
const cwd = get('--cwd', mkdtempSync(path.join(os.tmpdir(), 'acp-')));
const terminalAuth = !opts.includes('--no-auth-terminal');
const authMethod = get('--auth', null);

const started = Date.now();
const report = { cmd, cwd, steps: [], stderr: [], notifications: 0, updates: [] };
const step = (name, data) => report.steps.push({ name, ms: Date.now() - started, ...data });

let child;
const isWin = process.platform === 'win32';
try {
  child = isWin && /\.(cmd|bat)$/i.test(cmd[0])
    ? spawn(process.env.ComSpec || 'cmd.exe', ['/d', '/s', '/c', `"${cmd.map(a => /[ "]/.test(a) ? `"${a}"` : a).join(' ')}"`], { cwd, windowsVerbatimArguments: true, stdio: ['pipe', 'pipe', 'pipe'] })
    : spawn(cmd[0], cmd.slice(1), { cwd, stdio: ['pipe', 'pipe', 'pipe'] });
} catch (e) {
  step('spawn', { error: String(e) });
  console.log(JSON.stringify(report, null, 2));
  process.exit(2);
}
child.on('error', e => { step('spawn-error', { error: String(e) }); finish(2); });
child.on('exit', (code, sig) => { step('exit', { code, sig }); if (!done) finish(3); });
child.stderr.on('data', d => { for (const l of String(d).split(/\r?\n/)) if (l.trim()) report.stderr.push(l); if (report.stderr.length > 40) report.stderr.splice(0, report.stderr.length - 40); });

let nextId = 1;
const pending = new Map();
let buf = '';
child.stdout.on('data', d => {
  buf += d;
  let i;
  while ((i = buf.indexOf('\n')) >= 0) {
    const line = buf.slice(0, i).trim(); buf = buf.slice(i + 1);
    if (!line) continue;
    let msg; try { msg = JSON.parse(line); } catch { report.stderr.push('[non-json stdout] ' + line.slice(0, 200)); continue; }
    if (msg.id !== undefined && (msg.result !== undefined || msg.error !== undefined) && pending.has(msg.id)) {
      pending.get(msg.id)(msg); pending.delete(msg.id);
    } else if (msg.method && msg.id !== undefined) {
      // agent->client request
      if (msg.method === 'session/request_permission') {
        step('permission-request', { title: msg.params?.toolCall?.title, kind: msg.params?.toolCall?.kind, options: msg.params?.options?.map(o => o.kind) });
        send({ jsonrpc: '2.0', id: msg.id, result: { outcome: { outcome: 'cancelled' } } });
      } else {
        step('agent-request', { method: msg.method });
        send({ jsonrpc: '2.0', id: msg.id, error: { code: -32601, message: 'Method not found' } });
      }
    } else if (msg.method) {
      report.notifications++;
      const u = msg.params?.update;
      if (u && report.updates.length < 400) report.updates.push({ t: Date.now() - started, kind: u.sessionUpdate, text: u.content?.text?.slice(0, 200) });
    }
  }
});
function send(o) { try { child.stdin.write(JSON.stringify(o) + '\n'); } catch (e) { step('write-error', { error: String(e) }); } }
function rpc(method, params) {
  const id = nextId++;
  return new Promise(res => { pending.set(id, res); send({ jsonrpc: '2.0', id, method, params }); });
}
let done = false;
function finish(code) {
  if (done) return; done = true;
  report.totalMs = Date.now() - started;
  console.log(JSON.stringify(report, null, 2));
  try { if (isWin) spawn('taskkill', ['/PID', String(child.pid), '/T', '/F']); else child.kill('SIGKILL'); } catch {}
  setTimeout(() => process.exit(code), 200);
}
const timer = setTimeout(() => { step('timeout', { afterMs: timeoutMs }); finish(4); }, timeoutMs);

(async () => {
  const init = await rpc('initialize', {
    protocolVersion: 1,
    clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false, ...(terminalAuth ? { auth: { terminal: true } } : {}) },
    clientInfo: { name: 'NetIntelligentChat', title: 'NetIntelligentChat', version: 'probe' },
  });
  step('initialize', init.error ? { error: init.error } : {
    protocolVersion: init.result.protocolVersion, agentInfo: init.result.agentInfo,
    agentCapabilities: init.result.agentCapabilities, authMethods: init.result.authMethods });
  if (init.error) return finish(1);
  if (authMethod) {
    const au = await rpc('authenticate', { methodId: authMethod });
    step('authenticate', au.error ? { methodId: authMethod, error: au.error } : { methodId: authMethod, result: au.result });
  }
  const ns = await rpc('session/new', { cwd, mcpServers: [] });
  if (ns.error) { step('session/new', { error: ns.error }); return finish(1); }
  const r = ns.result;
  step('session/new', { sessionId: r.sessionId, models: r.models ? { current: r.models.currentModelId, available: r.models.availableModels?.map(m => m.modelId ?? m.id) } : null,
    modes: r.modes ? { current: r.modes.currentModeId, available: r.modes.availableModes?.map(m => m.id) } : null,
    configOptions: r.configOptions?.map(o => ({ id: o.id, category: o.category, current: o.currentValue })) });
  if (prompt) {
    const pr = await rpc('session/prompt', { sessionId: r.sessionId, prompt: [{ type: 'text', text: prompt }] });
    step('session/prompt', pr.error ? { error: pr.error } : { stopReason: pr.result?.stopReason });
    const text = report.updates.filter(u => u.kind === 'agent_message_chunk').map(u => u.text ?? '').join('');
    report.answerPreview = text.slice(0, 400);
    if (pr.error) return finish(1);
  }
  clearTimeout(timer);
  finish(0);
})();
