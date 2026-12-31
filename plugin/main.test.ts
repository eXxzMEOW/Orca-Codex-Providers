import {test, assert} from 'orca/testing';
import {createController} from './main.mjs';
import {selection, menuState, statusItem, listProviders, selectProvider, validateInput, addProvider} from './providers.mjs';
import {environment} from './runtime.mjs';

function fixture(current = 'xingchi') {
  return {
    defaultProviderId:current, canChangeDefault:true,
    data:[
      {id:'agentrouter',name:'AgentRouter OpenAI',baseUrl:'https://agentrouter.org/v1'},
      {id:'openai',name:'OpenAI',baseUrl:null},
      {id:'xingchi',name:'Custom',baseUrl:'https://api.xingchiapi.com/v1/'},
      {id:'another',name:'Локальный',baseUrl:'http://localhost:1234/v1'}
    ] as any[]
  };
}
function fake() {
  const data = fixture();
  const writes = [] as any[];
  async function call(method:string, params?:any) {
    if (method === 'modelProvider/list') return data;
    writes.push({method,params});
    if (method === 'modelProvider/default/set') {
      data.defaultProviderId = params.providerId;
      return {};
    }
    assert.equal(method,'config/value/write');
    const id = params.keyPath.split('.')[1];
    data.data.push({id,name:params.value.name,baseUrl:params.value.base_url,settings:{auth:{mode:params.value.auth ? 'externallyConfigured':'none'}}});
    return {status:'ok'};
  }
  return {call,data,writes};
}
async function fails(fn:()=>unknown, reason:string) {
  let observed = 'no error';
  try { await fn(); } catch (error:any) { observed=error.message; }
  assert.equal(observed,reason);
}

test('Lists all providers with stable labels and the active one first',async () => {
  const {call,writes} = fake();
  const state = await listProviders(call);
  assert.deepEqual(state.rows.map(p=>p.name), ['Xingchiapi','AgentRouter','Локальный','OpenAI']);
  assert.equal(statusItem(state).text,'Xingchiapi  ▾');
  assert.equal(statusItem(state).tone,'accent');
  assert.equal((await selectProvider(call,'xingchi')).active,'xingchi');
  assert.equal(writes.length,0);
});

test('Round trips via the Codex default API including the built-in and extra providers',async () => {
  const {call,writes} = fake();
  const ids=['agentrouter','openai','another','xingchi'];
  for (const id of ids) assert.equal((await selectProvider(call,id)).current.id,id);
  assert.deepEqual(writes,ids.map(providerId=>({method:'modelProvider/default/set',params:{providerId}})));
});

test('Never aliases an arbitrary new provider to Xingchiapi and handles missing default',async () => {
  const s=fixture('deleted');
  s.data=s.data.filter(p=>p.id==='another');
  const state=selection(s);
  assert.equal(state.rows[0].name,'Локальный');
  assert.equal(statusItem(state).tone,'warning');
  assert.equal(statusItem(undefined,true).tone,'warning');
  await fails(()=>selectProvider(async()=>s,'xingchi'),'changed');
});

test('Rejects malformed lists and ignores unsafe names, credentials and URL paths in UI',async () => {
  for (const data of [null,[],[{id:null}],[{id:'a'},{id:'a'}],[{id:'a\nb'}]]) await fails(()=>selection({data}),'list');
  const s=fixture();
  s.data.push({id:'extra',name:'https://example.invalid/hidden',baseUrl:'https://example.invalid/private?query=hidden',settings:{auth:{envKey:'hidden'}}});
  s.data.push({id:'b',name:'Second',baseUrl:'https://example.invalid/private'});
  s.data.push({id:'c',name:'Second',baseUrl:'https://example.invalid/hidden'});
  const frame=menuState(selection(s));
  const serialized=JSON.stringify(frame);
  assert.equal(/private|hidden|envKey|auth|endpoint/.test(serialized),false);
  assert.equal(new Set(frame.rows.filter(p=>p.name==='Second').map(p=>p.detail)).size,2);
});

test('Rejects unexpected legacy endpoints without blocking independent providers',async () => {
  const {call,writes,data} = fake();
  for (const id of ['agentrouter','xingchi']) {
    data.data.find(p=>p.id===id).baseUrl='https://invalid.example/v1';
    await fails(()=>selectProvider(call,id),'changed');
  }
  assert.equal(writes.length,0);
  assert.equal((await selectProvider(call,'another')).current.id,'another');
});

test('Rejects stale, unknown, immutable and unconfirmed choices',async () => {
  const {call,writes,data}=fake();
  const previous=selection(data).rows.find(p=>p.id==='another');
  data.data.find(p=>p.id==='another').baseUrl='https://changed.invalid';
  await fails(()=>selectProvider(call,'another',previous),'changed');
  await fails(()=>selectProvider(call,'missing'),'changed');
  data.canChangeDefault=false;
  await fails(()=>selectProvider(call,'agentrouter'),'locked');
  assert.equal(writes.length,0);
  data.canChangeDefault=true;
  await fails(()=>selectProvider(async()=>data,'openai'),'verification');
});

test('Checks duplicate names, URL boundaries, unsupported endpoints and key format',async () => {
  const s=selection(fixture());
  const input={name:'Proxy', url:'https://example.invalid/v1/'};
  for (const name of ['','  ','#','a\nb','a'.repeat(65),'https://example.invalid','sk-'+'hidden'])
    await fails(()=>validateInput({...input,name},s),'name');
  for (const name of [' XINGCHIAPI ','agentrouter','ЛОКАЛЬНЫЙ']) await fails(()=>validateInput({...input,name},s),'duplicate');
  for (const url of ['http://example.invalid','https://user:pass@example.invalid','https://example.invalid/?q=1','https://example.invalid#fragment',
      'file:///demo','http://127.0.0.1.example.invalid','https://exam ple.invalid','https://example.invalid/\\secret','not-a-url'])
    await fails(()=>validateInput({...input,url},s),'url');
  for (const url of ['https://example.invalid/v1/responses/','https://example.invalid/chat/completions'])
    await fails(()=>validateInput({...input,url},s),'path');
  for (const url of [input.url,'http://127.0.0.1:5555/v1','http://localhost','http://[::1]:8080/v1'])
    assert.equal(validateInput({...input,url},s).base,url.replace(/\/$/,''));
  await fails(()=>validateInput({...input,sealed:'not encrypted!'},s),'protection');
});

test('Writes one new custom provider only and leaves the default alone',async () => {
  const {call,writes}=fake();
  const res=await addProvider(call,{name:'  Локальный   2 ',url:'http://localhost:1234/v1/'},()=>{throw Error('unused');});
  assert.equal(res.state.current.id,'xingchi');
  assert.equal(writes.length,1);
  const p=writes[0].params;
  assert.equal(/^model_providers\.orca_[a-f0-9]{32}$/.test(p.keyPath),true);
  assert.equal(p.value.name,'Локальный 2');
  assert.equal(p.value.base_url,'http://localhost:1234/v1');
  assert.equal(p.value.wire_api,'responses');
  assert.equal(Object.hasOwn(p.value,'auth'),false);
});

test('Codex receives only a helper and random reference, optional selection follows verification',async () => {
  const {call,writes}=fake();
  const res=await addProvider(call,{name:'New',url:'https://example.invalid/v1',sealed:'QUJDRA==',select:true},async()=>({command:'test-helper'}));
  assert.equal(res.selected,true);
  assert.equal(res.state.current.name,'New');
  assert.equal(writes.length,2);
  assert.equal(JSON.stringify(writes).includes('QUJDRA=='),false);
  assert.deepEqual(writes[0].params.value.auth.args,[res.state.current.id]);
  assert.equal(writes[0].params.value.auth.command,'test-helper');
});

test('Cleans up a refused key write, keeps ambiguous writes and never silently selects a failed addition',async () => {
  const {call,writes}=fake();
  let discarded=0;
  const store=async()=>({command:'local',discard:async()=>{discarded++;}});
  for (const fault of ['rejected','timeout']) {
    const refuse=async(method:string)=>{if(method==='config/value/write')throw Error(fault);return call(method);};
    await fails(()=>addProvider(refuse,{name:'New',url:'https://example.invalid/v1',sealed:'QUJDRA==',select:true},store),fault);
  }
  assert.equal(discarded,1);
  assert.equal(writes.length,0);
  const denied=async(method:string,p:any)=>{if(method==='modelProvider/default/set')throw Error('locked');return call(method,p);};
  const result=await addProvider(denied,{name:'New',url:'https://example.invalid/v1',select:true},store);
  assert.equal(result.selectFailed,true);
  assert.equal(result.state.current.id,'xingchi');
  assert.equal(result.state.rows.length,5);
});

function harness(preferences?:any) {
  const fakeServer=fake();
  const commands:Record<string,Function>={};
  const frames:any[]=[], statuses:any[]=[];
  let event:(data:unknown)=>void;
  let launches=0, closed=0, offline=false;
  const worker=createController({commands:{register:(id:string,fn:Function)=>{commands[id]=fn;}},
    host:{call:async(method:string,p:any)=>{assert.equal(method,'statusBar.update');statuses.push(p);}}}, {
      run:async(task:Function)=>{if(offline)throw Error('details-hidden');return task(fakeServer.call);},
      preferences, file:null, launch:(input:any)=>{launches++;event=input;return {send:(p:any)=>frames.push(p),close:()=>{closed++;}};}
    });
  return {worker,commands,frames,statuses,fakeServer,event:(data:unknown)=>event(data),launches:()=>launches,closed:()=>closed,offline:(v:boolean)=>{offline=v;}};
}

test('Layout persists independently of providers and rejects invalid or stale changes',async () => {
  const saves:any[]=[];
  const preferences={load:async()=>saves.at(-1),save:async(data:any)=>{saves.push(data);}};
  const h=harness(preferences);
  await h.worker.start(); h.commands['choose-provider'](); await h.worker.idle();
  assert.equal(h.frames[0].layout,'expanded');
  const change={op:'layout',viewId:1,layoutId:1,layout:'compact'};
  h.event({...change,viewId:0}); h.event({...change,layout:'other'}); h.event(change);
  h.event({...change,layout:'expanded'}); h.event({...change,layout:'expanded',layoutId:2}); h.event({...change,layoutId:3});
  h.event({op:'dismissed',viewId:1}); h.commands['choose-provider']();
  assert.equal(h.frames.at(-1).layout,'compact');
  await h.worker.idle(); h.worker.dispose();
  assert.deepEqual(saves,[{layout:'compact'},{layout:'expanded'},{layout:'compact'}]);
  assert.equal(h.fakeServer.writes.length,0);
  const next=harness(preferences);
  await next.worker.start(); next.commands['choose-provider'](); await next.worker.idle();
  assert.equal(next.frames[0].layout,'compact'); next.worker.dispose();
});

test('Unreadable or old settings fall back; only the current failed save reports an error',async () => {
  for (const load of [async()=>({layout:3}),async()=>({minutes:23}),async()=>{throw Error('private');}]) {
    const h=harness({load,save:async()=>{throw Error('private');}});
    await h.worker.start(); h.commands['choose-provider'](); await h.worker.idle();
    assert.equal(h.frames[0].layout,'expanded');
    h.event({op:'layout',viewId:1,layoutId:1,layout:'compact'});
    h.event({op:'layout',viewId:1,layoutId:2,layout:'expanded'}); await h.worker.idle();
    assert.deepEqual(h.frames.filter(f=>f.op==='layout-error'),[{op:'layout-error',viewId:1,layoutId:2}]);
    h.event({op:'layout',viewId:1,layoutId:3,layout:'compact'}); h.commands['add-provider'](); await h.worker.idle();
    assert.equal(h.frames.filter(f=>f.op==='layout-error').length,1);
    assert.equal(h.fakeServer.writes.length,0); h.worker.dispose();
  }
});

test('One button, one menu, refresh discovers external changes and actions are serialized',async () => {
  const h=harness();
  await h.worker.start();
  assert.deepEqual(Object.keys(h.commands).sort(),['add-provider','choose-provider','refresh-providers','use-agentrouter','use-primary']);
  assert.equal(h.statuses.length,1);
  assert.equal(h.statuses[0].id,'provider');
  assert.equal(h.launches(),0);
  h.commands['choose-provider'](); await h.worker.idle();
  assert.equal(h.frames[0].op,'open');
  assert.equal(h.frames[0].rows.length,4);
  h.fakeServer.data.data.push({id:'new',name:'New'});
  h.event({op:'refresh'});await h.worker.idle();
  assert.equal(h.frames.at(-1).rows.length,5);
  h.event({op:'choose',id:'new'});await h.worker.idle();
  assert.equal(h.frames.at(-1).op,'done');
  assert.equal(h.statuses.at(-1).text,'New  ▾');
  h.event({op:'dismissed',viewId:h.frames[0].viewId});
  h.commands['add-provider']();await h.worker.idle();
  assert.equal(h.frames.at(-2).form,true);
  assert.equal(h.launches(),1);
  h.event({op:'add',name:'Another one',url:'https://example.invalid/v1'});await h.worker.idle();
  assert.equal(h.frames.at(-1).op,'added');
  await Promise.all([h.commands['use-agentrouter'](),h.commands['use-primary']()]);
  assert.equal(h.statuses.at(-1).text,'Xingchiapi  ▾');
  h.worker.dispose();
  assert.equal(h.closed(),1);
});

test('Reuses a potentially covered popup and reopens immediately after an outside click',async () => {
  const h=harness();
  await h.worker.start();
  const press=h.commands['choose-provider'];
  press();await h.worker.idle();
  const viewId=h.frames[0].viewId;
  assert.equal(viewId,1);
  press();
  assert.deepEqual(h.frames.at(-1),{op:'toggle',viewId});
  h.event({op:'dismissed',viewId,statusClick:false});
  press();
  assert.equal(h.frames.at(-1).op,'open');
  assert.equal(h.frames.at(-1).viewId,viewId+1);
  await h.worker.idle();
  assert.equal(h.launches(),1);
  assert.equal(h.fakeServer.writes.length,0);
  h.worker.dispose();
});

test('Only the originating status click is consumed and a late dismissal cannot hide the next form',async () => {
  const h=harness();
  await h.worker.start();
  const press=h.commands['choose-provider'];
  press();await h.worker.idle();
  const first=h.frames[0].viewId, count=h.frames.length;
  h.event({op:'dismissed',viewId:first,statusClick:true});
  press();
  assert.equal(h.frames.length,count);
  press();
  const second=h.frames.at(-1).viewId;
  assert.equal(second,first+1);
  h.commands['add-provider']();
  const form=h.frames.at(-1);
  assert.equal(form.form,true);
  h.event({op:'dismissed',viewId:second,statusClick:true});
  await h.worker.idle();
  press();
  assert.deepEqual(h.frames.at(-1),{op:'toggle',viewId:form.viewId});
  assert.equal(h.fakeServer.writes.length,0);
  h.worker.dispose();
});

test('A delayed selection cannot dismiss a new form and stale clicks allow a retry',async () => {
  const h=harness();
  await h.worker.start();
  h.commands['choose-provider']();await h.worker.idle();
  h.event({op:'choose',id:'missing'});
  assert.equal(h.frames.at(-1).op,'error');
  await h.worker.idle();
  h.event({op:'choose',id:'agentrouter'});
  h.event({op:'dismissed',viewId:h.frames[0].viewId});
  h.commands['add-provider']();
  await h.worker.idle();
  assert.equal(h.frames.some(frame=>frame.op==='done'),false);
  assert.equal(h.statuses.at(-1).text,'AgentRouter  ▾');
  h.worker.dispose();
});

test('A failed refresh is sanitized, retry recovers and disposal ignores late events',async () => {
  const h=harness();
  h.offline(true); await h.worker.start();
  h.commands['choose-provider']();await h.worker.idle();
  assert.equal(h.frames.at(-1).op,'error');
  assert.equal(JSON.stringify([...h.frames,...h.statuses]).includes('details-hidden'),false);
  h.offline(false);h.event({op:'refresh'});await h.worker.idle();
  assert.equal(h.statuses.at(-1).tone,'accent');
  h.worker.dispose(); h.event({op:'choose',id:'agentrouter'}); await h.worker.idle();
  assert.equal(h.fakeServer.writes.length,0);
  assert.equal(Object.keys(environment()).some(k=>/TOKEN|KEY|SECRET|AUTH|ORCA_/.test(k)),false);
});
