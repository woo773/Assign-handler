// 공문 한 건의 기본 결재선 제안. 공문 창 화면(Recommend)과 주무관 접수대기 목록이 같이 쓴다.
//  - 추천 후보(역할별 후보 범위), 갈래(본인 접수·게시 종결 권유), 기본 담당자, 기본 부장(팀장)

import { headOf, historyVotes, positionOf, recommend, staffKey, tokenize, type Candidate, type Recommendation } from './recommend.ts';
import { assigns, classifyRoute, findMe, isAdminStaff, isVp, poolFor, SELF, suggestSelf as shouldSuggestSelf, type RouteGuess } from './roles.ts';
import type { AttachHit } from './attachments.ts';
import type { DeptDict, DocInfo, DutyDict, HistoryRecord, ListPage, Role, Settings, Staff } from './types.ts';

/** 내 배부 기록에서 '직접 처리'가 이 점수(최대 20)를 넘으면 직접 처리를 권한다 */
export const SELF_VOTE = 8;

export interface LineSuggestion {
  role: Role;
  me: Staff | null;
  rec: Recommendation;
  route: RouteGuess;
  /** 배부하지 않고 본인 접수(교감: 직접 처리, 주무관: 게시·종결)를 권하는가 */
  suggestSelf: boolean;
  selfReasons: string[];
  /** 학교 행정실 주무관 */
  clerkSchool: boolean;
  /** 결재선 앞에 부장(팀장)을 늘 넣는가 (부서 주무관) */
  withHead: boolean;
  /** 공문마다 '부장을 관리자로' 체크박스로 부장을 넣을 수 있는가 (교감, 기본 꺼짐) */
  headOptional: boolean;
  vpStaff: Staff | null;
  top: Candidate | null;
  /** 교무 업무라서 교감에게 보내는가 (학교 주무관) */
  toVp: boolean;
  /** 기본 담당자 (staffKey, 없으면 빈칸) */
  defaultKey: string;
  /** 고르기 쉬운 후보 (최대 3명, 교감 포함) */
  choices: Candidate[];
}

export function suggestLine(
  info: Pick<DocInfo, 'title' | 'origDept' | 'senderInst' | 'attachments'>,
  staff: Staff[], history: HistoryRecord[], settings: Settings,
  dict: DeptDict | null, duty: DutyDict | null, attachHits: AttachHit[] = [],
): LineSuggestion {
  const role: Role = settings.role || 'vp';
  const me = findMe(staff, settings.me);
  const clerkSchool = role === 'clerk' && settings.orgKind === 'school';
  // 부서 주무관은 늘 팀장 → 담당자. 교감은 기본 담당자만, 공문마다 '부장을 관리자로'를 켜면 부장 → 담당자
  const withHead = role === 'clerk' && !clerkSchool;
  const headOptional = role === 'vp';
  const vpStaff = clerkSchool ? staff.find(isVp) ?? null : null;

  // 추천: 부장은 우리 부서 안에서, 교감은 본인 빼고, 그 밖은 전체에서
  const pool = poolFor(role, staff, me);
  const rec = recommend(info, pool, history, settings.confidentRatio, dict, attachHits, duty);

  // 갈래: 배부하지 않고 내가 직접 처리할 공문인가 (학교 업무 사전 + 내 기록)
  const route = classifyRoute(info, duty);
  const selfVote = historyVotes(tokenize(info.title), info.origDept || '', history).get(SELF)?.score ?? 0;
  const dictSelf = (role === 'vp' && route.route === 'vp') || (role === 'clerk' && route.route === 'post');
  // 부장교사는 학교 사전 갈래는 쓰지 않고 내 기록(본인 접수)만 본다
  const suggestSelf = assigns(role) && shouldSuggestSelf(dictSelf, selfVote, history);
  const selfReasons = [...(selfVote >= SELF_VOTE ? ['지난번에도 본인 접수'] : []), ...(dictSelf ? route.reasons : [])];

  // 기본 담당자. 학교 주무관은 행정실 업무가 아니면 교감에게 보낸다.
  const top = rec.candidates[0] ?? null;
  const toVp = clerkSchool && !!vpStaff && (!top || !isAdminStaff(top.staff));
  const defaultKey = toVp && vpStaff ? staffKey(vpStaff) : top?.key ?? '';
  const choices: Candidate[] = toVp && vpStaff
    ? [{ staff: vpStaff, key: staffKey(vpStaff), score: 0, reasons: ['교무 업무는 교감에게'] }, ...rec.candidates.filter((c) => c.key !== staffKey(vpStaff))].slice(0, 3)
    : rec.candidates;

  return { role, me, rec, route, suggestSelf, selfReasons, clerkSchool, withHead, headOptional, vpStaff, top, toVp, defaultKey, choices };
}

/** 결재경로설정 라디오 title과 맞춰 볼 '이름(직위)' */
export function titleOf(s: Staff): string {
  const p = positionOf(s);
  return p ? `${s.name}(${p})` : '';
}

/** 결재선 (부장·팀장 → 담당자). 부장을 넣지 않는 역할이면 담당자만 */
export function lineOf(handler: Staff | null, staff: Staff[], withHead: boolean): Staff[] {
  if (!handler) return [];
  const head = withHead ? headOf(handler, staff) : null;
  return [head && head !== handler ? head : null, handler].filter((x): x is Staff => !!x);
}

/**
 * 크롬 목록 한 줄 → 추천에 쓰는 공문 정보.
 *  접수대기: '기안부서'는 보낸 기관(예: 서울특별시교육청), 문서번호 앞부분이 원기안부서(예: 창의미래교육과-2145).
 *  결재대기: 문서번호는 우리 학교 접수번호라 쓰지 않고, '기안(발송)부서'(예: 서울특별시교육청 창의미래교육과)의 끝 낱말이 원기안부서.
 */
export function infoFromRow(row: { title: string; docNo: string; dept: string }, page: ListPage = 'receipt'): DocInfo {
  const dept = (row.dept || '').trim();
  let origDept = '';
  if (page === 'receipt') {
    const m = /^(.+?)-\d+$/.exec((row.docNo || '').trim());
    origDept = m ? m[1].trim() : '';
  } else {
    const parts = dept.split(/\s+/).filter(Boolean);
    origDept = parts.length > 1 ? parts[parts.length - 1] : '';
  }
  return {
    receipt: page === 'receipt',
    title: row.title,
    origDept,
    senderInst: dept,
    attachments: [],
    apprLines: [],
    missing: [],
    readMs: 0,
  };
}
