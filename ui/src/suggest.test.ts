import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { infoFromRow, lineOf, suggestLine } from './suggest.ts';
import { staffKey } from './recommend.ts';
import type { DutyDict, Settings, Staff } from './types.ts';

const duty = JSON.parse(readFileSync(new URL('../../data/duty-dictionary.json', import.meta.url), 'utf8')) as DutyDict;

const S = (name: string, extra: Partial<Staff> = {}): Staff => ({
  userId: '', name, position: '교사', dept: '', duties: '', isHead: false, headId: '', ...extra,
});
const SET = (extra: Partial<Settings> = {}): Settings => ({
  autoConfirm: false, confidentRatio: 1.6, historyDays: 365, orgKind: 'school', autoBody: false, autoUpdate: true, tkSave: 'save', orgName: '', role: 'clerk', me: '', ...extra,
});

test('목록 한 줄: 문서번호 앞부분은 원기안부서, 기안부서는 보낸 기관', () => {
  const i = infoFromRow({ title: '정산서 제출 안내', docNo: '창의미래교육과-2145', dept: '서울특별시교육청' });
  assert.equal(i.origDept, '창의미래교육과');
  assert.equal(i.senderInst, '서울특별시교육청');
  assert.equal(i.receipt, true);
  assert.deepEqual(i.attachments, []);
  assert.equal(infoFromRow({ title: 'x', docNo: '번호없음', dept: '' }).origDept, '');
  assert.equal(infoFromRow({ title: 'x', docNo: '서울창동초등학교-1234', dept: '서울창동초등학교' }).origDept, '서울창동초등학교');
});

test('학교 주무관: 행정 업무는 행정실 담당, 교무 업무는 교감에게', () => {
  const vp = S('강교감', { position: '교감' });
  const pay = S('남급여', { position: '주무관', dept: '행정실', duties: '급여, 사회보험, 학교회계지출' });
  const sv = S('이폭력', { dept: '생활교육부', duties: '학교폭력, 생활지도' });
  const staff = [vp, pay, sv];

  const a = suggestLine(infoFromRow({ title: '교육공무직원 급여 사회보험 정산 안내', docNo: '교육행정과-1', dept: '서울특별시교육청' }), staff, [], SET(), null, duty);
  assert.equal(a.defaultKey, staffKey(pay));
  assert.equal(a.toVp, false);

  const b = suggestLine(infoFromRow({ title: '학교폭력 예방교육 결과 제출', docNo: '민주시민교육과-2', dept: '서울특별시교육청' }), staff, [], SET(), null, duty);
  assert.equal(b.toVp, true);
  assert.equal(b.defaultKey, staffKey(vp));
  assert.equal(b.top?.staff.name, '이폭력');
  assert.equal(b.choices[0].staff.name, '강교감');
  // 학교 주무관은 담당자만 넣는다
  assert.equal(b.withHead, false);
  assert.deepEqual(lineOf(vp, staff, b.withHead).map((x) => x.name), ['강교감']);
});

test('부서 주무관은 팀장 → 담당자', () => {
  const lead = S('김팀장', { userId: 'lead', position: '장학관', isHead: true, dept: '초등교육지원과' });
  const w = S('박장학', { position: '장학사', dept: '초등교육지원과', duties: '휴직, 복직', headId: 'lead' });
  const s = suggestLine(infoFromRow({ title: '교원 휴직 복직 처리 안내', docNo: '교원정책과-3', dept: '서울특별시교육청' }), [lead, w], [], SET({ orgKind: 'office' }), null, null);
  assert.equal(s.withHead, true);
  assert.deepEqual(lineOf(w, [lead, w], s.withHead).map((x) => x.name), ['김팀장', '박장학']);
});

test('교육청 밖 기관 홍보물은 게시·종결을 권한다', () => {
  const s = suggestLine(infoFromRow({ title: '고향사랑기부제 네이버페이 이벤트 홍보 안내', docNo: '홍보실-9', dept: '어느군 홍보실' }),
    [S('남이슬', { position: '주무관', dept: '행정실' })], [], SET(), null, duty);
  assert.equal(s.suggestSelf, true);
});

test('결재대기 한 줄: 문서번호(우리 접수번호)는 쓰지 않고 기안(발송)부서 끝 낱말이 원기안부서', () => {
  const i = infoFromRow({ title: '정산 안내', docNo: '서울북부초-101', dept: '서울특별시교육청 창의미래교육과' }, 'sanctn');
  assert.equal(i.origDept, '창의미래교육과');
  assert.equal(i.senderInst, '서울특별시교육청 창의미래교육과');
  assert.equal(i.receipt, false);
  assert.equal(infoFromRow({ title: 'x', docNo: '서울북부초-1', dept: '서울가상초등학교' }, 'sanctn').origDept, '');
});

test('교감: 기본은 담당자만, "부장을 관리자로 지정"을 켜면 부장 → 담당자. 본인은 후보에서 뺀다', () => {
  const vp = S('강교감', { userId: 'vp', position: '교감' });
  const head = S('윤부장', { userId: 'h1', position: '교사', dept: '생활교육부', isHead: true });
  const sv = S('이폭력', { dept: '생활교육부', duties: '학교폭력, 생활지도', headId: 'h1' });
  const staff = [vp, head, sv];
  const info = infoFromRow({ title: '학교폭력 예방교육 결과 제출', docNo: '서울북부초-5', dept: '서울특별시교육청 민주시민교육과' }, 'sanctn');
  const s = suggestLine(info, staff, [], SET({ role: 'vp', me: staffKey(vp) }), null, duty);
  assert.equal(s.withHead, false);
  assert.equal(s.top?.staff.name, '이폭력');
  assert.ok(!s.rec.candidates.some((c) => c.staff.name === '강교감'));
  assert.deepEqual(lineOf(sv, staff, s.withHead).map((x) => x.name), ['이폭력']);
  const h = suggestLine(info, staff, [], SET({ role: 'vp', me: staffKey(vp), headManager: true }), null, duty);
  assert.equal(h.withHead, true);
  assert.deepEqual(lineOf(sv, staff, h.withHead).map((x) => x.name), ['윤부장', '이폭력']);
});
