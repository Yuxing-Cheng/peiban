import {
  initial,
  isYouTube,
  observe,
  recover,
  videoFromTab,
  ensureDevice,
  renameDevice,
  PROTOCOL,
  compatibility
} from './core.mjs';
import { snapshot } from './devices.mjs';
let queue = Promise.resolve();
let lastPublish = 0;
let observationPort = null;
const playback = new Map();
// Latest per-computer YouTube limit from the desktop program; null means unknown (never block).
let limit = null;
function bridgeFailure() {
  observationPort = null;
  limit = null;
  chrome.storage.local.set({
    lanStatus: { ok: false, at: Date.now(), message: '全屏连接未建立；请安装或升级本机同步程序至 2.3。' }
  });
}
function sendObservation(state, page) {
  try {
    if (!observationPort) {
      observationPort = chrome.runtime.connectNative('com.family_usage.sync');
      observationPort.onDisconnect.addListener(() => {
        void chrome.runtime.lastError;
        bridgeFailure();
      });
      observationPort.onMessage.addListener(result => {
        limit = result?.limit || null;
        chrome.storage.local.set({
          lanStatus: {
            ok: !!result.ok,
            at: Date.now(),
            computer: result.computer,
            desktop: {
              version: result.version || '',
              protocol: Number(result.protocol) || 0,
              compatibility: compatibility(result.protocol)
            },
            message: result.ok ? '全屏识别连接正常' : result.error
          }
        });
      });
    }
    observationPort.postMessage({
      op: 'observePlayback',
      protocol: PROTOCOL,
      client: state.device.id,
      views: page.views || []
    });
  } catch {
    bridgeFailure();
  }
}
async function publish(state, force = false) {
  if (!force && Date.now() - lastPublish < 10000) return;
  lastPublish = Date.now();
  try {
    const result = await chrome.runtime.sendNativeMessage('com.family_usage.sync', {
      op: 'publish',
      snapshot: snapshot(state)
    });
    if (!result?.ok) throw Error(result?.error || '本机同步连接失败');
    await chrome.storage.local.set({
      lanStatus: { ok: true, at: Date.now(), computer: result.computer, status: result.status }
    });
  } catch (error) {
    await chrome.storage.local.set({
      lanStatus: { ok: false, at: Date.now(), message: '本地记录已保留；请确认已安装局域网同步程序。' }
    });
  }
}
function serial(fn) {
  const task = queue.then(fn);
  queue = task.catch(async err => {
    console.error('Usage tracker failed:', err);
    await chrome.action.setBadgeText({ text: '!' });
    await chrome.action.setTitle({ title: '使用记录出现错误，请打开扩展管理页检查' });
  });
  return task;
}
async function load() {
  return ensureDevice((await chrome.storage.local.get('usage')).usage || initial());
}
async function save(s) {
  await chrome.storage.local.set({ usage: s });
}
async function current() {
  const lock = await chrome.idle.queryState(86400);
  if (lock === 'locked') return { target: null, reason: 'locked' };
  let win;
  try {
    win = await chrome.windows.getLastFocused();
  } catch (error) {
    // A sample can run after the last browser window closes.
    if (error?.message === 'No last-focused window') return { target: null };
    throw error;
  }
  if (!win || !win.focused || win.state === 'minimized' || win.incognito) return { target: null };
  const tabs = await chrome.tabs.query({ active: true, windowId: win.id });
  const tab = tabs[0];
  return {
    target:
      tab && !tab.incognito && isYouTube(tab.url)
        ? { tabId: tab.id, windowId: win.id, video: videoFromTab(tab) }
        : null,
    url: tab?.url,
    title: tab?.title || ''
  };
}
async function sample() {
  const s = await load(),
    page = await current(),
    { target, reason } = page;
  page.views = [];
  if (reason !== 'locked')
    for (const [id, value] of playback) {
      if (Date.now() - value.at > 3500) {
        playback.delete(id);
        continue;
      }
      try {
        const tab = await chrome.tabs.get(id);
        if (tab.incognito || !isYouTube(tab.url)) continue;
        const win = await chrome.windows.get(tab.windowId);
        if (value.pip || (tab.active && win.state !== 'minimized' && value.visible))
          page.views.push({ ...value, url: tab.url, title: tab.title || '', tab: id });
      } catch {
        playback.delete(id);
      }
    }
  sendObservation(s, page);
  observe(s, target, Date.now(), reason);
  await save(s);
  // Desktop owns the single authoritative clock. Old local extension history stays available.
  await chrome.action.setBadgeText({ text: page.views.some(v => v.playing) ? '播放' : '' });
  await chrome.action.setTitle({
    title: page.views.some(v => v.playing) ? '视频播放已送达检测；实际计时以家庭报告为准' : '查看使用时间记录'
  });
  return s;
}
// One unlock tab at a time; the password is typed there, never into the YouTube page.
async function openUnlock() {
  const url = chrome.runtime.getURL('unlock.html');
  // Without the "tabs" permission the url filter may be ignored, so confirm the match.
  const existing = (await chrome.tabs.query({ url })).find(t => t.url === url);
  if (existing) {
    await chrome.tabs.update(existing.id, { active: true });
    await chrome.windows.update(existing.windowId, { focused: true });
    return;
  }
  await chrome.tabs.create({ url });
}
async function ensureAlarm() {
  await chrome.alarms.create('usage-check', { periodInMinutes: 0.5 });
}
// A new install without the desktop program can do nothing: say so once, on a page of its own.
async function welcomeIfAlone() {
  try {
    const r = await chrome.runtime.sendNativeMessage('com.family_usage.sync', {
      op: 'limitStatus',
      protocol: PROTOCOL
    });
    if (r?.ok) return;
  } catch {}
  await chrome.tabs.create({ url: chrome.runtime.getURL('welcome.html') });
}
chrome.runtime.onInstalled.addListener(details =>
  serial(async () => {
    await ensureAlarm();
    await sample();
    if (details?.reason === 'install') await welcomeIfAlone();
  })
);
chrome.runtime.onStartup.addListener(() =>
  serial(async () => {
    const s = recover(await load(), Date.now());
    await save(s);
    await ensureAlarm();
    await sample();
  })
);
chrome.tabs.onActivated.addListener(() => serial(sample));
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.url || change.title || change.status === 'complete') serial(sample);
});
chrome.tabs.onRemoved.addListener(() => serial(sample));
chrome.windows.onFocusChanged.addListener(() => serial(sample));
chrome.windows.onRemoved.addListener(() => serial(sample));
chrome.idle.onStateChanged.addListener(() => serial(sample));
chrome.alarms.onAlarm.addListener(a => {
  if (a.name === 'usage-check') serial(sample);
});
chrome.action.onClicked.addListener(() =>
  serial(async () => {
    const s = await sample();
    await publish(s, true);
    try {
      const r = await chrome.runtime.sendNativeMessage('com.family_usage.sync', { op: 'report' });
      if (!r?.ok) throw Error();
    } catch {
      await chrome.tabs.create({ url: chrome.runtime.getURL('report.html') });
    }
  })
);
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  const ownReport = sender.id === chrome.runtime.id && sender.url === chrome.runtime.getURL('report.html');
  const youtube = sender.id === chrome.runtime.id && sender.tab && isYouTube(sender.url);
  if (msg?.type === 'playback' && youtube && sender.frameId === 0) {
    const data = {
      at: Date.now(),
      playing: msg.playing === true,
      pip: msg.pip === true,
      visible: msg.visible === true
    };
    for (const key of ['x', 'y', 'w', 'h', 'pageFraction'])
      data[key] = Number.isFinite(msg[key]) ? msg[key] : 0;
    playback.set(sender.tab.id, data);
    serial(sample).then(
      () => reply({ ok: true, limit }),
      () => reply({ ok: false, limit })
    );
    return true;
  }
  const unlockPage = sender.id === chrome.runtime.id && sender.url === chrome.runtime.getURL('unlock.html');
  if (msg?.type === 'openUnlock' && youtube) {
    openUnlock().then(
      () => reply({ ok: true }),
      () => reply({ ok: false })
    );
    return true;
  }
  if (msg?.type === 'limitStatus' && unlockPage) {
    chrome.runtime.sendNativeMessage('com.family_usage.sync', { op: 'limitStatus' }).then(
      r => {
        limit = r?.limit || limit;
        reply(r);
      },
      e => reply({ ok: false, error: '无法连接本机同步程序：' + e.message })
    );
    return true;
  }
  if (msg?.type === 'grantExtra' && unlockPage) {
    const minutes = [15, 30, 60].includes(msg.minutes) ? msg.minutes : 0;
    if (!minutes || typeof msg.password !== 'string') {
      reply({ ok: false, error: '请求无效' });
      return;
    }
    chrome.runtime
      .sendNativeMessage('com.family_usage.sync', { op: 'grantExtra', password: msg.password, minutes })
      .then(
        r => {
          if (r?.limit) limit = r.limit;
          reply(r);
        },
        e => reply({ ok: false, error: '无法连接本机同步程序：' + e.message })
      );
    return true;
  }
  if (msg?.type === 'openLanReport' && ownReport) {
    serial(async () => {
      await publish(await load(), true);
      return await chrome.runtime.sendNativeMessage('com.family_usage.sync', { op: 'report' });
    }).then(reply, () => reply({ ok: false }));
    return true;
  }
  if (msg?.type === 'renameDevice' && ownReport) {
    serial(async () => {
      const s = renameDevice(await load(), msg.name);
      await save(s);
      return s;
    }).then(
      s => reply({ ok: true, state: s }),
      e => reply({ ok: false, error: e.message })
    );
    return true;
  }
  if ((msg?.type === 'pulse' && youtube) || (msg?.type === 'report' && ownReport)) {
    serial(sample).then(
      s => reply(msg.type === 'report' ? { ok: true, state: s } : { ok: true }),
      () => reply({ ok: false })
    );
    return true;
  }
});
