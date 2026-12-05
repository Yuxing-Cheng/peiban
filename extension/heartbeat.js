// YouTube-only video state and geometry; never screenshots or form values.
// Also enforces the per-computer daily limit reported by the desktop program.
const pulseEvents = [
  'visibilitychange',
  'fullscreenchange',
  'enterpictureinpicture',
  'leavepictureinpicture',
  'play',
  'pause',
  'ended',
  'loadedmetadata'
];
let pulseTimer = 0,
  limit = null,
  overlay = null;
// After the extension is reloaded or updated, scripts left in already-open tabs lose their
// connection. Stop quietly instead of throwing "Extension context invalidated" every second.
function alive() {
  try {
    return !!chrome.runtime?.id;
  } catch {
    return false;
  }
}
function stop() {
  clearInterval(pulseTimer);
  for (const name of pulseEvents) document.removeEventListener(name, pulse, true);
  window.removeEventListener('pageshow', pulse);
  document.removeEventListener('play', enforce, true);
}
function minutes(ms) {
  const m = Math.max(0, Math.round(ms / 60000)),
    h = Math.floor(m / 60);
  return m === 0 ? '不到 1 分钟' : (h ? h + ' 小时' : '') + (m % 60 ? (m % 60) + ' 分钟' : '');
}
const warned = new Set();
function warnOnce(key, text) {
  if (warned.has(key)) return;
  warned.add(key);
  try {
    const store = 'familyUsageLimitWarned';
    const seen = JSON.parse(sessionStorage.getItem(store) || '[]');
    if (seen.includes(key)) return;
    seen.push(key);
    sessionStorage.setItem(store, JSON.stringify(seen));
  } catch {}
  const host = document.createElement('div'),
    root = host.attachShadow({ mode: 'open' }),
    box = document.createElement('div'),
    style = document.createElement('style');
  style.textContent =
    'div{position:fixed;right:24px;bottom:24px;z-index:2147483647;max-width:360px;padding:14px 18px;border-radius:12px;background:#183e37;color:#fff;font:15px/1.5 "Microsoft YaHei UI",system-ui,sans-serif;box-shadow:0 8px 30px #0005}';
  box.textContent = text;
  root.append(style, box);
  document.documentElement.append(host);
  setTimeout(() => host.remove(), 10000);
}
function showOverlay() {
  if (overlay) {
    overlay.update();
    return;
  }
  const host = document.createElement('div'),
    root = host.attachShadow({ mode: 'open' }),
    style = document.createElement('style'),
    panel = document.createElement('div'),
    title = document.createElement('h1'),
    detail = document.createElement('p'),
    button = document.createElement('button');
  style.textContent =
    ':host{all:initial}.back{position:fixed;inset:0;z-index:2147483647;background:#0f2622f2;display:flex;align-items:center;justify-content:center;font-family:"Microsoft YaHei UI",system-ui,sans-serif}.panel{max-width:520px;margin:24px;padding:32px;border-radius:20px;background:#fff;color:#182d32;text-align:center}h1{font-size:24px;margin:0 0 12px}p{font-size:15px;line-height:1.6;color:#4d6262;margin:0 0 22px}button{font:inherit;font-size:15px;padding:10px 22px;border:0;border-radius:10px;background:#176757;color:#fff;cursor:pointer}';
  const back = document.createElement('div');
  back.className = 'back';
  panel.className = 'panel';
  title.textContent = '今天这台电脑的 YouTube 时间已用完';
  button.textContent = '家长解锁…';
  button.addEventListener('click', () => {
    try {
      chrome.runtime.sendMessage({ type: 'openUnlock' }).catch(() => {});
    } catch {}
  });
  panel.append(title, detail, button);
  back.append(panel);
  root.append(style, back);
  document.documentElement.append(host);
  overlay = {
    host,
    update() {
      detail.textContent =
        '今日限额 ' +
        minutes(limit.limitMs + limit.extraMs) +
        '，已用 ' +
        minutes(limit.usedMs) +
        '。需要更多时间请找家长输入家长密码。';
    }
  };
  overlay.update();
}
function enforce() {
  if (!limit?.blocked) return;
  for (const video of document.querySelectorAll('video')) if (!video.paused) video.pause();
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  if (document.pictureInPictureElement) document.exitPictureInPicture().catch(() => {});
  showOverlay();
}
function applyLimit(next) {
  limit =
    next && next.enabled && (next.state === 'ok' || next.state === 'warn' || next.state === 'blocked')
      ? next
      : null;
  if (!limit?.blocked && overlay) {
    overlay.host.remove();
    overlay = null;
  }
  if (!limit) return;
  if (limit.blocked) {
    enforce();
    return;
  }
  for (const threshold of [2, 10])
    if (limit.remainingMs <= threshold * 60000) {
      warnOnce(
        limit.day + '|' + threshold,
        '今天这台电脑的 YouTube 时间还剩约 ' + minutes(limit.remainingMs) + '，到时视频会暂停。'
      );
      break;
    }
}
function pulse() {
  if (!alive()) {
    stop();
    return;
  }
  const video =
      document.pictureInPictureElement ||
      [...document.querySelectorAll('video')].sort((a, b) => {
        const score = v => {
          const r = v.getBoundingClientRect();
          return (
            (!v.paused && !v.ended ? 1e12 : 0) +
            Math.max(0, Math.min(innerWidth, r.right) - Math.max(0, r.left)) *
              Math.max(0, Math.min(innerHeight, r.bottom) - Math.max(0, r.top))
          );
        };
        return score(b) - score(a);
      })[0],
    r = video?.getBoundingClientRect();
  let visible = 0,
    total = 0;
  if (r && r.width > 0 && r.height > 0)
    for (let y = 0; y < 7; y++)
      for (let x = 0; x < 7; x++) {
        total++;
        const px = r.left + ((x + 0.5) * r.width) / 7,
          py = r.top + ((y + 0.5) * r.height) / 7;
        if (px < 0 || py < 0 || px >= innerWidth || py >= innerHeight) continue;
        const el = document.elementFromPoint(px, py),
          player = video.closest('#movie_player');
        if (el && (el === video || (player && el.closest('#movie_player') === player))) visible++;
      }
  try {
    chrome.runtime
      .sendMessage({
        type: 'playback',
        playing: !!video && !video.paused && !video.ended && video.readyState >= 3,
        pip: !!video && document.pictureInPictureElement === video,
        visible: document.visibilityState === 'visible',
        x: r ? r.x / innerWidth : 0,
        y: r ? r.y / innerHeight : 0,
        w: r ? r.width / innerWidth : 0,
        h: r ? r.height / innerHeight : 0,
        pageFraction: total ? visible / total : 0
      })
      .then(
        reply => {
          if (reply && 'limit' in reply) applyLimit(reply.limit);
        },
        () => {}
      );
  } catch {
    stop();
  }
}
pulseTimer = setInterval(pulse, 1000);
for (const name of pulseEvents) document.addEventListener(name, pulse, true);
document.addEventListener('play', enforce, true);
window.addEventListener('pageshow', pulse);
pulse();
