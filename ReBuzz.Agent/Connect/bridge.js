// NeoBuzz Live's desktop extension (docs/specs/mcp-server.md §3.6): MCP on stdio for the desktop AI app, passed on to the
// running NeoBuzz Live over Streamable HTTP on 127.0.0.1. The port and the token are read from NeoBuzz Live's settings
// for every request, so neither is kept here and a new one needs no new setup. While NeoBuzz Live is closed, the lists
// come from the copies packed beside this file and a call says to open it. Plain Node, no packages.
'use strict';
const fs = require('fs');
const http = require('http');
const path = require('path');
const readline = require('readline');

const config = JSON.parse(fs.readFileSync(path.join(__dirname, 'config.json'), 'utf8'));
const offline = JSON.parse(fs.readFileSync(path.join(__dirname, 'offline.json'), 'utf8'));

let initParams = null;      // what the client sent, to start a session in NeoBuzz Live whenever it is there
let session = null;         // the promise of the current session's id
let servedOffline = false;  // a list came from the packed copy: say so once the app answers

const write = message => process.stdout.write(JSON.stringify(message) + '\n');

class Closed extends Error {}

function settings() {
  let agent = {};
  try { agent = JSON.parse(fs.readFileSync(config.settings, 'utf8')).agent || {}; } catch (e) { /* not there yet */ }
  const port = Number(agent.port);
  if (!agent.token || !(port > 0 && port < 65536)) throw new Closed();
  return { port, token: agent.token };
}

/** One POST. Calls onMessage for every JSON-RPC message of the answer; resolves with the status and headers. */
function post(message, sessionId, onMessage) {
  return new Promise((resolve, reject) => {
    const { port, token } = settings();
    const body = Buffer.from(JSON.stringify(message));
    const headers = {
      'Content-Type': 'application/json',
      'Content-Length': body.length,
      'Accept': 'application/json, text/event-stream',
      'Authorization': 'Bearer ' + token,
    };
    if (sessionId) headers['Mcp-Session-Id'] = sessionId;
    // http.request has no time limit of its own: a long render may take minutes.
    const request = http.request({ host: '127.0.0.1', port, path: '/mcp', method: 'POST', headers, agent: false }, response => {
      const ok = response.statusCode === 200;
      const events = (response.headers['content-type'] || '').startsWith('text/event-stream');
      let text = '';
      response.setEncoding('utf8');
      response.on('data', chunk => {
        text += chunk;
        if (!ok || !events) return;
        let end;
        while ((end = text.indexOf('\n\n')) >= 0) {
          const data = text.slice(0, end).split('\n').filter(l => l.startsWith('data:')).map(l => l.slice(5).trim()).join('\n');
          text = text.slice(end + 2);
          if (data) onMessage(JSON.parse(data));
        }
      });
      response.on('error', reject);
      response.on('end', () => {
        try {
          if (ok && !events && text) onMessage(JSON.parse(text));
          resolve({ status: response.statusCode, headers: response.headers, text });
        } catch (e) { reject(e); }
      });
    });
    request.on('error', e => reject(e.code === 'ECONNREFUSED' ? new Closed() : e));
    request.end(body);
  });
}

async function openSession() {
  let answer = null;
  const params = initParams || { protocolVersion: offline.initialize.protocolVersion, capabilities: {}, clientInfo: { name: 'desktop-extension', version: config.version } };
  const r = await post({ jsonrpc: '2.0', id: 'initialize', method: 'initialize', params }, null, m => { answer = m; });
  if (r.status !== 200 || !answer || !answer.result) throw new Error(r.text || 'HTTP ' + r.status);
  const id = r.headers['mcp-session-id'];
  await post({ jsonrpc: '2.0', method: 'notifications/initialized' }, id, () => {});
  if (servedOffline) {
    servedOffline = false;
    write({ jsonrpc: '2.0', method: 'notifications/tools/list_changed' });
  }
  return { id, result: answer.result };
}

function currentSession() {
  if (!session) {
    const opening = openSession();
    session = opening;
    opening.catch(() => { if (session === opening) session = null; });
  }
  return session;
}

/**
 * Passes a message on. 404 (NeoBuzz Live was restarted) and 401 (a new token) mean that it wasn't carried out,
 * so it is sent once more in a new session; nothing else is ever sent twice.
 */
async function forward(message) {
  for (let attempt = 0; ; attempt++) {
    const used = currentSession();
    const { id } = await used;
    const r = await post(message, id, write);
    if (r.status === 200 || r.status === 202) return;
    if ((r.status === 404 || r.status === 401) && attempt === 0) {
      if (session === used) session = null;
      continue;
    }
    throw new Error(r.text || 'HTTP ' + r.status);
  }
}

/** The answer while NeoBuzz Live can't be reached. */
function closedAnswer(message) {
  switch (message.method) {
    case 'ping': return { result: {} };
    case 'logging/setLevel': return { result: {} };
    case 'tools/list': servedOffline = true; return { result: { tools: offline.tools } };
    case 'prompts/list': return { result: { prompts: offline.prompts } };
    case 'resources/list': return { result: { resources: [] } };
    case 'resources/templates/list': return { result: { resourceTemplates: [] } };
    case 'tools/call': return { result: { isError: true, content: [{ type: 'text', text: config.closed }] } };
    default: return { error: { code: -32000, message: config.closed } };
  }
}

async function handle(message) {
  const request = message.id !== undefined && message.id !== null && typeof message.method === 'string';
  try {
    if (message.method === 'initialize') {
      initParams = message.params || {};
      session = null;
      let result;
      try { result = (await currentSession()).result; } catch (e) {
        const known = offline.versions.includes(initParams.protocolVersion);
        result = { ...offline.initialize, protocolVersion: known ? initParams.protocolVersion : offline.initialize.protocolVersion };
      }
      result.capabilities = { ...result.capabilities, tools: { listChanged: true } };
      write({ jsonrpc: '2.0', id: message.id, result });
      return;
    }
    if (message.method === 'notifications/initialized') return;     // openSession sends its own
    await forward(message);
  } catch (e) {
    if (!request) return;
    if (e instanceof Closed) write({ jsonrpc: '2.0', id: message.id, ...closedAnswer(message) });
    else write({ jsonrpc: '2.0', id: message.id, error: { code: -32000, message: config.app + ' stopped answering: ' + e.message } });
  }
}

let pending = 0, ended = false;
const finish = () => { if (ended && pending === 0) process.exit(0); };
readline.createInterface({ input: process.stdin }).on('line', line => {
  if (!line.trim()) return;
  let message;
  try { message = JSON.parse(line); } catch (e) {
    write({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'Parse error' } });
    return;
  }
  pending++;
  handle(message).finally(() => { pending--; finish(); });
}).on('close', () => { ended = true; finish(); });
