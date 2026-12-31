import {test,assert} from 'orca/testing';
import {randomUUID} from 'node:crypto';
import {captureChat,inspectChat,launchChat} from './chats.mjs';
import {createController} from './main.mjs';
import {desktopResources} from './runtime.mjs';
import {selection} from './providers.mjs';

function lab() {
  const cwd='C:/private-root/Project', key='repo::'+cwd, epoch='renderer:'+randomUUID();
  const sessionId=randomUUID(), threadId=randomUUID(), turnId=randomUUID(), groupId=randomUUID();
  const tabId='agent-session:'+sessionId;
  const list={defaultProviderId:'alpha',canChangeDefault:true,data:['alpha','beta'].map(id=>({id,name:id,
    baseUrl:'http://127.0.0.1:3456/private-'+id,settings:{type:'customGateway',auth:{mode:'none'}}}))};
  const target=selection(list).rows[1];
  const worktree={id:key,path:cwd,instanceId:randomUUID(),hostId:'local'};
  const view={activeWorkspace:{hostId:'local',workspaceKey:key}};
  const main:any={kind:'main',live:true,windowKey:'main',focused:true,view,claims:[]};
  const windows:any[]=[main];
  const group:any={id:groupId,activeTabId:tabId,tabOrder:[tabId]};
  const agent=(id:string)=>({id:'agent-session:'+id,type:'agent-session',sessionId:id,agent:'codex',
    title:'private transcript',chatStatus:{state:'done'}});
  const tabs:any={worktree:key,publicationEpoch:epoch,activeGroupId:groupId,activeTabId:tabId,tabGroups:[group],tabs:[agent(sessionId)]};
  const history:any={sessionId,working:false,epoch:'source',fence:1,hasOlder:true,items:[{text:'private body'}],
    latestTurn:{turn:{turnId,state:'completed',outcome:'success'}},actionablePromptIds:[],queuedMessages:[]};
  const original={id:threadId,cwd,ephemeral:false,status:{type:'notLoaded'},modelProvider:'alpha',forkedFromId:null};
  const threads:any=new Map([[threadId,original]]);
  const calls:any[]=[], frames:any[]=[], statuses:any[]=[],commands:Record<string,Function>={};
  const fault:any={};
  let created='',forked='',seed='',server='';
  const host={
    envelope:(id:string,fields:any)=>({sessionId:id,forThread:fields.resumeFrom.providerSessionId}),
    async rpc(method:string,p:any={}) {
      calls.push({method,p});
      if(fault.block===method)throw Error('private host error');
      switch(method){
        case 'window.list':return {windows};
        case 'worktree.show':return {worktree};
        case 'session.tabs.list':return tabs;
        case 'agentSession.createSupport':
          if(p.resumeFrom)fault.onSupport?.();
          return {supported:!fault.unsupported};
        case 'agentSession.history':{
          const source=p.sessionId===sessionId;
          return {ok:true,page:source?history:{...history,sessionId:created,working:false},
            providerSession:{id:source?threadId:fault.wrongThread?threadId:forked}};
        }
        case 'agentSession.create':{
          if(fault.onCreate)await fault.onCreate();
          created=p.envelope.sessionId;
          if(p.resumeFrom.providerSessionId!==forked||p.envelope.forThread!==forked||p.tabPlacement.groupId!==groupId)throw Error('target');
          group.tabOrder.push('agent-session:'+created);tabs.tabs.push(agent(created));
          return {ok:true,value:{sessionId:created,tabId:'structured-agent-session-'+created}};
        }
        case 'session.tabs.activate':group.activeTabId=p.tabId;return tabs;
        case 'window.claim':{
          const split={id:randomUUID(),activeTabId:group.tabOrder.pop()};
          tabs.tabGroups.push({...split,tabOrder:[split.activeTabId]});
          main.focused=false;
          windows.push({kind:'tab',windowKey:'second',focused:true,live:true,view:{...view,split:{activeGroupId:split.id}},
            claims:[{kind:'group',hostId:'local',workspaceKey:key,groupId:split.id}]});
          return {ok:true,windowKey:'second'};
        }
        default:throw Error('unexpected host operation');
      }
    }
  };
  const run=(task:Function)=>task(async(method:string,p:any={})=>{
    calls.push({method,p});
    switch(method){
      case 'modelProvider/list':return list;
      case 'modelProvider/default/set':list.defaultProviderId=p.providerId;return {};
      case 'config/read':return {config:{profile:fault.profile,model_provider:list.defaultProviderId,
        model_providers:Object.fromEntries(list.data.map(r=>[r.id,{base_url:r.baseUrl}]))},origins:{}};
      case 'configRequirements/read':return {requirements:null};
      case 'thread/read':return {thread:threads.get(p.threadId)};
      case 'thread/turns/list':return {data:[{id:turnId,status:'completed',itemsView:p.itemsView,items:[]}]};
      case 'thread/start':{
        seed=randomUUID();server=p.config['model_providers.'+p.modelProvider].base_url;
        const thread={...original,id:seed,historyMode:'paginated',turns:[],modelProvider:p.modelProvider};
        threads.set(seed,thread);return {thread,modelProvider:p.modelProvider,model:'demo'};
      }
      case 'turn/start':{
        if(p.threadId!==seed||p.input.length!==0||new URL(server).hostname!=='127.0.0.1')throw Error('unexpected request');
        await (await fetch(server+'/responses',{method:'POST'})).text();return {turn:{id:turnId}};
      }
      case 'thread/fork':{
        if(fault.fork)throw Error(fault.fork);
        forked=randomUUID();
        const thread={...original,id:forked,modelProvider:p.modelProvider,forkedFromId:p.threadId};
        threads.set(forked,thread);return {thread,modelProvider:p.modelProvider};
      }
      case 'thread/archive':case 'thread/unsubscribe':return {};
      default:throw Error('unexpected Codex operation');
    }
  });
  let input:(x:any)=>void;
  const connect=async()=>{if(fault.connect)throw Error('private connection error');return host;};
  const worker=createController({host:{call:async(_:string,status:any)=>{statuses.push(status);}},commands:{register:(id:string,cmd:Function)=>{commands[id]=cmd;}}},
    {run,connect,file:null,launch:(listener:any)=>{
      fault.onLaunch?.();input=listener;
      return {send:(f:any)=>frames.push(f),close(){}};
    }});
  const emit=(op:string,args:any={})=>input({op,viewId:1,actionId:1,...args});
  const open=async()=>{
    await worker.start();commands['choose-provider']();await worker.idle();
    const beta=frames[0].rows.find((r:any)=>r.id==='beta');
    emit('chat-inspect',{id:beta.id,revision:beta.revision});await worker.idle();
    return frames.at(-1);
  };
  const consent=()=>{emit('chat-confirm');return frames.at(-1).challenge;};
  const count=(method:string)=>calls.filter(c=>c.method===method).length;
  return {host,connect,run,worker,commands,emit,open,consent,count,frames,statuses,calls,list,target,worktree,main,windows,group,tabs,history,fault,
    sessionId,threadId,turnId,created:()=>created,forked:()=>forked};
}

test('Capture the tab before starting WPF, and skip launch when the opening was cancelled',async()=>{
  const f=lab();let launches=0;
  f.fault.onLaunch=()=>{launches++;f.main.focused=false;};
  await f.worker.start();
  f.commands['choose-provider']();f.commands['choose-provider']();await f.worker.idle();
  assert.equal(launches,0);assert.equal(f.frames.length,0);
  f.commands['choose-provider']();await f.worker.idle();
  assert.equal(launches,1);assert.equal(f.frames[0].viewId,2);
  const target=f.frames[0].rows.find((row:any)=>row.id==='beta');
  f.emit('chat-inspect',{viewId:2,id:target.id,revision:target.revision});await f.worker.idle();
  assert.equal(f.frames.at(-1).info.canContinue,true);
  assert.equal(f.frames.at(-1).info.conversation,f.sessionId.slice(-8));
  f.worker.dispose();
});

test('A failed WPF launch stays visible through list refresh until the menu reopens',async()=>{
  const f=lab();let launches=0;
  f.fault.onLaunch=()=>{if(++launches===1)throw Error('private launch error');};
  await f.worker.start();
  f.commands['choose-provider']();await f.worker.idle();
  assert.equal(f.frames.length,0);assert.equal(f.statuses.at(-1).icon,'warning');
  await f.commands['refresh-providers']();
  assert.equal(f.statuses.at(-1).tooltip.includes('Не удалось открыть меню'),true);
  assert.equal(JSON.stringify(f.statuses).includes('private'),false);
  f.commands['choose-provider']();await f.worker.idle();
  assert.equal(launches,2);assert.equal(f.frames[0].op,'open');assert.equal(f.frames[0].viewId,2);
  assert.equal(f.statuses.at(-1).icon,'plug');
  assert.equal(f.count('modelProvider/default/set')+f.count('agentSession.create'),0);
  f.worker.dispose();
});

test('An unfocused window cannot donate history until a new focused opening and consent',async()=>{
  const f=lab();f.main.focused=false;
  const rejected=await f.open();
  assert.equal(rejected.info.canContinue,false);assert.equal(rejected.info.canStart,false);
  f.main.focused=true;
  f.emit('chat-confirm');f.emit('chat-run',{action:'continue'});await f.worker.idle();
  assert.equal(f.count('agentSession.history')+f.count('thread/fork')+f.count('agentSession.create'),0);
  f.emit('dismissed');f.commands['choose-provider']();await f.worker.idle();
  const row=f.frames[0].rows.find((r:any)=>r.id==='beta');
  const inspect=(actionId:number)=>f.emit('chat-inspect',{viewId:2,actionId,id:row.id,revision:row.revision});
  inspect(1);await f.worker.idle();assert.equal(f.frames.at(-1).info.canContinue,true);
  f.emit('chat-confirm',{viewId:2});const cancelled=f.frames.at(-1).challenge;
  f.emit('chat-cancel',{viewId:2});inspect(2);await f.worker.idle();
  f.emit('chat-confirm',{viewId:2,actionId:2});const fresh=f.frames.at(-1).challenge;
  assert.equal(!!cancelled && !!fresh && cancelled!==fresh,true);
  f.emit('chat-run',{viewId:2,action:'continue',challenge:cancelled});await f.worker.idle();
  assert.equal(f.count('thread/fork')+f.count('agentSession.create'),0);
  f.emit('chat-run',{viewId:2,actionId:2,action:'continue',challenge:fresh});await f.worker.idle();
  assert.equal(f.frames.at(-1).op,'chat-done');assert.equal(f.count('agentSession.create'),1);
  assert.equal(f.count('modelProvider/default/set'),0);f.worker.dispose();
});

test('Legacy commands select only their expected endpoints without launching chat actions',async()=>{
  const f=lab();
  const shortcuts=[['use-primary','xingchi','https://api.xingchiapi.com/v1'],
    ['use-agentrouter','agentrouter','https://agentrouter.org/v1']];
  for(const [,id,baseUrl] of shortcuts)f.list.data.push({...f.list.data[0],id,name:id,baseUrl});
  await f.worker.start();
  for(const [command,id] of shortcuts){
    const row=f.list.data.find(p=>p.id===id)!;
    const original=row.baseUrl, active=f.list.defaultProviderId;
    row.baseUrl+='/different';await f.commands[command]();
    assert.equal(f.list.defaultProviderId,active);
    row.baseUrl=original;await f.commands['refresh-providers']();await f.commands[command]();
    assert.equal(f.list.defaultProviderId,id);
  }
  assert.equal(f.count('modelProvider/default/set'),2);assert.equal(f.frames.length,0);
  assert.equal(f.count('window.list')+f.count('thread/fork')+f.count('agentSession.create'),0);
  f.worker.dispose();
});

test('History needs a fresh explicit confirmation and cancel or stale replies produce no writes',async()=>{
  for(const mode of ['skip','cancel','wrong','old-view','repeat-inspect']){
    const f=lab(), frame=await f.open();
    assert.equal(frame.op,'chat-info');assert.equal(frame.info.canContinue,true);
    assert.equal(frame.info.project,'Project');assert.equal(frame.info.source.startsWith('alpha'),true);
    const challenge=mode==='skip'?undefined:f.consent();
    if(mode==='cancel')f.emit('chat-cancel');
    if(mode==='old-view')f.commands['add-provider']();
    if(mode==='repeat-inspect')f.emit('chat-inspect',{actionId:2,id:'beta',revision:'stale'});
    f.emit('chat-run',{action:'continue',challenge:mode==='wrong'?'wrong':challenge});await f.worker.idle();
    assert.equal(f.count('thread/fork')+f.count('agentSession.create')+f.count('modelProvider/default/set'),0);
    assert.equal(/private|providerSession|config\.toml/.test(JSON.stringify(f.frames)),false);
    f.worker.dispose();
  }
});

test('One confirmation can create only one verified continuation and never changes the default',async()=>{
  const f=lab();await f.open();f.main.focused=false;
  const challenge=f.consent();
  for(let i=0;i<2;i++)f.emit('chat-run',{action:'continue',challenge});
  await f.worker.idle();
  assert.equal(f.frames.at(-1).op,'chat-done');
  for(const method of ['thread/fork','agentSession.create','session.tabs.activate'])assert.equal(f.count(method),1);
  assert.equal(f.count('modelProvider/default/set')+f.count('turn/start')+f.count('thread/archive'),0);
  assert.equal(f.list.defaultProviderId,'alpha');assert.equal(f.created()!==f.sessionId,true);
  const activation=f.calls.find(c=>c.method==='session.tabs.activate').p;
  assert.equal(activation.notifyClients,true);assert.equal(activation.tabId,'agent-session:'+f.created());
  assert.equal(f.calls.find(c=>c.method==='thread/fork').p.threadId,f.threadId);
  f.worker.dispose();
});

test('Bound window, tab, instance, publication, history and address are rechecked before forking',async()=>{
  for (const change of [
    (f:any)=>{f.windows.push({...f.main,windowKey:'other'});},
    (f:any)=>{f.worktree.instanceId=randomUUID();},(f:any)=>{f.tabs.publicationEpoch=randomUUID();},
    (f:any)=>{f.group.activeTabId='terminal';f.group.tabOrder.push('terminal');},
    (f:any)=>{f.history.working=true;},(f:any)=>{f.history.queuedMessages.push({});},
    (f:any)=>{f.history.backgroundTasks={state:'monitoring'};},(f:any)=>{f.history.actionablePromptIds.push('ask');},
    (f:any)=>{f.tabs.tabGroups.push({...f.group});},(f:any)=>{f.main.kind='unknown';},
    (f:any)=>{f.fault.profile='different';},(f:any)=>{f.history.epoch=undefined;},
    (f:any)=>{f.history.latestTurn.turn.outcome='failure';},
    (f:any)=>{f.history.latestTurn.turn.turnId=randomUUID();},(f:any)=>{f.history.fence++;},
    (f:any)=>{f.list.data[1].baseUrl+='/other';},(f:any)=>{f.fault.unsupported=true;}
  ]){
    const f=lab();await f.open();const challenge=f.consent();change(f);
    f.emit('chat-run',{action:'continue',challenge});await f.worker.idle();
    assert.equal(f.frames.at(-1).op,'chat-error');assert.equal(f.count('thread/fork')+f.count('agentSession.create'),0);
    f.worker.dispose();
  }
});

test('No host or no unique local owner leaves the existing default action available',async()=>{
  for(const kind of ['unavailable','remote','ambiguous','unsupported']){
    const f=lab();
    if(kind==='unavailable')f.fault.connect=true;
    if(kind==='remote')f.worktree.hostId='ssh:remote';
    if(kind==='ambiguous')f.main.focused=false;
    if(kind==='unsupported')f.fault.unsupported=true;
    const frame=await f.open();assert.equal(frame.info.canStart,false);assert.equal(frame.info.canContinue,false);
    f.emit('chat-run',{action:'default'});await f.worker.idle();
    assert.equal(f.list.defaultProviderId,'beta');assert.equal(f.count('modelProvider/default/set'),1);
    assert.equal(f.frames.at(-1).op,'chat-done');assert.equal(f.frames.at(-1).actionId,1);
    assert.equal(f.count('thread/start')+f.count('thread/fork'),0);
    f.worker.dispose();
  }
  const timed=await captureChat(()=>new Promise(()=>{}),10);
  assert.equal(timed.error,'host');
});

test('A focused window in a different project invalidates consent even with a matching group ID',async()=>{
  const f=lab(), workspaceKey='other::C:/private-root/Other';
  const other={kind:'tab',windowKey:'other',focused:false,live:true,
    view:{activeWorkspace:{hostId:'local',workspaceKey},split:{activeGroupId:f.group.id}},
    claims:[{kind:'group',hostId:'local',workspaceKey,groupId:f.group.id}]};
  f.windows.push(other);
  const frame=await f.open();
  assert.equal(frame.info.canContinue,true);assert.equal(frame.info.conversation,f.sessionId.slice(-8));
  const challenge=f.consent();f.main.focused=false;other.focused=true;
  f.emit('chat-run',{action:'continue',challenge});await f.worker.idle();
  assert.equal(f.frames.at(-1).op,'chat-error');
  assert.equal(f.count('thread/fork')+f.count('agentSession.create')+f.count('modelProvider/default/set'),0);
  f.worker.dispose();
});

test('A busy tab with lost focus needs a new opening and never offers stale history',async()=>{
  const f=lab();
  f.tabs.tabs[0].chatStatus.state='working'; // History still describes the previous success.
  f.main.focused=false;
  f.windows.push({...f.main,windowKey:'second',kind:'tab',view:{activeWorkspace:{hostId:'local',workspaceKey:'other'}}});
  const unbound=await f.open();
  assert.equal(unbound.info.canStart,false);assert.equal(unbound.info.canContinue,false);
  assert.equal(unbound.info.project,undefined);assert.equal(unbound.info.reason.includes('окно и вкладку'),true);
  const row=f.frames[0].rows.find((r:any)=>r.id==='beta');
  const inspect=async(viewId:number,actionId:number)=>{
    f.emit('chat-inspect',{viewId,actionId,id:row.id,revision:row.revision});await f.worker.idle();
    return f.frames.at(-1).info;
  };
  f.main.focused=true;
  assert.equal((await inspect(1,2)).canStart,false);
  f.emit('dismissed');f.commands['choose-provider']();await f.worker.idle();
  const busy=await inspect(2,1);
  assert.equal(busy.project,'Project');assert.equal(busy.canStart,true);assert.equal(busy.canContinue,false);
  assert.equal(busy.reason.includes('Дождитесь'),true);assert.equal(busy.source,undefined);
  f.emit('chat-confirm',{viewId:2});f.emit('chat-run',{viewId:2,action:'continue'});await f.worker.idle();
  assert.equal(f.count('agentSession.history')+f.count('thread/read')+f.count('thread/fork'),0);
  assert.equal(f.count('agentSession.create')+f.count('modelProvider/default/set'),0);
  f.worker.dispose();
});

test('A failed turn needs a later success and fresh inspection before sharing history',async()=>{
  const f=lab();f.history.latestTurn.turn={turnId:randomUUID(),state:'completed',outcome:'failure'};
  const failed=await f.open();
  assert.equal(failed.info.canContinue,false);assert.equal(failed.info.canStart,true);
  assert.equal(failed.info.source,undefined);assert.equal(f.count('thread/read'),0);
  f.history.latestTurn.turn={turnId:f.turnId,state:'completed',outcome:'success'};f.history.fence++;
  f.emit('chat-confirm');f.emit('chat-run',{action:'continue'});await f.worker.idle();
  assert.equal(f.count('thread/fork')+f.count('agentSession.create'),0);
  const beta=f.frames[0].rows.find((row:any)=>row.id==='beta');
  f.emit('chat-inspect',{actionId:2,id:beta.id,revision:beta.revision});await f.worker.idle();
  assert.equal(f.frames.at(-1).info.canContinue,true);
  f.emit('chat-confirm',{actionId:2});const challenge=f.frames.at(-1).challenge;
  f.emit('chat-run',{actionId:2,action:'continue',challenge});await f.worker.idle();
  assert.equal(f.frames.at(-1).op,'chat-done');assert.equal(f.count('thread/fork'),1);
  assert.equal(f.calls.find(c=>c.method==='thread/fork').p.lastTurnId,f.turnId);
  assert.equal(f.count('modelProvider/default/set'),0);f.worker.dispose();
});

test('A busy chat cannot be continued while a new tab or window is independent',async()=>{
  for(const action of ['tab','window']){
    const f=lab();f.history.working=true;
    const frame=await f.open();assert.equal(frame.info.canContinue,false);assert.equal(frame.info.canStart,true);
    f.emit('chat-run',{action});f.emit('chat-run',{action});await f.worker.idle();
    assert.equal(f.frames.at(-1).op,'chat-done');assert.equal(f.count('agentSession.create'),1);
    assert.equal(f.count('thread/archive'),1);assert.equal(f.count('thread/start'),1);
    assert.equal(f.calls.find(c=>c.method==='thread/fork').p.threadId!==f.threadId,true);
    assert.equal(f.count('session.tabs.activate'),action==='tab'?1:0);
    assert.equal(f.count('window.claim'),action==='window'?1:0);
    assert.equal(f.count('modelProvider/default/set'),0);
    if(action==='window'){
      const claim=f.calls.find(c=>c.method==='window.claim').p;
      assert.equal(claim.item.tabId,'structured-agent-session-'+f.created());
      assert.equal(claim.target,'new-window');
      const second=await captureChat(f.connect);
      assert.equal(second.sessionId,f.created());
      f.windows[1].focused=false;f.main.focused=true;f.tabs.activeGroupId=second.groupId;
      assert.equal((await captureChat(f.connect)).sessionId,f.sessionId);
    }
    f.worker.dispose();
  }
});

test('Refusals and ambiguous replies never replay a write or activate an unrelated tab',async()=>{
  for(const kind of ['timeout','agentSession.create','wrongThread','session.tabs.activate','window.claim']){
    const f=lab();const ctx=await captureChat(f.connect), snap=await inspectChat(f.run,ctx,f.target);
    if(kind==='timeout')f.fault.fork='timeout';else if(kind==='wrongThread')f.fault.wrongThread=true;else f.fault.block=kind;
    const reason=await launchChat(f.run,snap,kind==='window.claim'?'window':'continue',()=>{}).then(()=>'success',(e:any)=>e.message);
    assert.equal(reason,kind==='timeout'?'timeout':kind==='window.claim'?'window':kind==='session.tabs.activate'?'reveal':'create');
    assert.equal(f.count('agentSession.create'),kind==='timeout'?0:1);
    assert.equal(f.count('session.tabs.activate'),kind==='session.tabs.activate'?1:0);
    assert.equal(f.count('modelProvider/default/set'),0);
  }
});

test('Closing during adoption prevents activation and cannot close a replacement form',async()=>{
  const f=lab();await f.open();const challenge=f.consent();
  f.fault.onCreate=()=>{f.emit('dismissed');f.commands['add-provider']();};
  f.emit('chat-run',{action:'continue',challenge});await f.worker.idle();await f.worker.idle();
  assert.equal(f.count('agentSession.create'),1);assert.equal(f.count('session.tabs.activate'),0);
  assert.equal(f.frames.some(frame=>frame.op==='chat-done'||frame.op==='chat-error'),false);
  assert.equal(f.frames.find(frame=>frame.viewId===2).form,true);f.worker.dispose();
});

test('Use CLI modules only from the two supported desktop layouts',()=>{
  const base='C:\\Apps\\Orca';
  for (const path of ['\\Orca.exe','\\resources\\runtime\\bun-aot\\orca-runtime.exe']) {
    assert.equal(desktopResources(base+path),base+'\\resources');
  }
  for (const path of ['\\orca-runtime.exe','\\bin\\node.exe','\\other\\Orca.exe.bak']) {
    let refused=false;
    try { desktopResources(base+path); } catch { refused=true; }
    assert.equal(refused,true);
  }
});

test('Provider checks include the final host preflight and the adopted branch',async()=>{
  for (const stage of ['onSupport','onCreate']) {
    const f=lab();await f.open();
    f.fault[stage]=()=>{f.list.data[1].baseUrl+='/changed';};
    f.emit('chat-run',{action:'continue',challenge:f.consent()});await f.worker.idle();
    assert.equal(f.count('thread/fork'),1);assert.equal(f.count('agentSession.create'),stage==='onSupport'?0:1);
    assert.equal(f.count('session.tabs.activate')+f.count('modelProvider/default/set'),0);
    assert.equal(f.frames.at(-1).op,'chat-error');f.worker.dispose();
  }
});

test('A replaced or hidden menu cannot select a default or expose stale diagnostics',async()=>{
  for (const mode of ['changed','hidden','invalid']) {
    const f=lab();await f.open();
    if(mode==='changed')f.list.data[1].settings.auth.mode='different';
    if(mode==='invalid')f.emit('chat-inspect',{actionId:2,id:'beta',revision:'wrong'});
    f.emit('chat-run',{action:'default'});
    if(mode==='hidden')f.emit('dismissed');
    await f.worker.idle();assert.equal(f.count('modelProvider/default/set'),0);
    assert.equal(f.frames.some(frame=>frame.op==='chat-done'),false);
    assert.equal(JSON.stringify(f.frames).includes('private'),false);f.worker.dispose();
  }
});
