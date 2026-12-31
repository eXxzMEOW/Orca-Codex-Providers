// Exercise the real Codex app-server without Orca or any external account.
import {once} from 'node:events';
import {mkdir, readFile, writeFile} from 'node:fs/promises';
import {createServer} from 'node:http';
import {join, relative} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {withCodex} from '../runtime.mjs';
import {listProviders} from '../providers.mjs';
import {chatRoute, forkChat, readHead} from '../threads.mjs';

export async function testThreads(root, check) {
  const home = join(root, 'chat-home'), cwd = join(root, 'test project'), other = join(root, 'other project');
  await mkdir(home); await mkdir(cwd); await mkdir(other);
  const run = task => withCodex(task, home);
  const events = [], gates = new Map();
  const answer = (route, text) => 'TESTMSGREPLY' + route.toUpperCase() + text.slice('TESTMSG'.length);
  const server = createServer(async (req, res) => {
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const wire = Buffer.concat(chunks).toString();
    const route = req.url.split('/')[1];
    const marks = wire.match(/TESTMSG[A-Z]+/g) || [];
    const model = JSON.parse(wire || '{}').model;
    const project = [...new Set(wire.match(/TESTPROJECT[A-Z]+/g))].join();
    const event = {route, marks, project, model, seeded:wire.includes('orca_blank_'), auth:!!req.headers.authorization};
    const id = events.push(event), text = marks.at(-1) || '';
    const gate = gates.get(text);
    if (gate && !gate.release) await new Promise(release => { gate.release = release; gate.arrive(); });
    event.status = gate?.failure || 200;
    if (event.status !== 200) {
      const code = event.status === 400 ? 'model_not_found' : 'server_error';
      res.writeHead(event.status, {'Content-Type':'application/json',Connection:'close'});
      res.end(JSON.stringify({error:{code,message:'Test rejection'}}));
      return;
    }
    const message = {type:'message',id:'msg_' + id,role:'assistant',status:'completed',
      content:[{type:'output_text',text:answer(route,text),annotations:[]}]};
    const response = {id:'resp_' + id,object:'response',status:'completed',model,output:[message],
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
  const prepare = async (id, folder = cwd) => run(async call => {
    const selected = (await listProviders(call)).rows.find(row => row.id === id);
    return chatRoute(call, folder, selected);
  });
  const send = ({threadId, provider, model, folder = cwd}, text, failure) => run(async call => {
    const reply = await call('thread/resume', {threadId, cwd:folder, excludeTurns:true});
    check(reply.modelProvider === provider && reply.thread.id === threadId, 'route survived restart');
    const {turn} = await call('turn/start', {threadId, input:[{type:'text',text}], model});
    for (let i = 0; i < 80; i++) {
      await delay(70);
      const {data} = await call('thread/turns/list', {threadId, limit:1, itemsView:'notLoaded'});
      if (data[0]?.id === turn.id && ['completed','failed'].includes(data[0].status)) {
        check(data[0].status === (failure ? 'failed' : 'completed'), 'expected outcome for the submitted turn');
        await call('thread/unsubscribe', {threadId});
        return {id:turn.id, status:data[0].status};
      }
    }
    throw Error('chat turn timeout');
  });

  // Read from a new app-server, including the messages of any failed turn.
  const verifySaved = ({threadId, parent, provider, folder, model, history, latest}) => run(async call => {
    const {thread} = await call('thread/read', {threadId, includeTurns:false});
    check(thread.id === threadId && thread.forkedFromId === parent && thread.modelProvider === provider && thread.model === model &&
      !relative(folder, thread.cwd.replace(/^\\\\\?\\/, '')), 'saved provider model and project');
    const page = await call('thread/turns/list', {threadId, limit:50, sortDirection:'asc', itemsView:'full'});
    const last = page.data.at(-1);
    check(last?.id === latest.id && last.status === latest.status, 'saved turn identity and outcome');
    const messages = page.data.flatMap(turn => turn.items
      .filter(item => item.type === 'userMessage' || item.type === 'agentMessage')
      .map(item => [item.type, ...(JSON.stringify(item).match(/TESTMSG[A-Z]+/g) || [])]));
    const expected = history.map(mark => [mark.startsWith('TESTMSGREPLY') ? 'agentMessage' : 'userMessage', mark]);
    check(!page.nextCursor && JSON.stringify(messages) === JSON.stringify(expected), 'saved chat history and roles');
  });

  // Start the second turn only after the first HTTP request has arrived. Keep
  // both open until we choose which turn must finish first, without timing races.
  const overlap = async (left, right, reverse) => {
    const offset = events.length, jobs = [];
    try {
      for (const [chat, text, failure] of [left, right]) {
        const ready = new Promise(arrive => gates.set(text, {arrive, failure}));
        const done = send(chat, text, failure);
        jobs.push({chat, text, failure, done});
        // send has a bounded wait and also rejects if the app-server exits.
        await Promise.race([ready, done]);
      }
      const requests = events.slice(offset);
      check(requests.length === 2 && requests.every((e,i) => !e.status && e.marks.at(-1) === jobs[i].text),
        'both requests in flight in submission order');
      const order = reverse ? [1,0] : [0,1];
      for (const [step, i] of order.entries()) {
        const {chat, text, failure, done} = jobs[i], event = requests[i];
        check(event.route === chat.provider && event.project === chat.project && event.model === chat.model &&
          event.marks.join() === [...chat.history, text].join(), 'isolated route project model and prior messages');
        gates.get(text).release();
        chat.latest = await done;
        check(event.status === (failure || 200) && requests.filter(e => e.status).length === step + 1,
          'controlled reply order and status');
        chat.history.push(text);
        if (!failure) chat.history.push(answer(chat.provider, text));
      }
    } finally {
      for (const gate of gates.values()) gate.release?.();
      gates.clear();
      await Promise.allSettled(jobs.map(job => job.done));
    }
    check(events.length === offset + 2, 'no retries or extra requests');
    await verifySaved(left[0]); await verifySaved(right[0]);
  };

  try {
    server.listen(0, '127.0.0.1'); await once(server, 'listening');
    const base = 'http://127.0.0.1:' + server.address().port;
    const toml = 'model_provider = "alpha"\nmodel = "gpt-5.4"\n' + ['alpha','beta'].map(id =>
      '[model_providers.' + id + ']\nname = "' + id + '"\nbase_url = "' + base + '/' + id + '/v1"\n' +
      'wire_api = "responses"\nrequest_max_retries = 0\nstream_max_retries = 0\n').join('');
    await writeFile(file, toml, {flag:'wx'});
    await writeFile(join(cwd, 'AGENTS.md'), 'Project fixture TESTPROJECTCONTEXT', {flag:'wx'});
    await writeFile(join(other, 'AGENTS.md'), 'Project fixture TESTPROJECTOTHER', {flag:'wx'});
    const options = {cwd, route:await prepare('beta'), check:()=>{}, recheck:async()=>{}};
    const fresh = await forkChat(run, options);
    check(fresh.provider === 'beta' && fresh.threadId !== fresh.parent && events.length === 0, 'empty chat without provider traffic');
    const page = await run(call => call('thread/turns/list', {threadId:fresh.threadId, limit:2, itemsView:'full'}));
    check(page.data.length === 1 && !page.nextCursor && page.data[0].items.length === 0, 'empty turn has no messages');
    await send(fresh, 'TESTMSGORIGINAL');
    check(events.length === 1 && events[0].route === 'beta' && events[0].marks.join() === 'TESTMSGORIGINAL', 'first actual message on selected route');
    check(events[0].project === 'TESTPROJECTCONTEXT' && !events[0].seeded, 'first actual message retains project context');
    const source = await run(call => readHead(call, cwd, fresh.threadId));
    const branch = await forkChat(run, {...options, route:await prepare('alpha'), source});
    check(branch.provider === 'alpha' && branch.parent === source.threadId && branch.threadId !== source.threadId &&
      branch.turnId === source.turnId && events.length === 1, 'fork did not send a prompt');
    await send({...branch, model:'gpt-5'}, 'TESTMSGCONTINUE');
    check(events[1].route === 'alpha' && events[1].model === 'gpt-5' &&
      events[1].marks.join() === 'TESTMSGORIGINAL,TESTMSGREPLYBETAORIGINAL,TESTMSGCONTINUE', 'model change keeps history and new route');
    await send(fresh, 'TESTMSGSOURCE');
    check(events[2].route === 'beta' && events[2].marks.join() === 'TESTMSGORIGINAL,TESTMSGREPLYBETAORIGINAL,TESTMSGSOURCE', 'branch never rewrites source');
    const stale = await forkChat(run, {...options, source}).then(() => '', e => e.message);
    check(stale === 'thread', 'advanced source invalidates prior consent');
    const separate = await forkChat(run, {...options, cwd:other, route:await prepare('beta', other)});
    check(separate.provider === 'beta' && separate.threadId !== fresh.threadId && events.length === 3,
      'second project opens on its own route without traffic');
    const common = ['TESTMSGORIGINAL','TESTMSGREPLYBETAORIGINAL'];
    const original = {...fresh, folder:cwd, project:'TESTPROJECTCONTEXT', model:'gpt-5.4',
      history:[...common,'TESTMSGSOURCE','TESTMSGREPLYBETASOURCE']};
    const continued = {...branch, folder:cwd, project:'TESTPROJECTCONTEXT', model:'gpt-5',
      history:[...common,'TESTMSGCONTINUE','TESTMSGREPLYALPHACONTINUE']};
    const neighbor = {...separate, folder:other, project:'TESTPROJECTOTHER', model:'gpt-5.4', history:[]};
    await overlap([continued,'TESTMSGSAMEA'], [original,'TESTMSGSAMEB'], false);
    await overlap([continued,'TESTMSGBACKA'], [original,'TESTMSGBACKB'], true);
    // A provider ID alone cannot identify either the chat or its chosen model.
    original.model = 'gpt-5';
    await overlap([original,'TESTMSGCHANGED'], [neighbor,'TESTMSGDEFAULT'], true);
    const beforeOpen = events.length;
    const sibling = {...await forkChat(run, options), folder:cwd, project:'TESTPROJECTCONTEXT', model:'gpt-5.4', history:[]};
    check(sibling.threadId !== original.threadId && sibling.provider === original.provider && events.length === beforeOpen,
      'another chat with the same project and provider has a separate empty thread');
    await overlap([original,'TESTMSGLOCALFIRST'], [sibling,'TESTMSGLOCALSECOND'], false);
    await overlap([original,'TESTMSGREVERSEFIRST'], [sibling,'TESTMSGREVERSESECOND'], true);
    const saved = await run(call => readHead(call, cwd, fresh.threadId));
    await overlap([continued,'TESTMSGCROSSA'], [neighbor,'TESTMSGCROSSB'], false);
    await overlap([continued,'TESTMSGOTHERA'], [neighbor,'TESTMSGOTHERB'], true);
    for (const [status, tag] of [[503,'OUTAGE'], [400,'REJECT']]) {
      await overlap([neighbor,'TESTMSGOK' + tag], [continued,'TESTMSGFAIL' + tag,status], true);
      check((await readFile(file, 'utf8')) === toml && (await run(listProviders)).active === 'alpha',
        'failure leaves default and file unchanged');
      await overlap([neighbor,'TESTMSGNEXT' + tag], [continued,'TESTMSGRETRY' + tag], false);
    }
    const current = await run(call => readHead(call, cwd, fresh.threadId, saved));
    check(current.turnId === saved.turnId && current.model === saved.model, 'idle source still at same turn and model');
    await verifySaved(original);
    await verifySaved(sibling);
    check(events.every(e => !e.auth && !e.seeded), 'no credentials or synthetic parent in requests');
    check((await readFile(file, 'utf8')) === toml && (await run(listProviders)).active === 'alpha', 'default and file unchanged');
    const count = events.length;
    await writeFile(file, toml.replace('/beta/v1', '/other/v1'));
    const changed = await forkChat(run, options).then(() => '', e => e.message);
    check(changed === 'changed' && events.length === count, 'changed gateway rejected before launch');
  } finally { server.close(); server.closeAllConnections(); }
}
