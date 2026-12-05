const statusLine = document.getElementById('status'),
  message = document.getElementById('message'),
  form = document.getElementById('form'),
  submit = document.getElementById('submit'),
  password = document.getElementById('password');
function minutes(ms) {
  const m = Math.max(0, Math.round((Number(ms) || 0) / 60000)),
    h = Math.floor(m / 60);
  return m === 0 ? '0 分钟' : (h ? h + ' 小时' : '') + (m % 60 ? (m % 60) + ' 分钟' : '');
}
function describe(limit) {
  if (!limit || !limit.enabled) return '这台电脑未启用 YouTube 每日限额。';
  if (limit.state === 'unknown') return '暂时无法读取今天的用时（同步程序可能未运行），目前不会暂停视频。';
  const total =
    '今日限额 ' +
    minutes(limit.limitMs) +
    (limit.extraMs > 0 ? ' + 已追加 ' + minutes(limit.extraMs) : '') +
    '，已用 ' +
    minutes(limit.usedMs);
  return total + (limit.blocked ? '，时间已用完。' : '，剩余 ' + minutes(limit.remainingMs) + '。');
}
function show(text, kind) {
  message.textContent = text;
  message.className = kind || '';
}
chrome.runtime.sendMessage({ type: 'limitStatus' }).then(
  r => {
    statusLine.textContent = r?.ok ? describe(r.limit) : r?.error || '无法读取限额状态';
  },
  () => {
    statusLine.textContent = '无法连接扩展后台，请刷新本页。';
  }
);
form.addEventListener('submit', async event => {
  event.preventDefault();
  submit.disabled = true;
  show('正在验证…');
  try {
    const r = await chrome.runtime.sendMessage({
      type: 'grantExtra',
      password: password.value,
      minutes: Number(document.getElementById('minutes').value)
    });
    password.value = '';
    if (r?.ok) {
      statusLine.textContent = describe(r.limit);
      show('已追加。回到 YouTube 后点播放即可继续观看。', 'ok');
    } else show(r?.error || '追加失败', 'error');
  } catch (error) {
    show('追加失败：' + error.message, 'error');
  } finally {
    submit.disabled = false;
  }
});
