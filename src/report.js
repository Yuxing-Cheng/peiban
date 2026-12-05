// A family's own names (the order of its computers, Roblox account aliases and their order) are
// not in the program. They come from family.json on the record host, inside report-data.js.
let usageFamily = { devices: [], accounts: {}, accountOrder: [] };
function usageSetFamily(family) {
  const f = family || {},
    accounts = {};
  for (const [alias, name] of Object.entries(f.accounts || {})) accounts[alias.toLowerCase()] = String(name);
  usageFamily = {
    devices: (f.devices || []).map(d => String(d).toUpperCase()),
    accounts,
    accountOrder: (f.accountOrder || []).map(String)
  };
}
function usageRank(list, value) {
  const i = list.indexOf(value);
  return i < 0 ? list.length : i;
}
function usageAccountCompare(a, b) {
  return (
    usageRank(usageFamily.accountOrder, a) - usageRank(usageFamily.accountOrder, b) || a.localeCompare(b)
  );
}
function usageSelectedClip(data, range, days) {
  if (!days.size) return usageClip(data, range);
  const clips = [...days]
    .map(day => {
      const from = new Date(day + 'T00:00'),
        to = new Date(from);
      to.setDate(to.getDate() + 1);
      return usageClip(data, {
        from: Math.max(range.from, +from),
        to: Math.min(range.to, +to),
        valid: range.valid && Math.max(range.from, +from) < Math.min(range.to, +to)
      });
    })
    .filter(Boolean);
  return clips.length
    ? {
        seconds: clips.reduce((s, c) => s + c.seconds, 0),
        unknown: clips.some(c => c.unknown),
        estimated: clips.some(c => c.estimated)
      }
    : null;
}
function usageDeviceCompare(a, b) {
  return (
    usageRank(usageFamily.devices, a.toUpperCase()) - usageRank(usageFamily.devices, b.toUpperCase()) ||
    a.localeCompare(b)
  );
}
function usageMinutes(seconds) {
  return seconds > 0 && seconds < 60 ? '<1分钟' : Math.floor(Math.max(0, seconds) / 60) + '分钟';
}
function usageAccount(value) {
  const name = (value || '').replace(/（家长填写）/g, '').trim();
  return Object.hasOwn(usageFamily.accounts, name.toLowerCase())
    ? usageFamily.accounts[name.toLowerCase()]
    : name || '未选择账号';
}
function usagePeriodDays(period, now = new Date()) {
  const end = new Date(now),
    start = new Date(end);
  if (period === 'yesterday') {
    end.setDate(end.getDate() - 1);
    start.setTime(end.getTime());
  }
  if (period === 'week') start.setDate(start.getDate() - 6);
  if (period === 'month') start.setDate(start.getDate() - 29);
  if (period === 'year') start.setMonth(0, 1);
  return { day: period === 'all' ? '' : usageDay(start), toDay: period === 'all' ? '' : usageDay(end) };
}
function usageDailyLevel(seconds) {
  return seconds < 1800 ? 'low' : seconds <= 3600 ? 'medium' : 'high';
}
function usageDailyTotals(records) {
  const computers = new Map();
  for (const row of records) {
    if (!computers.has(row.computer)) computers.set(row.computer, new Map());
    const days = computers.get(row.computer),
      app = row.app.startsWith('Roblox') ? 'Roblox' : 'YouTube';
    const get = ms => {
      const key = usageDay(ms);
      if (!days.has(key)) days.set(key, { Roblox: 0, YouTube: 0, unknown: false, estimated: false });
      return days.get(key);
    };
    const parts = row.segments
      ? typeof row.segments === 'string'
        ? JSON.parse(row.segments)
        : row.segments
      : [row];
    for (const part of parts) {
      const start = Date.parse(part.start);
      if (!Number.isFinite(start)) continue;
      let end = Date.parse(part.end);
      const seconds = Number(part.seconds);
      if (part.seconds === '' || !Number.isFinite(seconds) || seconds < 0) {
        get(start).unknown = true;
        continue;
      }
      if (!Number.isFinite(end)) end = start + seconds * 1000;
      if (end < start) {
        get(start).unknown = true;
        continue;
      }
      if (end === start) {
        if (seconds > 0) get(start).unknown = true;
        else get(start);
        continue;
      }
      for (let from = start; from < end; ) {
        const midnight = new Date(from);
        midnight.setHours(24, 0, 0, 0);
        const to = Math.min(end, midnight.getTime()),
          clip = usageClip(part, { from, to, valid: true });
        if (clip) {
          const day = get(from);
          day[app] += clip.seconds;
          day.estimated = day.estimated || clip.estimated || (row.detail || '').includes('【估算');
        }
        from = to;
      }
    }
  }
  return computers;
}
function usageRange(v, now = new Date()) {
  const today =
    now.getFullYear() +
    '-' +
    String(now.getMonth() + 1).padStart(2, '0') +
    '-' +
    String(now.getDate()).padStart(2, '0');
  const has = !!(v.day || v.toDay || v.timeFrom || v.timeTo);
  if (!has) return { from: -Infinity, to: Infinity, valid: true };
  const startDay = v.day || v.toDay || today,
    endDay = v.toDay || startDay;
  const from = new Date(startDay + 'T' + (v.timeFrom || '00:00')).getTime();
  let to;
  if (v.timeTo) to = new Date(endDay + 'T' + v.timeTo).getTime();
  else {
    const d = new Date(endDay + 'T00:00');
    d.setDate(d.getDate() + 1);
    to = d.getTime();
  }
  return { from, to, valid: Number.isFinite(from) && Number.isFinite(to) && to > from };
}
function usageClip(data, range) {
  if (data.segments) {
    const parts = typeof data.segments === 'string' ? JSON.parse(data.segments) : data.segments;
    const clips = parts.map(part => usageClip(part, range)).filter(Boolean);
    return clips.length
      ? {
          seconds: clips.reduce((sum, c) => sum + c.seconds, 0),
          unknown: clips.some(c => c.unknown),
          estimated: clips.some(c => c.estimated)
        }
      : null;
  }
  const start = Date.parse(data.start),
    unknown = data.seconds === '',
    seconds = Number(data.seconds);
  let end = Date.parse(data.end),
    inferred = false;
  if (!Number.isFinite(start) || !range.valid) return null;
  if (unknown)
    return start >= range.from && start < range.to ? { seconds: 0, unknown: true, estimated: false } : null;
  if (!Number.isFinite(seconds) || seconds < 0) return null;
  if (!Number.isFinite(end)) {
    end = start + seconds * 1000;
    inferred = true;
  }
  if (end < range.from || start >= range.to) return null;
  const span = (end - start) / 1000,
    overlap = Math.max(0, (Math.min(end, range.to) - Math.max(start, range.from)) / 1000);
  if (overlap === 0 && !(span === 0 && start >= range.from && start < range.to)) return null;
  const full = start >= range.from && end <= range.to;
  const estimated = !full && (inferred || Math.abs(span - seconds) > 2);
  return {
    seconds: full
      ? seconds
      : estimated
        ? span > 0
          ? (seconds * overlap) / span
          : 0
        : Math.min(seconds, overlap),
    unknown: false,
    estimated
  };
}
function usageDuration(seconds) {
  seconds = Math.max(0, seconds);
  if (seconds === 0) return '0分钟';
  if (seconds < 60) return '少于1分钟';
  const minutes = Math.floor(seconds / 60),
    h = Math.floor(minutes / 60),
    m = minutes % 60;
  return (h ? h + '小时' : '') + (m ? m + '分钟' : '');
}
function usageExactDuration(seconds) {
  seconds = Math.max(0, Math.floor(seconds));
  const h = Math.floor(seconds / 3600),
    m = Math.floor(seconds / 60) % 60,
    s = seconds % 60;
  return (h ? h + '小时' : '') + (m ? m + '分' : '') + (s || (!h && !m) ? s + '秒' : '');
}
function usageDay(ms) {
  const d = new Date(ms);
  return (
    d.getFullYear() +
    '-' +
    String(d.getMonth() + 1).padStart(2, '0') +
    '-' +
    String(d.getDate()).padStart(2, '0')
  );
}
function usageMinimum(value) {
  const n = Number(value);
  return Number.isFinite(n) ? Math.max(0, Math.min(30, n)) : 10;
}
function usageDaypart(ms) {
  const hour = new Date(ms).getHours();
  return hour < 6
    ? { key: 'night', label: '凌晨' }
    : hour < 12
      ? { key: 'morning', label: '上午' }
      : hour < 18
        ? { key: 'afternoon', label: '下午' }
        : { key: 'evening', label: '晚上' };
}
function usageLength(seconds) {
  const minutes = Math.max(0, seconds / 60);
  return {
    level: minutes < 30 ? 'short' : minutes < 60 ? 'medium' : 'long',
    percent: Math.min(100, (minutes / 120) * 100)
  };
}
function usageQualifies(b, value) {
  const min = usageMinimum(value);
  return min === 0 || b.to - b.from > min * 60000;
}
function usageDeviceTone(name) {
  const known = usageFamily.devices.indexOf(name.toUpperCase());
  if (known >= 0) return known % 5;
  let hash = 0;
  for (const c of name) hash = (hash * 31 + c.charCodeAt(0)) >>> 0;
  return hash % 5;
}
function usageAxis(day) {
  const start = new Date(day + 'T00:00').getTime(),
    next = new Date(start);
  next.setDate(next.getDate() + 1);
  const end = next.getTime();
  return {
    start,
    end,
    percent: ms => Math.max(0, Math.min(100, ((ms - start) / (end - start)) * 100)),
    ticks: Array.from({ length: 25 }, (_, hour) => {
      const d = new Date(start);
      d.setHours(hour);
      return {
        hour,
        label: String(hour).padStart(2, '0') + ':00',
        position: ((d.getTime() - start) / (end - start)) * 100
      };
    })
  };
}
function usageBlocks(records, gapMs = 60000) {
  const pieces = [];
  for (const [index, row] of records.entries()) {
    const parts = row.segments
      ? typeof row.segments === 'string'
        ? JSON.parse(row.segments)
        : row.segments
      : [row];
    for (const part of parts) {
      let start = Date.parse(part.start),
        end = Date.parse(part.end);
      if (part.seconds === '' || !Number.isFinite(start) || !Number.isFinite(end) || end < start) continue;
      for (let from = start; from < end; ) {
        const midnight = new Date(from);
        midnight.setHours(24, 0, 0, 0);
        const to = Math.min(end, midnight.getTime()),
          clip = usageClip(part, { from, to, valid: true });
        if (clip)
          pieces.push({
            start: from,
            end: to,
            seconds: clip.seconds,
            estimated: clip.estimated,
            day: usageDay(from),
            computer: row.computer,
            app: row.app.startsWith('Roblox') ? 'Roblox' : 'YouTube',
            account: row.app.startsWith('Roblox') ? usageAccount(row.detail) : '',
            index,
            part: {
              ...part,
              start: new Date(from).toISOString(),
              end: new Date(to).toISOString(),
              seconds: String(clip.seconds)
            }
          });
        from = to;
      }
    }
  }
  pieces.sort(
    (a, b) =>
      (a.day + '|' + a.computer + '|' + a.app + '|' + a.account).localeCompare(
        b.day + '|' + b.computer + '|' + b.app + '|' + b.account
      ) || a.start - b.start
  );
  const blocks = [];
  for (const p of pieces) {
    let b = blocks.at(-1);
    if (
      !b ||
      b.day !== p.day ||
      b.computer !== p.computer ||
      b.app !== p.app ||
      b.account !== p.account ||
      p.start - b.end >= gapMs
    ) {
      b = {
        day: p.day,
        computer: p.computer,
        app: p.app,
        account: p.account,
        start: p.start,
        end: p.end,
        seconds: 0,
        pieces: [],
        indexes: []
      };
      blocks.push(b);
    }
    b.end = Math.max(b.end, p.end);
    b.seconds += p.seconds;
    b.pieces.push(p);
    if (!b.indexes.includes(p.index)) b.indexes.push(p.index);
  }
  return blocks.sort((a, b) => b.start - a.start);
}
// Plain-language next step for each monitoring warning shown in the device health panel.
function usageHealthHint(message) {
  const m = message || '';
  if (/扩展心跳|扩展信号|扩展未连接|页面地址无法确认/.test(m))
    return '在这台电脑的浏览器打开扩展管理页（Edge：edge://extensions，Chrome：chrome://extensions），确认“陪伴时光”（以前叫“使用时间管理”）已开启、没有错误，点“重新加载”，再刷新 YouTube 页面。';
  if (/Roblox 监控没有近期心跳/.test(m))
    return '确认屏幕右下角托盘有“陪伴时光”图标；没有的话，在这台电脑打开桌面的“陪伴时光”，它会重新启动监控。';
  if (/视频监控没有近期心跳|浏览器监控已停止/.test(m))
    return '同步程序可能已停止：在这台电脑打开桌面的“陪伴时光”，它会重新启动；不行就注销并重新登录 Windows。';
  if (/未同步/.test(m))
    return '确认这台电脑已开机、没有睡眠，并和记录主机在同一家庭网络。恢复连接后会自动补齐。';
  if (/时间异常/.test(m)) return '无需操作；本机日志恢复后会自动计入。';
  if (/尚未提供新版监控健康状态/.test(m)) return '这台电脑运行的是旧版本，请在这台电脑上升级。';
  if (/无法唯一对应|视频显示区域|可见区域检测失败/.test(m))
    return '同时打开多个同名视频窗口或画中画时可能出现；关闭多余窗口即可恢复。';
  if (/暂被占用/.test(m)) return '通常会自动恢复；持续出现时请重启电脑。';
  return '';
}
function usageClock(ms) {
  return new Date(ms).toLocaleTimeString('zh-CN', { hour12: false, hour: '2-digit', minute: '2-digit' });
}
// "自 19:20 起 · 已持续 5分钟"; earlier days include the date.
function usageSinceText(since, now = Date.now()) {
  const at = Date.parse(since);
  if (!since || !Number.isFinite(at)) return '';
  const label =
    usageDay(at) === usageDay(now)
      ? usageClock(at)
      : new Date(at).getMonth() + 1 + '月' + new Date(at).getDate() + '日 ' + usageClock(at);
  return '自 ' + label + ' 起' + (now - at >= 60000 ? ' · 已持续 ' + usageDuration((now - at) / 1000) : '');
}
// Normalised [start,end] epoch-ms intervals, sorted and non-overlapping.
function usageIntervals(list) {
  const sorted = (Array.isArray(list) ? list : [])
      .map(i => [Number(i[0]), Number(i[1])])
      .filter(([s, e]) => Number.isFinite(s) && Number.isFinite(e) && e >= s)
      .sort((a, b) => a[0] - b[0]),
    out = [];
  for (const [s, e] of sorted) {
    const last = out.at(-1);
    if (last && s <= last[1]) last[1] = Math.max(last[1], e);
    else out.push([s, e]);
  }
  return out;
}
function usageIntersect(a, b) {
  const out = [];
  let i = 0,
    j = 0;
  while (i < a.length && j < b.length) {
    const s = Math.max(a[i][0], b[j][0]),
      e = Math.min(a[i][1], b[j][1]);
    if (e > s) out.push([s, e]);
    if (a[i][1] < b[j][1]) i++;
    else j++;
  }
  return out;
}
// Seconds per local day, split at midnight.
function usageCoverageDays(intervals) {
  const days = new Map();
  for (const [s, e] of intervals)
    for (let from = s; from < e; ) {
      const midnight = new Date(from);
      midnight.setHours(24, 0, 0, 0);
      const to = Math.min(e, midnight.getTime()),
        key = usageDay(from);
      days.set(key, (days.get(key) || 0) + (to - from) / 1000);
      from = to;
    }
  return days;
}
// Monitor-online time: "both" means the video and Roblox monitors were running together.
function usageCoverage(coverage) {
  if (!coverage || !Number.isFinite(Number(coverage.since))) return null;
  const video = usageIntervals(coverage.video),
    roblox = usageIntervals(coverage.roblox);
  return {
    since: usageDay(Number(coverage.since)),
    both: usageCoverageDays(usageIntersect(video, roblox)),
    video: usageCoverageDays(video),
    roblox: usageCoverageDays(roblox)
  };
}
function usageCompactHours(seconds) {
  if (seconds < 60) return '<1分钟';
  if (seconds < 3600) return Math.floor(seconds / 60) + '分钟';
  return (Math.floor(seconds / 360) / 10).toFixed(1).replace(/\.0$/, '') + '小时';
}
function usageLimitText(limit) {
  if (!limit) return '';
  if (!limit.enabled) return '未设置 YouTube 每日限额';
  if (limit.state === 'unknown') return 'YouTube 限额状态暂不可用';
  const allowance = usageDuration((Number(limit.limitMs) || 0) / 1000),
    extra = Number(limit.extraMs) > 0 ? ' + 追加 ' + usageDuration(limit.extraMs / 1000) : '';
  if (limit.blocked) return '今日 YouTube 时间已用完（限额 ' + allowance + extra + '）';
  return '限额 ' + allowance + extra + ' · 剩余 ' + usageDuration((Number(limit.remainingMs) || 0) / 1000);
}
let usageState = null,
  usageRows = null,
  usagePending = null,
  usageRowsLoading = null;
// report-data.js calls this on first load and on every in-place refresh. The records live in
// report-rows.js, which changes only when a session changes; it is loaded only for a new rowsKey.
function usageReportUpdate(data) {
  if (typeof document === 'undefined' || !data) return;
  if (data.family) usageSetFamily(data.family);
  if (!('rows' in data) && data.rowsKey != null) {
    if (!usageRows || usageRows.key !== data.rowsKey) {
      usagePending = data;
      if (usageRowsLoading === data.rowsKey) return;
      // One request per key at a time; a failed or mismatched load is retried on the next refresh.
      const key = (usageRowsLoading = data.rowsKey),
        script = document.createElement('script');
      script.src = 'report-rows.js?k=' + encodeURIComponent(key);
      script.onload = script.onerror = () => {
        script.remove();
        if (usageRowsLoading === key) usageRowsLoading = null;
      };
      document.body.append(script);
      return;
    }
    data = { ...data, rows: usageRows.rows };
  }
  if (!usageState) usageState = usageStart();
  usageState.apply(data);
}
function usageReportRows(key, rows) {
  usageRows = { key, rows };
  const data = usagePending;
  if (data && data.rowsKey === key) {
    usagePending = null;
    usageReportUpdate(data);
  }
}
function usageStart() {
  const controls = Object.fromEntries(
    ['computer', 'app', 'query', 'day', 'toDay', 'timeFrom', 'timeTo', 'gap', 'minMinutes', 'period'].map(
      k => [k, document.getElementById(k)]
    )
  );
  const tbody = document.querySelector('tbody'),
    cardsHost = document.querySelector('.cards'),
    overviewHost = document.getElementById('overviewHost');
  let rows = [],
    records = [],
    dailyTotals = new Map(),
    devices = [],
    coverage = new Map(),
    generatedAt = 0,
    lastRows = null,
    windowStart = 0,
    started = false;
  let selectedDays = new Set(),
    dragState = null,
    suppressCalendarClick = 0;
  const saveDays = () => {
    try {
      sessionStorage.setItem('usageSelectedDays', JSON.stringify([...selectedDays]));
    } catch {}
  };
  const betweenDays = (a, b) => {
    const result = [];
    for (
      let d = new Date((a < b ? a : b) + 'T12:00');
      usageDay(d) <= (a > b ? a : b);
      d.setDate(d.getDate() + 1)
    )
      result.push(usageDay(d));
    return result;
  };
  function setPeriod() {
    const period = controls.period.value;
    if (period === 'custom') return;
    const dates = usagePeriodDays(period);
    controls.day.value = dates.day;
    controls.toDay.value = dates.toDay;
    controls.timeFrom.value = '';
    controls.timeTo.value = '';
  }
  const paintSelection = () => {
    for (const c of calendar.querySelectorAll('.calendar-day')) {
      const active =
        selectedDays.has(c.dataset.day) &&
        (!controls.computer.value || controls.computer.value === c.dataset.computer);
      c.classList.toggle('calendar-selected', active);
      c.setAttribute('aria-pressed', String(active));
    }
  };
  function commitDays(computer) {
    controls.computer.value = '';
    controls.app.value = '';
    if (!selectedDays.size) {
      controls.period.value = 'today';
      setPeriod();
      saveDays();
      filter();
      return;
    }
    const days = [...selectedDays].sort();
    controls.period.value = 'custom';
    controls.day.value = days[0] || '';
    controls.toDay.value = days.at(-1) || '';
    controls.app.value = controls.query.value = controls.timeFrom.value = controls.timeTo.value = '';
    controls.minMinutes.value = '0';
    saveDays();
    filter();
  }
  document.addEventListener?.('pointerup', () => {
    if (!dragState) return;
    const drag = dragState;
    dragState = null;
    if (drag.moved) {
      suppressCalendarClick = Date.now() + 400;
      commitDays(drag.computer);
    }
  });
  document.addEventListener?.('pointercancel', () => {
    if (dragState) {
      selectedDays = dragState.base;
      dragState = null;
      paintSelection();
    }
  });
  const clock = usageClock;
  const exactClock = ms =>
    new Date(ms).toLocaleTimeString('zh-CN', {
      hour12: false,
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit'
    });
  const when = iso => {
    const at = Date.parse(iso);
    return Number.isFinite(at)
      ? new Date(at).getMonth() + 1 + '月' + new Date(at).getDate() + '日 ' + clock(at)
      : '—';
  };
  const make = (tag, cls, text) => {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = text;
    return n;
  };
  const deviceBadge = name => make('span', 'device-badge device-tone-' + usageDeviceTone(name), name);
  const appBadge = name =>
    make('span', 'app-badge ' + (name.startsWith('Roblox') ? 'app-game' : 'app-video'), name);
  const durationBadge = seconds => {
    const length = usageLength(seconds),
      badge = make('span', 'session-duration minute-duration length-' + length.level),
      minutes = seconds > 0 && seconds < 60 ? '<1' : String(Math.max(0, Math.floor(seconds / 60)));
    badge.append(
      make('span', 'duration-label', '时长'),
      make('span', 'duration-number', minutes),
      make('span', 'duration-unit', '分钟')
    );
    const meter = make('span', 'duration-meter'),
      fill = make('span', 'duration-fill');
    fill.style.width = length.percent + '%';
    meter.append(fill);
    meter.setAttribute('aria-hidden', 'true');
    badge.append(meter);
    badge.setAttribute(
      'aria-label',
      seconds > 0 && seconds < 60 ? '时长少于1分钟' : '时长' + minutes + '分钟'
    );
    badge.title = '长度按120分钟比例显示；超过120分钟保持满格，数字显示实际分钟数';
    return badge;
  };
  const periodBadge = (from, to) => {
    const first = usageDaypart(from),
      last = usageDaypart(Math.max(from, to - 1)),
      badge = make('span', 'session-clock period-' + first.key);
    badge.append(
      make('span', 'period-label', first.label + (last.key !== first.key ? ' → ' + last.label : '')),
      make('strong', 'period-time', clock(from) + '–' + clock(to))
    );
    return badge;
  };

  const header = document.querySelector('header');
  header.classList.add('family-hero');
  header.innerHTML = `<div class="hero-copy"><h1>家庭使用记录</h1><p>游戏的快乐，视频的探索，把每一天留成看得见的时光。</p></div><svg class="hero-art" viewBox="0 0 64 64" aria-hidden="true"><circle cx="32" cy="32" r="30" fill="#e1eee6"/><rect x="14" y="17" width="36" height="24" rx="5" fill="#285a50"/><rect x="17" y="20" width="30" height="18" rx="3" fill="#edf4ee"/><path d="M29 24l8 5-8 5z" fill="#df8f79"/><path d="M28 41h8l2 6h-12z" fill="#285a50"/></svg>`;
  const toolbar = document.querySelector('.toolbar'),
    advanced = make('details', 'advanced-filters');
  advanced.append(make('summary', '', '更多筛选'));
  const extra = make('div', 'advanced-fields');
  for (const key of ['day', 'toDay', 'gap', 'query', 'minMinutes'])
    extra.append(controls[key].closest('label'));
  advanced.append(extra);
  toolbar.append(advanced);
  let expanded = new Set();
  try {
    expanded = new Set(JSON.parse(sessionStorage.getItem('usageExpanded') || '[]'));
  } catch {}
  function rememberDetails(details, key) {
    details.open = expanded.has(key);
    details.addEventListener('toggle', () => {
      if (!details.isConnected) return;
      if (details.open) expanded.add(key);
      else expanded.delete(key);
      try {
        sessionStorage.setItem('usageExpanded', JSON.stringify([...expanded]));
      } catch {}
    });
  }
  rememberDetails(document.getElementById('rawDetails'), 'raw');
  let openHealth = new Set();
  try {
    openHealth = new Set(JSON.parse(sessionStorage.getItem('usageHealthOpen') || '[]'));
  } catch {}
  let deviceOrder = {};
  try {
    deviceOrder = JSON.parse(sessionStorage.getItem('usageDeviceOrder') || '{}');
  } catch {}
  const calendar = make('section', 'usage-calendar');
  cardsHost.after(calendar);
  let calendarAnchor = usageDay(Date.now()),
    calendarMode = 'week';
  try {
    calendarMode = sessionStorage.getItem('calendarMode') || 'week';
    calendarAnchor = sessionStorage.getItem('calendarAnchor') || calendarAnchor;
  } catch {}

  function renderOverview() {
    const now = new Date(),
      today = usageDay(now),
      all = { Roblox: 0, YouTube: 0 },
      week = [];
    for (const days of dailyTotals.values())
      for (const d of days.values()) for (const app of ['Roblox', 'YouTube']) all[app] += d[app];
    for (let i = 6; i >= 0; i--) {
      const date = new Date(now.getFullYear(), now.getMonth(), now.getDate() - i),
        day = usageDay(date),
        item = { day, date, Roblox: 0, YouTube: 0, unknown: false, unrecorded: 0, tracked: 0 };
      for (const device of devices) {
        const d = (dailyTotals.get(device.computer) || new Map()).get(day);
        if (d) {
          item.Roblox += d.Roblox;
          item.YouTube += d.YouTube;
          item.unknown = item.unknown || d.unknown;
        }
        const cov = coverage.get(device.computer);
        if (cov && day >= cov.since) {
          item.tracked++;
          if (day < today && !(cov.both.get(day) > 0)) item.unrecorded++;
        }
      }
      week.push(item);
    }
    const todays = week[6],
      section = make('section', 'overview'),
      first = make('div', 'overview-today');
    first.append(
      make('small', '', `今天 · ${now.getMonth() + 1}月${now.getDate()}日`),
      make('p', 'value', usageDuration(todays.Roblox + todays.YouTube)),
      make(
        'p',
        'overview-split',
        `Roblox ${usageDuration(todays.Roblox)} · YouTube ${usageDuration(todays.YouTube)}`
      ),
      make(
        'small',
        'overview-total',
        `${devices.length} 台电脑 · 历史累计 Roblox ${usageDuration(all.Roblox)}，YouTube ${usageDuration(all.YouTube)}`
      )
    );
    const chart = make('div', 'overview-week'),
      top = Math.max(60, ...week.map(w => w.Roblox + w.YouTube)),
      bars = make('div', 'week-bars');
    chart.append(make('small', '', '最近 7 天'));
    for (const w of week) {
      const total = w.Roblox + w.YouTube,
        missing = w.tracked > 0 && w.unrecorded === w.tracked && total === 0,
        col = make('div', 'week-col' + (w.day === today ? ' is-today' : '')),
        stack = make('div', 'week-stack');
      for (const app of ['YouTube', 'Roblox'])
        if (w[app] > 0) {
          const seg = make('span', app === 'Roblox' ? 'week-seg calendar-game' : 'week-seg calendar-video');
          seg.style.height = Math.max(2, (w[app] / top) * 100) + '%';
          stack.append(seg);
        }
      col.append(
        make(
          'span',
          'week-value',
          missing
            ? '未记录'
            : !total && !w.tracked
              ? '—'
              : total
                ? usageCompactHours(total) + (w.unknown ? '+' : '')
                : '0'
        ),
        stack,
        make('span', 'week-label', w.day === today ? '今天' : '日一二三四五六'[w.date.getDay()])
      );
      col.title =
        w.day +
        (missing
          ? ' · 记录程序没有运行，无法确认是否使用'
          : ' · Roblox ' +
            usageDuration(w.Roblox) +
            '，YouTube ' +
            usageDuration(w.YouTube) +
            (w.unknown ? '（含未知时长）' : '') +
            (w.unrecorded ? '（有电脑当天未记录）' : ''));
      bars.append(col);
    }
    chart.append(bars);
    section.append(first, chart);
    overviewHost.replaceChildren(section);
  }
  function healthPanel(device, issues) {
    const panel = make('div', 'health-panel');
    panel.id = 'health-' + device.computer.replace(/[^A-Za-z0-9_-]/g, '_');
    panel.setAttribute('role', 'region');
    panel.setAttribute('aria-label', device.computer + ' 监控状态');
    if (!issues.length) panel.append(make('p', 'health-ok', '记录正常，没有需要处理的问题。'));
    for (const issue of issues) {
      const item = make('div', 'health-item'),
        hint = usageHealthHint(issue.message),
        since = usageSinceText(issue.since);
      item.append(make('strong', '', issue.message));
      if (since) item.append(make('small', 'health-since', since));
      if (hint) item.append(make('p', 'health-hint', hint));
      panel.append(item);
    }
    panel.append(make('small', 'health-updated', '记录更新：' + when(device.receivedAt)));
    return panel;
  }
  function renderCards() {
    const today = usageDay(Date.now());
    cardsHost.replaceChildren();
    for (const device of [...devices].sort((a, b) => usageDeviceCompare(a.computer, b.computer))) {
      const computer = device.computer,
        days = dailyTotals.get(computer) || new Map(),
        todays = days.get(today) || { Roblox: 0, YouTube: 0 },
        issues = (device.health || []).filter(h => h && h.message);
      const card = make('article', 'card'),
        head = make('div', 'device-head'),
        button = make(
          'button',
          'device-health ' + (issues.length ? 'has-issue' : 'is-ok'),
          issues.length ? issues.length + ' 项需注意' : '记录正常'
        ),
        panel = healthPanel(device, issues);
      const summary =
        (issues.length ? issues.length + ' 项需要注意' : '记录正常') +
        ' · 记录更新：' +
        when(device.receivedAt);
      button.type = 'button';
      button.title = summary + '（点击查看详情）';
      button.setAttribute('aria-label', summary);
      button.setAttribute('aria-controls', panel.id);
      const show = open => {
        panel.hidden = !open;
        button.setAttribute('aria-expanded', String(open));
      };
      show(openHealth.has(computer));
      button.addEventListener('click', () => {
        if (openHealth.has(computer)) openHealth.delete(computer);
        else openHealth.add(computer);
        try {
          sessionStorage.setItem('usageHealthOpen', JSON.stringify([...openHealth]));
        } catch {}
        show(openHealth.has(computer));
      });
      head.append(make('h2', '', computer), button);
      card.append(head, panel);
      const metrics = make('div', 'metrics');
      for (const app of ['Roblox', 'YouTube']) {
        const metric = make('div', 'metric'),
          total = [...days.values()].reduce((s, d) => s + d[app], 0);
        metric.append(
          appBadge(app + ' · 今日'),
          make('b', '', usageDuration(todays[app])),
          make('small', '', '历史累计 ' + usageDuration(total))
        );
        if (app === 'YouTube' && device.limit) {
          const text = usageLimitText(device.limit);
          if (text)
            metric.append(
              make(
                'small',
                'limit-line' +
                  (device.limit.blocked
                    ? ' limit-blocked'
                    : device.limit.state === 'warn'
                      ? ' limit-warn'
                      : ''),
                text
              )
            );
        }
        metrics.append(metric);
      }
      card.append(metrics);
      const cov = coverage.get(computer);
      card.append(
        make(
          'small',
          'coverage-line',
          cov
            ? '今日陪伴 ' + usageDuration(cov.both.get(today) || 0) + '（记录程序运行的时间）'
            : '陪伴时长：这台电脑升级到新版本后开始统计'
        )
      );
      cardsHost.append(card);
    }
  }
  function renderCalendar(v) {
    calendar.replaceChildren();
    calendar.className = 'usage-calendar calendar-view-' + calendarMode;
    const first = new Date(calendarAnchor + 'T12:00'),
      last = new Date(first);
    if (calendarMode === 'week') {
      first.setDate(first.getDate() - ((first.getDay() + 6) % 7));
      last.setTime(first.getTime());
      last.setDate(last.getDate() + 6);
    } else {
      first.setDate(1);
      last.setMonth(last.getMonth() + 1, 0);
    }
    const rangeLabel =
      calendarMode === 'month'
        ? first.getFullYear() + '年' + (first.getMonth() + 1) + '月'
        : first.getMonth() +
          1 +
          '月' +
          first.getDate() +
          '日 — ' +
          (last.getMonth() + 1) +
          '月' +
          last.getDate() +
          '日';
    const heading = make('div', 'calendar-heading'),
      title = make('div', 'calendar-title'),
      nav = make('div', 'calendar-nav');
    title.append(make('h2', '', '每日用时'), make('span', 'calendar-range', rangeLabel));
    const previous = make('button', '', '‹'),
      next = make('button', '', '›'),
      today = make('button', 'calendar-reset', '今天'),
      date = make('input', 'calendar-month'),
      mode = make('select');
    date.type = 'date';
    date.value = calendarAnchor;
    date.setAttribute('aria-label', '日历日期');
    for (const [value, label] of [
      ['week', '周历'],
      ['month', '月历']
    ]) {
      const option = make('option', '', label);
      option.value = value;
      mode.append(option);
    }
    mode.value = calendarMode;
    mode.setAttribute('aria-label', '日历视图');
    const redraw = () => {
      try {
        sessionStorage.setItem('calendarMode', calendarMode);
        sessionStorage.setItem('calendarAnchor', calendarAnchor);
      } catch {}
      renderCalendar(v);
    };
    mode.addEventListener('change', () => {
      calendarMode = mode.value;
      redraw();
    });
    date.addEventListener('change', () => {
      if (date.value) {
        calendarAnchor = date.value;
        redraw();
      }
    });
    const shift = n => {
      const d = new Date(calendarAnchor + 'T12:00');
      if (calendarMode === 'week') d.setDate(d.getDate() + 7 * n);
      else {
        d.setDate(1);
        d.setMonth(d.getMonth() + n);
      }
      calendarAnchor = usageDay(d);
      redraw();
    };
    previous.type = next.type = today.type = 'button';
    previous.title = '上一' + (calendarMode === 'week' ? '周' : '月');
    next.title = '下一' + (calendarMode === 'week' ? '周' : '月');
    previous.setAttribute('aria-label', previous.title);
    next.setAttribute('aria-label', next.title);
    previous.addEventListener('click', () => shift(-1));
    next.addEventListener('click', () => shift(1));
    today.addEventListener('click', () => {
      calendarAnchor = usageDay(Date.now());
      selectedDays = new Set([calendarAnchor]);
      controls.computer.value = controls.app.value = '';
      controls.period.value = 'today';
      setPeriod();
      saveDays();
      try {
        sessionStorage.setItem('calendarAnchor', calendarAnchor);
      } catch {}
      filter();
    });
    nav.append(previous, date, next, today, mode);
    heading.append(title, nav);
    calendar.append(heading);
    const legend = make('div', 'calendar-legend');
    legend.append(appBadge('Roblox'), appBadge('YouTube'));
    calendar.append(legend);

    const computers = [...new Set([...dailyTotals.keys(), ...devices.map(d => d.computer)])].sort(
        usageDeviceCompare
      ),
      host = make('div', 'calendar-columns'),
      todayKey = usageDay(Date.now());
    calendar.append(host);
    for (const computer of computers) {
      const card = make('article', 'calendar-computer device-tone-' + usageDeviceTone(computer)),
        days = dailyTotals.get(computer) || new Map(),
        cov = coverage.get(computer),
        head = make('div', 'calendar-device-head');
      let sum = 0;
      for (let d = new Date(first); d <= last; d.setDate(d.getDate() + 1)) {
        const data = days.get(usageDay(d));
        if (data) sum += data.Roblox + data.YouTube;
      }
      head.append(
        deviceBadge(computer),
        make(
          'span',
          'calendar-period-total',
          (calendarMode === 'week' ? '本周' : '本月') + ' ' + usageDuration(sum)
        )
      );
      card.append(head);
      const grid = make('div', 'calendar-grid');
      for (const w of ['一', '二', '三', '四', '五', '六', '日'])
        grid.append(make('span', 'calendar-weekday', w));
      if (calendarMode === 'month')
        for (let i = 0; i < (first.getDay() + 6) % 7; i++) grid.append(make('span', 'calendar-spacer'));
      for (let d = new Date(first); d <= last; d.setDate(d.getDate() + 1)) {
        const day = usageDay(d),
          data = days.get(day),
          total = data ? data.Roblox + data.YouTube : 0,
          cell = make('button', 'calendar-day ' + (data && !data.unknown ? usageDailyLevel(total) : 'none'));
        cell.type = 'button';
        const dateLine = make('span', 'calendar-date-line');
        dateLine.append(make('span', 'calendar-date', String(d.getDate())));
        if (day === todayKey) dateLine.append(make('span', 'calendar-today-label', '今天'));
        cell.append(dateLine);
        cell.classList.toggle('calendar-today', day === todayKey);
        cell.classList.toggle('calendar-future', day > todayKey);
        // Older records are archived on the computer, not deleted: never show them as no use.
        if (windowStart && day < usageDay(new Date(windowStart))) {
          cell.classList.add('none');
          cell.append(make('span', 'calendar-coverage calendar-offline', '已归档'));
          cell.title = day + ' · ' + computer + ' · 超过 90 天的记录已归档，不在报告中计算';
          cell.setAttribute('aria-label', cell.title);
          cell.dataset.day = day;
          cell.dataset.computer = computer;
          cell.disabled = true;
          grid.append(cell);
          continue;
        }
        cell.classList.toggle(
          'calendar-selected',
          (!v.computer || v.computer === computer) &&
            (selectedDays.size ? selectedDays.has(day) : !!v.day && v.day === v.toDay && day === v.day)
        );
        if (data) {
          cell.append(make('strong', 'calendar-total', data.unknown ? '待确认' : usageMinutes(total)));
          const meter = make('span', 'calendar-meter');
          meter.setAttribute('aria-hidden', 'true');
          for (const app of ['Roblox', 'YouTube']) {
            const bar = make('span', app === 'Roblox' ? 'calendar-game' : 'calendar-video');
            bar.style.width = (total ? (data[app] / total) * 100 : 0) + '%';
            meter.append(bar);
          }
          cell.append(meter);
          for (const app of ['Roblox', 'YouTube']) {
            const line = make('span', 'calendar-app');
            line.append(
              make(
                'span',
                app === 'Roblox'
                  ? 'calendar-app-name calendar-game-name'
                  : 'calendar-app-name calendar-video-name',
                app
              ),
              make('span', '', usageMinutes(data[app]))
            );
            cell.append(line);
          }
          if (data.unknown) cell.append(make('span', 'calendar-quality', '含未知时长'));
        }
        // Coverage separates "no use" from "not monitored"; days before tracking began show nothing.
        let coverageNote = '';
        if (cov && day >= cov.since && day <= todayKey) {
          const both = cov.both.get(day) || 0;
          if (both > 0) {
            cell.append(make('span', 'calendar-coverage', '陪伴 ' + usageCompactHours(both)));
            coverageNote =
              ' · 陪伴时长（视频与 Roblox 记录程序同时运行的时间） ' +
              usageExactDuration(both) +
              '（视频 ' +
              usageExactDuration(cov.video.get(day) || 0) +
              '，Roblox ' +
              usageExactDuration(cov.roblox.get(day) || 0) +
              '）';
          } else if (day < todayKey || !data) {
            cell.append(make('span', 'calendar-coverage calendar-offline', '未记录'));
            coverageNote = ' · 记录程序没有运行，无法确认是否使用';
          }
        }
        cell.title =
          day +
          ' · ' +
          computer +
          (data
            ? ' · Roblox ' +
              usageExactDuration(data.Roblox) +
              ' · YouTube ' +
              usageExactDuration(data.YouTube) +
              (data.unknown ? ' · 含未知时长' : '')
            : '') +
          coverageNote;
        cell.setAttribute('aria-label', cell.title);
        cell.dataset.day = day;
        cell.dataset.computer = computer;
        cell.setAttribute(
          'aria-pressed',
          String(selectedDays.has(day) && (!v.computer || v.computer === computer))
        );
        cell.addEventListener('pointerdown', e => {
          if (e.button !== 0 || e.pointerType === 'touch') return;
          dragState = {
            start: day,
            computer,
            base: new Set(selectedDays),
            add: e.ctrlKey || e.metaKey,
            moved: false
          };
        });
        cell.addEventListener('pointerenter', () => {
          if (!dragState || dragState.computer !== computer) return;
          dragState.moved = dragState.moved || day !== dragState.start;
          if (dragState.moved) {
            selectedDays = new Set([
              ...(dragState.add ? dragState.base : []),
              ...betweenDays(dragState.start, day)
            ]);
            paintSelection();
          }
        });
        cell.addEventListener('click', e => {
          if (Date.now() < suppressCalendarClick) return;
          if (e.ctrlKey || e.metaKey) {
            if (selectedDays.has(day)) selectedDays.delete(day);
            else selectedDays.add(day);
          } else selectedDays = new Set([day]);
          commitDays(computer);
        });
        grid.append(cell);
      }
      if (calendarMode === 'month') {
        const remainder = (((first.getDay() + 6) % 7) + last.getDate()) % 7;
        for (let i = remainder; i > 0 && i < 7; i++) grid.append(make('span', 'calendar-spacer'));
      }
      card.append(grid);
      host.append(card);
    }
  }
  function renderBlocks(v, range) {
    const blocks = usageBlocks(records, Number(v.gap || 60) * 1000),
      host = document.getElementById('continuousBlocks');
    host.replaceChildren();
    for (const r of rows) r.querySelector('.continuous').textContent = '时间待确认';
    for (const b of blocks)
      for (const i of b.indexes) {
        const cell = rows[i].querySelector('.continuous'),
          label = `${clock(b.start)}–${clock(b.end)}\n跨度 ${usageDuration((b.end - b.start) / 1000)}\n记录 ${usageDuration(b.seconds)}`;
        cell.textContent = cell.textContent === '时间待确认' ? label : cell.textContent + '\n' + label;
      }
    const days = new Map();
    for (const b of blocks) {
      if (selectedDays.size && !selectedDays.has(b.day)) continue;
      if ((v.computer && b.computer !== v.computer) || (v.app && b.app !== v.app)) continue;
      if (
        v.query &&
        !b.indexes.some(i =>
          (records[i].detail + ' ' + records[i].computer + ' ' + records[i].app)
            .toLowerCase()
            .includes(v.query.toLowerCase().trim())
        )
      )
        continue;
      const clips = b.pieces
        .filter(p => !rows[p.index].hidden)
        .map(p => ({ p, clip: usageClip(p.part, range) }))
        .filter(x => x.clip);
      if (!clips.length) continue;
      const seconds = clips.reduce((s, x) => s + x.clip.seconds, 0);
      const from = Math.max(Math.min(...clips.map(x => x.p.start)), range.from),
        to = Math.min(Math.max(...clips.map(x => x.p.end)), range.to);
      if (!days.has(b.day)) days.set(b.day, []);
      days.get(b.day).push({ ...b, seconds, from, to, indexes: b.indexes.filter(i => !rows[i].hidden) });
    }
    const months = new Map();
    for (const [day, items] of days) {
      const month = day.slice(0, 7);
      if (!months.has(month)) months.set(month, { Roblox: 0, YouTube: 0, days: 0 });
      const m = months.get(month);
      m.days++;
      for (const b of items) m[b.app] += b.seconds;
    }
    const monthHosts = new Map();
    if (months.size > 1) {
      for (const [month, m] of months) {
        const group = make('details', 'history-months');
        group.append(
          make(
            'summary',
            '',
            `${month} · ${m.days} 天有记录 · Roblox ${usageDuration(m.Roblox)} · YouTube ${usageDuration(m.YouTube)}`
          )
        );
        rememberDetails(group, 'month|' + month);
        host.append(group);
        monthHosts.set(month, group);
      }
    }
    for (const [day, items] of days) {
      const section = make('details', 'day-blocks day-disclosure'),
        totals = { Roblox: 0, YouTube: 0 };
      for (const b of items) totals[b.app] += b.seconds;
      const visibleItems = items.filter(b => usageQualifies(b, v.minMinutes)),
        heading = make('summary', 'day-heading');
      heading.append(
        make('strong', '', day),
        make(
          'span',
          'muted',
          Object.entries(totals)
            .filter(([, s]) => s > 0)
            .map(([app, s]) => app + ' ' + usageDuration(s))
            .join('　 /　 ')
        )
      );
      section.append(heading);
      section.open = true;
      section.addEventListener('toggle', () => {
        if (!section.isConnected) return;
        if (section.open) expanded.add('day|' + day);
        else expanded.delete('day|' + day);
        try {
          sessionStorage.setItem('usageExpanded', JSON.stringify([...expanded]));
        } catch {}
      });
      const populate = () => {
        if (section.dataset.loaded) return;
        section.dataset.loaded = 'true';
        const timeline = make('div', 'day-timeline'),
          axis = usageAxis(day),
          hours = make('div', 'track-hours');
        timeline.setAttribute('aria-label', day + ' 00:00 至 24:00 全天使用分布，每小时一个刻度');
        const legend = make('div', 'timeline-legend');
        legend.append(appBadge('Roblox'), appBadge('YouTube'));
        timeline.append(legend);
        for (const tick of axis.ticks) {
          const label = make('span', 'hour-label' + (tick.hour % 3 ? ' minor-hour' : ''), tick.label);
          label.style.left = tick.position + '%';
          if (tick.hour === 0) label.classList.add('first-hour');
          if (tick.hour === 24) label.classList.add('last-hour');
          hours.append(label);
        }
        timeline.append(hours);
        const panels = new Map(),
          buttons = new Map(),
          sessions = make('div', 'day-sessions');
        const order = deviceOrder[day] || [];
        function arrange() {
          sessions.replaceChildren();
          for (const name of [...order].sort(usageDeviceCompare))
            if (panels.has(name)) sessions.append(panels.get(name));
          for (const [name, button] of buttons)
            button.setAttribute('aria-expanded', String(order.includes(name)));
        }
        for (const computer of [...new Set(items.map(b => b.computer))].sort(usageDeviceCompare)) {
          const panel = make('section', 'computer-sessions');
          panel.append(deviceBadge(computer));
          panels.set(computer, panel);
          const lane = make('div', 'timeline-lane'),
            label = make('div', 'timeline-device-label');
          label.append(deviceBadge(computer));
          lane.append(label);
          const track = make('button', 'day-track');
          track.type = 'button';
          track.setAttribute('aria-label', computer + ' 全天时间条，点击展开或收起使用明细');
          track.setAttribute('aria-expanded', String(order.includes(computer)));
          track.title = '点击时间条展开 / 收起明细';
          track.addEventListener('click', () => {
            const index = order.indexOf(computer);
            if (index < 0) order.push(computer);
            else order.splice(index, 1);
            deviceOrder[day] = order;
            try {
              sessionStorage.setItem('usageDeviceOrder', JSON.stringify(deviceOrder));
            } catch {}
            arrange();
          });
          buttons.set(computer, track);
          for (const tick of axis.ticks) {
            const mark = make('i', 'hour-tick');
            mark.style.left = tick.position + '%';
            track.append(mark);
          }
          for (const b of items.filter(b => b.computer === computer)) {
            const bar = make('span', 'usage-bar ' + (b.app === 'Roblox' ? 'game-bar' : 'video-bar'));
            const left = axis.percent(b.from),
              right = axis.percent(b.to);
            bar.style.left = left + '%';
            bar.style.width = right - left + '%';
            bar.title =
              b.computer +
              ' · ' +
              b.app +
              ' · ' +
              clock(b.from) +
              '–' +
              clock(b.to) +
              ' · 记录 ' +
              usageDuration(b.seconds);
            bar.setAttribute('aria-label', bar.title);
            track.append(bar);
          }
          lane.append(track);
          timeline.append(lane);
        }
        section.append(timeline);
        section.append(sessions);
        for (const [computer, panel] of panels) {
          const short = items.filter(b => b.computer === computer && !usageQualifies(b, v.minMinutes)).length;
          if (short) {
            const all = make('button', 'text-button', `另有 ${short} 段短时使用 · 查看全部`);
            all.type = 'button';
            all.addEventListener('click', () => {
              controls.minMinutes.value = '0';
              filter();
            });
            panel.append(all);
          }
        }
        for (const b of visibleItems) {
          const details = make('details', 'continuous-card device-tone-' + usageDeviceTone(b.computer)),
            summary = make('summary'),
            identity = make('span', 'block-app');
          identity.append(deviceBadge(b.computer), appBadge(b.app));
          if (b.account) identity.append(make('span', 'account-name', b.account));
          summary.append(
            identity,
            periodBadge(b.from, b.to),
            durationBadge(b.seconds),
            make('small', '', b.indexes.length + ' 条记录')
          );
          details.append(summary);
          details.append(
            make(
              'p',
              'detail-note',
              `起止跨度 ${usageExactDuration((b.to - b.from) / 1000)} · 记录用时 ${usageExactDuration(b.seconds)}`
            )
          );
          const list = make('div', 'session-records');
          for (const i of b.indexes) {
            const r = records[i],
              pieces = b.pieces
                .filter(p => p.index === i)
                .map(p => ({ p, c: usageClip(p.part, range) }))
                .filter(x => x.c);
            if (!pieces.length) continue;
            const start = Math.max(range.from, Math.min(...pieces.map(x => x.p.start))),
              end = Math.min(range.to, Math.max(...pieces.map(x => x.p.end)));
            const line = make('div', 'session-record');
            line.append(
              make('span', 'time', exactClock(start) + '–' + exactClock(end)),
              make(
                'span',
                'record-title',
                r.detail.replace(/【估算[^】]*】\s*/g, '').replace(/（家长填写）/g, '')
              ),
              make('strong', '', usageExactDuration(pieces.reduce((s, x) => s + x.c.seconds, 0)))
            );
            list.append(line);
          }
          details.append(list);
          panels.get(b.computer).append(details);
          rememberDetails(details, b.day + '|' + b.computer + '|' + b.app + '|' + b.account + '|' + b.start);
        }
        arrange();
      };
      section.addEventListener('toggle', () => {
        if (section.open) populate();
      });
      if (section.open) populate();
      (monthHosts.get(day.slice(0, 7)) || host).append(section);
    }
    if (!days.size)
      host.append(make('p', 'empty', '所选范围没有可汇总的连续使用段；未知时间请查看逐条明细。'));
  }
  function filter() {
    const custom = [...controls.period.options].find(o => o.value === 'custom');
    if (custom) {
      const days = [...selectedDays].sort(),
        label =
          days.length === 1
            ? days[0]
            : days.length && betweenDays(days[0], days.at(-1)).length === days.length
              ? days[0] + ' — ' + days.at(-1)
              : days.join('、');
      custom.textContent = label || '自定义';
      controls.period.title = controls.period.value === 'custom' ? label : '';
    }

    const v = Object.fromEntries(Object.entries(controls).map(([k, c]) => [k, c.value]));
    const range = usageRange(v),
      q = v.query.trim().toLowerCase();
    let count = 0,
      unknown = 0,
      estimated = 0;
    const sums = { Roblox: 0, YouTube: 0 };
    for (const r of rows) {
      const match =
        (!v.computer || r.dataset.computer === v.computer) &&
        (!v.app || r.dataset.app.startsWith(v.app)) &&
        (!q || r.textContent.toLowerCase().includes(q));
      const clip = match ? usageSelectedClip(r.dataset, range, selectedDays) : null;
      r.hidden = !clip;
      if (clip) {
        count++;
        unknown += Number(clip.unknown);
        estimated += Number(clip.estimated);
        sums[r.dataset.app.startsWith('Roblox') ? 'Roblox' : 'YouTube'] += clip.seconds;
      }
    }
    const grouped = new Map();
    for (const r of rows) {
      if (r.hidden) continue;
      const clip = usageSelectedClip(r.dataset, range, selectedDays);
      if (!clip) continue;
      const app = r.dataset.app.startsWith('Roblox') ? 'Roblox' : 'YouTube',
        name = app === 'Roblox' ? usageAccount(r.querySelector('.titles').textContent) : r.dataset.computer,
        key = app + '|' + name;
      if (!grouped.has(key)) grouped.set(key, { app, name, seconds: 0 });
      grouped.get(key).seconds += clip.seconds;
    }
    const totalHost = document.getElementById('selectionTotals');
    totalHost.replaceChildren();
    if (range.valid) {
      for (const app of ['Roblox', 'YouTube']) {
        const entries = [...grouped.values()]
          .filter(g => g.app === app)
          .sort((a, b) =>
            app === 'YouTube' ? usageDeviceCompare(a.name, b.name) : usageAccountCompare(a.name, b.name)
          );
        if (!entries.length) continue;
        const group = make('section', 'summary-app-group'),
          metrics = make('div', 'summary-peers');
        group.append(appBadge(app));
        for (const { name, seconds } of entries) {
          const metric = make('div', 'selected-metric');
          metric.append(make('span', 'account-name', name), make('strong', '', usageDuration(seconds)));
          metrics.append(metric);
        }
        group.append(metrics);
        totalHost.append(group);
      }
    } else totalHost.textContent = '结束时间必须晚于开始时间';
    const archivedNote =
      windowStart && range.from < windowStart
        ? `报告只计算 ${usageDay(new Date(windowStart))} 起最近 90 天的记录；更早的记录已归档在本机，未删除。`
        : '';
    document.getElementById('selectionNote').textContent = [
      unknown ? `${unknown} 条时间未知，汇总不完整。` : '',
      archivedNote
    ]
      .filter(Boolean)
      .join(' ');
    document.getElementById('count').textContent = `显示 ${count} / ${rows.length} 条记录`;
    document.getElementById('empty').hidden = count !== 0;
    renderBlocks(v, range);
    renderCalendar(v);
    let unresolved = 0;
    for (const r of rows) {
      if (!r.hidden) {
        const start = Date.parse(r.dataset.start),
          end = Date.parse(r.dataset.end);
        const ungrouped = r.dataset.seconds === '' || !Number.isFinite(end) || end <= start;
        r.hidden = !ungrouped;
        if (ungrouped) unresolved++;
      }
    }
    document.getElementById('rawDetails').hidden = unresolved === 0;
    try {
      sessionStorage.setItem('usageFilters', JSON.stringify(v));
    } catch {}
  }
  function stale() {
    document.getElementById('staleReport').hidden = Date.now() - generatedAt < 60000;
  }
  // Re-load only the data file; the page, filters, scroll position and open panels stay as they are.
  function refresh() {
    if (dragState || ['INPUT', 'SELECT'].includes(document.activeElement?.tagName)) return;
    const script = document.createElement('script');
    script.src = 'report-data.js?t=' + Date.now();
    script.onload = script.onerror = () => script.remove();
    document.body.append(script);
  }
  function apply(data) {
    if (data.generatedAt === generatedAt) return;
    generatedAt = Number(data.generatedAt) || Date.now();
    windowStart = Number(data.windowStart) || 0;
    // Parsing thousands of rows is the page's main cost; skip it when the records are unchanged.
    if (data.rows !== lastRows || !rows.length) {
      lastRows = data.rows;
      tbody.innerHTML = data.rows || '';
      rows = [...tbody.querySelectorAll('tr')];
      records = rows.map(r => ({ ...r.dataset, detail: r.querySelector('.titles').textContent }));
      for (const row of rows) {
        row.cells[0].replaceChildren(deviceBadge(row.dataset.computer));
        row.cells[1].replaceChildren(appBadge(row.dataset.app));
        row.classList.add('device-tone-' + usageDeviceTone(row.dataset.computer));
      }
      dailyTotals = usageDailyTotals(records);
    }
    devices = Array.isArray(data.devices) ? data.devices.filter(d => d && d.computer) : [];
    coverage = new Map(devices.map(d => [d.computer, usageCoverage(d.coverage)]).filter(([, c]) => c));
    const known = new Set([...controls.computer.options].map(o => o.value));
    for (const name of [
      ...new Set([...rows.map(r => r.dataset.computer), ...devices.map(d => d.computer)])
    ].sort(usageDeviceCompare))
      if (!known.has(name)) {
        const o = document.createElement('option');
        o.value = name;
        o.textContent = name;
        controls.computer.append(o);
      }
    if (!started) {
      started = true;
      let saved = {};
      try {
        saved = JSON.parse(sessionStorage.getItem('usageFilters') || '{}');
      } catch {}
      for (const [key, control] of Object.entries(controls))
        if (saved[key] != null) control.value = saved[key];
      setPeriod();
      try {
        if (controls.period.value === 'custom')
          selectedDays = new Set(JSON.parse(sessionStorage.getItem('usageSelectedDays') || '[]'));
      } catch {}
      for (const [key, c] of Object.entries(controls))
        c.addEventListener('input', () => {
          if (['period', 'day', 'toDay', 'timeFrom', 'timeTo'].includes(key)) {
            selectedDays.clear();
            saveDays();
          }
          if (key === 'period') {
            setPeriod();
            if (c.value === 'custom') advanced.open = true;
          }
          if (['day', 'toDay', 'timeFrom', 'timeTo'].includes(key)) controls.period.value = 'custom';
          filter();
        });
      setInterval(stale, 3000);
      setInterval(refresh, 15000);
    }
    renderOverview();
    renderCards();
    filter();
    stale();
  }
  return { apply };
}
if (typeof document !== 'undefined' && typeof setTimeout === 'function')
  setTimeout(() => {
    if (!usageState) {
      const banner = document.getElementById('staleReport');
      if (banner) {
        banner.textContent =
          '记录数据未能加载：请确认 report-data.js 和 report-rows.js 与本页面位于同一文件夹，并检查同步程序是否仍在运行。';
        banner.hidden = false;
      }
    }
  }, 5000);
