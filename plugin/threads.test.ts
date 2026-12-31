import {test, assert} from 'orca/testing';
import {randomUUID} from 'node:crypto';
import {selection} from './providers.mjs';
import {chatRoute, forkChat, readHead} from './threads.mjs';

const cwd = 'C:\\test project';
const endpoint = 'http://127.0.0.1:1011/beta';
const why = async (p:Promise<unknown>) => p.then(()=>'accepted',(e:any)=>e.message);

function fixture() {
  const list = {defaultProviderId:'alpha',canChangeDefault:true,data:[
    {id:'alpha',name:'Alpha',baseUrl:'http://127.0.0.1:1011/alpha'},
    {id:'beta',name:'Beta',baseUrl:endpoint,settings:{type:'customGateway',auth:{mode:'none'}}}
  ]};
  const selected = selection(list).rows.find((row:any)=>row.id==='beta');
  const config:any = {model_provider:'alpha',profiles:{},model_providers:{beta:{base_url:endpoint,auth:{command:'not-for-the-menu'}}}};
  const origins:any = {model_provider:{name:{type:'user'},version:'revision'}};
  const policy:any = {requirements:null};
  const source:any = {threadId:randomUUID(),turnId:randomUUID(),provider:'alpha'};
  const head:any = {id:source.threadId,modelProvider:'alpha',ephemeral:false,cwd,status:{type:'notLoaded'}};
  const child:any = {...head,id:randomUUID(),modelProvider:'beta',forkedFromId:head.id};
  const turn:any = {id:source.turnId,status:'completed',items:[]};
  const calls:any[] = [];
  const call = async (method:string, p:any={}) => {
    calls.push({method,p});
    switch (method) {
      case 'modelProvider/list': return list;
      case 'config/read': assert.equal(p.cwd,cwd);return {config,origins};
      case 'configRequirements/read': return policy;
      case 'thread/read': assert.equal(p.includeTurns,false);return {thread:p.threadId===head.id?head:child};
      case 'thread/turns/list': assert.equal(p.itemsView,'notLoaded');return {data:[turn]};
      case 'thread/fork': return {thread:child,modelProvider:'beta'};
      case 'thread/unsubscribe': return {status:'unsubscribed'};
      default: throw Error('unexpected '+method);
    }
  };
  const route = () => chatRoute(call,cwd,selected);
  const run = (task:Function) => task(call);
  const request = async () => ({cwd,route:await route(),source,check:()=>{},recheck:async()=>{}});
  return {list,selected,config,origins,policy,source,head,child,turn,calls,call,route,run,request};
}

test('Chat routing checks the project, explicit profile, provider and managed restrictions',async()=>{
  const f=fixture();
  assert.equal(JSON.stringify(await f.route()).includes('not-for-the-menu'),false);
  f.config.model_provider='beta';
  assert.equal(await why(f.route()),'profile');
  f.config.model_provider='alpha';
  f.config.profile='locked';f.config.profiles.locked={model_provider:'alpha'};
  assert.equal(await why(f.route()),'profile');
  f.config.profile=null; f.origins.model_provider.name.type='project';
  assert.equal(await why(f.route()),'profile');
  f.origins.model_provider.name.type='user';
  for (const req of [{allowLocal:false},{modelProvider:'alpha'},{allowedModelProviders:[]},{allowedModelProviders:'beta'}]) {
    f.policy.requirements=req;
    assert.equal(await why(f.route()),'locked');
  }
  f.policy.requirements={allowedModelProviders:['beta']};
  assert.equal((await f.route()).canStart,false);
  assert.equal(await why(forkChat(f.run,{...await f.request(),source:undefined})),'locked');
  f.policy.requirements=null; f.list.canChangeDefault=false;
  assert.equal(await why(f.route()),'locked');
  f.list.canChangeDefault=true;f.config.model_providers.beta.base_url='https://other.invalid';
  assert.equal(await why(f.route()),'changed');
  f.config.model_providers.beta.base_url=endpoint;f.list.data[1].settings!.auth.mode='externallyConfigured';
  assert.equal(await why(f.route()),'changed');
  assert.equal(f.calls.some(c=>c.method.startsWith('thread/')),false);
});

test('Adoption permits host housekeeping but still verifies route, auth and restrictions',async()=>{
  const f=fixture(), route=await f.route();
  f.origins.model_provider.version='after-trust';
  const adopted=()=>chatRoute(f.call,cwd,f.selected,route,true);
  assert.equal(await why(adopted()),'accepted');
  f.config.model_providers.beta.auth.command='other';
  assert.equal(await why(adopted()),'changed');
  f.config.model_providers.beta.auth.command='not-for-the-menu';
  f.policy.requirements={hooks:{}};
  assert.equal(await why(adopted()),'changed');
});

test('A new config revision, profile change, cancellation or a busy source prevents the fork',async()=>{
  const f=fixture(), request=await f.request();
  f.config.profile='another';
  assert.equal(await why(forkChat(f.run,request)),'changed');
  f.config.profile=null; f.origins.model_provider.version='changed';
  assert.equal(await why(forkChat(f.run,request)),'changed');
  f.origins.model_provider.version='revision';
  assert.equal(await why(forkChat(f.run,{...request,recheck:async()=>{throw Error('cancelled');}})),'cancelled');
  f.head.status.type='active';
  assert.equal(await why(forkChat(f.run,request)),'chatBusy');
  f.head.status.type='notLoaded';f.turn.status='inProgress';
  assert.equal(await why(forkChat(f.run,request)),'chatBusy');
  for(const status of ['failed','interrupted']){
    f.turn.status=status;
    assert.equal(await why(forkChat(f.run,request)),'thread');
  }
  f.turn.status='completed'; f.turn.id=randomUUID();
  assert.equal(await why(forkChat(f.run,request)),'thread');
  f.turn.id=f.source.turnId;f.head.cwd='C:\\other';
  assert.equal(await why(readHead(f.call,cwd,f.source.threadId)),'thread');
  assert.equal(f.calls.some(c=>c.method==='thread/fork'),false);
});

test('Continuation is pinned through consented turn and releases just the new writer',async()=>{
  const f=fixture();
  const result=await forkChat(f.run,await f.request());
  assert.equal(result.threadId,f.child.id);
  assert.deepEqual(f.calls.filter(c=>!['modelProvider/list','config/read','configRequirements/read','thread/read','thread/turns/list'].includes(c.method)),[
    {method:'thread/fork',p:{threadId:f.source.threadId,lastTurnId:f.source.turnId,cwd,modelProvider:'beta',excludeTurns:true,deferGoalContinuation:true,threadSource:'user'}},
    {method:'thread/unsubscribe',p:{threadId:f.child.id}}
  ]);
  for (const id of [f.source.threadId,f.child.id]) assert.equal(f.calls.filter(c=>c.method==='thread/read'&&c.p.threadId===id).length>0,true);
});

test('A rejected or mismatched branch is never presented as a valid chat',async()=>{
  for (const change of ['same','wrong-parent','wrong-provider','late-write','timeout']) {
    const f=fixture();
    const run=(task:Function)=>task(async(method:string,p:any)=>{
      if(method==='thread/fork') {
        if(change==='timeout')throw Error('timeout');
        if(change==='same')f.child.id=f.head.id;
        if(change==='wrong-parent')f.child.forkedFromId=randomUUID();
        if(change==='wrong-provider')f.child.modelProvider='alpha';
        if(change==='late-write')f.turn.id=randomUUID();
      }
      return f.call(method,p);
    });
    assert.equal(await why(forkChat(run,await f.request())),change==='timeout'?'timeout':'thread');
    assert.equal(f.calls.some(c=>c.method==='thread/unsubscribe'&&c.p.threadId===f.source.threadId),false);
    assert.equal(f.calls.filter(c=>c.method==='thread/fork').length<=1,true);
  }
});

test('A seed without confirmed local routing never gets a turn or a fork',async()=>{
  const f=fixture();
  const run=(task:Function)=>task(async(method:string,p:any)=>{
    if (method!=='thread/start')return f.call(method,p);
    const local=p.config['model_providers.'+p.modelProvider];
    assert.equal(new URL(local.base_url).hostname,'127.0.0.1');
    assert.equal(local.stream_max_retries,0);
    assert.equal(p.config['features.hooks'],false);
    return {thread:f.head,modelProvider:p.modelProvider};
  });
  assert.equal(await why(forkChat(run,{...await f.request(),source:undefined})),'thread');
  assert.equal(f.calls.some(c=>c.method.startsWith('thread/')),false);
});

test('An empty seed may settle before or after the first poll but requires a local request and no replay',async()=>{
  for(const mode of ['settled','late-request','last-retry','persistent','other-turn','nonempty','partial','more','error','no-request']){
    const f=fixture();let url='',starts=0,reads=0,archived=0;
    const interrupted=mode==='persistent'?Infinity:mode==='last-retry'?3:1;
    const run=(task:Function)=>task(async(method:string,p:any)=>{
      if(method==='thread/start'){
        url=p.config['model_providers.'+p.modelProvider].base_url+'/responses';
        f.head.modelProvider=p.modelProvider;
        return {thread:{...f.head,historyMode:'paginated',turns:[]},model:'demo',modelProvider:p.modelProvider};
      }
      if(method==='turn/start'){
        starts++;
        assert.deepEqual(p,{threadId:f.head.id,input:[]});
        if(mode!=='no-request' && mode!=='late-request')await (await fetch(url,{method:'POST'})).text();
        return {turn:{id:f.turn.id}};
      }
      if(method==='thread/turns/list' && p.itemsView==='full'){
        const turn={...f.turn,itemsView:'full'};
        if(p.threadId===f.head.id && ++reads<=interrupted){
          turn.status='interrupted';
          if(mode==='other-turn')turn.id=randomUUID();
          if(mode==='nonempty')turn.items=[{type:'agentMessage'}];
          if(mode==='partial')turn.itemsView='notLoaded';
          if(mode==='more')return {data:[turn],nextCursor:'older'};
          if(mode==='error')turn.error={message:'test'};
        }else if(p.threadId===f.head.id && mode==='late-request'){
          // Codex may report the empty turn as interrupted before the POST arrives.
          const response=await fetch(url,{method:'POST'});
          assert.equal(response.status,200);await response.text();
        }
        return {data:[turn]};
      }
      if(method==='thread/archive'){assert.equal(p.threadId,f.head.id);archived++;return {};}
      return f.call(method,p);
    });
    const result=await why(forkChat(run,{...await f.request(),source:undefined}));
    const recovered=mode==='settled'||mode==='late-request'||mode==='last-retry';
    assert.equal(result,recovered?'accepted':'thread');
    assert.equal(starts,1);assert.equal(archived,1);
    assert.equal(reads,recovered?interrupted+1:mode==='persistent'?4:mode==='no-request'?2:1);
    assert.equal(f.calls.filter(c=>c.method==='thread/fork').length,recovered?1:0);
  }
});

test('One-use handler rejects other requests and a nonempty turn is never carried into a chat',async()=>{
  const f=fixture();
  const threadId=randomUUID(),id=randomUUID();
  let url='',archived=0;
  const run=(task:Function)=>task(async(method:string,p:any)=>{
    if(method==='thread/start'){
      url=p.config['model_providers.'+p.modelProvider].base_url+'/responses';
      return {model:'demo',modelProvider:p.modelProvider,thread:{id:threadId,cwd,status:{type:'idle'},modelProvider:p.modelProvider,
        ephemeral:false,historyMode:'paginated',turns:[]}};
    }
    if(method==='turn/start'){
      assert.deepEqual(p,{threadId,input:[]});
      assert.equal((await fetch(url)).status,403);
      assert.equal((await fetch(url+'-other',{method:'POST'})).status,403);
      const accepted=await fetch(url,{method:'POST',body:'local fixture'});
      assert.equal(accepted.status,200);
      assert.equal((await accepted.text()).includes('local fixture'),false);
      assert.equal((await fetch(url,{method:'POST'})).status,403);
      return {turn:{id}};
    }
    if(method==='thread/turns/list')return {data:[{id,status:'completed',itemsView:'full',items:[{type:'agentMessage'}]}]};
    if(method==='thread/archive'){assert.equal(p.threadId,threadId);archived++;return {};}
    return f.call(method,p);
  });
  assert.equal(await why(forkChat(run,{...await f.request(),source:undefined})),'thread');
  assert.equal(archived,1);
  assert.equal(f.calls.some(c=>c.method==='thread/fork'),false);
  assert.equal(await fetch(url).then(()=>true,()=>false),false);
});
