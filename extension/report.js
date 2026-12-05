import { dayKey } from './core.mjs';
import { snapshot, importSnapshot, deviceTotals } from './devices.mjs';
let state = null,
  limit = 100,
  imports = {};
const el = id => document.getElementById(id);
el('open-lan').onclick = async () => {
  const r = await chrome.runtime.sendMessage({ type: 'openLanReport' });
  if (!r?.ok) el('lan-status').textContent = '尚未连接本机同步程序；本地记录仍会保存。请先安装局域网版本。';
};
const duration = ms => {
  const s = Math.floor(ms / 1000);
  return `${Math.floor(s / 3600)}时 ${Math.floor((s % 3600) / 60)}分 ${s % 60}秒`;
};
const when = t => new Date(t).toLocaleString('zh-CN', { hour12: false });
function rows() {
  return [
    ...(state.sessions || []),
    ...(state.active ? [{ ...state.active, end: null, status: 'running' }] : []),
    ...Object.values(imports)
      .filter(x => x.device.id !== state.device.id)
      .flatMap(x => x.sessions)
  ].sort((a, b) => b.start - a.start);
}
function status(s) {
  return (
    {
      ended: '已结束',
      locked: '锁屏停止',
      interrupted: '结束时间未知（最后确认）',
      running: '计时中 / 等待确认',
      snapshot: '导出时尚在运行（截至快照）'
    }[s] || s
  );
}
function render() {
  if (document.activeElement !== el('device-name')) el('device-name').value = state.device.name;
  el('devices').replaceChildren();
  for (const d of deviceTotals(state, imports, dayKey(Date.now()))) {
    const box = document.createElement('div');
    box.className = 'day';
    const name = document.createElement('strong');
    name.textContent = d.name + (d.local ? '（本机）' : '（导入快照）');
    box.append(name);
    const count = document.createElement('p');
    count.textContent = `今天：${duration(d.today)} · 累计：${duration(d.total)}`;
    box.append(count);
    const stamp = document.createElement('small');
    stamp.textContent = '更新：' + when(d.updated);
    box.append(stamp);
    el('devices').append(box);
  }
  el('today').textContent = duration(state.daily[dayKey(Date.now())] || 0);
  el('total').textContent = duration(Object.values(state.daily).reduce((a, b) => a + b, 0));
  const all = rows();
  el('count').textContent = all.length;
  el('sessions').replaceChildren();
  for (const s of all.slice(0, limit)) {
    const tr = document.createElement('tr');
    for (const value of [
      s.deviceName || '旧记录（电脑未标记）',
      when(s.start),
      s.end ? when(s.end) : '—',
      duration(s.ms),
      status(s.status)
    ]) {
      const td = document.createElement('td');
      td.textContent = value;
      tr.append(td);
    }
    const titles = document.createElement('td');
    titles.className = 'video-titles';
    if (s.videos?.length) {
      const list = document.createElement('ul');
      for (const video of s.videos) {
        const item = document.createElement('li');
        item.textContent = video.title;
        list.append(item);
      }
      titles.append(list);
    } else titles.textContent = '未记录标题（旧记录、非视频页或未获取到）';
    tr.append(titles);
    el('sessions').append(tr);
  }
  el('empty').hidden = all.length > 0;
  el('more').hidden = all.length <= limit;
  el('daily').replaceChildren();
  for (const [date, ms] of Object.entries(state.daily)
    .sort((a, b) => b[0].localeCompare(a[0]))
    .slice(0, 30)) {
    const d = document.createElement('div');
    d.className = 'day';
    d.textContent = date;
    const b = document.createElement('b');
    b.textContent = duration(ms);
    d.append(b);
    el('daily').append(d);
  }
  el('status').textContent =
    `已更新：${when(Date.now())} · 本机时区：${Intl.DateTimeFormat().resolvedOptions().timeZone} · 最近 30 个有记录的日期；导出包含全部时段。`;
}
async function refresh() {
  try {
    const r = await chrome.runtime.sendMessage({ type: 'report' });
    if (!r?.ok) throw Error();
    state = r.state;
    imports = (await chrome.storage.local.get('deviceImports')).deviceImports || {};
    const lan = (await chrome.storage.local.get('lanStatus')).lanStatus;
    el('lan-status').textContent = lan?.ok
      ? '本机记录已提交给同步程序。点击上方按钮查看所有电脑的自动汇总。'
      : '本机记录仍会保存；请安装或检查局域网同步程序。';
    render();
  } catch {
    el('status').textContent = '无法读取记录。请在 Chrome 扩展管理页确认“陪伴时光”已启用。';
  }
}
function download(blob, name) {
  const url = URL.createObjectURL(blob),
    a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
el('save-device').onclick = async () => {
  const r = await chrome.runtime.sendMessage({ type: 'renameDevice', name: el('device-name').value });
  if (!r?.ok) {
    el('device-message').textContent = r?.error || '保存失败';
    return;
  }
  state = r.state;
  el('device-message').textContent = '电脑名称已保存。';
  render();
};
el('export-device').onclick = async () => {
  await refresh();
  if (state)
    download(
      new Blob([JSON.stringify(snapshot(state))], { type: 'application/json' }),
      `YouTube-device-${state.device.id}-${dayKey(Date.now())}.json`
    );
};
el('import-device').onclick = () => el('device-file').click();
el('device-file').onchange = async e => {
  try {
    const file = e.target.files[0];
    if (!file) return;
    if (file.size > 20 * 1024 * 1024) throw Error('文件超过 20 MB。');
    imports = importSnapshot(imports, JSON.parse(await file.text()), state.device.id);
    await chrome.storage.local.set({ deviceImports: imports });
    render();
    el('device-message').textContent =
      '已导入另一台电脑的记录快照。重复导入更新文件会替换旧快照，不会重复累计。';
  } catch (error) {
    el('device-message').textContent = error.message;
  } finally {
    e.target.value = '';
  }
};
el('more').onclick = () => {
  limit += 100;
  render();
};
el('export').onclick = () => {
  if (!state) return;
  const q = s => {
    let value = String(s ?? '');
    if (/^[\s]*[=+@-]/.test(value)) value = "'" + value;
    return '"' + value.replaceAll('"', '""') + '"';
  };
  const records = [
    [
      'computer',
      'device_id',
      'session_id',
      'start_local',
      'end_or_last_confirmed_local',
      'start_utc',
      'end_or_last_confirmed_utc',
      'duration_seconds',
      'status',
      'video_titles'
    ],
    ...rows().map(s => [
      s.deviceName || '旧记录（电脑未标记）',
      s.deviceId || 'legacy',
      s.id,
      when(s.start),
      s.end ? when(s.end) : '',
      new Date(s.start).toISOString(),
      s.end ? new Date(s.end).toISOString() : '',
      (s.ms / 1000).toFixed(1),
      s.status,
      (s.videos || []).map(v => v.title).join('\n')
    ])
  ];
  const blob = new Blob(['\uFEFF' + records.map(r => r.map(q).join(',')).join('\r\n')], {
    type: 'text/csv;charset=utf-8'
  });
  const url = URL.createObjectURL(blob),
    a = document.createElement('a');
  a.href = url;
  a.download = `YouTube-usage-${dayKey(Date.now())}.csv`;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
};
await refresh();
setInterval(refresh, 5000);
