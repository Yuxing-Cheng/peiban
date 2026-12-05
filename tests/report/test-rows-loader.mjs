// report-data.js / report-rows.js hand-off in report.js: one request per key, retried after a
// failed or mismatched load, and data applied only together with its own rows.
import fs from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';
const scripts = [],
  applied = [];
const ctx = vm.createContext({
  document: { body: { append: s => scripts.push(s) }, createElement: () => ({ remove() {} }) },
  console
});
vm.runInContext(fs.readFileSync(new URL('../../src/report.js',import.meta.url), 'utf8'), ctx);
vm.runInContext('usageState = { apply: d => applied.push(d) };', Object.assign(ctx, { applied }));
const update = d => vm.runInContext('usageReportUpdate(d)', Object.assign(ctx, { d }));
const rows = (k, r) => vm.runInContext('usageReportRows(k, r)', Object.assign(ctx, { k, r }));

update({ generatedAt: 1, rowsKey: 'A' });
assert.equal(scripts.length, 1);
assert.ok(scripts[0].src.includes('report-rows.js?k=A'));
assert.equal(applied.length, 0, 'data waits for its rows');
update({ generatedAt: 2, rowsKey: 'A' });
assert.equal(scripts.length, 1, 'no second request while one is in flight');
scripts[0].onerror();
update({ generatedAt: 3, rowsKey: 'A' });
assert.equal(scripts.length, 2, 'a failed load is retried on the next refresh');
rows('B', '<tr>b</tr>');
scripts[1].onload();
assert.equal(applied.length, 0, 'rows for another key are not applied to this data');
update({ generatedAt: 4, rowsKey: 'A' });
assert.equal(scripts.length, 3, 'a mismatched load is retried');
rows('A', '<tr>a</tr>');
scripts[2].onload();
assert.equal(applied.length, 1);
assert.equal(applied[0].rows, '<tr>a</tr>');
assert.equal(applied[0].generatedAt, 4, 'the newest data is applied');
update({ generatedAt: 5, rowsKey: 'A' });
assert.equal(scripts.length, 3, 'known rows are not loaded again');
assert.equal(applied[1].rows, '<tr>a</tr>');
update({ generatedAt: 6, rows: '<tr>old</tr>' });
assert.equal(applied[2].rows, '<tr>old</tr>', 'data with inline rows (older writers) still applies');
console.log('PASS rows loader: one request per key, retry after failure or mismatch, inline rows still accepted');
