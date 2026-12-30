import { createHash, randomUUID } from 'node:crypto';

// Only these two legacy shortcuts are tied to specific endpoints. Never infer
// Xingchiapi by excluding the other providers in the user's configuration.
const known = new Map([
  ['xingchi', ['Xingchiapi', 'https://api.xingchiapi.com/v1']],
  ['agentrouter', ['AgentRouter', 'https://agentrouter.org/v1']]
]);
const hidden = /[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/u;
const secretLike = /(?:\b(?:sk-|bearer\s+|sess-|api[_-]?key[=:])\S+|[\w+=/-]{42,})/i;
const normalized = s => s.normalize('NFKC').trim().replace(/\s+/g, ' ');
const keyOf = s => normalized(s).toLowerCase();
const limit = (s, n) => Array.from(s).length <= n ? s : Array.from(s).slice(0, n - 1).join('') + '…';

export function publicLabel(value) {
  if (typeof value !== 'string' || hidden.test(value) || secretLike.test(value) || /:\/\//.test(value)) return '';
  return limit(normalized(value), 100);
}

function address(value) {
  if (typeof value !== 'string' || !value || hidden.test(value)) return null;
  try {
    const url = new URL(value);
    if (url.username || url.password || url.search || url.hash || !['https:', 'http:'].includes(url.protocol)) return null;
    return { host: publicLabel(url.host), base: url.href.replace(/\/+$/, '') };
  } catch { return null; }
}

export function selection(result) {
  if (!Array.isArray(result?.data) || result.data.length === 0) throw Error('list');
  const active = result.defaultProviderId;
  const seen = new Set();
  const rows = result.data.map((p, index) => {
    const id = p?.id;
    if (typeof id !== 'string' || !id.trim() || hidden.test(id) || seen.has(id)) throw Error('list');
    seen.add(id);
    const legacy = known.get(id);
    const url = address(p.baseUrl);
    const blocked = !!legacy && url?.base !== legacy[1];
    const name = legacy?.[0] || (id === 'openai' ? 'OpenAI' : publicLabel(p.name) || publicLabel(id) || 'Провайдер ' + (index + 1));
    const detail = blocked ? 'Проверьте адрес в Codex' : url?.host || (id === 'openai' ? 'Встроенный провайдер' : 'Настройки Codex');
    return { id, name, detail, blocked, active: id === active, endpoint: url?.base, auth: p.settings?.auth?.mode, type: p.settings?.type };
  });
  const rank = p => p.active ? 0 : p.id === 'xingchi' ? 1 : p.id === 'agentrouter' ? 2 : 3;
  rows.sort((a,b) => rank(a) - rank(b) || a.name.localeCompare(b.name, 'ru', {numeric:true}));
  const duplicates = new Map();
  for (const p of rows) duplicates.set(keyOf(p.name), (duplicates.get(keyOf(p.name)) || 0) + 1);
  for (const p of rows) {
    if (duplicates.get(keyOf(p.name)) > 1) p.detail += ' · ' + (publicLabel(p.id) || String(rows.indexOf(p) + 1));
  }
  return { rows, active, current: rows.find(p => p.active), editable: result.canChangeDefault === true };
}

// Bind a click to the exact row, even if only a hidden path or auth mode changed.
export function rowRevision(row) {
  return row && createHash('sha256').update(JSON.stringify([row.id,row.name,row.detail,row.endpoint,row.type,row.auth,
    row.active,row.blocked])).digest('hex');
}

// The UI needs neither the auth source, the full URL, nor Codex-specific settings.
export function menuState(state) {
  return { editable: state.editable, rows: state.rows.map(row => {
    const {id,name,detail,active,blocked} = row;
    return {id,name,detail,active,blocked,revision:rowRevision(row)};
  }) };
}

export function statusItem(state, failed = false, models) {
  const p = state?.current;
  const warn = failed || !p || p.blocked;
  const label = p ? limit(p.name, 24) : 'Codex';
  const tooltip = failed ? 'Не удалось обновить список Codex. Нажмите, чтобы повторить.' :
    !p ? 'Выберите провайдера Codex для новых чатов' :
    p.blocked ? 'Проверьте адрес провайдера в настройках Codex' :
    'Провайдер Codex для новых чатов · ' + p.name + (state.editable ? '\nВыбрать или добавить провайдера' : '\nВыбор заблокирован в Codex');
  const notice = models?.unread && models.events.find(event => event.unread);
  const changes = notice ? 'Модели · ' + notice.provider + '\n' + notice.summary : '';
  const short = notice && (notice.provider === p?.name ? '' : notice.provider + ' ') + notice.summary;
  const preview = notice && models.unread === 1 && label.length + short.length <= 55 ? short : models?.unread;
  const badge = notice ? '  • ' + preview : '';
  const tip = (changes ? changes + '\n' + tooltip : tooltip).slice(0,255).replace(/[\ud800-\udbff]$/,'');
  return { id: 'provider', text: label + badge + '  ▾', tooltip: tip,
    icon: warn ? 'warning' : notice ? 'bell' : 'plug', tone: warn ? 'warning' : 'accent' };
}

export const listProviders = async call => selection(await call('modelProvider/list'));

export async function selectProvider(call, target, displayed, guard) {
  const before = await listProviders(call);
  const row = before.rows.find(p => p.id === target);
  if (!row || row.blocked || (displayed && ['id','endpoint','name','auth','type'].some(k => row[k] !== displayed[k]))) throw Error('changed');
  if (row.active) return before;
  if (!before.editable) throw Error('locked');
  if (guard && !guard()) throw Error('changed');
  await call('modelProvider/default/set', {providerId: row.id});
  const after = await listProviders(call);
  if (after.active !== row.id || !after.current || after.current.blocked ||
      ['endpoint','name','auth','type'].some(k => after.current[k] !== row[k])) throw Error('verification');
  return after;
}

export function validateInput(input, state) {
  if (typeof input?.name !== 'string' || hidden.test(input.name) || secretLike.test(input.name) || /:\/\//.test(input.name)) throw Error('name');
  const name = normalized(input.name);
  if (!name || name.length > 64 || !/[\p{L}\p{N}]/u.test(name)) throw Error('name');
  if (state.rows.some(p => keyOf(p.name) === keyOf(name))) throw Error('duplicate');
  const raw = typeof input.url === 'string' ? input.url.trim() : '';
  const url = address(raw);
  if (!url || !url.host || raw.length > 1024 || !/^https?:\/\//i.test(raw) || /[\s?#@\\]/.test(raw) || secretLike.test(raw.replace(/^https?:\/\//i, '').split('/').join(' '))) throw Error('url');
  const parsed = new URL(url.base);
  if (parsed.protocol !== 'https:' && !['localhost', '127.0.0.1', '[::1]'].includes(parsed.hostname)) throw Error('url');
  if (/\/(responses|chat\/completions)$/i.test(parsed.pathname)) throw Error('path');
  if (input.sealed && (typeof input.sealed !== 'string' || input.sealed.length > 32768 || !/^[A-Za-z0-9+/]+={0,2}$/.test(input.sealed))) throw Error('protection');
  return {name, base: url.base};
}

export async function addProvider(call, input, storeKey) {
  const before = await listProviders(call);
  const {name, base} = validateInput(input, before);
  // Allocate a fresh key instead of deriving a TOML path from user input. One
  // Codex write installs both the endpoint and its auth command, never the key.
  const id = 'orca_' + randomUUID().replaceAll('-', '');
  const value = { name, base_url: base, wire_api: 'responses', requires_openai_auth: false, supports_websockets: false };
  let stored;
  if (input.sealed) {
    stored = await storeKey(id, input.sealed, base);
    value.auth = { command: stored.command, args: [id], timeout_ms: 10000, refresh_interval_ms: 300000 };
  }
  try {
    const written = await call('config/value/write', {keyPath:'model_providers.' + id, value, mergeStrategy:'replace'});
    if (written?.status !== 'ok') throw Error('verification');
  } catch (error) {
    // A timeout can also mean that Codex committed the write but the reply was
    // lost. Never delete a credential which a committed entry could reference.
    if (stored && error.message === 'rejected') {
      const check = await listProviders(call).catch(() => null);
      if (check && !check.rows.some(p => p.id === id)) await stored.discard();
    }
    throw error;
  }
  const after = await listProviders(call);
  const added = after.rows.find(p => p.id === id);
  if (!added || added.name !== name || added.endpoint !== base || (stored && added.auth !== 'externallyConfigured')) throw Error('verification');
  if (input.select === true && after.editable) {
    try { return {state: await selectProvider(call, id, added), selected: true}; }
    catch { return {state: await listProviders(call), selectFailed: true}; }
  }
  return {state:after, selectFailed: input.select === true};
}

// A provider can be renamed or its id can be reused for another service.
// Compare catalogs only for the same id, endpoint and kind of source.
export function catalogKey(row) {
  const source = catalogSource(row) === 'codex' ? 'codex:' + (row.type || '') + '\n' : '';
  return createHash('sha256').update(row.id + '\n' + source + (row.endpoint || '')).digest('hex');
}

export function catalogSource(row) {
  if (row.blocked || (known.has(row.id) && row.endpoint !== known.get(row.id)[1])) return 'blocked';
  if (row.type === 'openai' || row.type === 'bedrock' || row.type === 'gcp' || (row.id === 'openai' && !row.endpoint)) return 'codex';
  if (!row.endpoint || row.endpoint.length > 1024 || /[?#@\\\s]/.test(row.endpoint)) return 'blocked';
  const url = address(row.endpoint);
  if (!url?.host || url.base !== row.endpoint) return 'blocked';
  if (url.base.startsWith('http:') && !['127.0.0.1', 'localhost', '[::1]'].includes(new URL(url.base).hostname)) return 'blocked';
  return 'http';
}

// modelProvider/list reports the auth mode, not a secret or a command to run.
// Native code independently verifies the ID, address and catalog binding.
function windowsKey(row) {
  return !row.blocked && known.has(row.id) && row.endpoint === known.get(row.id)[1] &&
    row.type === 'customGateway' && row.auth === 'externallyConfigured';
}

function canUseConnectionKey(row) {
  return windowsKey(row) || (!row.blocked && /^orca_[0-9a-f]{32}$/.test(row.id) && row.auth === 'externallyConfigured');
}

export function catalogRequest(row) {
  return {id:row.id, endpoint:row.endpoint, key:catalogKey(row), own:canUseConnectionKey(row)};
}

const validKey = key => typeof key === 'string' && /^[0-9a-f]{64}$/.test(key);
const validTime = value => Number.isSafeInteger(value) && value > 0 && value < 8640000000000000;
const validInterval = minutes => Number.isInteger(minutes) && minutes >= 1 && minutes <= 1440;
const modelErrors = new Map([
  ['blocked','Нет безопасного адреса для /models'], ['auth','Нужен ключ для /models'],
  ['providerAuth','Ключ подключения отклонён для /models'], ['separateAuth','Отдельный ключ отклонён для /models'],
  ['forbidden','Нет доступа к /models'], ['unsupported','Провайдер не поддерживает /models'],
  ['rate','Превышен лимит запросов'], ['timeout','Сервис не ответил вовремя'],
  ['format','Неполный или неверный список моделей'], ['empty','Пустой ответ, ждём подтверждения'],
  ['protection','Проверьте сохранённый ключ'], ['network','Не удалось получить модели'],
  ['redirect','Сервис перенаправляет запрос'], ['codex','Каталог Codex недоступен']
]);

// Store only short, displayable model identifiers. In particular, a provider's
// error text, headers, descriptions and received authorization never go to Orca.
export function catalogNames(items) {
  if (!Array.isArray(items) || items.length > 4096) throw Error('format');
  const names = new Set();
  for (const item of items) {
    if (typeof item !== 'string' || !item.trim() || item.length > 180 || hidden.test(item) || /(?:\b(?:sk-|bearer\s|sess-|gh[pousr]_|github_pat_)|[A-Za-z0-9]{48,})/i.test(item) ||
        !/^[\p{L}\p{N}._\-+@:/()\[\]★→ ~#]+$/u.test(item) || item.includes('://')) throw Error('format');
    names.add(item.trim());
  }
  return [...names].sort();
}

export async function codexCatalog(call, provider) {
  const seen = new Set(), result = [];
  let cursor;
  do {
    const page = await call('model/list', {modelProvider:provider, limit:100, includeHidden:false, ...(cursor ? {cursor} : {})});
    if (!Array.isArray(page?.data)) throw Error('format');
    for (const entry of page.data) {
      const name = entry?.id || entry?.model;
      if (typeof name !== 'string' || !name.trim()) throw Error('format');
      if (!entry.hidden) result.push(name + (entry.isDefault ? ' ★' : ''));
    }
    cursor = page.nextCursor;
    if (cursor != null && (!cursor || typeof cursor !== 'string' || seen.has(cursor) || seen.size >= 50)) throw Error('format');
    seen.add(cursor);
  } while (cursor);
  return catalogNames(result);
}

function diffCatalog(before, after) {
  const previous = new Set(before), current = new Set(after);
  const added = after.filter(name => !previous.has(name));
  const removed = before.filter(name => !current.has(name));
  if (!added.length && !removed.length) return null;
  return {added,removed};
}

function summary(change) {
  const format = (names, sign) => !names.length ? '' : sign + ' ' +
    limit(names.slice(0,3).join(', '),70) + (names.length > 3 ? ' и ещё ' + (names.length-3) : '');
  return [format(change.added,'+'),format(change.removed,'−')].filter(Boolean).join('   ');
}

// Bound both disk history and native frames even if thousands of long names
// change at once. Keep whole events, newest first, never a partial diff.
function recentChanges(events) {
  let bytes = 0;
  const recent = [];
  for (const event of events) {
    bytes += Buffer.byteLength(JSON.stringify(event));
    if (bytes > 6 * 1024 * 1024 || recent.length >= 30) break;
    recent.push(event);
  }
  return recent;
}

// A single worker owns the timer. The interactive command queue remains free
// even while a slow service waits for a network timeout.
export function createModelMonitor({list, probe, load, save, onChange, now = Date.now,
  schedule = setTimeout, cancel = clearTimeout}) {
  let enabled = true, minutes = 10, latest = [], snapshots = new Map(), events = [];
  let timer, due, active, abort, stopped = false, storageError = false, listError = false, checked = 0;
  let writing = Promise.resolve();
  const capture = () => ({version:1, enabled, minutes, checked, records:[...snapshots.values()], events});
  const persist = () => {
    const data = capture();
    writing = writing.then(async () => {
      try { await save(data); storageError = false; } catch { storageError = true; }
    });
    return writing;
  };
  function restore(raw) {
    if (raw?.version !== 1) return;
    enabled = raw.enabled !== false;
    minutes = validInterval(raw.minutes) ? raw.minutes : 10;
    if (validTime(raw.checked)) checked = raw.checked;
    for (const entry of Array.isArray(raw.records) ? raw.records : []) {
      if (!validKey(entry?.key) || !(validTime(entry.at) || (entry.at === 0 && modelErrors.has(entry.error)))) continue;
      try { snapshots.set(entry.key, {key:entry.key, at:entry.at, names:entry.at ? catalogNames(entry.names) : [],
        attempted:validTime(entry.attempted) ? entry.attempted : entry.at,
        source:entry.source === 'codex' ? 'codex' : 'http', error:modelErrors.has(entry.error) ? entry.error : null}); } catch { /* re-baseline malformed cache */ }
    }
    for (const entry of Array.isArray(raw.events) ? raw.events.slice(0,30) : []) {
      if (!validKey(entry?.key) || !validTime(entry.at)) continue;
      try { events.push({key:entry.key, at:entry.at, added:catalogNames(entry.added), removed:catalogNames(entry.removed), unread:entry.unread === true}); } catch { /* invalid history */ }
    }
    events = recentChanges(events);
  }
  function view() {
    const providers = new Map(latest.map(row=>[catalogKey(row),row]));
    const changes = events.filter(item=>providers.has(item.key)).map(item=>({
      at:item.at, provider:providers.get(item.key).name, summary:summary(item), unread:item.unread,
      added:item.added, removed:item.removed
    }));
    const rows = [...providers].map(([key,row])=>{
      const source = catalogSource(row);
      const entry = snapshots.get(key)?.source === source ? snapshots.get(key) : undefined;
      const error = source === 'blocked' ? 'blocked' : entry?.error;
      const automatic = windowsKey(row);
      return {key, name:row.name, detail:row.detail, source, windowsKey:automatic, at:entry?.at || 0,
        attempted:entry?.attempted || entry?.at || 0, names:entry?.names || [],
        error:automatic && error === 'auth' ? 'Ключ подключения не найден в Windows' : modelErrors.get(error) || ''};
    });
    return {enabled, minutes, checked, checking:!!active, rows, events:changes, unread:changes.filter(item=>item.unread).length,
      message:storageError ? 'Не удалось сохранить настройки или историю.' : listError ? 'Не удалось перечитать провайдеров Codex.' : ''};
  }
  const notify = () => { if (!stopped) onChange(view()); };
  function later(ms = minutes * 60000) {
    if (timer !== undefined) cancel(timer);
    timer = undefined;
    due = enabled ? now() + ms : undefined;
    if (!enabled || stopped || active) return;
    timer = schedule(() => { timer = undefined; void check(); }, ms);
    timer?.unref?.();
  }
  function observe(state) { if (state?.rows) latest = state.rows; }
  async function collect(signal, target) {
    const before = await list();
    if (signal.aborted) return;
    const results = new Map(), todo = before.rows.filter(row => !target || catalogKey(row) === target);
    const access = new Map(todo.map(row => [catalogKey(row),canUseConnectionKey(row)]));
    async function next() {
      while (!signal.aborted && todo.length) {
        const row = todo.shift(), key = catalogKey(row), source = catalogSource(row);
        try {
          if (source === 'blocked') throw Error('blocked');
          const names = catalogNames(await probe(row,source,signal));
          results.set(key,{key,source,names,at:now()});
        } catch (e) {
          results.set(key,{key,source,attempted:now(),error:modelErrors.has(e?.message) ? e.message : 'network'});
        }
      }
    }
    await Promise.all(Array.from({length:Math.min(3,todo.length)},next));
    if (signal.aborted) return;
    const current = await list();
    if (signal.aborted) return;
    observe(current);
    const valid = new Map(latest.map(row => [catalogKey(row),row]));
    events = events.filter(event => valid.has(event.key));
    for (const key of snapshots.keys()) if (!valid.has(key)) snapshots.delete(key);
    for (const [key,result] of results) {
      const row = valid.get(key);
      if (!row || catalogSource(row) !== result.source || canUseConnectionKey(row) !== access.get(key)) continue;
      const previous = snapshots.get(key);
      // A transient 200 with an empty array is common during a provider reload.
      if (previous?.names.length && !result.names?.length && !result.error && previous.error !== 'empty') result.error = 'empty';
      if (result.error) {
        snapshots.set(key,{...(previous || {key,source:result.source,at:0,names:[]}),attempted:result.attempted || result.at,error:result.error});
        continue;
      }
      if (previous?.at && previous.source === result.source) {
        const change = diffCatalog(previous.names,result.names);
        // Acknowledging an earlier frame must not clear a newer change, even
        // when several probes completed within the same millisecond.
        if (change) events = [{key, at:Math.max(result.at,(events[0]?.at || 0)+1), ...change, unread:true}, ...events].slice(0,30);
      }
      snapshots.set(key,result);
    }
    events = recentChanges(events);
    if (!target) checked = now();
    listError = false;
    await persist();
  }
  function check(target) {
    if (stopped || (target !== undefined && (!validKey(target) || !latest.some(row=>catalogKey(row) === target)))) return Promise.resolve();
    if (active) return active;
    if (timer !== undefined) cancel(timer);
    timer = undefined;
    if (!target) due = undefined;
    abort = new AbortController();
    active = collect(abort.signal,target).catch(() => { if (!abort.signal.aborted) listError = true; }).finally(() => {
      active = abort = undefined;
      later(due === undefined ? undefined : Math.max(0,due-now())); notify();
    });
    notify();
    return active;
  }
  async function configure(settings) {
    if (stopped || !validInterval(settings.minutes) || typeof settings.enabled !== 'boolean') return false;
    const resume = !enabled && settings.enabled;
    enabled = settings.enabled; minutes = settings.minutes;
    if (!enabled) abort?.abort();
    later(resume ? 10 : minutes * 60000);
    await persist(); notify();
    return !storageError;
  }
  async function read(through = Number.MAX_SAFE_INTEGER) {
    if (stopped || !Number.isSafeInteger(through) || !events.some(event => event.unread && event.at <= through)) return;
    const visible = new Set(latest.map(catalogKey));
    events = events.map(event => event.at <= through && visible.has(event.key) ? {...event,unread:false} : event);
    await persist(); notify();
  }
  return {view, observe, check, configure, read,
    async start(state) {
      try { restore(await load()); } catch { storageError = true; }
      observe(state); later(3500); notify();
    },
    dispose() { stopped = true; if (timer !== undefined) cancel(timer); abort?.abort(); }
  };
}
