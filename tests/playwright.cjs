// Locates Playwright without adding a project dependency: PLAYWRIGHT_MODULE, a normal
// install, or the copy bundled with the local Codex runtime.
const path=require('path'),os=require('os');
const candidates=[process.env.PLAYWRIGHT_MODULE,'playwright',path.join(os.homedir(),'.cache','codex-runtimes','codex-primary-runtime','dependencies','node','node_modules','playwright')].filter(Boolean);
for(const candidate of candidates){try{module.exports=require(candidate);return;}catch{}}
throw new Error('Playwright not found. Set PLAYWRIGHT_MODULE to the playwright package folder.');
