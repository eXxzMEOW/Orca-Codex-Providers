import { createHash, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { createServer } from 'node:http';
import { win32 } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { listProviders } from './providers.mjs';

const uuid = id => typeof id === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id);
const folder = path => typeof path === 'string' && win32.normalize(path).replace(/^\\\\\?\\/, '').toLowerCase();

export function sameProvider(a, b) {
  return !!a && !!b && ['id','endpoint','name','type','auth','blocked'].every(key => a[key] === b[key]);
}

// Inspect the effective project configuration, including profile and managed
// restrictions. Keep only revision IDs, never a config layer or auth settings.
export async function chatRoute(call, cwd, displayed, previous, adopted = false) {
  const state = await listProviders(call);
  const target = state.rows.find(row => row.id === displayed?.id);
  if (!sameProvider(displayed, target) || target.blocked || !state.current) throw Error('changed');
  const {config, origins} = await call('config/read', {cwd});
  const {requirements} = await call('configRequirements/read');
  if (!config || !origins || requirements === undefined || config.experimental_thread_store_endpoint) throw Error('profile');
  const origin = origins.model_provider?.name;
  const pinned = (config.profile && config.profiles?.[config.profile]?.model_provider) ||
    ((origin?.profile || origin?.type === 'project') && config.model_provider);
  if ((pinned && pinned !== target.id) || (config.model_provider ?? 'openai') !== state.active) throw Error('profile');
  if ((!state.editable && !target.active) || requirements?.allowLocal === false ||
      (requirements?.modelProvider != null && requirements.modelProvider !== target.id) ||
      (requirements?.allowedModelProviders != null && (!Array.isArray(requirements.allowedModelProviders) ||
        !requirements.allowedModelProviders.includes(target.id)))) throw Error('locked');
  const provider = config.model_providers?.[target.id];
  if (target.type === 'customGateway' || provider?.base_url) {
    let endpoint;
    try { endpoint = new URL(provider?.base_url).href.replace(/\/+$/, ''); } catch { throw Error('changed'); }
    if (!target.endpoint || endpoint !== target.endpoint) throw Error('changed');
  }
  const revisions = JSON.stringify([...new Set(Object.values(origins).map(o => o.version))].sort());
  // On first adoption Orca records its own hooks and workspace trust. This
  // changes the entire file revision, even when the effective route is intact.
  const stamp = createHash('sha256').update(JSON.stringify([state.active, state.editable, config.profile,
    config.model, pinned, config.openai_base_url, provider, requirements])).digest('hex');
  if (previous && (previous.stamp !== stamp || !sameProvider(previous.target, target) ||
      (!adopted && previous.revisions !== revisions))) throw Error('changed');
  const canStart = requirements?.modelProvider == null && requirements?.allowedModelProviders == null &&
    !requirements?.hooks && !requirements?.featureRequirements?.hooks;
  return {stamp, revisions, target, canStart, rows:state.rows};
}

function checkThread(thread, cwd, provider) {
  if (!uuid(thread?.id) || thread.ephemeral !== false || !thread.modelProvider ||
      folder(thread.cwd) !== folder(cwd) || (provider && thread.modelProvider !== provider)) throw Error('thread');
  if (!['notLoaded','idle'].includes(thread.status?.type)) throw Error('chatBusy');
}

// No transcript is needed to bind the confirmation to the last completed turn.
export async function readHead(call, cwd, threadId, expected) {
  if (!uuid(threadId)) throw Error('thread');
  const {thread} = await call('thread/read', {threadId, includeTurns:false});
  checkThread(thread, cwd, expected?.provider);
  if (thread.id !== threadId) throw Error('thread');
  const page = await call('thread/turns/list', {threadId, limit:1, sortDirection:'desc', itemsView:'notLoaded'});
  const turn = page.data?.[0];
  if (turn?.status === 'inProgress') throw Error('chatBusy');
  if (!uuid(turn?.id) || turn.status !== 'completed' || turn.error || (expected && turn.id !== expected.turnId)) throw Error('thread');
  return {threadId, turnId:turn.id, provider:thread.modelProvider, parent:thread.forkedFromId, model:thread.model};
}

function emptyPage(page, turnId, status = 'completed') {
  const turn = page?.data?.[0];
  return !page?.nextCursor && page?.data?.length === 1 && turn?.id === turnId && turn.status === status &&
    !turn.error && turn.itemsView === 'full' && Array.isArray(turn.items) && turn.items.length === 0;
}

// Orca 1.4.326 cannot adopt an empty rollout. Complete exactly one empty
// turn on a one-use loopback endpoint. No registered provider receives it.
// Never inspect, store or forward its request body. The server has no tools.
async function emptyTurn(call, cwd, check, use) {
  const id = 'orca_blank_' + randomUUID().replaceAll('-', '');
  const path = '/' + randomUUID();
  let model, accepted = false;
  const server = createServer((request, response) => {
    request.resume();
    if (!model || accepted || request.method !== 'POST' || request.url !== path + '/responses' || request.headers.authorization) {
      response.writeHead(403).end();
      return;
    }
    accepted = true;
    const result = {id:'resp_' + randomUUID(), object:'response', model, output:[]};
    response.writeHead(200, {'Content-Type':'text/event-stream', 'Cache-Control':'no-store', Connection:'close'});
    for (const [type, status] of [['response.created','in_progress'],['response.completed','completed']]) {
      response.write('event: ' + type + '\ndata: ' + JSON.stringify({type, response:{...result,status}}) + '\n\n');
    }
    response.end();
  });
  let seedId;
  try {
    server.listen(0, '127.0.0.1');
    await once(server, 'listening');
    check();
    const local = {name:'Orca', base_url:'http://127.0.0.1:' + server.address().port + path, wire_api:'responses',
      supports_websockets:false, request_max_retries:0, stream_max_retries:0};
    const reply = await call('thread/start', {cwd, modelProvider:id, historyMode:'paginated', threadSource:'user',
      config:{['model_providers.' + id]:local, 'features.hooks':false, 'features.memories':false, 'features.shell_snapshot':false}});
    checkThread(reply.thread, cwd, id);
    if (reply.modelProvider !== id || reply.thread.historyMode !== 'paginated' || reply.thread.forkedFromId != null ||
        reply.thread.preview || reply.thread.turns?.length !== 0) throw Error('thread');
    seedId = reply.thread.id;
    model = reply.model;
    check();
    const {turn} = await call('turn/start', {threadId:seedId, input:[]});
    if (!uuid(turn?.id)) throw Error('thread');
    const end = Date.now() + 6000;
    let interruptedReads = 0;
    while (Date.now() < end) {
      await delay(80);
      const page = await call('thread/turns/list', {threadId:seedId, limit:2, itemsView:'full'});
      if (page.data?.length === 0 || page.data?.[0]?.status === 'inProgress') continue;
      // Codex 0.180.0 can briefly report this empty turn as interrupted even
      // before the local POST arrives. Poll the same turn without replaying it.
      // A completed turn still requires the one accepted loopback request.
      if (emptyPage(page, turn.id, 'interrupted') && interruptedReads++ < 3) continue;
      if (!accepted || !emptyPage(page, turn.id)) throw Error('thread');
      await call('thread/unsubscribe', {threadId:seedId});
      check();
      return await use({threadId:seedId, turnId:turn.id, provider:id});
    }
    throw Error('timeout');
  } finally {
    server.close();
    server.closeAllConnections();
    // Only the synthetic parent created here is ours to archive. The user's
    // source is never subscribed, interrupted, archived or resumed by us.
    if (seedId) await call('thread/archive', {threadId:seedId}).catch(() => { throw Error('archive'); });
  }
}

export async function verifyBranch(call, cwd, source, branch) {
  const saved = await readHead(call, cwd, branch.threadId, branch);
  if (saved.parent !== branch.parent || saved.threadId === source?.threadId) throw Error('thread');
  if (source) await readHead(call, cwd, source.threadId, source);
  else {
    const page = await call('thread/turns/list', {threadId:branch.threadId, limit:2, itemsView:'full'});
    if (!emptyPage(page, branch.turnId)) throw Error('thread');
  }
  return saved;
}

// lastTurnId prevents an unconfirmed later message from entering a continuation
// even when the source advances between the final check and the fork itself.
export async function forkChat(run, {cwd, route, source, check, recheck}) {
  check();
  const fork = async parent => {
    await recheck();
    return run(async call => {
      const current = await chatRoute(call, cwd, route.target, route);
      if (!source && !current.canStart) throw Error('locked');
      await readHead(call, cwd, parent.threadId, parent);
      check();
      const result = await call('thread/fork', {threadId:parent.threadId, lastTurnId:parent.turnId,
        cwd, modelProvider:route.target.id, excludeTurns:true, deferGoalContinuation:true, threadSource:'user'});
      const {thread} = result;
      if (!uuid(thread?.id) || thread.id === parent.threadId) throw Error('thread');
      try {
        checkThread(thread, cwd, route.target.id);
        if (result.modelProvider !== route.target.id || thread.forkedFromId !== parent.threadId) throw Error('thread');
        return {threadId:thread.id, parent:parent.threadId, turnId:parent.turnId, provider:route.target.id};
      } finally {
        await call('thread/unsubscribe', {threadId:thread.id});
      }
    });
  };
  const branch = source ? await fork(source) : await run(async call => {
    if (!(await chatRoute(call, cwd, route.target, route)).canStart) throw Error('locked');
    return emptyTurn(call, cwd, check, fork);
  });
  check();
  await run(async call => {
    await chatRoute(call, cwd, route.target, route);
    await verifyBranch(call, cwd, source, branch);
  });
  check();
  return branch;
}
