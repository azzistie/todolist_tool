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

// All three diary fields and the global tip use the same editing rules.
function indent(text, start, end, key='Tab', shift=false) {
  const edit=context.indentEdit(text,start,end,key,shift);
  if(!edit)return null;
  const {from,to,insert,selection}=edit,caret=from+insert.length;
  return [text.slice(0,from)+insert+text.slice(to),...(selection??[caret,caret])];
}
assert.deepEqual(indent('',0,0),['\t',1,1]);
assert.deepEqual(indent('前🐱后',3,3),['前🐱\t后',4,4]);
assert.deepEqual(indent('A\n \t　目标',7,7,'Enter'),['A\n \t　目标\n \t　',11,11]);
assert.deepEqual(indent('\t一二三',2,3,'Enter'),['\t一\n\t三',4,4]);
assert.equal(indent('无缩进',3,3,'Enter'),null);
assert.deepEqual(indent('甲\n乙\n丙',0,4),['\t甲\n\t乙\n丙',1,6]);
assert.deepEqual(indent('\t甲\n\t乙\n丙',1,6,'Tab',true),['甲\n乙\n丙',0,4]);
assert.deepEqual(indent('    甲\n　　乙',2,9,'Tab',true),['甲\n乙',0,3]);
assert.deepEqual(indent('\n下一行',0,1),['\t\n下一行',1,2]);
assert.equal(indent('无缩进',2,2,'Tab',true),null);
console.log('PASS: Tab and Shift+Tab, block selections, Enter, full-width spaces and Unicode carets');

const days = {'2026-01-01': {
  goal: 'literal \\[ and \\] and \\*', run: '任务 *', detail: '任'.repeat(50),
  marks: {detail: [[26,48,11]]}
}};
const data = {days, tip:''};
const local = DayMerge.encode(data);
const wire = DayMerge.encode(data, true);
assert(!Object.hasOwn(JSON.parse(wire), 'tip'));
assert(Array.isArray(JSON.parse(local).days['2026-01-01'].marks.detail));
assert(!/[\[\]]/.test(wire), 'Markdown must not see array delimiters');
assert(DayMerge.same(data, DayMerge.decode(wire)));
assert(DayMerge.same(data, DayMerge.decode(local)));
assert.deepEqual(days['2026-01-01'].marks.detail, [[26,48,11]]);

const tip = '长期目标 📝\n* 第一项 [1]  \\* </textarea>\n';
const withTip = {days, tip};
const tipWire = DayMerge.encode(withTip, true);
assert(!/[\[\]*<>]/.test(tipWire));
assert(DayMerge.same(withTip, DayMerge.decode(tipWire)));
assert(!DayMerge.same(withTip, data));
assert.equal(context.parseBackup(tipWire).tip, tip);
assert.equal(context.parseBackup(local).tip, undefined);
for (const invalid of [null, 42, false, {}, []]) {
  const raw = JSON.stringify({format:'dayfold-v2', days, tip:invalid});
  assert.throws(()=>DayMerge.decode(raw));
  assert.throws(()=>context.parseBackup(raw));
}
assert.throws(()=>DayMerge.decode('{"format":"dayfold-v2","days":{},"tip":"one","tip":"two"}'));
const edited = structuredClone(data);
edited.days['2026-01-01'].goal = '修改日程';
for (const [left,right] of [[edited,withTip],[withTip,edited]]) {
  const merged = DayMerge.merge(data,left,right);
  assert.equal(merged.conflicts.length, 0);
  assert(DayMerge.same(merged,{days:edited.days,tip}));
}
assert.equal(DayMerge.merge(withTip, withTip, data).tip, '');
assert.equal(DayMerge.merge(null, data, withTip).tip, tip);
const conflict = DayMerge.merge(data, withTip, {days,tip:'其他内容'}).conflicts;
assert.equal(conflict.length,1);
assert.equal(conflict[0].field,'tip');
assert.equal(conflict[0].local.text,tip);
assert.equal(conflict[0].remote.text,'其他内容');
assert.equal(DayMerge.merge(withTip, data, {days,tip:'修改'}).conflicts.length,1);
console.log('PASS: shared tip, JSON backups, Markdown escaping, independent edits, conflicts and deletion');

// Existing Markdown notes may escape only the opening brackets.
const original = JSON.stringify({format: 'dayfold-v2', days});
const escaped = original.replace('[[26', '\\[\\[26');
const both = escaped.replace('11]]', '11\\]\\]').replace('任务 *', '任务 \\*');
const bad = [escaped.replace('48,11', '99,11'), escaped.replace('goal', 'unknown'),
  wire.replace('48,11', '48,19'), escaped + 'extra'];
const validNotes = [wire, local, original, escaped, both, tipWire];
const notes = [...validNotes, ...bad];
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
    assert.equal(result.ok, i < validNotes.length, 'Cloud validation case ' + i);
    if (result.ok) assert(DayMerge.same(notes[i]===tipWire?withTip:data, DayMerge.decode(result.text)));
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
