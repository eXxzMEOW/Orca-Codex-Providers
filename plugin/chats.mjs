import {randomUUID} from 'node:crypto';
import {win32} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {publicLabel, rowRevision} from './providers.mjs';
import {chatRoute, forkChat, readHead, verifyBranch} from './threads.mjs';

const errors = {
  host:'Эта Orca не подтвердила поддержку локальных чатов. Можно изменить общий выбор.',
  focus:'Не удалось подтвердить окно и вкладку. Вернитесь в нужный проект и откройте меню снова.',
  profile:'Для проекта действует другой профиль или маршрут Codex. Проверьте настройки.',
  locked:'Настройки Codex ограничивают выбор провайдера для чата.',
  changed:'Провайдер или профиль изменился. Откройте список заново.',
  chatBusy:'Дождитесь завершения запроса и фоновых задач в исходном чате.',
  noSource:'Откройте завершённый разговор Codex, чтобы продолжить с историей.',
  thread:'Codex не подтвердил маршрут или историю. Проверьте исходный чат.',
  archive:'Codex не подтвердил архивацию служебного потока. Проверьте список чатов.',
  timeout:'Время ожидания истекло. Перед повтором проверьте вкладки Orca.',
  create:'Orca не подтвердила открытие чата. Перед повтором проверьте вкладки.',
  route:'Чат создан, но маршрут не подтверждён. Проверьте настройки перед отправкой.',
  reveal:'Чат создан. Проверьте его вкладку в проекте Orca.',
  window:'Чат создан, но отдельное окно не подтверждено. Проверьте вкладки проекта.'
};
export function chatMessage(error) {
  return Object.hasOwn(errors,error?.message) ? errors[error.message] : 'Не удалось проверить чат. Проверьте Orca и Codex.';
}

const present = value => typeof value === 'string' && !!value.trim();
function unique(values) {
  if (values?.length !== 1) throw Error('focus');
  return values[0];
}
function owns(window, key, groupId) {
  return window.claims?.some(c => c.kind === 'group' && c.hostId === 'local' && c.workspaceKey === key && c.groupId === groupId);
}

// A split-off window has its own active group. The global activeGroupId can
// still belong to that window even after the user has returned to the main one.
function groupOf(windows, active, tabs) {
  const key = tabs.worktree;
  if (!['main','tab'].includes(active.kind) || !Array.isArray(tabs.tabGroups) ||
      new Set(tabs.tabGroups.map(g => g.id)).size !== tabs.tabGroups.length) throw Error('focus');
  const eligible = tabs.tabGroups.filter(group => {
    const owners = windows.filter(w => owns(w,key,group.id));
    return active.kind === 'tab' ? owners.length === 1 && owners[0] === active : !owners.length;
  });
  const split = active.view.split?.activeGroupId;
  const current = split || tabs.activeGroupId;
  const group = eligible.find(g => g.id === current) || (!split && unique(eligible));
  if (!group || !present(group.id) || !Array.isArray(group.tabOrder) ||
      (group.activeTabId ? !group.tabOrder.includes(group.activeTabId) : group.tabOrder.length) ||
      (group.activeTabId && tabs.tabGroups.some(g => g !== group && g.tabOrder.includes(group.activeTabId)))) throw Error('focus');
  return group;
}

// Only the first read needs actual Orca focus. WPF takes focus while the
// menu is open. Another focused Orca window always invalidates the binding.
async function position(host, before, allowCreated) {
  const {windows} = await host.rpc('window.list');
  const focused = windows.filter(w => w.focused);
  const window = before ? unique(windows.filter(w => w.windowKey === before.windowKey)) : unique(focused);
  const workspace = window.view?.activeWorkspace;
  const key = workspace?.workspaceKey;
  if (!window.live || !present(window.windowKey) || windows.some(w => w !== window && w.windowKey === window.windowKey) ||
      focused.some(w => w !== window) || workspace?.hostId !== 'local' ||
      !present(key) || (before && key !== before.key)) throw Error('focus');
  const worktree = 'id:' + key;
  const [{worktree:ws}, tabs] = await Promise.all([
    host.rpc('worktree.show',{worktree}), host.rpc('session.tabs.list',{worktree})
  ]);
  if (ws?.id !== key || ws.hostId !== 'local' || !present(ws.instanceId) || ws.isArchived ||
      !/^[a-z]:[\\/]/i.test(ws.path) || tabs.worktree !== key || !present(tabs.publicationEpoch)) throw Error('focus');
  const group = groupOf(windows,window,tabs);
  const tabId = group.activeTabId;
  const tab = tabs.tabs.find(t => t.id === tabId);
  if (tabId?.startsWith('agent-session:') && (tab?.type !== 'agent-session' || !present(tab.sessionId) ||
      tabId !== 'agent-session:' + tab.sessionId || tabs.tabs.filter(t => t.id === tabId).length !== 1)) throw Error('focus');
  const ctx = {host, windowKey:window.windowKey, key, worktree, instance:ws.instanceId, cwd:ws.path,
    epoch:tabs.publicationEpoch, groupId:group.id, tabId, sessionId:tab?.sessionId, agent:tab?.agent,
    project:publicLabel(win32.basename(ws.path)) || 'Локальный проект', state:tab?.chatStatus?.state};
  if (before) {
    if (['instance','cwd','epoch','groupId'].some(k => before[k] !== ctx[k]) ||
        ((!allowCreated || tabId !== allowCreated) && ['tabId','sessionId','agent'].some(k => before[k] !== ctx[k]))) throw Error('focus');
  }
  return ctx;
}

// Bound the time spent before showing the existing provider picker. A late
// read cannot attach itself to a later opening or authorize any operation.
export async function captureChat(connect, timeout = 1200) {
  let timer;
  try {
    return await Promise.race([Promise.resolve().then(connect).then(host => position(host)),
      new Promise((_, reject) => { timer = setTimeout(()=>reject(Error('host')),timeout); })]);
  } catch (error) { return {error:error?.message === 'focus' ? 'focus' : 'host'}; }
  finally { clearTimeout(timer); }
}

async function support(ctx, resumeFrom) {
  const reply = await ctx.host.rpc('agentSession.createSupport', {worktree:ctx.worktree,agent:'codex',...(resumeFrom && {resumeFrom})});
  if (reply?.supported !== true) throw Error('host');
}

async function history(host, sessionId) {
  const {ok,page,providerSession} = await host.rpc('agentSession.history', {sessionId,direction:'tail',limit:1});
  if (!ok || page?.sessionId !== sessionId || !present(page.epoch) || !Number.isSafeInteger(page.fence)) throw Error('thread');
  if (page.working !== false || page.actionablePromptIds?.length || page.queuedMessages?.length || page.nextQueuedMessageId ||
      page.backgroundTasks?.state === 'monitoring' || page.backgroundTasks?.tasks?.some(t => t.state === 'working')) throw Error('chatBusy');
  const last = page.latestTurn?.turn;
  if (!present(providerSession?.id) || last?.state !== 'completed' || last.outcome !== 'success' || !present(last.turnId)) throw Error('noSource');
  return {threadId:providerSession.id, turnId:last.turnId, epoch:page.epoch, fence:page.fence, hasHistory:page.hasOlder === true};
}

async function sourceOf(ctx, expected) {
  if (ctx.agent !== 'codex' || !ctx.sessionId) throw Error('noSource');
  if (['working','waiting','blocked'].includes(ctx.state)) throw Error('chatBusy');
  const current = await history(ctx.host,ctx.sessionId);
  if (expected && ['threadId','turnId','epoch','fence','hasHistory'].some(k => current[k] !== expected[k])) throw Error('thread');
  return current;
}

export async function inspectChat(run, bound, displayed) {
  if (bound.error) throw Error(bound.error);
  const ctx = await position(bound.host,bound);
  await support(ctx);
  const session = await sourceOf(ctx).catch(error => ({error}));
  return run(async call => {
    const route = await chatRoute(call,ctx.cwd,displayed);
    const info = {project:ctx.project, canStart:route.canStart, canContinue:false};
    let source;
    try {
      if (session.error) throw session.error;
      const head = await readHead(call,ctx.cwd,session.threadId);
      const provider = route.rows.find(row => row.id === head.provider);
      if (head.turnId !== session.turnId || !provider || provider.blocked) throw Error('thread');
      info.source = provider.name + ' · ' + provider.detail;
      info.conversation = publicLabel(ctx.sessionId.slice(-8));
      if (!session.hasHistory) throw Error('noSource');
      source = {...session,...head};
      info.canContinue = true;
    } catch (error) { info.reason = chatMessage(error); }
    if (!info.canStart) info.startReason = errors.locked;
    return {ctx,route,source,info};
  });
}

async function awaitPlacement(ctx, sessionId, windowKey, active) {
  const expires = Date.now() + 4500;
  const tabId = 'agent-session:' + sessionId;
  do {
    const [{windows}, tabs] = await Promise.all([
      ctx.host.rpc('window.list'), ctx.host.rpc('session.tabs.list',{worktree:ctx.worktree})
    ]);
    const window = windows.find(w => w.windowKey === windowKey && w.live && w.view?.activeWorkspace?.hostId === 'local' &&
      w.view.activeWorkspace.workspaceKey === ctx.key);
    const groups = tabs.tabGroups.filter(g => g.tabOrder.includes(tabId));
    const matches = tabs.tabs.filter(t => t.id === tabId || t.sessionId === sessionId);
    const tab = matches.length === 1 && matches[0];
    if (window && tabs.worktree === ctx.key && tabs.publicationEpoch === ctx.epoch && groups.length === 1 &&
        tab?.id === tabId && tab.sessionId === sessionId && tab.type === 'agent-session' && tab.agent === 'codex') {
      const group = groups[0];
      const here = windowKey === ctx.windowKey ? group.id === ctx.groupId : owns(window,ctx.key,group.id);
      if (here && (!active || (group.activeTabId === tabId && groupOf(windows,window,tabs).id === group.id))) return;
    }
    await delay(100);
  } while (Date.now() < expires);
  throw Error('timeout');
}

// The only writes to Orca are create and then activate OR claim the new tab.
// An ambiguous reply must never cause a second create or move the old tab.
export async function launchChat(run, snapshot, action, check) {
  const {ctx, route} = snapshot;
  const {host, cwd, worktree} = ctx;
  const source = action === 'continue' ? snapshot.source : undefined;
  if (action === 'continue' ? !source : !['tab','window'].includes(action) || !route.canStart) throw Error('changed');
  const recheck = async () => {
    check();
    const now = await position(host,ctx);
    if (source) await sourceOf(now,source);
    check();
  };
  await recheck();
  await support(ctx);
  const branch = await forkChat(run,{cwd,route,source,check,recheck});
  const sessionId = randomUUID();
  const fields = {worktree, agent:'codex', resumeFrom:{providerSessionId:branch.threadId}};
  await support(ctx,fields.resumeFrom);
  await run(call => chatRoute(call,cwd,route.target,route));
  await recheck();
  const envelope = host.envelope(sessionId,fields);
  let failure = 'create';
  try {
    const result = await host.rpc('agentSession.create',{envelope,...fields,tabPlacement:{groupId:ctx.groupId}});
    const guiId = 'structured-agent-session-' + sessionId;
    const tabId = 'agent-session:' + sessionId;
    if (result?.ok !== true || result.value?.sessionId !== sessionId || result.value.tabId !== guiId) throw Error('create');
    await awaitPlacement(ctx,sessionId,ctx.windowKey,false);
    const saved = await history(host,sessionId);
    if (saved.threadId !== branch.threadId || saved.turnId !== branch.turnId) throw Error('create');
    failure = 'route';
    await run(async call => {
      await chatRoute(call,cwd,route.target,route,true);
      await verifyBranch(call,cwd,source,branch);
    });
    failure = 'reveal';
    await position(host,ctx,tabId);
    if (source) await sourceOf(ctx,source);
    check();
    let key = ctx.windowKey;
    if (action === 'window') {
      failure = 'window';
      const claim = await host.rpc('window.claim', {item:{kind:'tab', hostId:'local', workspaceKey:ctx.key, tabId:guiId},
        target:'new-window', cause:'user', select:true});
      if (!claim?.ok || !present(claim.windowKey) || claim.windowKey === key) throw Error('window');
      key = claim.windowKey;
    } else {
      await host.rpc('session.tabs.activate',{worktree,tabId,notifyClients:true});
    }
    await awaitPlacement(ctx,sessionId,key,true);
    return {sessionId,threadId:branch.threadId,windowKey:key};
  } catch { throw Error(failure); }
}

// One menu opening owns the captured window. Each visit to the actions page
// gets a fresh selection, and only its explicit confirmation can carry history.
export function chatMenu({connect, run, viewId, active, send, row, enqueue, choose}) {
  const ready = captureChat(connect);
  let pending, last = 0;
  function receive(input) {
    const {actionId, op} = input;
    if (!active() || input.viewId !== viewId || !Number.isSafeInteger(actionId) || actionId <= 0) return;
    const reply = frame => {
      if (active() && pending?.actionId === actionId) send({...frame,viewId,actionId});
    };
    if (op === 'chat-inspect') {
      if (actionId <= last || pending?.running) return;
      last = actionId;
      const target = row(input.id);
      const item = pending = {actionId, target};
      if (!target || target.blocked || input.revision !== rowRevision(target)) {
        reply({op:'chat-error',message:errors.changed});
        pending = undefined;
        return;
      }
      enqueue(async () => {
        if (!active() || pending !== item) return;
        try {
          item.snapshot = await inspectChat(run, await ready, target);
          reply({op:'chat-info',info:item.snapshot.info});
        } catch (error) {
          const reason = chatMessage(error);
          reply({op:'chat-info',info:{canStart:false,canContinue:false,reason,startReason:reason}});
        }
      });
      return;
    }
    const item = pending;
    if (!item || item.actionId !== actionId || item.running) return;
    if (op === 'chat-cancel') { pending = undefined; return; }
    const {snapshot, target} = item;
    if (rowRevision(target) !== rowRevision(row(target.id))) {
      reply({op:'chat-error',message:errors.changed});
      pending = undefined;
      return;
    }
    if (op === 'chat-confirm' && snapshot?.source && !item.challenge) {
      item.challenge = randomUUID();
      reply({op:'chat-confirm',challenge:item.challenge,info:snapshot.info});
      return;
    }
    if (op !== 'chat-run') return;
    const {action} = input;
    if (action === 'default' && !item.challenge) {
      pending = undefined;
      choose(target,actionId);
      return;
    }
    const allowed = action === 'continue' ? snapshot?.source && item.challenge && input.challenge === item.challenge :
      !item.challenge && snapshot?.info.canStart && ['tab','window'].includes(action);
    if (!allowed) { reply({op:'chat-error',message:errors.changed}); pending = undefined; return; }
    item.running = true;
    const deadline = Date.now() + 35000;
    const check = () => {
      if (!active() || pending !== item) throw Error('focus');
      if (Date.now() > deadline) throw Error('timeout');
      if (rowRevision(target) !== rowRevision(row(target.id))) throw Error('changed');
    };
    enqueue(async () => {
      try {
        await launchChat(run,snapshot,action,check);
        reply({op:'chat-done'});
      } catch (error) { reply({op:'chat-error',message:chatMessage(error)}); }
      finally { pending = undefined; }
    });
  }
  return {ready,receive};
}
