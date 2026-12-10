import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { assigns, checksMine, classifyRoute, fileRole, homeTabLabel, isAdminStaff, officeRole, poolFor, SELF, senderKind, suggestSelf } from './roles.ts';
import { staffKey } from './recommend.ts';
import type { DutyDict, Staff } from './types.ts';

const duty = JSON.parse(readFileSync(new URL('../../data/duty-dictionary.json', import.meta.url), 'utf8')) as DutyDict;

const S = (name: string, extra: Partial<Staff> = {}): Staff => ({
  userId: '', name, position: '교사', dept: '', duties: '', isHead: false, headId: '', ...extra,
});

test('역할: 장학사는 교사처럼, 팀장은 배부 없이 결재·본인 접수(편철)', () => {
  assert.equal(assigns('officer'), false);
  assert.equal(assigns('lead'), false);
  assert.equal(assigns('vp'), true);
  assert.equal(checksMine('officer'), true);
  assert.equal(checksMine('lead'), true);
  assert.equal(checksMine('head'), false);
  assert.equal(fileRole('lead'), true);
  assert.equal(fileRole('officer'), false);
  assert.equal(officeRole('officer') && officeRole('lead'), true);
});

test('보낸 곳 종류', () => {
  assert.equal(senderKind('서울특별시교육청 초등교육과'), 'office');
  assert.equal(senderKind('서울특별시북부교육지원청 학생맞춤협력과'), 'office');
  assert.equal(senderKind('서울가람초등학교'), 'school');
  assert.equal(senderKind('한양대학교 원격평생교육원'), 'external');
  assert.equal(senderKind('문서24'), 'external');
});

test('교육청 밖 기관의 홍보물은 게시·종결 갈래', () => {
  const r = classifyRoute({ title: '고향사랑기부제 네이버페이 이벤트 홍보 안내', origDept: '', senderInst: '어느군 홍보실' }, duty);
  assert.equal(r.route, 'post');
  assert.ok(r.reasons.includes('교육청 밖 기관'));
});

test('가정통신문 일괄 발송은 교감 직접 처리 갈래', () => {
  const r = classifyRoute({ title: '2026 겨울방학 안전 공통 가정통신문 일괄 발송 안내', origDept: '초등교육과', senderInst: '서울특별시교육청' }, duty);
  assert.equal(r.route, 'vp');
});

test('업무 공문은 배부 갈래', () => {
  const r = classifyRoute({ title: '2026학년도 학교폭력 실태조사 결과 제출', origDept: '학교생활교육과', senderInst: '서울특별시북부교육지원청' }, duty);
  assert.equal(r.route, 'assign');
});

test('사전이 없으면 언제나 배부', () => {
  assert.equal(classifyRoute({ title: '홍보', origDept: '', senderInst: '문서24' }, null).route, 'assign');
});

test('부장은 우리 부서 사람 중에서 추천한다', () => {
  const staff = [
    S('부장', { dept: '생활교육부', isHead: true }), S('가', { dept: '생활교육부' }), S('나', { dept: '교무부' }),
  ];
  const pool = poolFor('head', staff, staff[0]);
  assert.deepEqual(pool.map((s) => s.name), ['부장', '가']);
  assert.equal(poolFor('head', staff, null).length, 3);          // 나를 모르면 전체
  assert.equal(poolFor('vp', staff, staff[2]).some((s) => staffKey(s) === staffKey(staff[2])), false);
});

test('직접 처리 권하기: 내 기록이 충분하면 사전보다 기록을 믿는다', () => {
  const at = new Date().toISOString();
  const many = Array.from({ length: 250 }, () => ({ words: ['x'], dept: '', handlerId: SELF, corrected: false, at }));
  assert.equal(suggestSelf(true, 0, []), true);      // 기록이 없으면 사전대로
  assert.equal(suggestSelf(true, 0, many), false);   // 기록이 많은데 이 공문은 직접 처리한 적 없음
  assert.equal(suggestSelf(true, 4, many), true);
  assert.equal(suggestSelf(false, 9, many), true);   // 사전은 아니라지만 늘 직접 처리하던 공문
  assert.equal(suggestSelf(false, 2, []), false);
});

test('행정실 사람', () => {
  assert.ok(isAdminStaff(S('가', { position: '주무관', dept: '행정실' })));
  assert.ok(isAdminStaff(S('나', { position: '행정실장' })));
  assert.ok(!isAdminStaff(S('다', { position: '교사', dept: '교무부' })));
});

test('첫 탭 이름: 교감·부장·팀장 배부·결재, 교사·장학사 접수·결재, 주무관 배부', () => {
  assert.equal(homeTabLabel('vp'), '배부·결재');
  assert.equal(homeTabLabel('head'), '배부·결재');
  assert.equal(homeTabLabel('lead'), '배부·결재');
  assert.equal(homeTabLabel('teacher'), '접수·결재');
  assert.equal(homeTabLabel('officer'), '접수·결재');
  assert.equal(homeTabLabel('clerk'), '배부');
});
