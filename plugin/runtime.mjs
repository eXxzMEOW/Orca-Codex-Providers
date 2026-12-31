import { spawn } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { existsSync } from 'node:fs';
import { mkdir, readFile, rename, stat, unlink, writeFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join, dirname } from 'node:path';
import { createInterface } from 'node:readline';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { catalogKey, catalogRequest, codexCatalog } from './providers.mjs';

const local = process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local');
const bin = join(dirname(fileURLToPath(import.meta.url)), 'native');
export const home = join(homedir(), '.codex');
export const config = join(home, 'config.toml');
export const menuExe = join(bin, 'ProviderMenu.exe');
const authExe = join(bin, 'ProviderAuth.exe');
const vault = join(local, 'Codex-AgentRouter', 'Providers');

function executable() {
  const winget = join(local, 'Microsoft', 'WinGet');
  const pkg = join(winget, 'Packages', 'OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe');
  const arch = process.arch === 'arm64' ? 'aarch64' : 'x86_64';
  const file = [join(pkg, 'codex-' + arch + '-pc-windows-msvc.exe'), join(winget,'Links','codex.exe'),
    join(homedir(), '.local', 'bin', 'codex.exe')].find(path => existsSync(path));
  if (!file) throw Error('missing');
  return file;
}

// Do not inherit API tokens, routing overrides or the active agent session.
export function environment() {
  const env = {};
  for (const k of ['USERPROFILE','USERNAME','LOCALAPPDATA','APPDATA','TEMP','TMP','PATH','PATHEXT',
    'SYSTEMROOT','WINDIR','COMSPEC','SYSTEMDRIVE','PROGRAMDATA','PROGRAMFILES','PROGRAMFILES(X86)',
    'PROCESSOR_ARCHITECTURE','HOMEDRIVE','HOMEPATH','OS','NUMBER_OF_PROCESSORS']) {
    if (process.env[k]) env[k] = process.env[k];
  }
  return env;
}

export async function withCodex(task, dir = home) {
  const processEnv = {...environment(), CODEX_HOME: dir, RUST_LOG: 'off'};
  const child = spawn(executable(), ['app-server','--disable','plugins','--listen','stdio://'], {
    cwd:dir, env:processEnv, shell:false, windowsHide:true, stdio:['pipe','pipe','ignore']
  });
  const lines = createInterface({input:child.stdout});
  let waiting, id = 0, closed = false;
  function stop(reason = 'codex') {
    closed = true;
    waiting?.reject(Error(reason));
    waiting = undefined;
  }
  for (const stream of [child, child.stdin, child.stdout, lines]) stream.on('error', () => stop());
  child.once('exit', () => stop());
  const timer = setTimeout(() => { stop('timeout'); child.kill(); }, 15000);
  lines.on('line', line => {
    let reply;
    try { reply = JSON.parse(line); } catch { return; }
    if (!waiting || reply.id !== id || reply.method) return;
    const p = waiting;
    waiting = undefined;
    if (reply.error) p.reject(Error('rejected'));
    else p.resolve(reply.result);
  });
  const send = data => child.stdin.write(JSON.stringify(data) + '\n');
  const call = (method,params = {}) => new Promise((resolve,reject) => {
    if (closed || waiting) return reject(Error('codex'));
    waiting = {resolve,reject};
    send({id:++id,method,params});
  });
  try {
    await call('initialize', {clientInfo:{name:'orca_codex_providers',version:'2.5.0'},capabilities:{experimentalApi:true}});
    send({method:'initialized',params:{}});
    return await task(call);
  } finally {
    clearTimeout(timer);
    child.stdin.end();
    lines.close();
    if (child.exitCode === null && !child.killed) {
      const cleanup = setTimeout(() => child.kill(), 2500);
      cleanup.unref();
      child.once('exit', () => clearTimeout(cleanup));
    }
  }
}

const digest = data => createHash('sha256').update(data).digest('hex');

// Codex's auth command must outlive the installed plugin's versioned directory.
// The password box encrypts under CurrentUser before a message leaves the GUI.
export async function storeKey(id, sealed, endpoint, dir = vault) {
  if (!/^orca_[0-9a-f]{32}$/.test(id)) throw Error('protection');
  const bytes = Buffer.from(sealed, 'base64');
  const dpapi = Buffer.from('01000000d08c9ddf0115d1118c7a00c04fc297eb', 'hex');
  if (bytes.length < 64 || bytes.length > 24576 || !bytes.subarray(0, dpapi.length).equals(dpapi)) throw Error('protection');
  try {
    await mkdir(dir, {recursive:true});
    const helper = await readFile(authExe);
    const command = join(dir, 'ProviderAuth-' + digest(helper).slice(0,16) + '.exe');
    try { await writeFile(command, helper, {flag:'wx',mode:0o700}); }
    catch (err) { if (err.code !== 'EEXIST') throw err; }
    if (!(await readFile(command)).equals(helper)) throw Error('helper');
    const path = join(dir, id + '.dpapi');
    const binding = join(dir,id + '.models');
    await writeFile(path, bytes, {flag:'wx',mode:0o600});
    try {
      // Only a key originally saved for this exact provider and base URL may
      // be used for an authenticated catalog query. Never migrate old secrets.
      if (endpoint) await writeFile(binding,catalogKey({id,endpoint}),{flag:'wx',mode:0o600});
    } catch (error) { await unlink(path).catch(()=>{}); throw error; }
    return { command, discard: () => Promise.all([path,binding].map(file=>unlink(file).catch(()=>{}))) };
  } catch { throw Error('protection'); }
  finally { bytes.fill(0); }
}

// Put user settings outside the versioned plugin. The Orca profile path ends
// before plugins/<id>/<hash>, so an upgrade keeps its own history and timer.
const profile = dirname(dirname(dirname(dirname(bin))));

// Desktop workers can run under Electron or the packaged Orca runtime.
// Never search PATH, the project or an environment override for CLI modules.
export function desktopResources(executable) {
  if (/\\resources\\runtime\\bun-aot\\orca-runtime\.exe$/i.test(executable)) return dirname(dirname(dirname(executable)));
  if (/\\Orca\.exe$/i.test(executable)) return join(dirname(executable), 'resources');
  throw Error('host');
}

// Use the CLI shipped with the running desktop. It owns local authentication,
// request envelopes and the preflight fence against a different runtime.
export async function connectOrca() {
  const root = dirname(bin);
  const installed = join(profile, 'plugins', 'local.codex-providers');
  if (process.platform !== 'win32' || (process.env.ORCA_USER_DATA_PATH && join(process.env.ORCA_USER_DATA_PATH) !== profile) ||
      (process.env.CODEX_HOME && join(process.env.CODEX_HOME) !== home) ||
      dirname(root) !== installed || !/^[0-9a-f]{64}$/.test(root.slice(installed.length + 1))) throw Error('host');
  const require = createRequire(import.meta.url);
  const out = join(desktopResources(process.execPath), 'app.asar.unpacked', 'out');
  const {RuntimeClient} = require(join(out,'cli/runtime/client.js'));
  const {structuredAgentSessionCreateFingerprint:fingerprint, createStructuredAgentSessionOperationId:operationId} =
    require(join(out,'shared/agent-session/lifecycle/operations/structured-agent-session-mutation.js'));
  const client = new RuntimeClient(profile, 5000, null, null);
  const status = await client.getCliStatus();
  const {target, app, runtime} = status.result;
  const id = status._meta?.runtimeId;
  if (!status.ok || client.isRemote || target.kind !== 'local' || !app.running || app.pid !== process.ppid ||
      !id || runtime.runtimeId !== id || runtime.state !== 'ready' || typeof fingerprint !== 'function' ||
      typeof operationId !== 'function' || !['agent-session.structured.resume-history.v1',
        'agentSession.create.tab-placement.v1','session-tabs.authoritative-inventory.v1'].every(c => runtime.capabilities?.includes(c))) throw Error('host');
  return {
    async rpc(method, params = {}) {
      const timeoutMs = method === 'agentSession.create' ? 15000 : 4500;
      const reply = await client.call(method, params, {preflightRuntimeId:id, timeoutMs});
      if (!reply.ok || reply._meta?.runtimeId !== id) throw Error('host');
      return reply.result;
    },
    envelope(sessionId, fields) {
      return {sessionId, clientOperationId:operationId(randomUUID), expectedRuntimeFence:null,
        payloadFingerprint:fingerprint({sessionId,...fields})};
    }
  };
}

const profileFile = digest(profile.toLowerCase() + '\n' + home.toLowerCase()) + '.json';
const cache = join(local,'Codex-AgentRouter','Monitors',profileFile);
export function layoutStorage(path = join(local,'Codex-AgentRouter','Menus',profileFile)) {
  return jsonStorage(path,1024);
}
export function modelStorage(path = cache) {
  return jsonStorage(path,16 * 1024 * 1024);
}
function jsonStorage(path,limit) {
  return {
    async load() {
      try {
        if ((await stat(path)).size > limit) throw Error('storage');
        return JSON.parse(await readFile(path,'utf8'));
      } catch (error) { if (error.code !== 'ENOENT') throw error; }
    },
    async save(data) {
      const text = JSON.stringify(data);
      if (Buffer.byteLength(text) > limit) throw Error('storage');
      await mkdir(dirname(path),{recursive:true});
      const tmp = path + '.' + randomUUID() + '.tmp';
      try {
        await writeFile(tmp,text,{flag:'wx',mode:0o600});
        await rename(tmp,path);
      } finally { await unlink(tmp).catch(()=>{}); }
    }
  };
}

// A catalog helper has no operation for returning credentials. It accepts only
// a single provider via stdin and returns filtered model names or an error code.
export function probeModels(row, source, signal, options = {}) {
  if (source === 'codex') return (options.run || withCodex)(call => codexCatalog(call,row.id));
  if (source !== 'http' || row.blocked) return Promise.reject(Error('blocked'));
  return new Promise((resolve,reject) => {
    if (signal.aborted) return reject(Error('cancelled'));
    const child = spawn(menuExe,['--models'],{cwd:bin,env:{...environment(),LOCALAPPDATA:options.local || local},
      shell:false,windowsHide:true,stdio:['pipe','pipe','ignore']});
    let done = false, size = 0;
    const chunks = [];
    const stop = () => finish('cancelled');
    const timer = setTimeout(()=>finish('timeout'),13000);
    signal.addEventListener('abort',stop,{once:true});
    function finish(error,names) {
      if (done) return;
      done = true;
      signal.removeEventListener('abort',stop);
      clearTimeout(timer);
      if (child.exitCode === null && !child.killed) child.kill();
      if (error) reject(Error(error)); else resolve(names);
    }
    for (const stream of [child,child.stdin,child.stdout]) stream.on('error',()=>finish('network'));
    child.stdout.on('data',chunk=>{
      size += chunk.length;
      if (size > 4*1024*1024) finish('format'); else chunks.push(chunk);
    });
    child.once('close',code=>{
      if (done) return;
      if (code !== 0) return finish('network');
      try {
        const result = JSON.parse(Buffer.concat(chunks).toString('utf8'));
        if (result.error) finish(result.error);
        else if (Array.isArray(result.names)) finish(null,result.names);
        else finish('format');
      } catch { finish('format'); }
    });
    child.stdin.end(JSON.stringify(catalogRequest(row)) + '\n');
  });
}
