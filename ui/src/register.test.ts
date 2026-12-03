import { test } from 'node:test';
import assert from 'node:assert/strict';
import { frequentNames, importRegister, parseCsv, parseRegister } from './register.ts';
import { SELF } from './roles.ts';
import { staffKey } from './recommend.ts';
import type { Staff } from './types.ts';

// 실제 대장과 같은 열 모양 (가짜 이름·제목)
const CSV = [
  '문서번호,결재유형,제목,기안(접수)자,결재권자,등록일자,수신(발신)자,처리상태,게시여부,연계유형,공개구분,공개제한근거,최초발송일자',
  '가람초-3,접수,2026 학교폭력 예방교육 실시 안내,김접수,이바다,2026-11-26,서울특별시교육청 민주시민교육과,종료,N,일반,공개,,2026-11-26',
  '가람초-2,접수,"놀이공원 할인, 교직원 이벤트 홍보",김접수,김접수,2026-11-25,문서24,종료,Y,일반,공개,,2026-11-25',
  '가람초-1,접수,&apos;가정통신문&apos; 일괄 발송 안내,김접수,박교감,2026-11-24,서울특별시교육청 초등교육과,종료,N,일반,공개,,2026-11-24',
  '가람초-0,접수,진행 중인 공문,김접수,,2026-11-24,서울특별시교육청 초등교육과,진행,N,일반,공개,,',
  '가람초-9,생산,생산 문서는 빼요,김접수,김접수,2026-11-24,,종료,N,일반,공개,,',
  '가람초-8,접수,명단에 없는 사람,김접수,모르는분,2026-11-23,서울특별시교육청 초등교육과,종료,N,일반,공개,,',
].join('\r\n');

const S = (name: string, extra: Partial<Staff> = {}): Staff => ({
  userId: '', name, position: '교사', dept: '', duties: '', isHead: false, headId: '', ...extra,
});

test('따옴표 안의 쉼표·줄바꿈도 한 칸으로 읽는다', () => {
  assert.deepEqual(parseCsv('a,"b,c","d\ne"\r\n1,2,3'), [['a', 'b,c', 'd\ne'], ['1', '2', '3']]);
});

test('문서등록대장: 접수 줄만, 글자 기호를 풀어서 읽는다', () => {
  const r = parseRegister(CSV);
  assert.ok(r.ok);
  if (!r.ok) return;
  assert.equal(r.rows.length, 5); // 생산 1줄 제외
  assert.equal(r.rows[1].title, '놀이공원 할인, 교직원 이벤트 홍보');
  assert.equal(r.rows[1].posted, true);
  assert.equal(r.rows[2].title, "'가정통신문' 일괄 발송 안내");
  assert.equal(r.rows[3].handler, '');
});

test('대장 모양이 아니면 알려 준다', () => {
  const r = parseRegister('이름,업무\n홍길동,학교폭력');
  assert.equal(r.ok, false);
});

test('대장 → 배부 기록: 명단에 있는 사람만, 내 이름은 직접 처리로', () => {
  const r = parseRegister(CSV);
  if (!r.ok) throw new Error('parse');
  const staff = [S('이바다', { dept: '생활교육부' }), S('김접수', { position: '주무관', dept: '행정실' })];
  const im = importRegister(r.rows, staff, '박교감');
  assert.equal(im.total, 4);                  // 결재권자 있는 줄
  assert.equal(im.records.length, 3);         // 이바다, 김접수, 박교감(직접 처리)
  assert.equal(im.self, 1);
  assert.equal(im.unmatched.get('모르는분'), 1);
  const bada = im.records.find((x) => x.handlerId === staffKey(staff[0]))!;
  assert.deepEqual(bada.words, ['학교폭력', '예방교육']);
  assert.equal(bada.dept, '서울특별시교육청 민주시민교육과');
  assert.equal(bada.src, 'register');
  assert.equal(bada.at.slice(0, 10), '2026-11-26');
  assert.ok(im.records.some((x) => x.handlerId === SELF));
  // 제목 원문은 남지 않는다
  assert.ok(!JSON.stringify(im.records).includes('예방교육 실시 안내'));
});

test('같은 이름이 둘이면 그 줄은 뺀다', () => {
  const r = parseRegister(CSV);
  if (!r.ok) throw new Error('parse');
  const im = importRegister(r.rows, [S('이바다', { dept: '1학년' }), S('이바다', { dept: '2학년' })]);
  assert.equal(im.ambiguous, 1);
  assert.equal(im.records.length, 0);
});

test('자주 나온 이름', () => {
  const r = parseRegister(CSV);
  if (!r.ok) throw new Error('parse');
  assert.equal(frequentNames(r.rows, 'receiver', 1)[0][0], '김접수');
});
