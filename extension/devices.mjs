export function snapshot(state) {
  return {
    format: 'youtube-usage-device-v1',
    exportedAt: Date.now(),
    device: state.device,
    sessions: [
      ...state.sessions,
      ...(state.active ? [{ ...state.active, end: state.active.last, status: 'snapshot' }] : [])
    ],
    daily: state.daily,
    dailyByDevice: state.dailyByDevice
  };
}
export function validateSnapshot(x) {
  if (
    !x ||
    x.format !== 'youtube-usage-device-v1' ||
    !x.device ||
    typeof x.device.id !== 'string' ||
    !/^[a-zA-Z0-9-]{1,80}$/.test(x.device.id) ||
    typeof x.device.name !== 'string' ||
    x.device.name.length > 60 ||
    !Number.isFinite(x.exportedAt) ||
    !Array.isArray(x.sessions) ||
    x.sessions.length > 100000
  )
    throw Error('不是有效的设备记录文件。');
  for (const s of x.sessions) {
    if (
      !s ||
      typeof s.id !== 'string' ||
      !Number.isFinite(s.start) ||
      !Number.isFinite(s.ms) ||
      s.ms < 0 ||
      (s.end != null && !Number.isFinite(s.end)) ||
      typeof s.status !== 'string' ||
      (s.deviceId !== x.device.id && s.deviceId !== 'legacy')
    )
      throw Error('设备记录内容不完整。');
    if (
      s.videos &&
      (!Array.isArray(s.videos) || s.videos.some(v => typeof v.title !== 'string' || v.title.length > 500))
    )
      throw Error('视频标题格式错误。');
  }
  for (const [id, days] of Object.entries(x.dailyByDevice || {})) {
    if (id !== x.device.id && id !== 'legacy') throw Error('设备标识不一致。');
    for (const [day, ms] of Object.entries(days))
      if (!/^\d{4}-\d{2}-\d{2}$/.test(day) || !Number.isFinite(ms) || ms < 0)
        throw Error('每日汇总格式错误。');
  }
  return x;
}
export function deviceTotals(state, imports, day) {
  return [
    { device: state.device, dailyByDevice: state.dailyByDevice, local: true },
    ...Object.values(imports).filter(x => x.device.id !== state.device.id)
  ].map(x => {
    const days = x.dailyByDevice?.[x.device.id] || {};
    return {
      id: x.device.id,
      name: x.device.name,
      today: days[day] || 0,
      total: Object.values(days).reduce((a, b) => a + b, 0),
      updated: x.local ? state.updatedAt : x.exportedAt,
      local: !!x.local
    };
  });
}
export function importSnapshot(imports, input, localId) {
  const x = validateSnapshot(input);
  if (x.device.id === localId) throw Error('这是本机记录，无需重复导入。');
  if (imports[x.device.id]?.exportedAt >= x.exportedAt) throw Error('已经有同一台电脑相同或更新的快照。');
  return { ...imports, [x.device.id]: x };
}
