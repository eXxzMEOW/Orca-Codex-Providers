import {test,assert} from 'orca/testing';
import {createController} from './main.mjs';
import {catalogKey,catalogNames,catalogRequest,catalogSource,codexCatalog,createModelMonitor,selection,statusItem} from './providers.mjs';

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
  assert.equal(item.icon,'bell'); assert.equal(statusItem(state,true,view).icon,'warning');
  assert.equal(item.text.includes('Шлюз'),true);assert.equal(item.text.includes('• + Sol'),true);
  assert.equal(item.tooltip.includes('− Astro'),true);assert.equal(item.tooltip.includes('+ Sol'),true);
  await h.monitor.read();assert.equal(h.monitor.view().unread,0);assert.equal(h.monitor.view().events.length,1);
  h.monitor.dispose();
});

test('Long Unicode changes fit the Orca status and tooltip limits',()=>{
  const provider='🌐'.repeat(60);
  const event={provider,summary:'+ '+'𐐀'.repeat(120),unread:true};
  const result=statusItem({...state,current:{...gateway,name:provider}},false,{unread:1,events:[event]});
  assert.equal(result.text.length<=64 && result.tooltip.length<=256,true);
  assert.equal(/[\ud800-\udbff]$/.test(result.tooltip),false);
  assert.equal(result.text.includes('• 1'),true);
});

test('A catalog refresh checks only that address, preserves the schedule and rejects stale keys',async()=>{
  const h=harness(); await h.start(); await h.monitor.check();
  const all=h.monitor.view().checked;
  h.names.set('b',['Sol']); h.names.set('a',['Updated']);
  await h.monitor.check(catalogKey(more));
  const view=h.monitor.view();
  assert.equal(h.calls(),4); assert.equal(view.checked,all);
  assert.equal(view.rows[0].names.includes('Astro'),true);
  assert.equal(view.events[0].provider,more.name);
  assert.equal(statusItem(state,false,view).text.includes('Второй + Sol'),true);
  assert.equal([...h.timers.values()][0].ms<600000,true);
  await h.monitor.check('invalid'); await h.monitor.check('0'.repeat(64));
  assert.equal(h.calls(),4);
  h.rows([cloud]); await h.monitor.check(catalogKey(more));
  assert.equal(h.calls(),4); assert.equal(h.monitor.view().rows.length,1);
  h.monitor.dispose();
});

test('Reading an earlier frame never clears simultaneous or newer changes',async()=>{
  const h=harness({now:()=>1000}); await h.start(); await h.monitor.check();
  h.names.set('a',['Updated']); await h.monitor.check();
  const through=h.monitor.view().events[0].at;
  h.names.set('b',['Revised']); await h.monitor.check();
  assert.equal(h.monitor.view().unread,2);
  assert.equal(statusItem(state,false,h.monitor.view()).text.includes('• 2'),true);
  await h.monitor.read(through);
  const view=h.monitor.view();
  assert.equal(view.unread,1); assert.equal(view.events[0].unread,true);
  assert.equal(view.events[1].unread,false);
  await h.monitor.read(NaN); assert.equal(h.monitor.view().unread,1);
  h.monitor.dispose();
});

test('Failed first check survives restart without becoming a comparison baseline',async()=>{
  const first=harness(); await first.start(); first.names.set('a',Error('auth')); await first.monitor.check();
  const data=first.disk(); first.monitor.dispose();
  const h=harness({load:async()=>data}); await h.start();
  const row=h.monitor.view().rows[0];
  assert.equal(row.at,0); assert.equal(row.attempted>0,true); assert.equal(row.error.includes('ключ'),true);
  await h.monitor.check();
  assert.equal(h.monitor.view().unread,0); assert.equal(h.monitor.view().rows[0].error,'');
  h.monitor.dispose();
});

test('Controller connects the existing status button, safe menu details, pause and explicit read',async()=>{
  const commands:Record<string,Function>={}, frames:any[]=[], statuses:any[]=[], probes:string[]=[];
  const data={defaultProviderId:'a',canChangeDefault:true,data:[
    {id:'a',name:'Шлюз',baseUrl:'https://example.invalid/private'},
    {id:'b',name:'Второй',baseUrl:'https://example.invalid/hidden'}]};
  let input:any, alias='Astro', saved:any;
  const controller=createController({commands:{register:(id:string,fn:Function)=>{commands[id]=fn;}},
    host:{call:async(method:string,p:any)=>{assert.equal(method,'statusBar.update');statuses.push(p);}}},{
    file:null,run:(task:Function)=>task(async(method:string)=>{assert.equal(method,'modelProvider/list');return data;}),
    launch:(fn:Function)=>{input=fn;return {send:(f:any)=>frames.push(f),close(){}};},
    models:{probe:async(row:any)=>{probes.push(row.id);return [row.id==='a'?alias:'Stable'];},
      load:async()=>({version:1,enabled:false,minutes:18}),save:async(value:any)=>{saved=value;}}
  });
  await controller.start(); commands['choose-provider'](); await controller.idle();
  assert.equal(frames[0].monitor.minutes,18); assert.equal(frames[0].monitor.enabled,false);
  const key=frames[0].monitor.rows[0].key;
  await input({op:'models-check'});
  assert.equal(frames.at(-1).op,'monitor'); assert.equal(frames.at(-1).monitor.rows[0].count,1);
  assert.equal(frames.at(-1).monitor.rows[0].names,undefined);
  input({op:'models-detail',key});
  assert.deepEqual(frames.at(-1).monitor.rows[0].names,['Astro']);
  assert.equal(frames.at(-1).monitor.rows[1].names,undefined);
  alias='Sol'; await input({op:'models-check',key});
  assert.deepEqual(probes,['a','b','a']);
  assert.equal(statuses.every(item=>item.id==='provider'),true);
  assert.equal(statuses.at(-1).text.includes('• + Sol'),true);
  const view=frames.at(-1).monitor;
  await input({op:'models-read'});assert.equal(saved.events[0].unread,true);
  await input({op:'models-read',through:view.events[0].at});
  assert.equal(saved.events[0].unread,false); assert.equal(statuses.at(-1).text,'Шлюз  ▾');
  await input({op:'models-settings',minutes:23,enabled:false});
  assert.equal(saved.minutes,23);assert.equal(JSON.stringify([frames,statuses,saved]).includes('/private'),false);
  input({op:'dismissed',viewId:frames[0].viewId}); await input({op:'models-check'});
  controller.dispose(); assert.equal(probes.length,3);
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

test('A change of the connection auth mode discards a stale response without storing the mode',async()=>{
  let row={...gateway,id:'agentrouter',endpoint:'https://agentrouter.org/v1',auth:'externallyConfigured'};
  const h=harness({list:async()=>({rows:[row]}),probe:async()=>{row={...row,auth:'none'};return ['old'];}});
  await h.start(); await h.monitor.check();
  assert.equal(h.monitor.view().rows[0].windowsKey,false);assert.equal(h.disk().records.length,0);
  await h.monitor.check();assert.deepEqual(h.monitor.view().rows[0].names,['old']);
  assert.equal(JSON.stringify(h.disk()).includes('auth'),false);h.monitor.dispose();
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

test('Large changes retain complete recent events within the native message budget',async()=>{
  const h=harness(); h.rows([gateway]); await h.start();
  for (let i=0;i<5;i++) {
    h.names.set('a',Array.from({length:4096},(_,j)=>'модель-'+i+'-'+j+'-'+'тест'.repeat(40)));
    await h.monitor.check();
  }
  const view=h.monitor.view();
  assert.equal(view.unread>0 && view.unread<4,true);
  assert.equal(view.events.every((event:any)=>event.added.length===4096 && event.removed.length===4096),true);
  assert.equal(Buffer.byteLength(JSON.stringify(h.disk().events))<6*1024*1024,true);
  h.monitor.dispose();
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

test('Only the two pinned external gateways opt into Windows access, without passing the auth command',()=>{
  for (const [id,baseUrl] of [['xingchi','https://api.xingchiapi.com/v1'],['agentrouter','https://agentrouter.org/v1']]) {
    const settings={type:'customGateway',auth:{mode:'externallyConfigured',command:'ignored'}};
    const row=selection({data:[{id,baseUrl:baseUrl+'/',settings}]}).rows[0];
    assert.deepEqual(catalogRequest(row),{id,endpoint:baseUrl,key:catalogKey(row),own:true});
    for (const item of [{...row,id:'alias'}, {...row,type:'other'}, {...row,blocked:true}, {...row,endpoint:baseUrl+'/other'},
        ...['none','environmentVariable',undefined].map(auth=>({...row,auth}))]) {
      assert.equal(catalogRequest(item).own,false);
    }
    for (const url of [baseUrl+'/other',baseUrl+'?q=1',baseUrl.replace('https:','http:'),baseUrl.replace('/v1','.invalid/v1')]) {
      const changed=selection({data:[{id,baseUrl:url,settings}]}).rows[0];
      assert.equal(catalogSource(changed),'blocked');assert.equal(catalogRequest(changed).own,false);
    }
  }
  const own={...gateway,id:'orca_'+'f'.repeat(32),auth:'externallyConfigured'};
  assert.equal(catalogRequest(own).own,true);
  assert.equal(catalogRequest({...own,auth:'none'}).own,false);
});

test('Scheduled and manual checks use the same Windows access rules and preserve the last successful result',async()=>{
  const row={...gateway,id:'xingchi',endpoint:'https://api.xingchiapi.com/v1',auth:'externallyConfigured'};
  const calls:boolean[]=[];
  let rejection='';
  const h=harness({probe:async (current:any)=>{
    calls.push(catalogRequest(current).own);
    if (rejection) throw Error(rejection);
    return ['Astro'];
  }});
  h.rows([row]);await h.start();
  const first=[...h.timers.values()][0];h.timers.clear();first.fn();await h.monitor.check();
  assert.deepEqual(calls,[true]);assert.equal(h.monitor.view().rows[0].windowsKey,true);
  for(const [code,message] of [['providerAuth','Ключ подключения'],['separateAuth','Отдельный ключ'],['auth','Windows']]) {
    rejection=code;await h.monitor.check(catalogKey(row));
    const v=h.monitor.view();assert.equal(v.unread,0);assert.deepEqual(v.rows[0].names,['Astro']);
    assert.equal(v.rows[0].error.includes(message),true);
  }
  h.rows([{...row,auth:'none'}]);await h.monitor.check();
  assert.equal(h.monitor.view().rows[0].windowsKey,false);
  assert.deepEqual(calls,[true,true,true,true,false]);
  assert.equal(/windowsKey|xingchi|externallyConfigured|example\.invalid/.test(JSON.stringify(h.disk())),false);
  h.monitor.dispose();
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
