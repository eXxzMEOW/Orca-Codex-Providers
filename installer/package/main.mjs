import { spawn } from 'node:child_process';
import { watchFile, unwatchFile } from 'node:fs';
import { dirname } from 'node:path';
import { createInterface } from 'node:readline';
import { addProvider, createModelMonitor, listProviders, menuState, selectProvider, statusItem } from './providers.mjs';
import { config, environment, menuExe, modelStorage, probeModels, storeKey, withCodex } from './runtime.mjs';

const problems = new Map([
  ['name', 'Укажите название до 64 символов без адреса или ключа.'],
  ['duplicate', 'Такое название уже есть. Укажите другое.'],
  ['url', 'Нужен HTTPS-адрес без пароля, параметров и фрагмента. HTTP доступен на localhost.'],
  ['path', 'Укажите базовый URL без /responses и /chat/completions.'],
  ['protection', 'Не удалось защитить ключ в Windows. Проверьте доступ к папке профиля.'],
  ['locked', 'Codex запрещает менять провайдера по умолчанию.'],
  ['changed', 'Провайдер изменился. Обновите список и проверьте адрес.'],
  ['verification', 'Codex не подтвердил изменение. Обновите список.'],
  ['rejected', 'Codex отклонил изменение. Проверьте настройки и повторите.'],
  ['missing', 'Не найден Codex CLI. Проверьте установку Codex.'],
  ['timeout', 'Codex не ответил вовремя. Обновите список.'],
  ['menu', 'Не удалось открыть меню. Проверьте установку плагина Codex.']
]);
const describe = error => problems.get(error?.message) || 'Не удалось получить список Codex. Повторите обновление.';
const inputErrors = new Set(['name','duplicate','url','path','protection']);

function startMenu(onInput, onExit) {
  const child = spawn(menuExe, [], { cwd:dirname(menuExe), env:environment(), shell:false,
    windowsHide:false, stdio:['pipe','pipe','ignore'] });
  const lines = createInterface({input:child.stdout});
  let ended = false;
  function finish(failed) {
    if (ended) return;
    ended = true;
    lines.close();
    child.stdin.end();
    onExit(failed);
  }
  for (const stream of [child, child.stdin, child.stdout, lines]) stream.on('error', () => finish(true));
  child.once('close', code => finish(code !== 0));
  lines.on('line', line => {
    if (ended || line.length > 40000) return;
    let message;
    try { message = JSON.parse(line); } catch { return; }
    if (message && typeof message.op === 'string') onInput(message);
  });
  return {
    send(frame) {
      if (!ended && child.stdin.writable) child.stdin.write(JSON.stringify(frame) + '\n');
    },
    close() { if (!ended) child.stdin.end(); }
  };
}

export function createController(orca, { run = withCodex, save = storeKey, launch = startMenu, file = config, models } = {}) {
  let state, menu, debounce, watch, ignoreStatusUntil = 0, visible = false, alive = true;
  let queue = Promise.resolve(), viewId = 0, listFailed = false, detail;
  // Keep all names in the worker. Only the open catalog needs its full list.
  function menuMonitor(view = monitor?.view()) {
    if (!view) return;
    return { ...view, rows:view.rows.map(({names,...row}) =>
      ({...row, count:names.length, names:row.key === detail ? names : undefined})) };
  }
  const publish = async (failed = false) => {
    if (!alive) return;
    listFailed = failed;
    await orca.host.call('statusBar.update', statusItem(state, failed, monitor?.view())).catch(() => {});
  };
  const monitor = models && createModelMonitor({ ...models, list:()=>run(listProviders), onChange:view => {
    if (!alive) return;
    if (menu && visible) menu.send({op:'monitor',monitor:menuMonitor(view)});
    void publish(listFailed);
  }});
  function request(op = 'list', input, recipient = menu) {
    const displayed = op === 'choose' ? state?.rows.find(p => p.id === input.id) : undefined;
    const origin = viewId;
    const sameView = () => menu === recipient && origin === viewId;
    const task = async () => {
      if (!alive) return;
      try {
        let result;
        if (op === 'add') result = await run(call => addProvider(call, input, save));
        else if (op === 'choose') result = { state:await run(call => selectProvider(call, input.id, displayed)), selected:true };
        else result = { state:await run(listProviders) };
        if (!alive) return;
        state = result.state;
        monitor?.observe(state);
        const response = result.selected ? 'done' : op === 'add' ? 'added' : op === 'refresh' ? 'refreshed' : 'list';
        const message = result.selectFailed ? 'Провайдер добавлен. Выберите его в списке.' :
          op === 'add' ? 'Провайдер добавлен' : op === 'refresh' ? 'Список обновлён' : '';
        if (menu && visible) menu.send({ ...menuState(state), monitor:menuMonitor(), op: sameView() ? response : 'list', message: sameView() ? message : '' });
        await publish();
        return op === 'choose' ? 'Новые чаты Codex · ' + state.current.name : 'Провайдеры Codex · ' + state.rows.length;
      } catch (error) {
        const message = describe(error);
        const badInput = inputErrors.has(error?.message);
        if (alive && menu && visible && sameView()) menu.send({op:'error', message, code:badInput ? error.message : ''});
        if (alive && !badInput) {
          if (op === 'choose' || op === 'add') {
            try {
              state = await run(listProviders);
              monitor?.observe(state);
              if (menu && visible) menu.send({op:'list', monitor:menuMonitor(), ...menuState(state)});
              await publish();
              return message;
            } catch { /* last known list remains available for retry */ }
          }
          await publish(true);
        }
        return message;
      }
    };
    queue = queue.then(task, task);
    return queue;
  }
  function open(form = false) {
    if (!alive) return;
    // A click on the status bar can deactivate WPF before Orca delivers the
    // command for that same click. An ordinary dismissal must allow an immediate retry.
    const sameClick = !form && Date.now() < ignoreStatusUntil;
    ignoreStatusUntil = 0;
    if (sameClick) return;
    try {
      if (!menu) {
        const instance = launch(input => {
          if (!alive || menu !== instance) return;
          if (input.op === 'dismissed') {
            if (input.viewId !== viewId) return;
            visible = false;
            ignoreStatusUntil = input.statusClick ? Date.now() + 200 : 0;
            return;
          }
          if (!visible) return;
          if (input.op === 'models-detail' && monitor) {
            detail = input.key;
            if (detail) instance.send({op:'monitor',monitor:menuMonitor()});
            return;
          }
          if (input.op === 'models-check') return monitor?.check(input.key);
          if (input.op === 'models-settings') return monitor?.configure(input);
          if (input.op === 'models-read' && Number.isSafeInteger(input.through)) return monitor?.read(input.through);
          if (input.op === 'choose' && !state?.rows.some(p => p.id === input.id)) {
            instance.send({op:'error',message:describe(Error('changed'))});
            void request();
            return;
          }
          if (['refresh','add','choose'].includes(input.op)) void request(input.op, input, instance);
        }, failed => {
          if (menu !== instance) return;
          menu = undefined;
          if (alive && failed && visible) {
            void orca.host.call('statusBar.update', {...statusItem(state,true),tooltip:describe(Error('menu'))}).catch(() => {});
          }
          visible = false;
        });
        menu = instance;
      }
      // Only the native window knows whether Orca is covering it.
      if (visible && !form) { menu.send({op:'toggle', viewId}); return; }
      visible = true;
      detail = undefined;
      viewId++;
      menu.send({op:'open', viewId, form, monitor:menuMonitor(), ...(state ? menuState(state) : {})});
      void request();
    } catch { return describe(Error('menu')); }
  }
  async function start() {
    orca.commands.register('choose-provider', () => open());
    orca.commands.register('add-provider', () => open(true));
    orca.commands.register('refresh-providers', () => request('refresh'));
    orca.commands.register('use-primary', () => request('choose',{id:'xingchi'}));
    orca.commands.register('use-agentrouter', () => request('choose',{id:'agentrouter'}));
    if (file) {
      watch = () => {
        clearTimeout(debounce);
        debounce = setTimeout(() => { void request(); }, 220);
      };
      watchFile(file,{persistent:false,interval:1250},watch);
    }
    await request();
    if (alive) await monitor?.start(state);
  }
  return {start, idle:() => queue, dispose() {
    alive = false;
    monitor?.dispose();
    if (watch) unwatchFile(file, watch);
    clearTimeout(debounce);
    menu?.close();
    menu = undefined;
  }};
}

let controller;
export default async function activate(orca) {
  controller?.dispose();
  controller = createController(orca, {models:{...modelStorage(),probe:probeModels}});
  await controller.start();
}
export function deactivate() { controller?.dispose(); }
