import {test,assert} from 'orca/testing';
import {catalogKey,catalogNames,catalogSource,codexCatalog,createModelMonitor,selection,statusItem} from './providers.mjs';

const gateway = {id:'a',name:'Шлюз',endpoint:'https://example.invalid/v1',detail:'example.invalid',type:'customGateway'};
const cloud = {id:'openai',name:'OpenAI',type:'openai'};
const more = {...gateway,id:'b',name:'Второй'};
const state = {current:gateway,rows:[gateway],editable:true};

function harness(custom:any={}) {
  let rows:any[]=[gateway,cloud,more], current=10000;
  let disk:any, calls=0, timers=new Map<number,any>(), id=0;
  const names=new Map<string,unknown>([['a',['Astro','sol']],['b',['test']],['openai',['local']]]);
  const views:any[]=[];
  const monitor=createModelMonitor({
    list:async()=>({rows}),probe:async(row:any)=>{
      calls++;
      const response=names.get(row.id);
      if (response instanceof Error) throw response;
      return response;
    },
    now:()=>++current, schedule:(fn:Function,ms:number)=>{timers.set(++id,{fn,ms});return id;}, cancel:(key:number)=>timers.delete(key),
    save:async(data:any)=>{disk=structuredClone(data);},load:async()=>disk,onChange:(v:any)=>views.push(v),...custom
  });
  return {monitor,views,names,timers,calls:()=>calls, disk:()=>disk, rows:(value:any[])=>{rows=value;}, start:()=>monitor.start({rows})};
}

test('Every supported provider is polled at the chosen interval, without overlaps or timer leaks',async()=>{
  const h=harness(); await h.start();
  assert.equal(h.monitor.view().minutes,10);
  assert.equal(h.timers.size,1);
  const pending=h.monitor.check(); assert.equal(h.monitor.check(),pending); await pending;
  assert.equal(h.calls(),3); assert.equal(h.monitor.view().unread,0);
  assert.equal([...h.timers.values()][0].ms,600000);
  assert.equal(await h.monitor.configure({minutes:0,enabled:true}),false);
  assert.equal(await h.monitor.configure({minutes:1441,enabled:true}),false);
  assert.equal(await h.monitor.configure({minutes:1.5,enabled:true}),false);
  assert.equal(await h.monitor.configure({minutes:7,enabled:true}),true);
  assert.equal([...h.timers.values()][0].ms,420000);
  const next=[...h.timers.values()][0]; h.timers.clear(); next.fn(); await h.monitor.check();
  assert.equal(h.calls(),6); assert.equal(h.timers.size,1);
  await h.monitor.configure({minutes:1,enabled:false}); assert.equal(h.timers.size,0);
  await h.monitor.check();assert.equal(h.calls(),9);assert.equal(h.timers.size,0);
  h.monitor.dispose(); assert.equal(h.timers.size,0);
});

test('Model changes have one in-app badge, a short tooltip and readable history',async()=>{
  const h=harness();await h.start(); await h.monitor.check();
  h.names.set('a',['sol','Astro','Astro']);await h.monitor.check();
  assert.equal(h.monitor.view().events.length,0);
  h.names.set('a',['sol','Sol']);await h.monitor.check();
  const view=h.monitor.view();
  assert.equal(view.unread,1);assert.deepEqual(view.events[0].added,['Sol']);assert.deepEqual(view.events[0].removed,['Astro']);
  const item=statusItem(state,false,view);
  assert.equal(item.text.includes('Шлюз'),true);assert.equal(item.text.includes('• 1'),true);
  assert.equal(item.tooltip.includes('− Astro'),true);assert.equal(item.tooltip.includes('+ Sol'),true);
  await h.monitor.read();assert.equal(h.monitor.view().unread,0);assert.equal(h.monitor.view().events.length,1);
  h.monitor.dispose();
});

test('Network errors and an unconfirmed empty page do not wipe a known catalog',async()=>{
  const h=harness(); await h.start(); await h.monitor.check();
  for (const response of [Error('auth'),Error('timeout'),Error('private reason'),null,[],Error('format')]) {
    h.names.set('a',response);await h.monitor.check();
    assert.equal(h.monitor.view().rows[0].names.length,2);assert.equal(h.monitor.view().unread,0);
  }
  assert.equal(JSON.stringify(h.views).includes('private reason'),false);
  h.names.set('a',[]); await h.monitor.check();await h.monitor.check();
  assert.equal(h.monitor.view().events[0].removed.length,2);
  h.monitor.dispose();
});

test('Endpoint change or removal during the request discards stale results',async()=>{
  let rows=[gateway]; const h=harness({list:async()=>({rows}),probe:async()=>{rows=[{...gateway,endpoint:'https://different.invalid/v1'}];return ['old'];}});
  await h.start(); await h.monitor.check();
  assert.equal(h.monitor.view().rows[0].names.length,0); assert.equal(h.disk().records.length,0);
  assert.equal(catalogKey(gateway)===catalogKey(rows[0]),false);
  h.monitor.dispose();
});

test('One slow provider cannot serialize all probes, concurrency stays bounded and pause cancels',async()=>{
  let running=0,max=0; const calls:any[]=[];
  const h=harness({probe:async(row:any,source:string,signal:AbortSignal)=>{
    running++;max=Math.max(max,running);calls.push([row.id,source]);
    await new Promise<void>(done=>signal.addEventListener('abort',()=>done(),{once:true}));running--;return ['late'];
  }});
  h.rows(Array.from({length:12},(_,i)=>({...gateway,id:String(i)})));await h.start();const cycle=h.monitor.check();
  await Promise.resolve();await Promise.resolve();assert.equal(max,3);
  await h.monitor.configure({minutes:10,enabled:false});await cycle;
  assert.equal(running,0);assert.equal(calls.length,3);assert.equal(h.disk().records.length,0);assert.equal(h.timers.size,0);
  h.monitor.dispose();
});

test('Restart retains history, ignores malformed cache and never saves provider endpoints or auth',async()=>{
  const a=harness();await a.start();await a.monitor.check();a.names.set('a',['Sol']);await a.monitor.check();
  const data=a.disk();a.monitor.dispose();
  assert.equal(/example\.invalid|Шлюз|auth|endpoint/.test(JSON.stringify(data)),false);
  data.records.push({key:'invalid',names:['bad']});data.events.push({key:catalogKey(gateway),at:1,added:['sk-'+'fake'],removed:[]});
  const b=harness({load:async()=>data});await b.start();assert.equal(b.monitor.view().events.length,1);assert.equal(b.monitor.view().unread,1);
  b.rows([cloud]);await b.monitor.check();assert.equal(b.monitor.view().unread,0);assert.equal(b.disk().records.length,1);
  b.monitor.dispose();
});

test('Bounded history, settings failure and read errors are visible without leaking details',async()=>{
  const h=harness({save:async()=>{throw Error('private path');}});await h.start();
  for(let i=0;i<36;i++){h.names.set('a',['v'+i]);await h.monitor.check();}
  assert.equal(h.monitor.view().events.length,30);assert.equal(h.monitor.view().message.includes('сохранить'),true);
  assert.equal(JSON.stringify(h.views).includes('private path'),false);h.monitor.dispose();
  const b=harness({list:async()=>{throw Error('internal');}}); await b.start();await b.monitor.check();
  assert.equal(b.monitor.view().message.includes('Codex'),true);assert.equal(b.timers.size,1);b.monitor.dispose();
});

test('Catalog access enforces endpoint rules and both legacy shortcuts',()=>{
  assert.equal(catalogSource(cloud),'codex');assert.equal(catalogSource(gateway),'http');
  for(const endpoint of [undefined,'http://example.invalid/v1','https://u:p@example.invalid/v1','https://example.invalid/v1?token=1'])
    assert.equal(catalogSource({...gateway,endpoint}),'blocked');
  for (const id of ['agentrouter','xingchi']) {
    const row=selection({data:[{id,baseUrl:gateway.endpoint}]}).rows[0];
    assert.equal(catalogSource(row),'blocked');
  }
  for (const item of ['bad\nmessage','sk-'+'fake','a'.repeat(60),'https://example.invalid','',undefined]) {
    let failed=false; try { catalogNames([item]); } catch { failed=true; } assert.equal(failed,true);
  }
});

test('The built-in catalog uses provider-scoped pagination, with a guard against repeated cursors',async()=>{
  const result=await codexCatalog(async(method:string,params:any)=>{
    assert.equal(method,'model/list');assert.equal(params.modelProvider,'openai');
    if (!params.cursor) return {data:[{id:'a',isDefault:true},{id:'hidden',hidden:true}],nextCursor:'next'};
    return {data:[{id:'b'}],nextCursor:null};
  },'openai');
  assert.deepEqual(result,['a ★','b']);
  let failure=false;
  try { await codexCatalog(async()=>({data:[],nextCursor:'loop'}),'openai'); } catch { failure=true; }
  assert.equal(failure,true);
});
