import assert from 'node:assert/strict';
import {initial,observe,recover,isYouTube,dayKey,PROTOCOL,compatibility} from '../../extension/core.mjs';
const target={tabId:1,windowId:1}, base=new Date(2026,8,20,12).getTime();
let passed=0;
function test(name,fn){fn();passed++;console.log('PASS '+name);}
test('YouTube hosts only; no lookalikes or other sites',()=>{
  assert.equal(isYouTube('https://www.youtube.com/watch?v=x'),true);
  assert.equal(isYouTube('https://m.youtube.com/'),true);
  for(const url of ['https://youtube.com.bad.test/','https://notyoutube.com/','https://example.com/?youtube.com','chrome://newtab/',''])assert.equal(isYouTube(url),false);
});
test('foreground timing ends on tab/application switch; background adds zero',()=>{
  const s=initial();observe(s,target,base);observe(s,target,base+5000);observe(s,null,base+8000);observe(s,null,base+13000);
  assert.equal(s.sessions.length,1);assert.equal(s.sessions[0].ms,8000);assert.equal(s.active,null);assert.equal(s.daily[dayKey(base)],8000);
});
test('switching between YouTube tabs does not double-count',()=>{
  const s=initial();observe(s,target,base);observe(s,{tabId:2,windowId:1},base+4000);observe(s,null,base+10000);
  assert.equal(s.sessions.length,2);assert.equal(s.sessions.reduce((n,x)=>n+x.ms,0),10000);
});
test('unobserved long gaps excluded; endpoint marked interrupted',()=>{
  const s=initial();observe(s,target,base);observe(s,target,base+5000);observe(s,target,base+90000);
  assert.equal(s.sessions[0].status,'interrupted');assert.equal(s.sessions[0].end,base+5000);assert.equal(s.sessions[0].ms,5000);assert.equal(s.active.ms,0);
});
test('restart closes unfinished session at last confirmation',()=>{
  const s=initial();observe(s,target,base);observe(s,target,base+5000);recover(s,base+100000);
  assert.equal(s.active,null);assert.equal(s.sessions[0].end,base+5000);assert.equal(s.sessions[0].status,'interrupted');
});
test('lock stops timing without counting locked time',()=>{
  const s=initial();observe(s,target,base);observe(s,null,base+6000,'locked');observe(s,null,base+16000,'locked');
  assert.equal(s.sessions[0].ms,6000);assert.equal(s.sessions[0].status,'locked');
});
test('midnight split assigns each day only its own time',()=>{
  const t=new Date(2026,8,20,23,59,55).getTime(),s=initial();observe(s,target,t);observe(s,null,t+10000);
  assert.equal(s.daily['2026-09-20'],5000);assert.equal(s.daily['2026-09-21'],5000);
});
test('backward clock change does not add negative duration',()=>{
  const s=initial();observe(s,target,base);observe(s,target,base-1000);assert.equal(s.sessions[0].ms,0);assert.equal(s.sessions[0].status,'interrupted');
});
test('state survives JSON persistence without losing active session',()=>{
  let s=initial();observe(s,target,base);s=JSON.parse(JSON.stringify(s));observe(s,null,base+4500);assert.equal(s.sessions[0].ms,4500);
});
console.log(`${passed} timing tests passed.`);
assert.equal(compatibility(PROTOCOL),'ok');assert.equal(compatibility(undefined),'desktop-older');assert.equal(compatibility(PROTOCOL-1),'desktop-older');assert.equal(compatibility(PROTOCOL+1),'extension-older');
console.log('PASS protocol: same number is ok, a missing or lower one means the desktop program is older, a higher one that the extension is');
