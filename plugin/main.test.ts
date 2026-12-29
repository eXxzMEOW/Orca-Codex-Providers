import { test, assert } from 'orca/testing';
import {selection,selectProvider} from './main.mjs';

function pair(current='primary-demo') {
  return {data:[{id:'primary-demo'},{id:'openai'},{id:'agentrouter',baseUrl:'https://agentrouter.org/v1'}],defaultProviderId:current,canChangeDefault:true};
}

test('Reports the selected provider without saving on start or on a repeated click', async () => {
  const call=async (method) => {assert.equal(method,'modelProvider/list');return pair()};
  assert.equal(await selectProvider(call), 'primary');
  assert.equal(await selectProvider(call,'primary'), 'primary');
});

test('Supports a round trip using only Codex default provider selection',async () => {
  let state=pair();const choices=[];
  const call=async (method,params) => {
    if(method==='modelProvider/list')return state;
    assert.equal(method,'modelProvider/default/set');
    assert.deepEqual(Object.keys(params),['providerId']);
    state=pair(params.providerId);choices.push(params.providerId);return {};
  };
  assert.equal(await selectProvider(call,'router'),'router');
  assert.equal(await selectProvider(call,'primary'),'primary');
  assert.deepEqual(choices,['agentrouter','primary-demo']);
});

test('Refuses unknown providers, unexpected endpoints and unverified changes', async () => {
  const third=pair();third.data.push({id:'third'});
  const wrong=pair();wrong.data[2].baseUrl='https://invalid.example/v1';
  for(const invalid of [third,wrong,pair('openai')]) {
    let failed=false;try{selection(invalid)}catch{failed=true}assert.equal(failed,true);
  }
  for (const mode of ['immutable','unverified','bad-option']) {
    const s=pair();s.canChangeDefault=mode!=='immutable';
    let writes=0,failed=false;
    try {await selectProvider(async method=>{if(method==='modelProvider/default/set')writes++;return s;},mode==='bad-option'?'unknown':'router');}catch{failed=true}
    assert.equal(failed,true);assert.equal(writes,mode==='unverified'?1:0);
  }
});
