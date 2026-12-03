import { test } from 'node:test';
import assert from 'node:assert/strict';
import { analyzeTables, fileNameOf, handlerBoost, likelyListAttachments, sameOrg } from './attachments.ts';
import { recommend } from './recommend.ts';
import { recommendViewers } from './viewers.ts';
import type { Staff } from './types.ts';

const S = (name: string, duties = '', extra: Partial<Staff> = {}): Staff => ({
  userId: '', name, position: '교사', dept: '', duties, isHead: false, headId: '', ...extra,
});

test('첨부 이름에서 파일 이름만 뽑는다', () => {
  assert.deepEqual(fileNameOf('1. 연수 대상자 명단.xlsx (12KB)'), { fileName: '1. 연수 대상자 명단.xlsx', ext: 'xlsx' });
  assert.deepEqual(fileNameOf('2. 운영 안내.pdf'), { fileName: '2. 운영 안내.pdf', ext: 'pdf' });
});

test('명단이 있을 것 같은 첨부만 고른다', () => {
  const r = likelyListAttachments([
    '1. 운영 계획.hwpx', '2. 연수 대상자 명단.xlsx', '3. 선정 결과.hwp', '4. 공문 안내.pdf',
  ]);
  assert.deepEqual(r.map((x) => x.fileName), ['2. 연수 대상자 명단.xlsx', '3. 선정 결과.hwp']);
  assert.deepEqual(r[0].matched, ['명단', '대상자']);   // '대상'은 '대상자'에 포함
  assert.equal(r[0].readable, true);
  assert.equal(r[1].readable, true);                   // .hwp도 직접 읽음
});

test('약한 말(결과·대상)만 맞은 빈 양식은 빼고, 강한 말이 있으면 남긴다', () => {
  const r = likelyListAttachments([
    '1. 결과 보고 양식.hwpx', '2. 대상 학교 신청서.xlsx', '3. 선정 결과 안내.xlsx', '4. 운영 결과.xlsx',
  ]);
  assert.deepEqual(r.map((x) => x.fileName), ['3. 선정 결과 안내.xlsx', '4. 운영 결과.xlsx']);
});

test('학교 이름 표기 차이를 맞춘다', () => {
  assert.ok(sameOrg('서울북부초등학교', '북부초'));
  assert.ok(sameOrg('북부초', '서울북부초'));
  assert.ok(!sameOrg('서울남부초등학교', '북부초'));
});

const staff = [S('정들판', '방과후학교'), S('조아라', '3-1 담임'), S('이바다', '학교폭력'), S('한별', '정보')];
const table = [
  ['연번', '학교명', '성명', '직위', '선정여부'],
  ['1', '서울북부초등학교', '정들판', '교사', '선정'],
  ['2', '서울북부초등학교', '조아라', '교사', '미선정'],
  ['3', '서울남부초등학교', '이바다', '교사', '선정'],
];

test('선정 명단: 미선정 줄과 다른 학교 줄은 뺀다', () => {
  const hits = analyzeTables('대상자 명단.xlsx', [table], staff, '북부초');
  assert.deepEqual(hits.map((h) => h.staff.name), ['정들판']);
  assert.equal(hits[0].selected, true);
  assert.equal(hits[0].orgUnverified, false);
});

test('학교 이름을 설정하지 않았으면 확인 필요로 표시하고 가산을 줄인다', () => {
  const hits = analyzeTables('대상자 명단.xlsx', [table], staff, '');
  assert.deepEqual(hits.map((h) => h.staff.name).sort(), ['이바다', '정들판']);
  assert.ok(hits.every((h) => h.orgUnverified));
  assert.ok(handlerBoost(hits[0], 2) < handlerBoost({ ...hits[0], orgUnverified: false }, 2));
});

test('한 칸에 여러 이름, 직위가 붙은 이름도 찾는다', () => {
  const hits = analyzeTables('위원 명단.hwpx', [[['위원', '한별 교사, 조아라(교사)']]], staff, '');
  assert.deepEqual(hits.map((h) => h.staff.name).sort(), ['조아라', '한별']);
});

test('명단에 1명이면 그 사람이 담당자 1순위, 공람에도 나온다', () => {
  const hits = analyzeTables('선정 결과.xlsx', [table], staff, '북부초');
  const r = recommend({ title: '2026 교원 연수 안내', origDept: '', attachments: [] }, staff, [], 1.6, null, hits);
  assert.equal(r.candidates[0].staff.name, '정들판');
  assert.ok(r.candidates[0].reasons.includes('첨부 명단: 선정 결과.xlsx'));
  assert.equal(r.confidence, 'strong');

  const v = recommendViewers({ title: '', attachments: [] }, null, staff, new Set(), hits);
  assert.deepEqual(v.candidates.map((c) => c.staff.name), ['정들판']);
  assert.ok(v.candidates[0].reasons.includes('첨부 명단'));
});
