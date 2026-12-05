import assert from 'node:assert/strict';
const handlers={};
const event=name=>({addListener:fn=>handlers[name]=fn});
let stored={},focused=true,url='https://www.youtube.com/',locked=false,clock=100000;
let observations=[],connects=0,disconnect,portMessage,nativeRequests=[],created=[];
const realNow=Date.now;Date.now=()=>clock;
globalThis.chrome={
  storage:{local:{get:async key=>({[key]:structuredClone(stored[key])}),set:async obj=>{Object.assign(stored,structuredClone(obj));}}},
  idle:{queryState:async()=>locked?'locked':'active',onStateChanged:event('idle')},
  windows:{getLastFocused:async()=>({id:1,focused,state:'normal',incognito:false}),onFocusChanged:event('focus'),onRemoved:event('windowRemoved')},
  tabs:{query:async q=>q?.url?[{id:7,url:'https://www.youtube.com/'}]:[{id:1,windowId:1,url,incognito:false}],update:async()=>{},onActivated:event('tab'),onUpdated:event('updated'),onRemoved:event('removed'),create:async o=>{created.push(o.url);}},
  alarms:{create:async()=>{},onAlarm:event('alarm')},
  action:{setBadgeText:async()=>{},setTitle:async()=>{},onClicked:event('action')},
  runtime:{id:'unit-test',sendNativeMessage:async (host,msg)=>{nativeRequests.push(msg);return msg.op==='grantExtra'?(msg.password==='parent'?{ok:true,limit:{enabled:true,state:'ok',blocked:false,remainingMs:1800000}}:{ok:false,error:'家长密码不正确'}):{ok:true,limit:null};},connectNative:()=>{connects++;return {onDisconnect:{addListener:fn=>disconnect=fn},onMessage:{addListener:fn=>portMessage=fn},postMessage:msg=>observations.push(msg)};},getURL:path=>'chrome-extension://unit-test/'+path,onInstalled:event('install'),onStartup:event('startup'),onMessage:event('message')}
};
await import('../../extension/worker.js');
const read=()=>new Promise((resolve,reject)=>{
  const timer=setTimeout(()=>reject(Error('worker response timeout')),2000);
  handlers.message({type:'report'},{id:'unit-test',url:chrome.runtime.getURL('report.html')},r=>{clearTimeout(timer);resolve(r);});
});
try {
  await handlers.install();let r=await read();assert.equal(r.state.active.tabId,1);
  assert.equal(observations.at(-1).op,'observePlayback');assert.equal(connects,1);
  clock+=5000;await read();
  focused=false;clock+=3000;handlers.focus(-1);r=await read();assert.equal(r.state.active,null);assert.equal(r.state.sessions[0].ms,8000);
  clock+=5000;r=await read();assert.equal(r.state.sessions[0].ms,8000);
  console.log('PASS actual worker excludes background application time');
  assert.equal(observations.at(-1).views.length,0);
  focused=true;url='https://example.com/';clock+=1000;handlers.tab();r=await read();assert.equal(r.state.active,null);
  console.log('PASS actual worker ignores non-YouTube tabs without saving their URL');
  url='https://www.youtube.com/watch?v=not-stored';clock+=1000;handlers.updated(1,{url});await read();
  locked=true;clock+=3000;handlers.idle();r=await read();assert.equal(r.state.active,null);assert.equal(r.state.sessions.at(-1).status,'locked');
  assert.equal(JSON.stringify(stored).includes('not-stored'),false);assert.equal(JSON.stringify(stored).includes('example.com'),false);
  console.log('PASS actual worker stops on lock and does not persist page URLs');
  locked=false;clock+=1000;await read();clock+=5000;await read();focused=false;clock+=50000;handlers.startup();r=await read();assert.equal(r.state.sessions.at(-1).status,'interrupted');
  console.log('PASS actual worker startup closes abandoned interval without counting gap');
  let replied=false;const result=handlers.message({type:'report'},{id:'other',url:'https://www.youtube.com/'},()=>{replied=true;});assert.equal(result,undefined);assert.equal(replied,false);
  console.log('PASS worker refuses report requests from unrelated senders');
  disconnect();await read();assert.equal(connects,2);
  console.log('PASS native connection reused, background clears observations, disconnected host reconnects');
  let active=true,minimized=false;
  chrome.tabs.get=async()=>({id:1,windowId:1,url,title:'Video - YouTube',active,incognito:false});
  chrome.windows.get=async()=>({state:minimized?'minimized':'normal'});
  const pulse=(pip=false)=>new Promise(resolve=>handlers.message({type:'playback',playing:true,pip,visible:true,x:0,y:0,w:1,h:1,pageFraction:1},{id:'unit-test',url,frameId:0,tab:{id:1}},resolve));
  focused=false;locked=false;await pulse();assert.equal(observations.at(-1).views.length,1);
  minimized=true;await pulse();assert.equal(observations.at(-1).views.length,0);
  active=false;await pulse(true);assert.equal(observations.at(-1).views.length,1);
  locked=true;await pulse(true);assert.equal(observations.at(-1).views.length,0);
  locked=false;clock+=4000;await read();assert.equal(observations.at(-1).views.length,0);
  console.log('PASS calculator focus preserves playback, minimized normal video excluded, PiP allowed with inactive tab, lock and stale telemetry excluded');
  // Limit relay: the native host reports the limit on the observation port; YouTube pulses get it back.
  locked=false;active=true;minimized=false;
  const youtubePulse=()=>new Promise(resolve=>handlers.message({type:'playback',playing:true,pip:false,visible:true,x:0,y:0,w:1,h:1,pageFraction:1},{id:'unit-test',url,frameId:0,tab:{id:1}},resolve));
  portMessage({ok:true,computer:'PC',limit:{enabled:true,state:'blocked',blocked:true,remainingMs:0,limitMs:3600000,extraMs:0,usedMs:3600000,day:'2026-10-02'}});
  let reply=await youtubePulse();assert.equal(reply.limit.blocked,true);
  disconnect();reply=await youtubePulse();assert.equal(reply.limit,null,'lost native connection never blocks');
  console.log('PASS limit relayed to YouTube pages; unknown limit after disconnect fails open');
  const unlock={id:'unit-test',url:chrome.runtime.getURL('unlock.html')};
  const ask=(msg,sender)=>new Promise(resolve=>{const r=handlers.message(msg,sender,resolve);if(r!==true)resolve(undefined);});
  assert.equal(await ask({type:'grantExtra',password:'parent',minutes:30},{id:'unit-test',url,tab:{id:1},frameId:0}),undefined,'YouTube page cannot grant time');
  assert.equal((await ask({type:'grantExtra',password:'parent',minutes:999},unlock)).ok,false,'only 15/30/60 minutes');
  assert.equal((await ask({type:'grantExtra',password:'wrong',minutes:30},unlock)).error,'家长密码不正确');
  assert.equal((await ask({type:'grantExtra',password:'parent',minutes:30},unlock)).ok,true);
  assert.deepEqual(nativeRequests.filter(r=>r.op==='grantExtra').map(r=>r.minutes),[30,30]);
  reply=await youtubePulse();assert.equal(reply.limit.blocked,false,'grant takes effect immediately');
  await ask({type:'openUnlock'},{id:'unit-test',url,tab:{id:1},frameId:0});assert.deepEqual(created,[chrome.runtime.getURL('unlock.html')],'unlock opens extension page, ignoring unrelated tabs');
  console.log('PASS unlock: only the extension page can grant, minutes validated, password checked by native host, grant applies immediately');
} finally {Date.now=realNow;}

