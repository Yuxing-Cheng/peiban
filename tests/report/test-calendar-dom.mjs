import fs from 'node:fs';import vm from 'node:vm';import assert from 'node:assert/strict';
class Element{constructor(tag='div'){this.tagName=tag.toUpperCase();this.children=[];this.dataset={};this.style={};this.events={};this.value='';this.textContent='';this.hidden=false;this.options=[];this.attributes={};this.classList={add(){},toggle(){}};}append(...nodes){this.children.push(...nodes);if(this.tagName==='SELECT')this.options.push(...nodes);}replaceChildren(...nodes){this.children=[...nodes];}setAttribute(k,v){this.attributes[k]=v;}getAttribute(k){return this.attributes[k];}addEventListener(k,fn){this.events[k]=fn;}before(node){this.beforeNode=node;}after(node){this.afterNode=node;}closest(){return new Element('label');}scrollIntoView(){}querySelector(s){return this.parts?.[s]||new Element();}querySelectorAll(){return this.rows||[];}}
const ids=new Map();const get=id=>{if(!ids.has(id))ids.set(id,new Element(['computer','period','app','gap'].includes(id)?'select':'div'));return ids.get(id);};
for(const [k,v]of Object.entries({computer:'',period:'today',app:'',gap:'60',minMinutes:'10'}))get(k).value=v;
const now=new Date(),day=[now.getFullYear(),String(now.getMonth()+1).padStart(2,'0'),String(now.getDate()).padStart(2,'0')].join('-');
const makeRow=(computer,title)=>{const row=new Element('tr');row.dataset={computer,app:'Roblox',start:day+'T10:00:00',end:day+'T11:05:00',seconds:'3900',segments:''};row.cells=[new Element(),new Element()];row.parts={'.titles':new Element(),'.continuous':new Element()};row.parts['.titles'].textContent=title;return row;};
const row=makeRow('PC','Player'),row2=makeRow('PC2','Player2');
const cards=new Element(),tbody=new Element('tbody');tbody.rows=[row,row2];
const document={querySelectorAll:()=>[],querySelector:s=>s==='.cards'?cards:s==='tbody'?tbody:new Element(),getElementById:get,createElement:tag=>new Element(tag),activeElement:{tagName:'BODY'}};
const intervals=[];
const ctx={Date,document,window:{scrollTo(){},scrollY:0},sessionStorage:{getItem(){return null},setItem(){}},setInterval:(fn,ms)=>intervals.push(ms)};vm.runInNewContext(fs.readFileSync(new URL('../../src/report.js',import.meta.url),'utf8'),ctx);
const midnight=new Date(day+'T00:00').getTime();
const devices=[
 {computer:'PC',receivedAt:new Date().toISOString(),health:[{message:'Edge 窗口已打开，但未收到扩展心跳；记录可能不完整',since:new Date(Date.now()-5*60000).toISOString()}],coverage:{since:midnight,video:[[midnight+3600000,midnight+7200000]],roblox:[[midnight+3600000,midnight+5400000]]},limit:{enabled:true,state:'ok',limitMs:3600000,extraMs:0,remainingMs:1500000,blocked:false}},
 {computer:'PC2',receivedAt:new Date().toISOString(),health:[]}
];
ctx.usageReportUpdate({generatedAt:1,devices,rows:'',rowCount:2});
const all=node=>[node,...node.children.flatMap(all)];
const calendar=cards.afterNode;assert.ok(calendar);assert.ok(all(calendar).some(e=>e.className==='calendar-total'&&e.textContent===ctx.usageMinutes(3900)));assert.ok(all(calendar).some(e=>e.className==='calendar-day high'));
assert.ok(all(calendar).some(e=>e.className==='calendar-coverage'&&e.textContent==='陪伴 30分钟'),'calendar shows time both monitors were online');
const cardNodes=all(cards),health=cardNodes.filter(e=>e.className?.startsWith('device-health'));
assert.equal(health.length,2);assert.equal(health[0].className,'device-health has-issue');assert.equal(health[1].className,'device-health is-ok');
const panels=cardNodes.filter(e=>e.className==='health-panel');assert.equal(panels[0].hidden,true);health[0].events.click();assert.equal(panels[0].hidden,false);assert.equal(health[0].getAttribute('aria-expanded'),'true');
assert.ok(all(panels[0]).some(e=>e.className==='health-hint'&&e.textContent.includes('edge://extensions')));assert.ok(all(panels[0]).some(e=>e.className==='health-since'&&e.textContent.includes('已持续 5分钟')));
assert.ok(cardNodes.some(e=>e.className==='limit-line'&&e.textContent==='限额 1小时 · 剩余 25分钟'));
assert.ok(cardNodes.some(e=>e.className==='coverage-line'&&e.textContent.startsWith('今日陪伴 30分钟')));
assert.ok(cardNodes.some(e=>e.className==='coverage-line'&&e.textContent.includes('升级到新版本后开始统计')),'old peers say coverage is not available instead of zero');
const nodes=all(get('continuousBlocks')),buttons=nodes.filter(e=>e.className==='day-track'),sessions=nodes.find(e=>e.className==='day-sessions');assert.equal(buttons.length,2);assert.equal(sessions.children.length,0);buttons[1].events.click();buttons[0].events.click();assert.deepEqual(sessions.children.map(p=>p.children[0].textContent),['PC','PC2']);buttons[1].events.click();assert.deepEqual(sessions.children.map(p=>p.children[0].textContent),['PC']);assert.equal(get('selectionNote').textContent,'');assert.equal(ctx.usageMinutes(7500),'125分钟');
get('period').value='yesterday';get('period').events.input();const yesterday=new Date(now);yesterday.setDate(yesterday.getDate()-1);assert.equal(get('day').value,[yesterday.getFullYear(),String(yesterday.getMonth()+1).padStart(2,'0'),String(yesterday.getDate()).padStart(2,'0')].join('-'));
assert.deepEqual(intervals.sort(),[15000,3000].sort(),'one stale check and one data refresh timer, registered once');
ctx.usageReportUpdate({generatedAt:2,devices:[{...devices[0],health:[]},devices[1]],rows:''});assert.deepEqual(intervals.length,2,'refresh does not add timers');
assert.equal(all(cards).filter(e=>e.className==='device-health has-issue').length,0,'refreshed data replaces health state in place');
assert.equal(get('period').value,'yesterday','filters survive an in-place refresh');
ctx.usageReportUpdate({generatedAt:3,devices,rows:'',rowCount:0,windowStart:midnight+86400000});const archived=all(cards.afterNode).filter(e=>e.children?.some(c=>c.textContent==='已归档'));assert.ok(archived.length&&archived.every(e=>e.disabled),'days before the report window say archived, not zero');assert.ok(get('selectionNote').textContent.includes('更早的记录已归档在本机'),'selection note names the report window');
console.log('PASS DOM smoke: data-driven start, calendar totals and coverage, health panel toggle/hints/duration, limit and coverage lines, in-place refresh keeps filters, archived days beyond the 90-day window');
