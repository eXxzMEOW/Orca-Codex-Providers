import { randomUUID } from 'node:crypto';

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

function publicLabel(value) {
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
    return { id, name, detail, blocked, active: id === active, endpoint: url?.base, auth: p.settings?.auth?.mode };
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

// The UI needs neither the auth source, the full URL, nor Codex-specific settings.
export function menuState(state) {
  return { editable: state.editable, rows: state.rows.map(({id, name, detail, active, blocked}) =>
    ({id, name, detail, active, blocked})) };
}

export function statusItem(state, failed = false) {
  const p = state?.current;
  const warn = failed || !p || p.blocked;
  const label = p ? limit(p.name, 24) : 'Codex';
  const tooltip = failed ? 'Не удалось обновить список Codex. Нажмите, чтобы повторить.' :
    !p ? 'Выберите провайдера Codex для новых чатов' :
    p.blocked ? 'Проверьте адрес провайдера в настройках Codex' :
    'Провайдер Codex для новых чатов · ' + p.name + (state.editable ? '\nВыбрать или добавить провайдера' : '\nВыбор заблокирован в Codex');
  return { id: 'provider', text: label + '  ▾', tooltip, icon: warn ? 'warning' : 'plug', tone: warn ? 'warning' : 'accent' };
}

export const listProviders = async call => selection(await call('modelProvider/list'));

export async function selectProvider(call, target, displayed) {
  const before = await listProviders(call);
  const row = before.rows.find(p => p.id === target);
  if (!row || row.blocked || (displayed && (row.endpoint !== displayed.endpoint || row.name !== displayed.name))) throw Error('changed');
  if (row.active) return before;
  if (!before.editable) throw Error('locked');
  await call('modelProvider/default/set', {providerId: row.id});
  const after = await listProviders(call);
  if (after.active !== row.id || !after.current || after.current.blocked || after.current.endpoint !== row.endpoint) throw Error('verification');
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
    stored = await storeKey(id, input.sealed);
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
