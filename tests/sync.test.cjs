// Run with Node.js on Windows. No API key, user data or network required.
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');

const root = path.resolve(__dirname, '..');
const html = fs.readFileSync(path.join(root, 'dayfold.html'), 'utf8');
const script = html.split('<script>')[1].split('</script>')[0];
const context = {};
vm.runInNewContext(script.slice(0, script.indexOf('const $=id=>')), context);
const { DayMerge } = context;

const days = {'2026-01-01': {
  goal: 'literal \\[ and \\] and \\*', run: '任务 *', detail: '任'.repeat(50),
  marks: {detail: [[26,48,11]]}
}};
const local = DayMerge.encode(days);
const wire = DayMerge.encode(days, true);
assert(Array.isArray(JSON.parse(local).days['2026-01-01'].marks.detail));
assert(!/[\[\]]/.test(wire), 'Markdown must not see array delimiters');
assert(DayMerge.same(days, DayMerge.decode(wire)));
assert(DayMerge.same(days, DayMerge.decode(local)));
assert.deepEqual(days['2026-01-01'].marks.detail, [[26,48,11]]);

// Existing Markdown notes may escape only the opening brackets.
const original = JSON.stringify({format: 'dayfold-v2', days});
const escaped = original.replace('[[26', '\\[\\[26');
const both = escaped.replace('11]]', '11\\]\\]').replace('任务 *', '任务 \\*');
const bad = [escaped.replace('48,11', '99,11'), escaped.replace('goal', 'unknown'),
  wire.replace('48,11', '48,19'), escaped + 'extra'];
const notes = [wire, local, original, escaped, both, ...bad];
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'todolist-sync-'));
const exe = path.join(tmp, 'SyncReader.exe');
const sessionExe = path.join(tmp, 'SyncSession.exe');
function compile(output, ...files) {
  const csc = path.join(process.env.WINDIR, 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
  execFileSync(csc, ['/nologo', '/codepage:65001', '/r:System.Web.Extensions.dll',
    '/r:System.Security.dll', '/out:' + output, 'Cloud.cs', ...files], {cwd:root, stdio:'inherit'});
}
try {
  compile(exe, 'Youdao.cs', path.join(__dirname, 'SyncReader.cs'));
  const results = execFileSync(exe, {input:JSON.stringify(notes), encoding:'utf8'})
    .trim().split(/\r?\n/).map(line => JSON.parse(line));
  assert.equal(results.length, notes.length);
  for (const [i, result] of results.entries()) {
    assert.equal(result.ok, i < 5, 'Cloud validation case ' + i);
    if (result.ok) assert(DayMerge.same(days, DayMerge.decode(result.text)));
    if (i === 3 || i === 4) assert.equal(result.text, original);
  }
  console.log('PASS: legacy arrays, Markdown escapes, cloud round trip, invalid notes');

  // This executable uses an in-memory test double instead of the network client.
  compile(sessionExe, '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
    '/main:SyncSession', 'Host.cs', path.join(__dirname, 'SyncSession.cs'));
  const before = fs.readdirSync(tmp).sort();
  for (const args of [[], ['restart']]) {
    execFileSync(sessionExe, args, {cwd:tmp, stdio:'inherit'});
    assert.deepEqual(fs.readdirSync(tmp).sort(), before, 'session created a file');
  }
  console.log('PASS: legacy key deletion, memory-only auth, transient errors, logout, reconnect and process restart');
} finally {
  fs.rmSync(sessionExe, {force:true});
  fs.rmSync(exe, {force:true});
  fs.rmdirSync(tmp);
}
