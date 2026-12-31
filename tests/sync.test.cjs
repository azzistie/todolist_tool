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

// Only the ending timestamp names each interval. Pasted annotations can be
// stale, so derive every duration from the two timestamps in the original order.
const {timeBreakdown,durationText}=context;
const checklist=[
  '这行在第一个时间戳前',
  '2026-12-30 09:19:22 起点',
  '不统计这行',
  '2026-12-30 09:39:12 整理 [耗时：99:00:00]',
  '2026-12-30 09:56:26 计划',
  '2026-12-30 10:22:27 阅读  [耗时：00:26:01]',
  '2026-12-30 10:28:25 讨论',
  '2026-12-30 10:33:04 阅读  [耗时: 00:04:39]',
  '第二段的备注',
  '2026-12-30 10:53:33 记录',
  '2026-12-30 11:20:59 调试',
  '下一步 <A> & [B] 📝',
  '\tC:\\work\\test',
  '2026-12-30 11:50:22 总结',
  '',
  '2026-12-30 14:28:33 返回'
].join('\r\n');
const stats=timeBreakdown(checklist);
assert.equal(durationText(stats.total),'05:09:11');
assert.equal(stats.count,9);
assert.equal(stats.items.length,8);
assert(!stats.items.some(x=>x.name==='起点'));
assert.equal(stats.items[0].name,'返回');
assert.equal(durationText(stats.items[0].seconds),'02:38:11');
assert.equal(durationText(stats.items.find(x=>x.name==='整理').seconds),'00:19:50');
const reading=stats.items.find(x=>x.name==='阅读');
assert.equal(durationText(reading.seconds),'00:30:40');
assert.deepEqual(Array.from(reading.parts,p=>p.seconds),[1561,279]);
assert.equal(reading.parts[1].note,'第二段的备注');
assert.equal(stats.items.find(x=>x.name==='调试').parts[0].note,'下一步 <A> & [B] 📝\n\tC:\\work\\test');
const morning=timeBreakdown(checklist,true);
assert.equal(durationText(morning.total),'02:31:00');
assert.equal(morning.count,8);
assert(!morning.items.some(x=>x.name==='返回'));
assert.equal(timeBreakdown('').total,0);
assert.equal(timeBreakdown('2026-12-30 11:00:00 一条\n备注').count,0);
assert.equal(timeBreakdown('2026-12-31 23:59:59 开始\n2027-01-01 00:00:01 完成').total,2);
assert.equal(durationText(90001),'25:00:01');
const invalidTimes=timeBreakdown('2026-02-28 10:00:00 A\n2026-02-28 10:00:00 B\n2026-02-28 09:00:00 C\n2026-02-29 13:00:00 D\n2026-03-01 24:00:00 E');
assert.equal(invalidTimes.total,0);
assert.equal(invalidTimes.skipped,4);
console.log('PASS: timing intervals, grouped items, continuation lines, gaps, cross-midnight and invalid timestamps');

// Manual grouping is a second view. Keep source timing and all notes intact.
const {readTimeGroups,groupTimeItems,timeGroupName}=context;
const picked=new Set(['梳理接口','阅读','调试']);
assert.equal(timeGroupName(picked,new Set()),'梳理接口、阅读、调试');
picked.delete('阅读');
assert.equal(timeGroupName(picked,new Set()),'梳理接口、调试');
picked.add('阅读');
assert.equal(timeGroupName(picked,new Set()),'梳理接口、调试、阅读');
assert.equal(timeGroupName(picked,new Set(['梳理接口、调试、阅读','梳理接口、调试、阅读（2）'])),'梳理接口、调试、阅读（3）');
const longName='分析'.repeat(40);
assert.equal(timeGroupName([longName,'<测试> & 验证'],new Set()),longName+'、<测试> & 验证');
const groupRules=[
  {name:'学习 & <实践>',members:['阅读','调试']},
  {name:'其他',members:['返回','讨论']}
];
const rules=readTimeGroups(JSON.stringify(groupRules));
const originalStats=JSON.stringify(stats);
const grouped=groupTimeItems(stats.items,rules);
assert.equal(grouped.length,stats.items.length-2);
assert.equal(grouped[0].name,'其他');
assert.equal(durationText(grouped[0].seconds),'02:44:09');
const learning=grouped.find(item=>item.name==='学习 & <实践>');
assert.equal(durationText(learning.seconds),'00:58:06');
assert.equal(learning.members.find(x=>x.name==='阅读').parts[1].note,'第二段的备注');
assert.equal(groupTimeItems(morning.items,rules).find(x=>x.name==='其他').seconds,358);
for(const source of [stats,morning,timeBreakdown(checklist.replace('11:20:59','11:18:00'))]){
  const view=groupTimeItems(source.items,rules);
  assert.equal(view.reduce((sum,x)=>sum+x.seconds,0),source.total);
  const originalItems=view.flatMap(x=>x.members??[x]);
  assert.equal(originalItems.length,source.items.length);
  assert(source.items.every(x=>originalItems.includes(x)));
}
assert.equal(JSON.stringify(stats),originalStats);
assert.equal(JSON.stringify(groupTimeItems(stats.items,readTimeGroups(null))),JSON.stringify(stats.items));
assert.equal(JSON.stringify(rules),JSON.stringify(groupRules));
for(const badGroup of [
  {},[null],[{name:'',members:['阅读','调试']}],[{name:'无效',members:['阅读']}],
  [{name:'无效',members:['阅读','阅读']}],[...groupRules,{name:'重复',members:['阅读','计划']}],
  [...groupRules,{name:'其他',members:['整理','总结']}]
])assert.throws(()=>readTimeGroups(JSON.stringify(badGroup)));
console.log('PASS: manual comparison, independent groups, duration conservation and safe group validation');

// The right pie can combine whole groups and individual entries repeatedly.
const {combineTimeGroups,splitTimeGroup}=context;
const statItemKey=vm.runInContext('statItemKey',context);
assert.notEqual(statItemKey({index:0,name:'一组'}),statItemKey({name:'0'}));
const joined=combineTimeGroups(rules,new Set([0,1]),'综合');
assert.equal(joined.length,1);
assert.deepEqual(Array.from(joined[0].members),['阅读','调试','返回','讨论']);
const nested=combineTimeGroups(joined,new Set(['计划',0]),'计划、综合');
const restored=readTimeGroups(JSON.stringify(nested));
assert.deepEqual(Array.from(restored[0].members),['计划','阅读','调试','返回','讨论']);
for(const source of [morning,stats]){
  const view=groupTimeItems(source.items,restored);
  const combined=view.find(item=>item.name==='计划、综合');
  assert.equal(combined.members.length,source===morning?4:5);
  assert.equal(view.reduce((sum,x)=>sum+x.seconds,0),source.total);
  const entries=view.flatMap(x=>x.members??[x]);
  assert.equal(entries.length,source.items.length);
  assert(source.items.every(x=>entries.includes(x)));
}
const previous=splitTimeGroup(restored,0);
assert.equal(JSON.stringify(previous),JSON.stringify(joined));
assert.equal(JSON.stringify(splitTimeGroup(previous,0)),JSON.stringify(groupRules));
const mixedGroups=combineTimeGroups(rules,new Set([0,'计划']),'工作');
assert.equal(mixedGroups[0],rules[1]);
assert.deepEqual(Array.from(mixedGroups[1].members),['阅读','调试','计划']);
assert.equal(JSON.stringify(rules),JSON.stringify(groupRules));
assert.equal(JSON.stringify(stats),originalStats);
assert.throws(()=>readTimeGroups(JSON.stringify([{...rules[0],children:[rules[1]]}])));
assert.throws(()=>readTimeGroups(JSON.stringify([{...joined[0],children:[rules[0],rules[0]]}])));
console.log('PASS: repeated right-pie merges, hidden members, duration conservation and stepwise split');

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

// Changing only the color of a tip must count as a real edit, just like
// changing only the color of a diary field. Ranges use UTF-16 offsets.
const coloredTip={...withTip,tipMarks:[[0,4,2],[5,7,15]]};
const coloredWire=DayMerge.encode(coloredTip,true);
const coloredLocal=DayMerge.encode(coloredTip);
assert(!Object.hasOwn(JSON.parse(tipWire),'tipMarks'));
assert(!/[\[\]*<>]/.test(coloredWire));
assert.equal(typeof JSON.parse(coloredWire).tipMarks,'string');
assert.deepEqual(JSON.parse(coloredLocal).tipMarks,coloredTip.tipMarks);
assert.equal(JSON.stringify(context.parseBackup(coloredWire).tipMarks),JSON.stringify(coloredTip.tipMarks));
assert(!DayMerge.same(withTip,coloredTip));
assert(DayMerge.same(coloredTip,DayMerge.merge(withTip,withTip,coloredTip)));
assert(DayMerge.same(withTip,DayMerge.merge(coloredTip,withTip,coloredTip)));
const otherColor={...withTip,tipMarks:[[0,4,3]]};
const colorConflict=DayMerge.merge(withTip,coloredTip,otherColor).conflicts;
assert.equal(colorConflict.length,1);
assert.equal(colorConflict[0].field,'tip');
assert.equal(colorConflict[0].remote.marks[0][2],3);
assert.equal(colorConflict[0].local.marks[1][2],15);
const invalidTips=[
  {tipMarks:[[0,1,1]]},{tip:'',tipMarks:[[0,1,1]]},{tip,tipMarks:null},
  {tip,tipMarks:'[]'},{tip,tipMarks:'[[0,1,7]]'},{tip,tipMarks:[[0,3,2],[1,4,5]]},
  {tip,tipMarks:[[0,tip.length+1,3]]}
].map(note=>JSON.stringify({format:'dayfold-v2',days,...note}));
for(const raw of invalidTips){
  assert.throws(()=>DayMerge.decode(raw));
  assert.throws(()=>context.parseBackup(raw));
}
console.log('PASS: colored tip wire format, backups, color-only conflicts, removal and validation');

// Sizes are independent of text and marks. A column can have a width even
// when its date has no entries. Unset dimensions keep the device default.
const sized={
  ...coloredTip,tipSize:{width:740,height:612.5},
  columnWidths:{'2026-01-02':'full','2026-01-01':251},rowScales:{run:1.2,goal:.7}
};
const sizeWire=DayMerge.encode(sized,true);
const sizeOnly={days:{},tipSize:{height:514},rowScales:{detail:1.125}};
const sizeOnlyWire=DayMerge.encode(sizeOnly,true);
assert(DayMerge.same(DayMerge.decode(sizeWire),sized));
assert(DayMerge.same(DayMerge.decode(sizeOnlyWire),sizeOnly));
assert(!DayMerge.same(coloredTip,sized));
assert(!Object.hasOwn(JSON.parse(sizeOnlyWire),'tip'));
assert(!Object.hasOwn(JSON.parse(coloredWire),'columnWidths'));
assert(DayMerge.same(DayMerge.merge(null,{days:{}},sized),sized));
assert(DayMerge.same(DayMerge.merge(coloredTip,sized,coloredTip),sized));
const widthEdit={...coloredTip,tipSize:{width:740},columnWidths:{'2026-01-01':251},rowScales:{run:1.2}};
const heightEdit={...withTip,tipSize:{height:612.5},columnWidths:{'2026-01-02':'full'},rowScales:{goal:.7}};
for(const [a,b] of [[widthEdit,heightEdit],[heightEdit,widthEdit]]){
  const result=DayMerge.merge(withTip,a,b);
  assert.equal(result.conflicts.length,0);
  assert(DayMerge.same(result,sized));
}
assert(DayMerge.same(DayMerge.merge(sized,sized,coloredTip),coloredTip));
assert(DayMerge.same(DayMerge.merge(sized,widthEdit,sized),widthEdit));
const changedSizes={...sized,tipSize:{width:600},columnWidths:{'2026-01-01':'full'},rowScales:{run:1.6}};
const otherSizes={...sized,tipSize:{width:780,height:525},columnWidths:{'2026-01-01':300,'2026-01-02':215}};
for(const [base,here,there,expected] of [
  [sized,coloredTip,changedSizes,changedSizes],
  [sized,otherSizes,coloredTip,coloredTip],
  [sized,otherSizes,changedSizes,changedSizes],
  [null,otherSizes,sized,sized],
  [sized,otherSizes,sized,otherSizes],
  // Cloud width wins, but the local height and a different date still upload.
  [sized,otherSizes,{...sized,tipSize:{width:630,height:612.5}},
    {...otherSizes,tipSize:{width:630,height:525}}]
]){
  const result=DayMerge.merge(base,here,there);
  assert.equal(result.conflicts.length,0);
  assert(DayMerge.same(result,expected));
}
const mixedColors=DayMerge.merge(sized,{...otherSizes,tipMarks:[[0,4,1]]},{...changedSizes,tipMarks:[[0,4,3]]});
assert.deepEqual(Array.from(mixedColors.conflicts,c=>c.field),['tip']);
assert.equal(mixedColors.tipSize.width,600);
assert.equal(mixedColors.columnWidths['2026-01-01'],'full');
assert(DayMerge.same(DayMerge.merge(sized,otherSizes,changedSizes,{reapplyEdits:true}),
  {...otherSizes,rowScales:changedSizes.rowScales}));
console.log('PASS: automatic cloud column widths and Tip dimensions, resets, independent edits and highlight conflicts');

// Only competing edits to the same row prefer Youdao, including a reset.
const table=rowScales=>rowScales?{days:{},rowScales}:{days:{}};
const previousRows=table({goal:.8,run:1.2,detail:1.4});
const localRows=table({goal:1.1,run:1.5,detail:1.6});
const cloudRows=table({goal:1.3,detail:1.4});
for(const [base,here,there,expected] of [
  [previousRows,localRows,cloudRows,table({goal:1.3,detail:1.6})],
  [previousRows,localRows,table(),table()],
  [previousRows,table(),previousRows,table()],
  [null,table({goal:1.1}),table({goal:1.6}),table({goal:1.6})],
  [null,localRows,table(),localRows]
]){
  const result=DayMerge.merge(base,here,there);
  assert.equal(result.conflicts.length,0);
  assert(DayMerge.same(result,expected));
}
const mixed=DayMerge.merge(previousRows,{...localRows,tip:'local'},{...cloudRows,tip:'remote'});
assert.deepEqual(Array.from(mixed.conflicts,c=>c.field),['tip']);
assert.equal(mixed.rowScales.goal,1.3);
assert(!Object.hasOwn(mixed.rowScales,'run'));
// Input received while waiting for a write is a new change for the next sync.
assert(DayMerge.same(DayMerge.merge(previousRows,localRows,cloudRows,{reapplyEdits:true}),localRows));
console.log('PASS: automatic cloud row heights, resets, other edits and pending changes');
const invalidSizes=[
  {tipSize:null},{tipSize:{}},{tipSize:[]},{tipSize:{width:'540'}},{tipSize:{height:-1}},
  {tipSize:{width:100001}},{tipSize:{length:500}},{columnWidths:{'2026-02-29':100}},
  {columnWidths:{'2026-01-02':0}},{columnWidths:{'2026-01-01':'auto'}},{columnWidths:{}},
  {rowScales:{run:'full'}},{rowScales:{detail:1001}},{rowScales:{goal:true}},{rowScales:{tip:1}}
].map(value=>JSON.stringify({format:'dayfold-v2',days:{},...value}));
for(const raw of invalidSizes)assert.throws(()=>DayMerge.decode(raw));
assert.throws(()=>DayMerge.decode('{"format":"dayfold-v2","days":{},"tipSize":{"width":410,"width":520}}'));
console.log('PASS: size-only sync, legacy migration, independent edits, resets, conflicts and validation');

// Existing Markdown notes may escape only the opening brackets.
const original = JSON.stringify({format: 'dayfold-v2', days});
const escaped = original.replace('[[26', '\\[\\[26');
const both = escaped.replace('11]]', '11\\]\\]').replace('任务 *', '任务 \\*');
assert.equal(DayMerge.literalText(escaped),null);
assert.equal(DayMerge.literalText(both).days['2026-01-01'].run,'任务 \\*');

// Simulate Markdown adding one extra slash before every punctuation mark
// that cannot already form a valid JSON escape. Real backslashes must survive.
const punctuation="!#$%&'()*+,-.:;<=>?@[]^_\x60{|}~";
const sample='  中文📝\n\tC:\\work\\[1]\\*  \\n \\u002a \\"  "goal":"value" </textarea> / '+
  Array.from(punctuation,c=>'x'+c+'z').join(' ');
const special={days:{'2026-01-01':{goal:sample,run:sample,detail:sample,
  marks:{detail:[[0,4,12]]}}},tip:sample};
const safeNote=DayMerge.encode(special,true);
const oldNote=DayMerge.encode(special);
const damaged=Array.from(punctuation).reduce((s,c)=>s.replaceAll('x'+c+'z','x\\'+c+'z'),oldNote)
  .replace('[[0,4,12]]','\\[\\[0,4,12\\]\\]');
assert(DayMerge.same(special,DayMerge.decode(safeNote)));
assert.equal(context.parseBackup(safeNote).tip,sample);
assert.equal(DayMerge.literalText(safeNote),null);
const literal=DayMerge.literalText(damaged);
for(const c of punctuation){
  assert(!safeNote.includes('x'+c+'z'));
  assert(literal.tip.includes('x\\'+c+'z'));
}
assert(literal.days['2026-01-01'].goal.includes('C:\\work\\[1]\\*'));
assert.deepEqual(Array.from(literal.days['2026-01-01'].marks.detail[0]),[0,4,12]);
const badMarks=JSON.parse(wire);
badMarks.days['2026-01-01'].marks.detail='[[26,48,19]]';
const bad = [escaped.replace('48,11', '99,11'), escaped.replace('goal', 'unknown'),
  JSON.stringify(badMarks), escaped + 'extra', original.replace('任务 *','任务 \\q')];
const validNotes = [wire, local, original, escaped, both, tipWire, safeNote, oldNote, damaged];
validNotes.push(coloredLocal,coloredWire,sizeWire,sizeOnlyWire);
const notes = [...validNotes, ...bad,...invalidTips,...invalidSizes];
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
    const expected=notes[i]===sizeWire?sized:notes[i]===sizeOnlyWire?sizeOnly:
      [coloredLocal,coloredWire].includes(notes[i])?coloredTip:
      [safeNote,oldNote,damaged].includes(notes[i])?special:notes[i]===tipWire?withTip:data;
    if (result.ok) assert(DayMerge.same(expected,DayMerge.decode(result.text)));
    if (notes[i]===damaged) assert.equal(result.text,oldNote);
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
