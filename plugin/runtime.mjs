import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync } from 'node:fs';
import { mkdir, readFile, unlink, writeFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join, dirname } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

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
    await call('initialize', {clientInfo:{name:'orca_codex_providers',version:'2.1.0'},capabilities:{experimentalApi:true}});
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
export async function storeKey(id, sealed, dir = vault) {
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
    await writeFile(path, bytes, {flag:'wx',mode:0o600});
    return { command, discard: () => unlink(path).catch(() => {}) };
  } catch { throw Error('protection'); }
  finally { bytes.fill(0); }
}
