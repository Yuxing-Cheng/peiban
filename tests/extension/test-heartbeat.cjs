// Runs the real content script in headless Edge with a fake extension runtime.
const {chromium}=require('../playwright.cjs');const assert=require('node:assert/strict');const fs=require('fs');const path=require('path');
const script=fs.readFileSync(path.join(__dirname,'..','..','extension','heartbeat.js'),'utf8');
(async()=>{
 const b=await chromium.launch({channel:'msedge',headless:true});
 try{
  const p=await b.newPage();const errors=[];p.on('pageerror',e=>errors.push(e.message));
  await p.clock.install();
  await p.setContent('<div id="movie_player"><video id="v" width="400" height="300"></video></div>');
  await p.evaluate(()=>{
   const v=document.getElementById('v');let paused=false;window.pauses=0;
   Object.defineProperty(v,'paused',{get:()=>paused});Object.defineProperty(v,'readyState',{get:()=>4});v.pause=()=>{paused=true;window.pauses++;};v.resume=()=>{paused=false;v.dispatchEvent(new Event('play'));};
   window.limitReply=null;window.sent=[];window.opened=0;
   window.chrome={runtime:{id:'test',sendMessage:msg=>{if(!window.chrome.runtime.id)throw new Error('Extension context invalidated.');window.sent.push(msg.type);if(msg.type==='openUnlock')window.opened++;return Promise.resolve({ok:true,limit:window.limitReply});}}};
  });
  await p.addScriptTag({content:script});
  const hosts=()=>p.evaluate(()=>[...document.documentElement.children].filter(e=>e.shadowRoot).map(e=>e.shadowRoot.textContent));
  await p.clock.runFor(1100);assert.ok((await p.evaluate(()=>window.sent)).includes('playback'));assert.deepEqual(await hosts(),[]);
  // 9 minutes left: one warning per day and threshold, not one per second.
  await p.evaluate(()=>{window.limitReply={enabled:true,state:'warn',blocked:false,remainingMs:540000,limitMs:3600000,extraMs:0,usedMs:3060000,day:'2026-10-02'};});
  await p.clock.runFor(3100);let shown=await hosts();assert.equal(shown.length,1);assert.match(shown[0],/还剩约 9 分钟/);
  await p.clock.runFor(11000);assert.deepEqual(await hosts(),[],'warning disappears after 10 s and is not repeated');
  await p.evaluate(()=>{window.limitReply.remainingMs=90000;});await p.clock.runFor(1100);shown=await hosts();assert.equal(shown.length,1);assert.match(shown[0],/还剩约 2 分钟/);
  await p.clock.runFor(11000);
  // Limit reached: overlay, video paused, and pressing play pauses again.
  await p.evaluate(()=>{window.limitReply={enabled:true,state:'blocked',blocked:true,remainingMs:0,limitMs:3600000,extraMs:0,usedMs:3600000,day:'2026-10-02'};});
  await p.clock.runFor(1100);shown=await hosts();assert.equal(shown.length,1);assert.match(shown[0],/YouTube 时间已用完[\s\S]*今日限额 1 小时，已用 1 小时/);
  assert.ok(await p.evaluate(()=>document.getElementById('v').paused));
  const before=await p.evaluate(()=>window.pauses);await p.evaluate(()=>document.getElementById('v').resume());assert.equal(await p.evaluate(()=>window.pauses),before+1,'play while blocked is paused immediately');
  await p.evaluate(()=>[...document.documentElement.children].find(e=>e.shadowRoot?.querySelector('button')).shadowRoot.querySelector('button').click());assert.equal(await p.evaluate(()=>window.opened),1,'parent unlock opens the extension page');
  // Parent grants time: overlay removed, video stays paused until someone presses play.
  await p.evaluate(()=>{window.limitReply={enabled:true,state:'ok',blocked:false,remainingMs:1800000,limitMs:3600000,extraMs:1800000,usedMs:3600000,day:'2026-10-02'};});
  await p.clock.runFor(1100);assert.deepEqual(await hosts(),[]);
  // Unknown limit (sync program not running) never blocks.
  await p.evaluate(()=>{window.limitReply={enabled:true,state:'unknown'};});await p.clock.runFor(1100);assert.deepEqual(await hosts(),[]);
  // Extension reloaded: the old script stops quietly instead of throwing every second.
  await p.evaluate(()=>{window.chrome.runtime.id=undefined;window.sent=[];});await p.clock.runFor(5000);
  assert.deepEqual(await p.evaluate(()=>window.sent),[]);assert.deepEqual(errors,[]);
  console.log('PASS content script: 10/2-minute warnings shown once, overlay and pause at limit, play re-paused, unlock button, grant removes overlay, unknown never blocks, silent stop after extension reload');
 }finally{await b.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
