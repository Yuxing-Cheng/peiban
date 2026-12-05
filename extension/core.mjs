export const MAX_GAP = 20000;
// What this extension and the desktop program speak (FamilySync.NativeProtocol). They are
// released separately, so each side must keep working with an older or newer other side.
export const PROTOCOL = 1;
// 'ok', or which side is behind: 'desktop-older' (also a desktop from before the number existed)
// or 'extension-older'.
export function compatibility(desktopProtocol) {
  const theirs = Number(desktopProtocol) || 0;
  return theirs === PROTOCOL ? 'ok' : theirs < PROTOCOL ? 'desktop-older' : 'extension-older';
}
export function initial() {
  return { version: 1, active: null, sessions: [], daily: {}, updatedAt: null };
}
export function ensureDevice(state) {
  if (!state.device) {
    const id = crypto.randomUUID();
    state.device = { id, name: '未命名电脑-' + id.slice(0, 6) };
  }
  if (!state.dailyByDevice) state.dailyByDevice = { legacy: { ...state.daily } };
  for (const s of [...state.sessions, ...(state.active ? [state.active] : [])]) {
    if (!s.deviceId) {
      s.deviceId = 'legacy';
      s.deviceName = '旧记录（电脑未标记）';
    }
  }
  return state;
}
export function renameDevice(state, name) {
  ensureDevice(state);
  name = String(name || '').trim();
  if (!name || name.length > 60) throw Error('电脑名称需为 1–60 个字符。');
  state.device.name = name;
  for (const s of [...state.sessions, ...(state.active ? [state.active] : [])])
    if (s.deviceId === state.device.id) s.deviceName = name;
  return state;
}
export function isYouTube(url) {
  try {
    const u = new URL(url);
    return u.protocol === 'https:' && (u.hostname === 'youtube.com' || u.hostname.endsWith('.youtube.com'));
  } catch {
    return false;
  }
}
export function dayKey(t) {
  const d = new Date(t);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
export function videoFromTab(tab) {
  if (!isYouTube(tab.url) || tab.status === 'loading') return null;
  const u = new URL(tab.url);
  const key =
    u.pathname === '/watch' ? u.searchParams.get('v') : /^\/(?:shorts|live)\/([^/]+)/.exec(u.pathname)?.[1];
  const title = String(tab.title || '')
    .replace(/\s*[-–—]\s*YouTube\s*$/i, '')
    .trim()
    .slice(0, 500);
  if (!key || !/^[A-Za-z0-9_-]{1,64}$/.test(key) || !title || title === 'YouTube') return null;
  return { key, title };
}
function credit(state, from, to) {
  while (from < to) {
    const d = new Date(from),
      next = new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1).getTime();
    const end = Math.min(to, next),
      key = dayKey(from);
    state.daily[key] = (state.daily[key] || 0) + (end - from);
    if (state.dailyByDevice) {
      const id = state.active.deviceId || 'legacy';
      const days = state.dailyByDevice[id] || (state.dailyByDevice[id] = {});
      days[key] = (days[key] || 0) + (end - from);
    }
    from = end;
  }
}
function close(state, end, status) {
  if (!state.active) return;
  state.sessions.push({ ...state.active, end, status });
  state.active = null;
}
// Foreground observations are serialized by the worker. Unknown gaps are never
// treated as proven viewing time. Service-worker suspension does not reset state.
export function observe(state, target, now, reason = 'switch') {
  if (state.active) {
    const gap = now - state.active.last;
    if (gap < 0 || gap > MAX_GAP) close(state, state.active.last, 'interrupted');
    else {
      credit(state, state.active.last, now);
      state.active.ms += gap;
      state.active.last = now;
      if (!target || target.tabId !== state.active.tabId || target.windowId !== state.active.windowId)
        close(state, now, reason === 'locked' ? 'locked' : 'ended');
    }
  }
  if (target && !state.active)
    state.active = {
      id: crypto.randomUUID(),
      tabId: target.tabId,
      windowId: target.windowId,
      start: now,
      last: now,
      ms: 0,
      ...(state.device ? { deviceId: state.device.id, deviceName: state.device.name } : {})
    };
  if (state.active && target?.video) {
    const videos = state.active.videos || (state.active.videos = []);
    const previous = videos.find(v => v.key === target.video.key);
    if (previous) {
      previous.title = target.video.title;
      previous.lastSeen = now;
    } else videos.push({ ...target.video, firstSeen: now, lastSeen: now });
  }
  state.updatedAt = now;
  return state;
}
export function recover(state, now) {
  close(state, state.active?.last, 'interrupted');
  state.updatedAt = now;
  return state;
}
