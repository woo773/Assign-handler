import { test } from 'node:test';
import assert from 'node:assert/strict';
import { batchTitles, cardFromShown, cleanTitle, rankTaskCards, rankTaskCardsMulti, splitName, titleWords } from './taskcard.ts';
import type { TaskCard, TaskCardRecord } from './types.ts';

// 교육지원청 부서의 실제 단위과제카드 이름 모양 (일부)
const NAMES = [
  '[학적관리지원] 초등학적관리지원', '[교부금및보조금관리] 특별교부금관리', '[포상운영및추천] 포상운영및추천',
  '[학생평가활동지원] 학생평가활동지원', '[정보화교육지원] 정보화교육지원', '[상담활동운영] 학업중단숙려제운영',
  '[방과후학교운영지원] 방과후학교운영지원', '[교육원강사및학생선발] 영재교육원학생선발관리',
  '[교육원강사및학생선발] 영재교육원강사선발관리', '[학생보호및안전교육지원] 자살예방교육지원',
  '[학생보호및안전교육지원] 흡연예방교육지원', '[수업연구교사제및동아리운영] 수업연구교사제및동아리운영',
  '[수석교사제운영지원] 수석교사제운영지원', '[교육과정편성운영지원] 교육과정편성운영지원',
  '[교원능력개발평가운영] 교원능력개발평가운영', '[교직원휴직및복직관리] 계약제교직원휴직및복직관리',
  '[교직원휴직및복직관리] 교육공무원휴직및복직관리', '[학교평가운영및지원] 학교평가운영및지원',
  '[부서일반사무지원] 부서일반사무지원', '[부서예산회계관리] 북부초등교육지원과(예산집행관리)',
];
const CARDS: TaskCard[] = NAMES.map((name, i) => ({ id: 'C' + i, name, period: '5년' }));
const top = (title: string, history: TaskCardRecord[] = []) => rankTaskCards(title, '', CARDS, history).picks[0]?.card.name;

test('이름 나누기·제목 정리', () => {
  assert.deepEqual(splitName('[수석교사제운영지원] 수석교사제운영지원'), { unit: '수석교사제운영지원', card: '수석교사제운영지원' });
  assert.deepEqual(splitName('부서일반사무지원'), { unit: '', card: '부서일반사무지원' });
  assert.ok(!cleanTitle('(신화초-추가)2026년 초등 수석교사 업적평가').includes('신화초'));
  assert.ok(!/\d/.test(cleanTitle('2026학년도 2학기 계획')));
  assert.ok(titleWords('(신화초-추가)2026년 초등 수석교사 업적평가 자료 제출').includes('수석교사'));
});

test('제목과 가장 가까운 과제카드', () => {
  assert.equal(top('(신화초-추가)2026년 초등 수석교사 업적평가 자료 제출'), '[수석교사제운영지원] 수석교사제운영지원');
  assert.equal(top('2027학년도 영재교육원 학생 선발 계획 안내'), '[교육원강사및학생선발] 영재교육원학생선발관리');
  assert.equal(top('2027학년도 영재교육원 강사 선발 공고'), '[교육원강사및학생선발] 영재교육원강사선발관리');
  assert.equal(top('교육공무원 휴직 및 복직 처리 안내'), '[교직원휴직및복직관리] 교육공무원휴직및복직관리');
  assert.equal(top('2026 청소년 흡연 예방교육 운영 안내'), '[학생보호및안전교육지원] 흡연예방교육지원');
  assert.equal(top('학업중단 숙려제 운영 현황 조사'), '[상담활동운영] 학업중단숙려제운영');
});

test('편철 기록이 이름 겹침보다 앞선다', () => {
  const rec: TaskCardRecord = { words: titleWords('2026 기초학력 진단평가 결과 제출'), dept: '', cardId: 'C3', name: NAMES[3], at: '' };
  // 기록 없이는 '평가'가 들어간 여러 카드 중 하나
  const r = rankTaskCards('2026 기초학력 진단평가 결과 제출', '', CARDS, [rec, { ...rec }]);
  assert.equal(r.picks[0].card.id, 'C3');
  assert.ok(r.picks[0].reasons.some((x) => x.includes('지난번')));
  // ID가 바뀌어도 이름이 같으면 같은 카드로 본다
  const moved = rankTaskCards('2026 기초학력 진단평가 결과 제출', '', CARDS, [{ ...rec, cardId: 'OLD' }]);
  assert.equal(moved.picks[0].card.id, 'C3');
});

test('아무 근거가 없으면 추천하지 않는다', () => {
  const r = rankTaskCards('가나다라', '', CARDS, []);
  assert.equal(r.picks.length, 0);
  assert.equal(r.confidence, 'unsure');
  assert.equal(rankTaskCards('아무 제목', '', [], []).picks.length, 0);
});

test('확신: 뚜렷한 1순위만 strong', () => {
  assert.equal(rankTaskCards('수석교사 업적평가 자료 제출', '', CARDS, []).confidence, 'strong');
});

test('문서관리카드 과제카드 칸 글자 → 카드', () => {
  assert.equal(cardFromShown('영재교육원학생선발관리 (10년)', CARDS)?.id, 'C7');
  assert.equal(cardFromShown('[교육원강사및학생선발] 영재교육원강사선발관리', CARDS)?.id, 'C8');
  assert.equal(cardFromShown('', CARDS), null);
  assert.equal(cardFromShown('없는 카드', CARDS), null);
});

test('일괄과제결재: 여러 공문 제목을 합쳐 하나를 추천', () => {
  const titles = [
    '(방학초) 교육공무원(초등학교 교사) 질병휴직 복직 발령 보고',
    '(신학초)교육공무원 육아휴직 발령 보고',
    '(창일초) 교육공무원 휴직 연장 보고',
  ];
  const r = rankTaskCardsMulti(titles, CARDS, []);
  assert.equal(r.picks[0].card.name, '[교직원휴직및복직관리] 교육공무원휴직및복직관리');
  assert.ok(r.common.includes('교육공무원'));
  assert.equal(r.wordsEach.length, 3);
  assert.ok(r.picks[0].reasons.some((x) => x.includes('3건 중')));
});

test('일괄과제결재: 한 건만 다른 공문이어도 많은 쪽을 따른다', () => {
  const r = rankTaskCardsMulti([
    '2027학년도 영재교육원 학생 선발 계획 안내',
    '영재교육원 학생 선발 결과 보고',
    '2026 청소년 흡연 예방교육 운영 안내',
  ], CARDS, []);
  assert.equal(r.picks[0].card.name, '[교육원강사및학생선발] 영재교육원학생선발관리');
});

test('일괄과제결재: 제목이 하나면 보통 추천과 같다', () => {
  const t = '수석교사 업적평가 자료 제출';
  assert.equal(rankTaskCardsMulti([t], CARDS, []).picks[0].card.id, rankTaskCards(t, '', CARDS, []).picks[0].card.id);
  assert.equal(rankTaskCardsMulti([], CARDS, []).picks.length, 0);
});

test('일괄과제결재 창 글자 → 고른 공문 제목', () => {
  const rows = [
    { title: '(방학초) 교육공무원(초등학교 교사) 질병휴직 복직 발령 보고', docNo: '초등교육지원과-14663' },
    { title: '2026년 학교폭력 실태조사 안내', docNo: '초등교육지원과-14687' },
    { title: '(신학초)교육공무원 육아휴직 발령 보고', docNo: '초등교육지원과-14728' },
  ];
  const lines = ['일괄과제결재', '의견작성', '제목', '(방학초) 교육공무원(초등학교 교사) 질병휴직 복직 발령 보고', '(신학초)교육공무원 육아휴직…'];
  assert.deepEqual(batchTitles(lines, rows), [rows[0].title, rows[2].title]);
  // 목록이 없으면 제목처럼 보이는 줄
  assert.deepEqual(batchTitles(lines, []), ['(방학초) 교육공무원(초등학교 교사) 질병휴직 복직 발령 보고', '(신학초)교육공무원 육아휴직…']);
  // 문서번호만 보여도 찾는다
  assert.deepEqual(batchTitles(['초등교육지원과-14687'], rows), [rows[1].title]);
});
