// Run with a Windows Node >= 20 or Orca's bundled Node. No real provider
// credentials or chat data. Only a random, in-memory test token is used.
import {randomBytes} from 'node:crypto';
import {spawn, spawnSync} from 'node:child_process';
import {createServer} from 'node:http';
import {once} from 'node:events';
import {join, dirname, basename, resolve} from 'node:path';
import {tmpdir} from 'node:os';
import {mkdir, mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {environment, withCodex, storeKey, probeModels, modelStorage, layoutStorage} from '../runtime.mjs';
import {listProviders, selectProvider, addProvider, catalogRequest, catalogSource, createModelMonitor} from '../providers.mjs';
import {createController} from '../main.mjs';
import {testThreads} from './threads.mjs';

const temp = resolve(tmpdir());
const dir = await mkdtemp(join(temp, 'OrcaProviderTest-'));
const config = join(dir,'config.toml');
const vault = join(dir,'test vault','Codex-AgentRouter','Providers');
const key = randomBytes(30).toString('hex');
const run = task => withCodex(task,dir);
const env = {...environment(), CODEX_HOME:dir, RUST_LOG:'off'};
let checks=0, received=false, wrongAuth=false, requests=0, diverted=0, alias='Astro', failure=0;
function check(value, label) {
  if (!value) throw Error(label);
  checks++;
}
function token() {
  const ps = join(env.SYSTEMROOT,'System32','WindowsPowerShell','v1.0','powershell.exe');
  const r=spawnSync(ps,['-NoProfile','-NonInteractive','-Command',
    'Add-Type -AssemblyName System.Security; $v=[Text.Encoding]::ASCII.GetBytes([Console]::In.ReadToEnd()); '+
    '[Console]::Out.Write([Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect($v,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)))'],
    {input:key, windowsHide:true, timeout:10000, encoding:'utf8', env});
  check(r.status === 0 && r.stdout.length > 80 && !r.stdout.includes(key), 'test token protection');
  return r.stdout;
}
const server=createServer((req,res)=>{
  req.resume();
  const authorized=req.headers.authorization === 'Bearer ' + key;
  if (req.url === '/v1/models' && req.method === 'GET') {
    requests++;
    if (!authorized) { res.writeHead(401); res.end(); return; }
    if (failure) { res.writeHead(failure,{Location:'/other/models'}); res.end(JSON.stringify({error:'test'})); return; }
    res.writeHead(200,{'Content-Type':'application/json'});
    res.end(JSON.stringify({data:[{id:'main',actual_model:alias},{id:alias},{id:alias}]}));
  } else if (req.url === '/other/models') {
    if (req.headers.authorization) wrongAuth=true;
    diverted++; res.writeHead(401); res.end();
  } else if (req.url?.startsWith('/v1/responses')) {
    if (!authorized) wrongAuth=true;
    received=authorized;
    if (!authorized) {res.writeHead(401); res.end();return;}
    const item={type:'message',id:'msg_local',role:'assistant',status:'completed',content:[{type:'output_text',text:'OK',annotations:[]}]};
    const final={id:'resp_local',object:'response',status:'completed',model:'gpt-5',output:[item],usage:{input_tokens:1,output_tokens:1,total_tokens:2}};
    res.writeHead(200,{'Content-Type':'text/event-stream','Cache-Control':'no-cache','Connection':'close'});
    const emit=(type,payload)=>res.write('event: '+type+'\ndata: '+JSON.stringify({type,...payload})+'\n\n');
    emit('response.created',{response:{...final,status:'in_progress',output:[]}});
    emit('response.output_item.added',{output_index:0,item:{...item,status:'in_progress',content:[]}});
    emit('response.output_text.delta',{item_id:item.id,output_index:0,content_index:0,delta:'OK'});
    emit('response.output_item.done',{output_index:0,item});
    emit('response.completed',{response:final});
    res.end();
  } else {
    res.writeHead(200,{'Content-Type':'application/json'});
    res.end(JSON.stringify({object:'list',data:[],models:[]}));
  }
});
let controller;
let child;
try {
  server.listen(0,'127.0.0.1'); await once(server,'listening');
  const base='http://127.0.0.1:'+server.address().port+'/v1';
  await mkdir(vault,{recursive:true});
  const original='model_provider = "local_demo"\nmodel = "gpt-5"\n[model_providers.local_demo]\nname = "Local Demo"\nbase_url = "'+base+'"\nwire_api = "responses"\n';
  // Learn the auth mode from a real app-server with only loopback addresses.
  // The pinned HTTPS forms below are used strictly for building IPC metadata.
  const authDir=join(dir,'legacy'); await mkdir(authDir);
  const authFile=join(authDir,'config.toml');
  const adapters=[['xingchi','https://api.xingchiapi.com/v1'],['agentrouter','https://agentrouter.org/v1']];
  const fixture=original+adapters.map(([id])=>'[model_providers.'+id+']\nname = "'+id+'"\nbase_url = "'+base+'"\n'+
    'wire_api = "responses"\nauth = { command = "unused-fixture.exe", args = [] }\n').join('');
  await writeFile(authFile,fixture,{flag:'wx'});
  const connections=await withCodex(listProviders,authDir);
  for (const [id,endpoint] of adapters) {
    const row=connections.rows.find(p=>p.id===id);
    check(row && row.type==='customGateway' && row.auth==='externallyConfigured','external auth mode from app server');
    check(catalogSource(row)==='blocked' && !catalogRequest(row).own,'legacy address cannot change');
    const meta=catalogRequest({...row,endpoint,blocked:false});
    check(meta.own && !JSON.stringify(meta).includes('unused-fixture'),'only pinned request metadata');
  }
  check((await readFile(authFile,'utf8'))===fixture && connections.active==='local_demo' && requests===0,'no auth command needed to list providers');
  await writeFile(config,original,{flag:'wx'});
  const initial=await run(listProviders);
  check(initial.current.id==='local_demo' && initial.rows.some(p=>p.id==='openai'),'initial list');
  const blob=token();
  let auth;
  const save=async(id,data,endpoint)=>{auth=await storeKey(id,data,endpoint,vault);return auth;};
  const result=await run(call=>addProvider(call,{name:'Локальный тест',url:base,sealed:blob,select:false},save));
  const added=result.state.rows.find(p=>p.name==='Локальный тест');
  check(added && result.state.active===initial.active,'add preserves default');
  check(added.auth==='externallyConfigured','recognized auth command');
  const stored=await readFile(join(vault,added.id+'.dpapi'));
  check(!stored.includes(key) && stored.toString('base64')===blob,'protected file');
  const after=await readFile(config,'utf8');
  check(!after.includes(key) && !after.includes(blob) && after.includes(added.id) && after.includes('ProviderAuth-'),'no token in config');
  const badParent=spawnSync(auth.command,[added.id],{cwd:dir,env,timeout:6000,windowsHide:true});
  check(badParent.status===2 && badParent.stdout.length===0,'helper refuses direct access');
  const probe=(row,source,signal)=>probeModels(row,source,signal,{local:join(dir,'test vault'),run});
  const disk=join(dir,'models.json');
  const options={...modelStorage(disk),probe,list:async()=>({rows:[added]}),onChange:()=>{}};
  let monitor=createModelMonitor(options);
  try {
    await monitor.start({rows:[added]});
    await monitor.configure({enabled:false,minutes:17});
    await monitor.check();
    let view=monitor.view();
    check(requests===1 && view.unread===0 && view.rows[0].names.join(',')==='Astro,main → Astro','authenticated catalog and first baseline');
    failure=401; await monitor.check(); view=monitor.view();
    check(requests===2 && view.rows[0].names[0]==='Astro' && view.rows[0].error.includes('Ключ подключения'),'distinguish rejected credential without retry');
    failure=503; await monitor.check(); view=monitor.view();
    check(view.rows[0].names[0]==='Astro' && !!view.rows[0].error && !view.unread,'preserve last good catalog');
    failure=302; await monitor.check();
    check(diverted===0 && monitor.view().rows[0].error.includes('перенаправляет'),'never follow catalog redirect');
    failure=0; alias='Sol'; await monitor.check(); view=monitor.view();
    check(view.unread===1 && view.events[0].added.includes('Sol') && view.events[0].removed.includes('Astro'),'live catalog change');
    monitor.dispose(); monitor=createModelMonitor(options);
    await monitor.start({rows:[added]}); view=monitor.view();
    check(view.minutes===17 && !view.enabled && view.unread===1,'persist preferences and changes');
    await monitor.read(); await monitor.check();
    check(monitor.view().unread===0 && monitor.view().events.length===1,'acknowledge and suppress duplicates');
    alias=key; await monitor.check(); view=monitor.view();
    check(view.unread===0 && view.rows[0].names[0]==='Sol' && !!view.rows[0].error,'reject reflected authorization');
    const saved=await readFile(disk,'utf8');
    check(![key,blob,base,added.id].some(secret=>saved.includes(secret)) && !JSON.stringify(view).includes(key),'no secrets or raw provider config in catalog history');
    const changed={...added,endpoint:base.replace('/v1','/other')};
    const err=await probe(changed,'http',new AbortController().signal).then(()=>'',e=>e.message);
    check(err==='auth' && diverted===1 && !wrongAuth,'changed address cannot reuse protected key');
    check((await run(listProviders)).active===initial.active && (await readFile(config,'utf8'))===after,'model probes never select or modify config');
  } finally { monitor.dispose(); }
  const status=[],commands={},frames=[];
  const prefFile=join(dir,'menu.json');
  await writeFile(prefFile,'{broken');
  let input;
  controller=createController({host:{call:async(m,p)=>{if(m==='statusBar.update')status.push(p);}},commands:{register:(id,cb)=>{commands[id]=cb;}}},
    {run,save,file:config,preferences:layoutStorage(prefFile),models:{...modelStorage(disk),probe},launch:cb=>{input=cb;return {send:f=>frames.push(f),close(){}};}});
  await controller.start();
  commands['choose-provider']();await controller.idle();
  check(frames[0].rows.some(p=>p.id===added.id),'new provider after reopening');
  check(frames[0].layout==='expanded','broken layout defaults to expanded');
  const history=await readFile(disk,'utf8');
  await input({op:'layout',layout:'compact',viewId:frames[0].viewId,layoutId:1});
  check(await readFile(prefFile,'utf8')===JSON.stringify({layout:'compact'}),'only layout is persisted');
  check(await readFile(disk,'utf8')===history && await readFile(config,'utf8')===after,'layout preserves monitoring and configuration');
  const reload=spawnSync(process.execPath,['--input-type=module','-e',
    `import {layoutStorage} from ${JSON.stringify(new URL('../runtime.mjs',import.meta.url).href)};
     if ((await layoutStorage(process.argv[1]).load()).layout!=='compact') process.exitCode=1;`,prefFile],
    {env:{...env,ELECTRON_RUN_AS_NODE:'1'},windowsHide:true,timeout:10000});
  check(reload.status===0,'new process reads compact layout');
  const catalog=frames[0].monitor.rows.find(p=>p.name===added.name);
  check(catalog.count===2 && !catalog.names && !frames[0].monitor.enabled,'summary from persisted catalog');
  input({op:'models-detail',key:catalog.key});
  check(frames.at(-1).monitor.rows.find(p=>p.key===catalog.key).names.includes('Sol'),'requested catalog names');
  const beforeCheck=requests;
  alias='Nova';
  await input({op:'models-check',key:catalog.key});
  const view=frames.at(-1).monitor;
  check(requests===beforeCheck+1 && view.unread===1 && view.events[0].added.includes('Nova') && view.events[0].removed.includes('Sol'),'menu checks selected catalog');
  check(status.at(-1).text.startsWith('Local Demo') && status.at(-1).tooltip.includes('Nova') && status.at(-1).tooltip.includes('Sol'),'in app change notification');
  await input({op:'models-read',through:view.events[0].at});
  check(!status.at(-1).text.includes('•') && JSON.parse(await readFile(disk,'utf8')).events[0].unread===false,'read from menu persists');
  check((await readFile(config,'utf8'))===after && (await run(listProviders)).active===initial.active,'catalog menu leaves Codex untouched');
  input({op:'choose',id:added.id});await controller.idle();
  check((await run(listProviders)).current.id===added.id && frames.at(-1).op==='done','menu switches default');
  const exe=join(env.LOCALAPPDATA,'Microsoft','WinGet','Packages','OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe',
    'codex-'+(process.arch==='arm64'?'aarch64':'x86_64')+'-pc-windows-msvc.exe');
  child=spawn(exe,['exec','--ephemeral','--skip-git-repo-check','--ignore-rules','--disable','plugins','--sandbox','read-only','-m','gpt-5','Reply OK'],
    {cwd:dir,env,windowsHide:true,shell:false,stdio:['ignore','ignore','ignore']});
  const timeout=setTimeout(()=>child.kill(),20000);
  const [exitCode]=await once(child,'close');clearTimeout(timeout);
  check(received && !wrongAuth,'Codex authorization at loopback');
  check(exitCode===0,'mock Responses API completed');
  input({op:'choose',id:initial.active});await controller.idle();
  check((await run(listProviders)).current.id===initial.active,'switch back');
  const external=await run(call=>addProvider(call,{name:'Внешний',url:base,select:true},save));
  check(external.selected && external.state.current.name==='Внешний','add with automatic selection');
  const deadline=Date.now()+7000;
  while (Date.now()<deadline && !status.at(-1)?.text.includes('Внешний')) await new Promise(r=>setTimeout(r,120));
  check(status.at(-1)?.text.includes('Внешний'),'automatic file watcher');
  check(!JSON.stringify([frames,status]).includes(key) && !JSON.stringify([frames,status]).includes(blob),'no token in menu');
  const end=await run(call=>selectProvider(call,initial.active));
  check(end.rows.length===initial.rows.length+2 && end.current.id===initial.active,'original plus two test entries');
  controller.dispose(); controller=undefined;
  await testThreads(dir,check);
  console.log('Integration checks passed:',checks,'(temporary Codex, DPAPI, loopback, switch, refresh and chat routes)');
} catch (e) {
  console.error('Integration failed after',checks,'checks:',/^[a-z A-Z]{1,60}$/.test(e.message) ? e.message : 'unexpected failure');
  process.exitCode=1;
} finally {
  controller?.dispose();
  if (child && child.exitCode===null && !child.killed) child.kill();
  server.closeAllConnections();server.close();
  if (dirname(dir)===temp && /^OrcaProviderTest-[a-zA-Z0-9]{6}$/.test(basename(dir))) {
    await rm(dir,{recursive:true,force:true,maxRetries:12,retryDelay:150});
  }
}
