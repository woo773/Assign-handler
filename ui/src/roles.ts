// 역할별 동작과 공문 갈래 판단.
//
// 실제 두 학교 문서등록대장(2026.3~11, 약 1만3천 건)에서 본 흐름:
//   주무관(행정실 접수) ─┬─ 게시하고 종결 (외부 기관 홍보·행사 안내 등, 약 25%)
//                        ├─ 행정실 담당에게 바로 (급여·회계·시설·계약)
//                        └─ 교감에게 ── 교감이 직접 처리·공람 (가정통신문 일괄 발송, 직무연수, 교원 인사 등, 약 30%)
//                                    └─ 부장 → 담당자 배부
// 그래서 교감에게는 '직접 처리할 공문 같아요', 주무관에게는 '게시하고 종결할 공문 같아요'를 따로 알려 준다.

import type { DocInfo, DutyDict, DutyRoute, HistoryRecord, Role, SenderKind, Staff } from './types.ts';
import { staffKey, tokenize } from './recommend.ts';

/** 배부하지 않고 내가 직접 처리한 공문의 기록 열쇠 (교감: 직접 처리·공람, 주무관: 게시·종결, 부장: 내가 처리) */
export const SELF = '@self';

/** 화면·설정에 보이는 순서 */
export const ROLES: Role[] = ['vp', 'lead', 'head', 'teacher', 'officer', 'clerk'];

export const ROLE_LABEL: Record<Role, string> = {
  vp: '교감',
  lead: '팀장',
  head: '부장교사',
  teacher: '교사',
  officer: '장학사',
  clerk: '주무관',
};

/** '교감으로', '교사로' (받침에 따라) */
export const ROLE_AS: Record<Role, string> = {
  vp: '교감으로',
  lead: '팀장으로',
  head: '부장교사로',
  teacher: '교사로',
  officer: '장학사로',
  clerk: '주무관으로',
};

export const ROLE_DESC: Record<Role, string> = {
  vp: '공문을 부장·담당자에게 배부하거나, 직접 처리할 공문은 본인이 접수해요.',
  lead: '배부하지 않아요. 결재대기 공문을 결재하거나, 내 업무는 본인이 접수해 과제카드에 편철해요.',
  head: '우리 부서 공문을 부서 선생님께 배부하거나, 내 업무는 본인이 접수해요.',
  teacher: '배부하지 않아요. 받은 공문이 내 업무가 맞는지 확인하고 접수해요.',
  officer: '배부하지 않아요. 받은 공문이 내 업무가 맞는지 확인하고 접수해요.',
  clerk: '접수 공문을 처음 나눠요. 행정실 업무는 담당에게, 교무 업무는 교감에게 배부하고, 홍보물 등은 본인이 접수해 게시·종결해요.',
};

/** 이 역할이 결재선을 지정(배부)하는가. 교사·장학사·팀장은 배부하지 않는다 */
export const assigns = (r: Role | '') => r !== 'teacher' && r !== 'officer' && r !== 'lead';

/** 배부하지 않고 '내 업무가 맞는지' 확인하고 접수하는 화면을 쓰는 역할 (교사·장학사·팀장) */
export const checksMine = (r: Role | '') => r === 'teacher' || r === 'officer' || r === 'lead';

/**
 * 첫 탭 이름 (2026-12-10 사용자 지시): 교감·부장·팀장 = 배부·결재, 교사·장학사 = 접수·결재, 주무관 = 배부.
 * 이 탭에서 받은 공문을 배부·접수하고, 내부결재(기안 문서)도 [결재하기]·F7로 처리한다.
 */
export const homeTabLabel = (r: Role | '') =>
  r === 'teacher' || r === 'officer' ? '접수·결재' : r === 'clerk' ? '배부' : '배부·결재';

/** 결재대기 공문을 본인 접수할 때 '저장 후 편철'·'바로 편철'을 고르는 역할 (교감·부장·팀장) */
export const fileRole = (r: Role | '') => r === 'vp' || r === 'head' || r === 'lead';

/** 교육청·교육지원청에서 쓰는 역할 (업무분장표 기본값이 부서 업무분장표) */
export const officeRole = (r: Role | '') => r === 'officer' || r === 'lead';

/** 보낸 곳의 종류: 교육청·교육지원청 / 다른 학교 / 그 밖의 기관 */
export function senderKind(text: string): SenderKind {
  const t = (text || '').replace(/\s/g, '');
  if (/교육청|교육지원청|교육부/.test(t)) return 'office';
  if (/(초등|중|고등|특수)학교|유치원/.test(t) && !/대학교/.test(t)) return 'school';
  return 'external';
}

export type RouteKind = 'assign' | 'vp' | 'post';

export interface RouteGuess {
  route: RouteKind;
  /** 판단 근거 낱말 (가중치 큰 순) */
  reasons: string[];
  vpScore: number;
  postScore: number;
}

function routeScore(r: DutyRoute, tokens: string[], kind: SenderKind): { score: number; top: string[] } {
  let score = r.prior + (r.senders[kind] ?? 0);
  const hits: [string, number][] = [];
  for (const t of tokens) {
    const w = r.words[t];
    if (w === undefined) continue;
    score += w;
    if (w > 0) hits.push([t, w]);
  }
  hits.sort((a, b) => b[1] - a[1]);
  return { score, top: hits.slice(0, 3).map((h) => h[0]) };
}

/** 공문 갈래: 배부할 공문 / 교감이 직접 처리할 공문 / 게시하고 종결할 공문 */
export function classifyRoute(doc: Pick<DocInfo, 'title' | 'origDept' | 'senderInst'>, duty: DutyDict | null): RouteGuess {
  if (!duty?.routes) return { route: 'assign', reasons: [], vpScore: 0, postScore: 0 };
  const tokens = tokenize(doc.title || '');
  const kind = senderKind(`${doc.senderInst || ''} ${doc.origDept || ''}`);
  const post = routeScore(duty.routes.post, tokens, kind);
  const vp = routeScore(duty.routes.vp, tokens, kind);
  const kindLabel = kind === 'external' ? '교육청 밖 기관' : kind === 'school' ? '다른 학교' : '';
  if (post.score > duty.routes.post.threshold) {
    return { route: 'post', reasons: [kindLabel, ...post.top].filter(Boolean), vpScore: vp.score, postScore: post.score };
  }
  if (vp.score > duty.routes.vp.threshold) {
    return { route: 'vp', reasons: vp.top, vpScore: vp.score, postScore: post.score };
  }
  return { route: 'assign', reasons: [], vpScore: vp.score, postScore: post.score };
}

/** 내 기록에 '직접 처리'가 이만큼 있으면 사전보다 내 기록을 믿는다 */
export const SELF_TRUST_RECORDS = 200;

/**
 * 배부하지 않고 직접 처리하라고 권할까.
 *  dictSays  학교 업무 사전이 '직접 처리 갈래'라고 함 (여러 학교 평균이라 학교마다 습관이 다르면 틀림)
 *  selfScore 내 기록 투표에서 '직접 처리' 몫 (0~20)
 * 내 '직접 처리' 기록이 충분하면 사전은 기록이 조금이라도 뒷받침할 때만 쓴다.
 */
export function suggestSelf(dictSays: boolean, selfScore: number, history: HistoryRecord[]): boolean {
  if (selfScore >= 8) return true;
  if (!dictSays) return false;
  let mine = 0;
  for (const h of history) if (h.handlerId === SELF && ++mine >= SELF_TRUST_RECORDS) break;
  return mine < SELF_TRUST_RECORDS || selfScore >= 3;
}

/** 행정실 사람인가 (주무관이 교무 공문을 교감에게 넘길지 판단할 때) */
export function isAdminStaff(s: Staff): boolean {
  return /행정/.test(s.dept) || /주무관|실장|행정/.test(s.position);
}

export function isVp(s: Staff): boolean {
  return /교감/.test(s.position);
}

/** 명단에서 나 */
export function findMe(staff: Staff[], me: string): Staff | null {
  return me ? staff.find((s) => staffKey(s) === me) ?? null : null;
}

/**
 * 역할에 맞게 추천 후보로 볼 사람을 고른다.
 *  - 부장: 나와 우리 부서 사람 (부서를 모르면 전체)
 *  - 그 밖: 전체 (교감 본인은 후보에서 뺌)
 */
export function poolFor(role: Role | '', staff: Staff[], me: Staff | null): Staff[] {
  if (role === 'head' && me?.dept) return staff.filter((s) => s.dept === me.dept);
  if (role === 'vp' && me) return staff.filter((s) => staffKey(s) !== staffKey(me));
  return staff;
}
