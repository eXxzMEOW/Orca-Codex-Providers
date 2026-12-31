import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {appendFile, mkdir, writeFile} from 'node:fs/promises';
import {createServer} from 'node:http';
import {join} from 'node:path';
import {createInterface} from 'node:readline';
import {setTimeout as sleep} from 'node:timers/promises';

const [layout, iteration] = process.argv.slice(2);
assert(['compact','expanded'].includes(layout) && /^\d+$/.test(iteration));
const compact = layout === 'compact', cwd = process.cwd();
assert.equal(process.env.CODEX_HOME,join(cwd,'user','.codex'));
assert.equal(process.env.LOCALAPPDATA,join(cwd,'local'));
const dir = join(cwd,'temp',layout+iteration);
await mkdir(dir);
const result = {layout, iteration:+iteration};
const now = () => performance.now();
const names = Array.from({length:100},(_,i)=>`model-${i}`);
let slow = false, requests = 0, started, unexpected = 0;
const server = createServer((req,res)=>{
  req.resume();
  if (req.headers.authorization || !/^\/p[0-3]\/models$/.test(req.url)) {
    unexpected++; res.writeHead(403).end(); return;
  }
  requests++;
  if (slow && req.url === '/p1/models') return res.writeHead(503).end();
  const send = () => res.end(JSON.stringify({data:names.map(id=>({id}))}));
  if (slow && req.url === '/p0/models') { started(); setTimeout(send,600); }
  else send();
});
let controller, child, closed;
try {
  server.listen(0,'127.0.0.1'); await once(server,'listening');
  const base = `http://127.0.0.1:${server.address().port}`;
  const ids = ['p0','p1','p2','p3'];
  const file = join(dir,'config.toml');
  await writeFile(file, 'model_provider="p0"\nmodel="gpt-5"\n'+ids.map(id=>
    `[model_providers.${id}]\nname="${id}"\nbase_url="${base}/${id}"\nwire_api="responses"\n`).join(''));
  const at = Date.now();
  const {createHash} = await import('node:crypto');
  const records = ids.map(id=>({key:createHash('sha256').update(`${id}\n${base}/${id}`).digest('hex'),at,names,source:'http'}));
  const events = Array.from({length:30},(_,i)=>({key:records[0].key,at:at-i,added:names,removed:[],unread:false}));
  const cache = join(dir,'models.json'), pref = join(dir,'menu.json');
  await writeFile(cache,JSON.stringify({version:1,enabled:true,minutes:10,records,events}));
  await writeFile(pref,JSON.stringify({layout}));
  const begin = now();
  const {createController} = await import('./plugin/main.mjs');
  const {menuExe,environment,withCodex,probeModels,modelStorage,layoutStorage} = await import('./plugin/runtime.mjs');
  result.importMs = now()-begin;
  let lists = 0, runs = 0, status = 0, schedule, monitor, failure, input, bytes = 0;
  const listTimes = [], commands = {}, frames = [];
  // Let Codex validate the real temporary config. Never send built-in catalogs to a probe.
  const run = async task => {
    const time = now(); runs++;
    return withCodex(call => task(async (method,params) => {
      const reply = await call(method,params);
      if (method !== 'modelProvider/list') return reply;
      lists++; listTimes.push(now()-time);
      return {...reply,data:reply.data.filter(row=>ids.includes(row.id))};
    }),dir);
  };
  const connect = async () => ({async rpc(method) {
    switch (method) {
      case 'window.list': return {windows:[{focused:true,live:true,kind:'main',windowKey:'main',
        view:{activeWorkspace:{hostId:'local',workspaceKey:'lab'}}}]};
      case 'worktree.show': return {worktree:{id:'lab',path:dir,hostId:'local',instanceId:'1'}};
      case 'session.tabs.list': return {worktree:'lab',publicationEpoch:'1',activeGroupId:'g',tabs:[],
        tabGroups:[{id:'g',tabOrder:[]}]};
      case 'agentSession.createSupport': return {supported:true};
      default: throw Error('Unexpected host call');
    }
  }});
  const write = frame => {
    const line = JSON.stringify(frame)+'\n'; bytes += Buffer.byteLength(line);
    child.stdin.write(line);
  };
  const launch = listener => {
    input = listener;
    child = spawn(menuExe,[],{env:environment(),windowsHide:true});
    closed = once(child,'close');
    createInterface({input:child.stdout}).on('line', line=>{
      const msg = JSON.parse(line);
      if (msg.op === 'ack') frames.push({...msg,time:now()});
      else if (msg.op === 'failure') failure = Error(msg.message);
      else listener(msg);
    });
    return {send:f=>{if (f.monitor) monitor=f.monitor; write(f);},close:()=>child.stdin.end()};
  };
  const wait = async find => {
    const end = now()+20000;
    for (;;) {
      if (failure) throw failure;
      const value = find(); if (value) return value;
      if (now()>end || child?.exitCode != null) throw Error(`Timeout: ${find}, frames: ${frames.map(f=>f.id)}`);
      await sleep(1);
    }
  };
  const ack = id => wait(()=>frames.find(f=>f.id===id));
  const ui = async (op, viewId) => {
    const offset = frames.length, time = now(); write({op,viewId});
    return (await wait(()=>frames.slice(offset).find(f=>f.id===op))).time-time;
  };
  controller = createController({host:{call:async()=>{status++;}},commands:{register:(k,v)=>{commands[k]=v;}}},
    {run,connect,launch,file,preferences:layoutStorage(pref),models:{...modelStorage(cache),
      schedule:(fn,ms)=>{schedule={fn,ms};}, probe:(row,source,signal)=>{
        assert(source==='http' && row.endpoint===base+'/'+row.id && ids.includes(row.id));
        return probeModels(row,source,signal,{local:dir});
      }}});
  await controller.start();
  result.startMs = now()-begin; result.initialListMs = listTimes[0];
  assert.equal(schedule.ms,3500);
  for (const view of [1,2]) {
    frames.length=0;
    const key = view===1?'first':'repeat', time=now(), count=lists;
    commands['choose-provider']();
    result[key+'Ms'] = (await ack('open')).time-time;
    if (compact) await ui('select');
    const action = await ack('chat-info'); assert(action.enabled);
    result[key+'ActionMs'] = action.time-time;
    result[key+'ListMs'] = (await ack('list')).time-time;
    await controller.idle();
    result[key+'Reads'] = lists-count;
    if (view===1) await ui('hide',view);
  }
  result.modelsMs = await ui('models');
  result.changesMs = await ui('changes'); assert.equal(frames.at(-1).count,30);
  result.catalogsMs = await ui('catalogs'); assert.equal(frames.at(-1).count,4);
  result.changesAgainMs = await ui('changes');
  const poll = async delayed => {
    const count=lists, sent=requests, offset=frames.length, time=now();
    slow=delayed;
    const pending = new Promise(resolve=>{started=resolve;});
    schedule.fn();
    assert(monitor.checking);
    const running = await wait(()=>frames.slice(offset).find(f=>f.id==='monitor'));
    if (!delayed) result.historyRefreshMs=running.time-time;
    if (delayed) {
      const duplicate = input({op:'models-check'});
      await Promise.race([pending,sleep(4000,null,{ref:false}).then(()=>{throw Error('No slow request');})]);
      result.pingMs=await ui('ping'); result.switchSlowMs=await ui('catalogs');
      assert(monitor.checking); await duplicate;
    }
    const end=await wait(()=>frames.slice(offset).filter(f=>f.id==='monitor')[1]);
    assert(!monitor.checking && !monitor.message && monitor.rows.every(r=>r.count===100));
    assert.equal(monitor.rows.filter(r=>r.error).length,delayed?1:0);
    assert.equal(schedule.ms,600000); assert.equal(lists-count,2); assert.equal(requests-sent,4);
    return end.time-time;
  };
  result.pollMs=await poll(false); result.slow503Ms=await poll(true);
  const detail=now(); await ui('detail');
  const last=await wait(()=>frames.find(f=>f.detail)); result.detailMs=last.time-detail;
  assert.equal(unexpected,0); assert.equal(requests,8);
  const cpu = process.cpuUsage();
  Object.assign(result,{lists,runs,status,requests,bytes,workerCpu:(cpu.user+cpu.system)/1000,
    workerPeak:process.resourceUsage().maxRSS/1024,wpfCpu:last.cpu,wpfPeak:last.peak});
  await appendFile('samples.jsonl',JSON.stringify(result)+'\n');
  console.log(layout,iteration,'start, repeat action, changes again, history refresh (ms):',
    ...[result.startMs,result.repeatActionMs,result.changesAgainMs,result.historyRefreshMs].map(Math.round));
} finally {
  controller?.dispose(); server.close(); server.closeAllConnections();
  if (child) {
    const stop = setTimeout(()=>child.kill(),3000);
    try { await closed; } finally { clearTimeout(stop); }
  }
}
