const {chromium}=require('../playwright.cjs');const assert=require('node:assert/strict');const {pathToFileURL}=require('url');const path=require('path');const fs=require('fs');const reportDir=process.env.REPORT_DIR||__dirname;
(async()=>{
 const dataFile=path.join(reportDir,'report-data.js'),original=fs.readFileSync(dataFile,'utf8');
 const b=await chromium.launch({channel:'msedge',headless:true});
 try{
  const p=await b.newPage({viewport:{width:1400,height:1000}});const errors=[],dialogs=[];p.on('pageerror',e=>errors.push(e.message));p.on('dialog',d=>{dialogs.push(d.message());d.dismiss();});
  await p.clock.install();
  await p.goto(pathToFileURL(path.join(reportDir,'家庭使用记录.html')).href);
  await p.locator('.cards .card').first().waitFor();
  const cards=await p.locator('.cards .card').count();assert.ok(cards>=1,'cards rendered from data file');
  await p.evaluate(()=>{window.noReloadMarker=true;});
  await p.locator('#app').selectOption('Roblox');await p.locator('body').click({position:{x:5,y:5}});
  // Health button opens an inline panel instead of a blocking alert.
  const button=p.locator('.device-health').first();await button.click();
  assert.equal(await button.getAttribute('aria-expanded'),'true');assert.ok(await p.locator('.health-panel').first().isVisible());assert.deepEqual(dialogs,[]);
  // New data with a warning arrives: the page updates in place, keeping filters and the open panel.
  const data=JSON.parse(original.slice(original.indexOf('usageReportUpdate(')+'usageReportUpdate('.length,original.lastIndexOf(');')));
  data.generatedAt=Date.now();for(const device of data.devices)device.health=[{message:'Edge 窗口已打开，但未收到扩展心跳；记录可能不完整',since:new Date(Date.now()-120000).toISOString()}];
  fs.writeFileSync(dataFile,'usageReportUpdate('+JSON.stringify(data)+');\n');
  await p.clock.runFor(16000);
  await p.locator('.device-health.has-issue').first().waitFor({timeout:5000});
  assert.equal(await p.evaluate(()=>window.noReloadMarker),true,'no full page reload');
  assert.equal(await p.locator('#app').inputValue(),'Roblox','filter kept');
  const panel=p.locator('.health-panel').first();assert.ok(await panel.isVisible(),'open panel stays open');
  assert.match(await panel.innerText(),/未收到扩展心跳[\s\S]*edge:\/\/extensions/);
  assert.equal(await p.locator('#staleReport').isHidden(),true);
  assert.deepEqual(errors,[]);
  console.log('PASS health panel opens inline without alert; data refresh applies in place keeping filters and open panels; no page errors');
 }finally{fs.writeFileSync(dataFile,original);await b.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
