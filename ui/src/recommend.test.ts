import { test } from 'node:test';
import assert from 'node:assert/strict';
import { headOf, needsUserId, positionOf, pruneHistory, recommend, tokenize } from './recommend.ts';
import type { HistoryRecord, Staff } from './types.ts';

const S = (userId: string, name: string, duties: string, extra: Partial<Staff> = {}): Staff => ({
  userId, name, position: '교사', dept: '', duties, isHead: false, headId: '', ...extra,
});

const staff: Staff[] = [
  S('head1', '김부장', '생활교육 총괄', { isHead: true, dept: '생활교육부' }),
  S('t1', '이선생', '학교폭력, 생활지도, 성교육', { headId: 'head1' }),
  S('t2', '박선생', '방과후학교, 돌봄', { headId: 'head2' }),
  S('t3', '최선생', '정보, 개인정보, 디지털'),
];

test('흔한 낱말과 숫자는 낱말로 치지 않는다', () => {
  assert.deepEqual(tokenize('2026학년도 학교폭력 예방교육 계획 제출 안내'), ['학교폭력', '예방교육']);
});

test('제목 키워드가 맞는 사람이 1순위이고 유력하다', () => {
  const r = recommend({ title: '2026년 학교폭력 예방 주간 운영 안내', origDept: '학교생활교육과', attachments: [] }, staff, []);
  assert.equal(r.candidates[0].staff.userId, 't1');
  assert.equal(r.confidence, 'strong');
  assert.ok(r.candidates[0].reasons.includes('제목: 학교폭력'));
});

test('아무 근거가 없으면 확인 필요', () => {
  const r = recommend({ title: '전혀 관계없는 제목입니다', origDept: '', attachments: [] }, staff, []);
  assert.equal(r.candidates.length, 0);
  assert.equal(r.confidence, 'unsure');
});

test('배부 기록이 점수를 올린다', () => {
  const history: HistoryRecord[] = [
    { words: ['늘봄'], dept: '', handlerId: 't2', corrected: true, at: new Date().toISOString() },
  ];
  const r = recommend({ title: '늘봄 프로그램 강사 안내', origDept: '', attachments: [] }, staff, history);
  assert.equal(r.candidates[0].staff.userId, 't2');
  assert.match(r.candidates[0].reasons.join(), /과거 배부 1회/);
});

test('부장 찾기: 본인이 부장이거나 부장이 없으면 null', () => {
  assert.equal(headOf(staff[1], staff)?.userId, 'head1');
  assert.equal(headOf(staff[0], staff), null);
  assert.equal(headOf(staff[2], staff), null); // head2는 명단에 없음
});

test('보존기간이 지난 기록은 지운다', () => {
  const now = new Date('2026-11-27T00:00:00Z');
  const h: HistoryRecord[] = [
    { words: [], dept: '', handlerId: 'a', corrected: false, at: '2025-01-01T00:00:00Z' },
    { words: [], dept: '', handlerId: 'b', corrected: false, at: '2026-11-01T00:00:00Z' },
  ];
  assert.deepEqual(pruneHistory(h, 365, now).map((x) => x.handlerId), ['b']);
});

// ── 부서 사전 ─────────────────────────────────────────────
import { readFileSync } from 'node:fs';
import { findDept, linkHeads, staffKey } from './recommend.ts';
import type { DeptDict } from './types.ts';

const dict = JSON.parse(readFileSync(new URL('../../data/dept-dictionary.json', import.meta.url), 'utf8')) as DeptDict;

test('원기안부서에서 사전 부서를 찾는다 (가장 긴 이름, 가운뎃점 차이 무시)', () => {
  assert.equal(findDept('서울특별시교육청 초등교육과', dict)?.name, '초등교육과');
  assert.equal(findDept('학생역량‧혁신교육과', dict)?.name, '학생역량·혁신교육과');
  assert.equal(findDept('어느 학교', dict), null);
});

test('제목에 키워드가 없어도 원기안부서 업무로 담당자를 찾는다', () => {
  const people: Staff[] = [
    S('a', '돌봄담당', '돌봄교실, 방과후학교'),
    S('b', '정보담당', '정보, 개인정보'),
  ];
  const r = recommend({ title: '2026년 겨울방학 프로그램 운영 안내', origDept: '초등교육과', attachments: [] }, people, [], 1.6, dict);
  assert.equal(r.dept?.dept.name, '초등교육과');
  assert.equal(r.candidates[0]?.staff.userId, 'a');
  assert.ok(r.candidates[0].reasons.some((x) => x.startsWith('초등교육과 업무:')));
});

// ── 업무 글 나누기·분야 사전·배부 기록 ─────────────────────
import { dutyKeywords, gradesInTitle, historyVotes, sameDept } from './recommend.ts';
import type { DutyDict } from './types.ts';

const duty = JSON.parse(readFileSync(new URL('../../data/duty-dictionary.json', import.meta.url), 'utf8')) as DutyDict;

test('업무 글을 키워드로 나눈다 (괄호·및·∘, 흔한 조각 낱말 제외)', () => {
  const k = dutyKeywords({ duties: '급식 및 영양교육, 학교폭력전담기구(사안처리) 운영 총괄 ∘학생인권(노동인권), 경계선지능 학생 학습비타민 등 연계' });
  for (const w of ['급식', '영양교육', '학교폭력전담기구', '사안처리', '학생인권', '노동인권', '경계선지능', '학습비타민']) assert.ok(k.includes(w), w);
  for (const w of ['운영', '총괄', '연계', '학생']) assert.ok(!k.includes(w), w);
});

test('원기안부서: 기관 이름이 붙어도 같은 부서', () => {
  assert.ok(sameDept('서울특별시교육청 민주시민교육과', '민주시민교육과'));
  assert.ok(!sameDept('민주시민교육과', '초등교육과'));
});

test('제목에서 콕 집은 학년만', () => {
  assert.deepEqual(gradesInTitle('2026 6학년 졸업앨범 안내'), [6]);
  assert.deepEqual(gradesInTitle('3,4학년 생존수영 교육'), [3, 4]);
  assert.deepEqual(gradesInTitle('초1 맞춤형 프로그램'), [1]);
  assert.deepEqual(gradesInTitle('1~6학년 전체 안전교육'), []);
  assert.deepEqual(gradesInTitle('2026학년도 계획'), []);
});

test('업무 글에 제목 낱말이 없어도 분야 사전으로 찾는다', () => {
  const people: Staff[] = [
    S('a', '보건담당', '보건교육, 건강관리, 감염병 방역관리'),
    S('b', '체육담당', '체육교육, PAPS'),
  ];
  // '응급처치'는 보건 담당 업무 글에 없지만 분야 사전에서 보건 분야 낱말
  const r = recommend({ title: '교직원 응급처치 교육 신청 안내', origDept: '', attachments: [] }, people, [], 1.6, null, [], duty);
  assert.equal(r.candidates[0]?.staff.userId, 'a');
  assert.ok(r.candidates[0].reasons.includes('분야: 보건'));
});

test('제목의 학년과 담당 학년이 맞으면 올린다', () => {
  const people: Staff[] = [
    S('g6', '육학년', '6학년 학년교육과정, 학년행사', { dept: '6학년' }),
    S('g3', '삼학년', '3학년 학년교육과정', { dept: '3학년' }),
  ];
  const r = recommend({ title: '6학년 졸업앨범 제작 안내', origDept: '', attachments: [] }, people, []);
  assert.equal(r.candidates[0]?.staff.userId, 'g6');
  assert.ok(r.candidates[0].reasons.includes('6학년'));
});

test('배부 기록이 수천 건이어도 많이 받은 사람이 독식하지 않는다', () => {
  const at = new Date().toISOString();
  const history: HistoryRecord[] = [
    // 행정 담당은 다른 공문을 아주 많이 받았다 (같은 부서에서 온 것도 많음)
    ...Array.from({ length: 500 }, () => ({ words: ['교부', '예산'], dept: '재정지원과', handlerId: 'admin', corrected: false, at })),
    // 늘봄 공문은 박선생이 두 번 받았다
    { words: ['늘봄', '강사'], dept: '재정지원과', handlerId: 't2', corrected: false, at },
    { words: ['늘봄', '프로그램'], dept: '초등교육과', handlerId: 't2', corrected: false, at },
  ];
  const v = historyVotes(['늘봄', '예산'], '재정지원과', history);
  assert.ok((v.get('t2')?.score ?? 0) > (v.get('admin')?.score ?? 0));
});

test('사용자ID를 나중에 넣어도 예전(이름+부서) 기록을 본다', () => {
  const at = new Date().toISOString();
  const history: HistoryRecord[] = [{ words: ['늘봄'], dept: '', handlerId: '~박선생|교육과정부', corrected: false, at }];
  const r = recommend({ title: '늘봄 강사 안내', origDept: '', attachments: [] }, [S('t2new', '박선생', '', { dept: '교육과정부' })], history);
  assert.equal(r.candidates[0]?.staff.userId, 't2new');
});

test('사용자ID가 없어도 이름+부서로 구분하고 부장을 잇는다', () => {
  const list = linkHeads([
    S('', '부장님', '총괄', { isHead: true, dept: '교무부' }),
    S('', '선생님', '학적', { dept: '교무부' }),
  ]);
  assert.equal(list[1].headId, staffKey(list[0]));
  assert.equal(headOf(list[1], list)?.name, '부장님');
});

test('사용자ID는 명단에 동명이인이 있을 때만 꼭 필요하다', () => {
  const list: Staff[] = [S('', '이바다', '학적'), S('', '김하늘', '과학', { dept: '연구부' }), S('', '김하늘', '체육', { dept: '체육부' }), S('kim3', '김하늘', '보건')];
  assert.equal(needsUserId(list[0], list), false);   // 한 명뿐 → 이름으로 찾음
  assert.equal(needsUserId(list[1], list), true);    // 같은 이름이 또 있음
  assert.equal(needsUserId(list[3], list), false);   // 이미 ID가 있음
});

test('부장인 교사는 부장교사로 보인다', () => {
  assert.equal(positionOf({ position: '교사', isHead: true }), '부장교사');
  assert.equal(positionOf({ position: '교사', isHead: false }), '교사');
  assert.equal(positionOf({ position: '장학관', isHead: true }), '장학관');
});
