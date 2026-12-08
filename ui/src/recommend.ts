// 추천 엔진. 설계서 7장의 층:
//   ① 교육청 부서 사전 (data/dept-dictionary.json, 원기안부서 → 업무 분야)
//   ② 업무분장표 (학교 또는 교육청 부서, 사용자가 불러온 것만)
//   ②' 학교 업무 분야 사전 (data/duty-dictionary.json, 공문 제목 → 업무 분야 → 그 분야를 맡은 사람)
//   ③ 이 PC의 배부 기록 (직접 배부 + 문서등록대장에서 불러온 기록)
// 외부로 아무것도 보내지 않는다.

import type { DeptDict, DeptEntry, DeptTeam, DocInfo, DutyArea, DutyDict, HistoryRecord, Staff } from './types.ts';
import { handlerBoost, type AttachHit } from './attachments.ts';

export type Confidence = 'strong' | 'several' | 'unsure';

export interface Candidate {
  staff: Staff;
  key: string;
  score: number;
  /** 근거 칩 (예: '제목: 학교폭력', '과거 배부 3회') */
  reasons: string[];
}

export interface DeptMatch {
  dept: DeptEntry;
  /** 제목과 업무가 가장 많이 겹치는 팀 (없으면 null) */
  team: DeptTeam | null;
}

export interface Recommendation {
  candidates: Candidate[];
  confidence: Confidence;
  /** 배부 기록에 남길 제목·첨부 낱말 */
  words: string[];
  /** 원기안부서를 사전에서 찾았으면 */
  dept: DeptMatch | null;
}

/** 업무 판단에 도움이 안 되는 흔한 낱말 */
const STOP = new Set([
  '안내', '알림', '협조', '요청', '제출', '관련', '계획', '결과', '보고', '개최', '실시', '운영', '추진',
  '학교', '초등학교', '교육', '교육청', '지원청', '서울특별시', '서울', '년도', '학년도', '공문', '송부',
  '및', '등', '의', '건', '붙임', '첨부', '변경', '재안내', '추가', '수정', '알려드립니다',
]);

/** 제출·정산처럼 '배부 대상'보다 '처리 행위'를 뜻해 점수에 약하게만 반영할 낱말 */
const ACTION = new Set(['제출', '정산', '회신', '취합', '조사', '확인']);

/** 사람을 가리키는 열쇠: 사용자ID, 없으면 이름+부서 */
export function staffKey(s: Pick<Staff, 'userId' | 'name' | 'dept'>): string {
  return s.userId ? s.userId : `~${s.name}|${s.dept}`;
}

/** 명단에 이름이 같은 사람이 또 있는가 (동명이인) */
export function hasNamesake(s: Pick<Staff, 'name'>, staff: Pick<Staff, 'name'>[]): boolean {
  const n = s.name.trim();
  return staff.filter((x) => x.name.trim() === n).length > 1;
}

/**
 * 결재선 지정에 에듀파인 사용자ID가 꼭 있어야 하는가.
 * 평소에는 이름으로 찾고(찾은 ID는 자동 저장), 명단에 동명이인이 있을 때만 ID가 필요하다.
 * 에듀파인에만 있는 동명이인은 지정할 때 알아내서 멈추고 ID를 물어본다.
 */
export function needsUserId(s: Pick<Staff, 'userId' | 'name'>, staff: Pick<Staff, 'name'>[]): boolean {
  return !s.userId && hasNamesake(s, staff);
}

/** 한글·영문·숫자 덩어리로 나누고, 짧거나 흔한 낱말은 뺀다 */
export function tokenize(text: string): string[] {
  const out: string[] = [];
  for (const raw of (text || '').split(/[^0-9A-Za-z가-힣]+/)) {
    const w = raw.replace(/^제?\d+(학년도|년도|학년|년|회|차|기|월|일)?/, '').trim();
    if (w.length < 2 || STOP.has(w)) continue;
    out.push(w);
  }
  return [...new Set(out)];
}

/** 업무 글에서 그 말만으로는 업무를 가리키지 못하는 낱말 */
const GENERIC = new Set([
  '업무', '관리', '운영', '총괄', '기획', '추진', '지원', '담당', '행사', '관련', '계획', '교육', '제반', '처리', '보고',
  '학생', '교사', '학교', '업무지원', '선정', '학년', '프로그램', '작성', '구성', '주관', '협조', '실시', '안내', '제작',
  '편성', '평가', '위원회', '연수', '기타', '각종', '전반', '부장', '계', '팀', '부서', '정산', '구입', '신청', '등',
  '연계', '생활', '개정', '외부', '공고', '배정', '심의', '집행', '증명', '통합', '강사', '채용', '채용관리', '지원사업',
  '학생모집', '공동체', '안전하고', '학교만들기', '봉사자', '활동', '자료', '진단', '선출', '후보등록', '임원', '대회',
  '참가', '모집', '실적', '외부기관', '의뢰', '검사', '연구', '보충', '준비', '확충', '정비', '대여', '배부', '탑재',
]);

/**
 * 업무분장표의 업무 글 → 키워드.
 * '급식 및 영양교육, 학교폭력전담기구(사안처리)' → 급식, 영양교육, 학교폭력전담기구, 사안처리
 * 띄어쓴 긴 구절은 낱말로도 나눈다 ('학교폭력예방교육 행사 추진' → 학교폭력예방교육).
 */
export function dutyKeywords(s: Pick<Staff, 'duties'>): string[] {
  const out = new Set<string>();
  for (const raw of (s.duties || '').split(/[,，、/\n;()（）∘◦•▪○·‧]+|\s+및\s+|\s+등\s*/)) {
    const p = raw.replace(/^[\s\-*★]+|[\s\-*★]+$/g, '').replace(/\s*등$/, '').trim();
    if (p.length < 2) continue;
    const words = p.split(/\s+/);
    const parts = words.filter((w) => w.length >= 2 && !GENERIC.has(w) && !/^\d/.test(w));
    if (words.length === 1) { if (parts.length) out.add(parts[0]); continue; }
    // 띄어쓴 구절: 짧으면 구절 그대로, 낱말은 세 글자 이상만 (두 글자 조각은 흔해서 엉뚱하게 맞음)
    if (p.length <= 10) out.add(p);
    for (const w of parts) if (w.length >= 3) out.add(w);
  }
  return [...out].filter((k) => !GENERIC.has(k) && !STOP.has(k));
}

export const compact = (s: string) => (s || '').replace(/[\s‧∙・]/g, '').replace(/·/g, '');

function includes(hay: string, needle: string): boolean {
  return compact(hay).includes(compact(needle));
}

/** 원기안부서가 같은가. '서울특별시교육청 민주시민교육과'와 '민주시민교육과'는 같다고 본다. */
export function sameDept(a: string, b: string): boolean {
  const x = compact(a), y = compact(b);
  if (!x || !y) return false;
  if (x === y) return true;
  return (x.length >= 4 && y.endsWith(x)) || (y.length >= 4 && x.endsWith(y));
}

/** 이 사람이 맡은 업무 분야 (업무분장표 글에 분야의 match 말이 있으면) */
export function staffAreas(s: Pick<Staff, 'duties' | 'dept'>, duty: DutyDict | null): DutyArea[] {
  if (!duty?.areas?.length) return [];
  const text = compact(`${s.duties || ''}`);
  if (!text) return [];
  return duty.areas.filter((a) => a.match.some((m) => text.includes(compact(m))));
}

/** 공문 제목이 가리키는 업무 분야와 점수 (높은 순) */
export function docAreas(title: string, duty: DutyDict | null): { area: DutyArea; score: number; words: string[] }[] {
  if (!duty?.areas?.length) return [];
  const t = compact(title);
  const out: { area: DutyArea; score: number; words: string[] }[] = [];
  for (const a of duty.areas) {
    let score = 0;
    const words: string[] = [];
    for (const [w, v] of Object.entries(a.words)) {
      if (v > 0 && t.includes(compact(w))) { score += v; words.push(w); }
    }
    if (score > 0) out.push({ area: a, score, words });
  }
  return out.sort((a, b) => b.score - a.score);
}

/** 원기안부서 글자에서 사전의 부서를 찾는다 (가장 긴 이름 우선). 실·국 이름만 맞으면 그것을 쓴다. */
export function findDept(origDept: string, dict: DeptDict | null | undefined): DeptEntry | null {
  if (!origDept || !dict?.departments?.length) return null;
  const o = compact(origDept);
  let best: DeptEntry | null = null;
  for (const d of dict.departments) {
    const n = compact(d.name);
    if (n.length >= 2 && o.includes(n) && (!best || n.length > compact(best.name).length)) best = d;
  }
  return best;
}

/** 부서 안에서 제목 낱말과 업무가 가장 많이 겹치는 팀 */
export function findTeam(dept: DeptEntry, titleWords: string[]): DeptTeam | null {
  let best: DeptTeam | null = null;
  let bestHits = 0;
  for (const t of dept.teams) {
    const text = compact(t.duties.join(' '));
    const hits = titleWords.filter((w) => w.length >= 2 && text.includes(compact(w))).length;
    if (hits > bestHits) { best = t; bestHits = hits; }
  }
  return best;
}

export function recommend(
  doc: Pick<DocInfo, 'title' | 'origDept' | 'attachments'>,
  staff: Staff[],
  history: HistoryRecord[],
  confidentRatio = 1.6,
  dict: DeptDict | null = null,
  attachHits: AttachHit[] = [],
  duty: DutyDict | null = null,
): Recommendation {
  const title = doc.title || '';
  const att = (doc.attachments || []).join(' ');
  const dept = doc.origDept || '';
  const words = tokenize(title + ' ' + att.replace(/\.[A-Za-z0-9]{2,5}\b/g, ' '));
  const titleList = tokenize(title);

  // 제목에 나온 학년 (한두 개 학년만 콕 집은 경우만. '1~6학년'·'전 학년'은 뺀다)
  const grades = gradesInTitle(title);

  // ②' 업무 분야 사전: 제목이 가리키는 분야
  const areasOfDoc = docAreas(title, duty).slice(0, 3);
  const areaById = new Map(areasOfDoc.map((a) => [a.area.id, a]));

  // ③ 배부 기록: 제목 낱말이 겹치는 지난 공문 가운데 가까운 것들이 누구에게 갔는지 (가까운 이웃 투표)
  const hist = historyVotes(titleList, dept, history);

  // ① 부서 사전: 원기안부서 → 그 부서(와 팀)의 업무 글
  const found = findDept(dept, dict);
  const team = found ? findTeam(found, titleList) : null;
  const teamText = team ? compact(team.duties.join(' ')) : '';
  const deptKeys = found ? found.keywords.map(compact).filter((k) => k.length >= 2) : [];
  const deptLabel = found ? found.name : '';

  const scored: Candidate[] = staff
    .filter((s) => s.name)
    .map((s) => {
      let score = 0;
      const reasons: string[] = [];
      let dictHits = 0;
      let dictScore = 0;

      for (const k of dutyKeywords(s)) {
        const w = Math.min(k.length, 6) / 2;
        const ck = compact(k);
        // ② 업무분장표 키워드: 제목 일치가 가장 강하고, 긴 키워드일수록 가중
        if (includes(title, k)) {
          score += 3 * w;
          reasons.push(`제목: ${k}`);
        } else if (att && includes(att, k)) {
          score += 1 * w;
          reasons.push(`첨부: ${k}`);
        } else if (dept && includes(dept, k)) {
          score += 0.8 * w;
          reasons.push(`원기안부서: ${dept}`);
        } else if (found && dictHits < 2 && ck.length >= 2) {
          // ① 사전: 담당자 업무가 원기안부서(팀)의 업무와 겹침.
          // 교육청 부서는 업무가 넓어서(예: 초등교육과) 거의 모든 사람과 겹치므로 보조 근거로만 쓴다.
          if (teamText && teamText.includes(ck)) {
            dictScore += 0.8 * w; dictHits++;
            reasons.push(`${deptLabel} 업무: ${k}`);
          } else if (ck.length >= 3 && deptKeys.some((d) => d.includes(ck) || (d.length >= 3 && ck.includes(d)))) {
            dictScore += 0.4 * w; dictHits++;
            reasons.push(`${deptLabel} 업무: ${k}`);
          }
        }
      }
      score += Math.min(dictScore, DEPT_MAX);

      // ④ 첨부 명단 (사용자가 승인해 연 첨부): 명단에 1명이면 강하게
      const key = staffKey(s);
      const hit = attachHits.find((h) => h.key === key);
      if (hit) {
        score += handlerBoost(hit, attachHits.length);
        reasons.push(`첨부 명단: ${hit.file}` + (hit.orgUnverified ? ' (학교 확인 필요)' : ''));
      }

      // 학년: 제목에 '6학년'이 있으면 6학년 담당(학년부장·담임)
      for (const g of grades) {
        if (new RegExp(`(^|[^0-9])${g}학년`).test(compact(`${s.dept} ${s.duties}`))) {
          score += GRADE_WEIGHT;
          reasons.push(`${g}학년`);
          break;
        }
      }

      // ②' 업무 분야: 제목이 가리키는 분야를 이 사람이 맡았는가.
      // 여러 분야를 두루 맡은 사람(부장 총괄 등)은 한 분야 전담자보다 약하게.
      if (areaById.size > 0) {
        const mine = staffAreas(s, duty);
        let best: { score: number; name: string } | null = null;
        for (const a of mine) {
          const d = areaById.get(a.id);
          if (d && (!best || d.score > best.score)) best = { score: d.score, name: a.name };
        }
        if (best) {
          const breadth = Math.max(1, mine.length / 4);
          score += (Math.min(best.score, 6) * AREA_WEIGHT) / Math.sqrt(breadth);
          reasons.push(`분야: ${best.name}`);
        }
      }

      // ③ 배부 기록
      // 사용자ID를 나중에 넣었어도 그 전(이름+부서 열쇠) 기록을 함께 본다
      const hv = [...new Set([key, `~${s.name}|${s.dept}`])].map((k) => hist.get(k)).filter((v): v is Vote => !!v)
        .reduce<Vote | null>((a, v) => (a ? { score: a.score + v.score, count: a.count + v.count, corrected: a.corrected || v.corrected } : { ...v }), null);
      if (hv) {
        score += hv.score;
        reasons.push(hv.corrected ? `과거 배부 ${hv.count}회 (직접 고침)` : `과거 배부 ${hv.count}회`);
      }

      // 처리어만 맞은 경우는 약하게
      if (reasons.length > 0 && words.length > 0 && words.every((w) => ACTION.has(w))) score *= 0.5;

      return { staff: s, key, score: Math.round(score * 10) / 10, reasons: [...new Set(reasons)] };
    })
    .filter((c) => c.score > 0)
    .sort((a, b) => b.score - a.score || a.staff.name.localeCompare(b.staff.name, 'ko'));

  const top = scored[0];
  const second = scored[1];
  let confidence: Confidence = 'unsure';
  if (top && top.score >= 4 && (!second || top.score >= second.score * confidentRatio)) confidence = 'strong';
  else if (top) confidence = 'several';

  return { candidates: scored.slice(0, 3), confidence, words, dept: found ? { dept: found, team } : null };
}

/** 업무 분야 점수에 곱하는 값 */
const AREA_WEIGHT = 1.5;
/** 교육청 부서 사전 층의 최대 점수 */
const DEPT_MAX = 2.5;
/** 제목의 학년과 담당 학년이 맞을 때 */
const GRADE_WEIGHT = 4;

/** 제목에서 콕 집은 학년 (예: '6학년 졸업앨범' → [6]). 범위(1~6학년)나 셋 이상이면 빈 배열. */
export function gradesInTitle(title: string): number[] {
  const t = title || '';
  if (/전\s*학년|[1-6]\s*[~∼-]\s*[1-6]\s*학년/.test(t)) return [];
  const out = new Set<number>();
  for (const m of t.matchAll(/(?:^|[^0-9])([1-6])(?:\s*[,·]\s*([1-6]))?\s*학년(?!도)/g)) {
    out.add(Number(m[1]));
    if (m[2]) out.add(Number(m[2]));
  }
  for (const m of t.matchAll(/초([1-6])(?![0-9])/g)) out.add(Number(m[1]));
  return out.size > 0 && out.size <= 2 ? [...out] : [];
}
/** 배부 기록에서 볼 가까운 공문 수 */
const NEIGHBORS = 10;
/** 배부 기록 층의 최대 점수 (가까운 공문이 모두 한 사람에게 갔을 때) */
const HISTORY_MAX = 20;

interface Vote { score: number; count: number; corrected: boolean }

/**
 * 배부 기록 투표. 제목 낱말이 겹치는 지난 공문을 드문 낱말일수록 가깝게 보고(IDF),
 * 가장 가까운 NEIGHBORS건이 누구에게 갔는지 나눠 갖는다. 같은 원기안부서면 조금 더 가깝게.
 * 기록이 수천 건이어도 많이 받은 사람이 독식하지 않도록 '몫'으로 계산한다.
 */
export function historyVotes(titleWords: string[], dept: string, history: HistoryRecord[]): Map<string, Vote> {
  const out = new Map<string, Vote>();
  if (history.length === 0 || titleWords.length === 0) return out;
  const want = new Set(titleWords);
  const df = new Map<string, number>();
  for (const h of history) for (const w of h.words) if (want.has(w)) df.set(w, (df.get(w) ?? 0) + 1);
  if (df.size === 0) return out;
  const N = history.length;
  const idf = (w: string) => Math.log(1 + N / (1 + (df.get(w) ?? 0)));
  const maxSim = titleWords.reduce((a, w) => a + (df.has(w) ? idf(w) : 0), 0) || 1;

  const near: { h: HistoryRecord; sim: number }[] = [];
  for (const h of history) {
    let sim = 0;
    for (const w of h.words) if (want.has(w)) sim += idf(w);
    if (sim === 0) continue;
    // 긴 제목의 기록은 우연히 겹치기 쉬우니 조금 낮춘다
    sim = sim / Math.sqrt(Math.max(1, h.words.length / 4));
    if (dept && sameDept(h.dept, dept)) sim *= 1.3;
    if (h.corrected) sim *= 1.5;
    near.push({ h, sim });
  }
  near.sort((a, b) => b.sim - a.sim || (a.h.at < b.h.at ? 1 : -1));
  const top = near.slice(0, NEIGHBORS);
  const total = top.reduce((a, x) => a + x.sim, 0);
  // 가장 가까운 공문이 이 공문과 얼마나 닮았는가 (0~1): 닮지 않았으면 기록 층 전체를 약하게
  const closeness = Math.min(1, top[0].sim / maxSim);
  for (const { h, sim } of top) {
    const v = out.get(h.handlerId) ?? { score: 0, count: 0, corrected: false };
    v.score += (sim / total) * HISTORY_MAX * (0.4 + 0.6 * closeness);
    v.count++;
    v.corrected ||= h.corrected;
    out.set(h.handlerId, v);
  }
  for (const v of out.values()) v.score = Math.round(v.score * 10) / 10;
  return out;
}

/** 화면에 보일 직위: 부장인데 직위가 '교사'면 '부장교사' */
export function positionOf(s: Pick<Staff, 'position' | 'isHead'>): string {
  return s.isHead && (s.position || '').trim() === '교사' ? '부장교사' : s.position;
}

/** 담당자의 부장 (본인이 부장이거나 부장이 지정 안 됐으면 null). headId는 부장의 staffKey. */
export function headOf(s: Staff, staff: Staff[]): Staff | null {
  if (s.isHead || !s.headId) return null;
  const me = staffKey(s);
  return staff.find((x) => staffKey(x) === s.headId && staffKey(x) !== me) ?? null;
}

/** 부장이 지정되지 않은 사람은 같은 부서의 부장(1명일 때)으로 잇는다. */
export function linkHeads(list: Staff[]): Staff[] {
  return list.map((s) => {
    if (s.isHead || !s.dept) return s;
    if (s.headId && list.some((h) => staffKey(h) === s.headId)) return s;
    const heads = list.filter((h) => h.isHead && h.dept === s.dept);
    return heads.length === 1 ? { ...s, headId: staffKey(heads[0]) } : { ...s, headId: '' };
  });
}

/** 오래된 배부 기록 정리 */
export function pruneHistory(history: HistoryRecord[], days: number, now = new Date()): HistoryRecord[] {
  const limit = now.getTime() - days * 86400000;
  return history.filter((h) => {
    const t = Date.parse(h.at);
    return Number.isNaN(t) || t >= limit;
  });
}
