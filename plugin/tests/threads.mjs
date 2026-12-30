// Exercise the real Codex app-server without Orca or any external account.
import {once} from 'node:events';
import {mkdir, readFile, writeFile} from 'node:fs/promises';
import {createServer} from 'node:http';
import {join} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {withCodex} from '../runtime.mjs';
import {listProviders} from '../providers.mjs';
import {chatRoute, forkChat, readHead} from '../threads.mjs';

export async function testThreads(root, check) {
  const home = join(root, 'chat-home'), cwd = join(root, 'test project');
  await mkdir(home); await mkdir(cwd);
  const run = task => withCodex(task, home);
  const events = [];
  const server = createServer(async (req, res) => {
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const wire = Buffer.concat(chunks).toString();
    const route = req.url.split('/')[1];
    const marks = wire.match(/TESTMSG[A-Z]+/g) || [];
    events.push({route, marks, seeded:wire.includes('orca_blank_'), auth:!!req.headers.authorization,
      project:wire.includes('TESTPROJECTCONTEXT'), model:JSON.parse(wire || '{}').model});
    const message = {type:'message',id:'msg_' + events.length,role:'assistant',status:'completed',
      content:[{type:'output_text',text:'TESTMSGREPLY' + route.toUpperCase(),annotations:[]}]};
    const response = {id:'resp_' + events.length,object:'response',status:'completed',model:'gpt-5.4',output:[message],
      usage:{input_tokens:1,output_tokens:1,total_tokens:2}};
    res.writeHead(200,{'Content-Type':'text/event-stream',Connection:'close'});
    const emit = (type, data) => res.write('event: ' + type + '\ndata: ' + JSON.stringify({type,...data}) + '\n\n');
    emit('response.created',{response:{...response,status:'in_progress',output:[]}});
    emit('response.output_item.added',{output_index:0,item:{...message,status:'in_progress',content:[]}});
    emit('response.output_text.delta',{item_id:message.id,output_index:0,content_index:0,delta:message.content[0].text});
    emit('response.output_item.done',{output_index:0,item:message});
    emit('response.completed',{response}); res.end();
  });
  const file = join(home, 'config.toml');
  const prepare = async id => run(async call => {
    const selected = (await listProviders(call)).rows.find(row => row.id === id);
    return chatRoute(call, cwd, selected);
  });
  const send = (branch, text, model) => run(async call => {
    const threadId = branch.threadId;
    const reply = await call('thread/resume', {threadId, cwd, excludeTurns:true});
    check(reply.modelProvider === branch.provider && reply.thread.id === threadId, 'route survived restart');
    const {turn} = await call('turn/start', {threadId, input:[{type:'text',text}], model});
    for (let i = 0; i < 80; i++) {
      await delay(70);
      const {data} = await call('thread/turns/list', {threadId, limit:1, itemsView:'notLoaded'});
      if (data[0]?.id === turn.id && data[0].status === 'completed') {
        await call('thread/unsubscribe', {threadId});
        return;
      }
    }
    throw Error('chat turn timeout');
  });
  try {
    server.listen(0, '127.0.0.1'); await once(server, 'listening');
    const base = 'http://127.0.0.1:' + server.address().port;
    const toml = 'model_provider = "alpha"\nmodel = "gpt-5.4"\n' + ['alpha','beta'].map(id =>
      '[model_providers.' + id + ']\nname = "' + id + '"\nbase_url = "' + base + '/' + id + '/v1"\nwire_api = "responses"\n').join('');
    await writeFile(file, toml, {flag:'wx'});
    await writeFile(join(cwd, 'AGENTS.md'), 'Project fixture TESTPROJECTCONTEXT', {flag:'wx'});
    const options = {cwd, route:await prepare('beta'), check:()=>{}, recheck:async()=>{}};
    const fresh = await forkChat(run, options);
    check(fresh.provider === 'beta' && fresh.threadId !== fresh.parent && events.length === 0, 'empty chat without provider traffic');
    const page = await run(call => call('thread/turns/list', {threadId:fresh.threadId, limit:2, itemsView:'full'}));
    check(page.data.length === 1 && !page.nextCursor && page.data[0].items.length === 0, 'empty turn has no messages');
    await send(fresh, 'TESTMSGORIGINAL');
    check(events.length === 1 && events[0].route === 'beta' && events[0].marks.join() === 'TESTMSGORIGINAL', 'first actual message on selected route');
    check(events[0].project && !events[0].seeded, 'first actual message retains project context');
    const source = await run(call => readHead(call, cwd, fresh.threadId));
    const branch = await forkChat(run, {...options, route:await prepare('alpha'), source});
    check(branch.provider === 'alpha' && branch.parent === source.threadId && branch.threadId !== source.threadId &&
      branch.turnId === source.turnId && events.length === 1, 'fork did not send a prompt');
    await send(branch, 'TESTMSGCONTINUE', 'gpt-5');
    check(events[1].route === 'alpha' && events[1].model === 'gpt-5' &&
      events[1].marks.join() === 'TESTMSGORIGINAL,TESTMSGREPLYBETA,TESTMSGCONTINUE', 'model change keeps history and new route');
    await send(fresh, 'TESTMSGSOURCE');
    check(events[2].route === 'beta' && events[2].marks.join() === 'TESTMSGORIGINAL,TESTMSGREPLYBETA,TESTMSGSOURCE', 'branch never rewrites source');
    const stale = await forkChat(run, {...options, source}).then(() => '', e => e.message);
    check(stale === 'thread', 'advanced source invalidates prior consent');
    check(events.length === 3 && events.every(e => !e.auth && !e.seeded), 'no other requests or credentials');
    check((await readFile(file, 'utf8')) === toml && (await run(listProviders)).active === 'alpha', 'default and file unchanged');
    await writeFile(file, toml.replace('/beta/v1', '/other/v1'));
    const changed = await forkChat(run, options).then(() => '', e => e.message);
    check(changed === 'changed' && events.length === 3, 'changed gateway rejected before launch');
  } finally { server.close(); server.closeAllConnections(); }
}
