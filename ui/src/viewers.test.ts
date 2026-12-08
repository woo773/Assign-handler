import { test } from 'node:test';
import assert from 'node:assert/strict';
import { extractGrades, groupGrade, namesInText, pickGroups, recommendViewers, staffGrades } from './viewers.ts';
import type { Staff } from './types.ts';

const S = (name: string, duties: string, extra: Partial<Staff> = {}): Staff => ({
  userId: '', name, position: '교사', dept: '', duties, isHead: false, headId: '', ...extra,
});

test('학년 찾기: 학년도는 빼고 범위·나열·저/고학년을 푼다', () => {
  assert.deepEqual(extractGrades('2026학년도 5학년 수학여행').grades, [5]);
  assert.deepEqual(extractGrades('3~4학년 대상').grades, [3, 4]);
  assert.deepEqual(extractGrades('1-3학년 생존수영').grades, [1, 2, 3]);
  assert.deepEqual(extractGrades('5·6학년 및 고학년').grades, [5, 6]);
  assert.deepEqual(extractGrades('3, 4, 6학년 희망자').grades, [3, 4, 6]);
  assert.deepEqual(extractGrades('저학년 놀이').grades, [1, 2]);
  assert.deepEqual(extractGrades('2026학년도 교육과정').grades, []);
  const all = extractGrades('전학년 대상 안전교육');
  assert.equal(all.all, true);
  assert.equal(all.grades.length, 6);
});

test('담당자 학년: 담임 반·학년 부장·부서', () => {
  assert.deepEqual(staffGrades(S('가', '5-1 담임')), [5]);
  assert.deepEqual(staffGrades(S('나', '학년부장', { dept: '6학년' })), [6]);
  assert.deepEqual(staffGrades(S('다', '정보, 개인정보')), []);
});

test('본문 이름 찾기: 두 글자 이름은 다른 낱말 속이면 무시', () => {
  const staff = [S('한별', ''), S('이바다', ''), S('김수', '')];
  const text = '협조 교원: 한별 교사, 이바다(5-2)\n김수학 교실 운영';
  assert.deepEqual(namesInText(text, staff).map((s) => s.name), ['한별', '이바다']);
});

test('공람 추천: 해당 학년 담임 + 본문 명단, 결재선 사람은 빼기', () => {
  const staff = [
    S('윤가람', '5-1 담임'), S('서나래', '5-2 담임'), S('조아라', '3-1 담임'),
    S('한별', '정보'), S('이바다', '학교폭력'),
  ];
  const r = recommendViewers(
    { title: '학교폭력 예방교육 결과 제출', attachments: [] },
    '5학년 학생 대상으로 실시. 협조 교원: 한별 교사, 이바다',
    staff,
    new Set(['~이바다|']),
  );
  assert.deepEqual(r.grades, [5]);
  const names = r.candidates.map((c) => c.staff.name);
  assert.deepEqual(names.sort(), ['서나래', '윤가람', '한별']);
  assert.ok(r.candidates.find((c) => c.staff.name === '윤가람')!.reasons.includes('본문: 5학년'));
  assert.ok(r.candidates.every((c) => c.preselect));
});

test('전 학년이면 학년 후보는 체크하지 않는다', () => {
  const staff = [S('윤가람', '5-1 담임')];
  const r = recommendViewers({ title: '전학년 안전교육 안내', attachments: [] }, null, staff);
  assert.equal(r.allGrades, true);
  assert.equal(r.candidates[0].preselect, false);
});

test('공람그룹: 공문에 나온 학년 그룹만 처음부터 체크 (학년도·전 학년은 빼기)', () => {
  const G = (id: string, name: string) => ({ id, name, tree: 'Cmmn' });
  const groups = [G('a', '(2026)목원초(교원)'), G('b', '(2026)목원초(5학년)'), G('c', '(2026)목원초(6학년)'), G('d', '(2026)목원초 부장단')];
  assert.equal(groupGrade('(2026)목원초(5학년)'), 5);
  assert.equal(groupGrade('2026학년도 교원'), null);
  assert.deepEqual([...pickGroups(groups, { grades: [5], allGrades: false })], ['b']);
  assert.deepEqual([...pickGroups(groups, { grades: [1, 2, 3, 4, 5, 6], allGrades: true })], []);
  assert.deepEqual([...pickGroups(groups, { grades: [], allGrades: false })], []);
});
