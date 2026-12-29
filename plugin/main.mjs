// Local only. Uses Codex's settings API, without reading keys, dialogs, projects or chat history.
import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {homedir} from 'node:os';
import {join} from 'node:path';
import {watchFile, unwatchFile} from 'node:fs';

const home = join(homedir(), '.codex');
const config = join(home, 'config.toml');
const exe = join(process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local'),
    'Microsoft', 'WinGet', 'Packages', 'OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe',
    'codex-x86_64-pc-windows-msvc.exe');
const choices = ['primary', 'router'];
const label = {primary: 'Codex · Основной', router: 'AgentRouter'};

export function selection(result) {
    const data = result?.data || [];
    const main = data.filter(x => x.id !== 'openai' && x.id !== 'agentrouter');
    const router = data.find(x => x.id === 'agentrouter');
    // Never guess if the provider set changes. The URL has to match the requested service.
    if (main.length !== 1 || router?.baseUrl !== 'https://agentrouter.org/v1' || !main[0].id) throw Error('providers');
    const ids = {primary: main[0].id, router: 'agentrouter'};
    const active = choices.find(k => ids[k] === result.defaultProviderId);
    if (!active) throw Error('default');
    return {active, ids, editable: result.canChangeDefault === true};
}

export async function selectProvider(call, target) {
    const before = selection(await call('modelProvider/list'));
    if (target === undefined || target === before.active) return before.active;
    if (!before.editable || !choices.includes(target)) throw Error('selection');
    await call('modelProvider/default/set', {providerId: before.ids[target]});
    const after = selection(await call('modelProvider/list'));
    if (after.active !== target || after.ids[target] !== before.ids[target]) throw Error('verification');
    return after.active;
}

async function codex(target) {
    const env = {CODEX_HOME: home, RUST_LOG: 'off'};
    for (const k of ['USERPROFILE','USERNAME','LOCALAPPDATA','APPDATA','TEMP','TMP','PATH','PATHEXT',
        'SYSTEMROOT','WINDIR','COMSPEC','SYSTEMDRIVE','PROGRAMDATA','PROGRAMFILES','PROGRAMFILES(X86)',
        'PROCESSOR_ARCHITECTURE','HOMEDRIVE','HOMEPATH','OS','NUMBER_OF_PROCESSORS']) {
        if (process.env[k]) env[k] = process.env[k];
    }
    const child = spawn(exe,['app-server','--disable','plugins','--listen','stdio://'],{
        cwd:home, env, shell:false, windowsHide:true, stdio:['pipe','pipe','ignore']
    });
    const lines = createInterface({input:child.stdout});
    let waiting, id = 0, closed = false;
    const stop = () => { closed = true; waiting?.reject(Error('Codex')); waiting = undefined; };
    child.on('error',stop); child.once('exit',stop); child.stdin.on('error',stop);
    child.stdout.on('error',stop); lines.on('error',stop);
    const timer = setTimeout(() => { stop(); child.kill(); }, 12000);
    lines.on('line', line => {
        let reply;
        try {reply = JSON.parse(line);} catch {return;}
        if (!waiting || reply.id !== id || reply.method) return;
        const p = waiting; waiting = undefined;
        if (reply.error) p.reject(Error('Codex')); else p.resolve(reply.result);
    });
    const send = data => child.stdin.write(JSON.stringify(data) + '\n');
    const call = (method,params={}) => new Promise((resolve,reject) => {
        if (closed || waiting) return reject(Error('Codex'));
        waiting = {resolve,reject}; send({id:++id,method,params});
    });
    try {
        await call('initialize',{clientInfo:{name:'orca_codex_providers',version:'1.0.0'},capabilities:{experimentalApi:true}});
        send({method:'initialized',params:{}});
        return await selectProvider(call, target);
    } finally {
        clearTimeout(timer); child.stdin.end(); lines.close();
        if (!closed) {
            const cleanup = setTimeout(() => {if (!closed) child.kill();}, 2500);
            cleanup.unref(); child.once('exit', () => clearTimeout(cleanup));
        }
    }
}

let dispose;
export default async function activate(orca) {
    let work = Promise.resolve();
    let alive = true;
    async function show(active) {
        if (!alive) return;
        for (const id of choices) {
            const checked = id === active;
            const unknown = active === undefined;
            await orca.host.call('statusBar.update', {
                id, text:label[id], icon:unknown ? 'warning' : checked ? 'check' : 'plug',
                tone:unknown ? 'warning' : checked ? 'accent' : 'neutral',
                tooltip:unknown ? 'Не удалось проверить провайдера Codex. Нажмите для повторной проверки.' :
                    (checked ? 'Выбран для новых чатов' : 'Выбрать для новых чатов') + ' в Codex и Orca · ' + label[id]
            });
        }
    }
    function refresh(target) {
        work = work.then(async () => {
            if (!alive) return;
            try {
                const active = await codex(target);
                await show(active);
                return 'Новые чаты Codex · ' + label[active];
            } catch {
                await show(undefined).catch(() => {});
                return 'Не удалось проверить выбор. Проверьте провайдеров в настройках Codex.';
            }
        });
        return work;
    }
    orca.commands.register('use-primary', () => refresh('primary'));
    orca.commands.register('use-agentrouter', () => refresh('router'));
    const onConfigChanged = () => {void refresh();};
    watchFile(config, {persistent:false,interval:2500}, onConfigChanged);
    dispose = () => { alive = false; unwatchFile(config, onConfigChanged); };
    await refresh();
}
export function deactivate() {dispose?.();}
