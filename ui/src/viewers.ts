// 공람 추천: 공문에 나온 학년의 선생님 + 본문 명단에 이름이 나온 선생님.
// 본문은 메모리에서만 쓰고 저장하지 않는다. 배부 기록에도 넣지 않는다.

import { staffKey } from './recommend.ts';
import type { Staff } from './types.ts';
import type { AttachHit } from './attachments.ts';

export type Where = '제목' | '첨부' | '본문';

export interface ViewerCandidate {
  staff: Staff;
  key: string;
  reasons: string[];
  /** 처음부터 체크해 둘지 */
  preselect: boolean;
}

export interface ViewerRecommendation {
  /** 공문에서 찾은 학년 (1~6) */
  grades: number[];
  /** 학년을 어디서 찾았는지 (학년 → 처음 찾은 곳) */
  gradeWhere: Map<number, Where>;
  /** '전 학년' 같은 말이 있었는지 (전체 선생님은 너무 많아 체크하지 않음) */
  allGrades: boolean;
  candidates: ViewerCandidate[];
}

const ALL = [1, 2, 3, 4, 5, 6];

/** 글에서 학년 찾기. '2026학년도'처럼 학년도는 빼고, 범위·나열·저/중/고학년을 풀어 준다. */
export function extractGrades(text: string): { grades: number[]; all: boolean } {
  const t = (text || '').replace(/\s+/g, ' ');
  const set = new Set<number>();
  let all = false;

  if (/(전\s?학년|全학년|모든\s?학년|1\s?~\s?6\s?학년)(?!도)/.test(t)) all = true;
  if (/저학년(?!도)/.test(t)) [1, 2].forEach((g) => set.add(g));
  if (/중학년(?!도)/.test(t)) [3, 4].forEach((g) => set.add(g));
  if (/고학년(?!도)/.test(t)) [5, 6].forEach((g) => set.add(g));

  // 나열·범위: '3~4학년', '5·6학년', '3, 4, 5학년', '1-2학년'
  const list = /(?<![\d가-힣])((?:[1-6]\s*(?:~|∼|-|–|·|ㆍ|,|및|와|과)\s*)+[1-6])\s*학년(?!도)/g;
  for (const m of t.matchAll(list)) {
    const nums = m[1].match(/[1-6]/g)!.map(Number);
    const isRange = /[~∼\-–]/.test(m[1]) && nums.length === 2;
    if (isRange) for (let g = Math.min(...nums); g <= Math.max(...nums); g++) set.add(g);
    else nums.forEach((g) => set.add(g));
  }
  // 하나: '5학년', '제5학년'
  for (const m of t.matchAll(/(?<!\d)([1-6])\s*학년(?!도)/g)) set.add(Number(m[1]));

  if (all) ALL.forEach((g) => set.add(g));
  return { grades: [...set].sort(), all };
}

/** 담당자가 맡은 학년: '5-1 담임', '5학년 부장', 부서 '5학년' 등 */
export function staffGrades(s: Staff): number[] {
  const text = [s.dept, s.position, s.duties].join(' ');
  const set = new Set<number>();
  for (const m of text.matchAll(/(?<!\d)([1-6])\s*-\s*\d{1,2}\s*(?:반|담임)?/g)) set.add(Number(m[1]));
  for (const m of text.matchAll(/(?<!\d)([1-6])\s*학년(?!도)/g)) set.add(Number(m[1]));
  return [...set];
}

/** 본문에서 명단의 이름 찾기. 두 글자 이름은 앞뒤가 한글이 아닐 때만 (다른 낱말 속 글자 오인 방지). */
export function namesInText(text: string, staff: Staff[]): Staff[] {
  if (!text) return [];
  const found: Staff[] = [];
  const counts = new Map<string, number>();
  for (const s of staff) counts.set(s.name, (counts.get(s.name) ?? 0) + 1);
  for (const s of staff) {
    const n = s.name.trim();
    if (n.length < 2) continue;
    const esc = n.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const re = n.length === 2
      ? new RegExp(`(?<![가-힣])${esc}(?![가-힣])|(?<![가-힣])${esc}(?=\\s?(교사|선생|부장|교감|교장|강사|님))`)
      : new RegExp(`(?<![가-힣])${esc}`);
    if (re.test(text)) found.push(s);
  }
  // 동명이인은 누구인지 알 수 없으니 모두 후보로 두되, 표시만 같이 한다
  return found.filter((s) => (counts.get(s.name) ?? 0) >= 1);
}

/** 공람지정 창의 공람그룹 (프로그램 실행 중 한 번 읽어 둔 것) */
export interface ViewerGroup {
  id: string;
  name: string;
  tree: string;
}

/** 공람그룹 중 처음부터 체크해 둘 것: 공문에 나온 학년 그룹 ('(2026)목원초(5학년)'). 전 학년이면 체크하지 않음. */
export function groupGrade(name: string): number | null {
  const m = /(?<!\d)([1-6])\s*학년(?!도)/.exec(name || '');
  return m ? Number(m[1]) : null;
}

export function pickGroups(groups: ViewerGroup[], rec: Pick<ViewerRecommendation, 'grades' | 'allGrades'>): Set<string> {
  if (rec.allGrades || rec.grades.length === 0) return new Set();
  const want = new Set(rec.grades);
  return new Set(groups.filter((g) => { const n = groupGrade(g.name); return n !== null && want.has(n); }).map((g) => g.id));
}

export function recommendViewers(
  doc: { title: string; attachments: string[] },
  body: string | null,
  staff: Staff[],
  exclude: Set<string> = new Set(),
  attachHits: AttachHit[] = [],
): ViewerRecommendation {
  const gradeWhere = new Map<number, Where>();
  let allGrades = false;
  const scan = (text: string, where: Where) => {
    const r = extractGrades(text);
    if (r.all) allGrades = true;
    for (const g of r.grades) if (!gradeWhere.has(g)) gradeWhere.set(g, where);
  };
  scan(doc.title, '제목');
  scan((doc.attachments || []).join(' '), '첨부');
  if (body) scan(body, '본문');
  const grades = [...gradeWhere.keys()].sort();

  const byKey = new Map<string, ViewerCandidate>();
  const add = (s: Staff, reason: string, preselect: boolean) => {
    const key = staffKey(s);
    if (exclude.has(key)) return;
    const c = byKey.get(key) ?? { staff: s, key, reasons: [], preselect: false };
    if (!c.reasons.includes(reason)) c.reasons.push(reason);
    c.preselect = c.preselect || preselect;
    byKey.set(key, c);
  };

  // 해당 학년 선생님 (전 학년이면 너무 많아 체크는 하지 않음)
  if (grades.length > 0) {
    for (const s of staff) {
      const mine = staffGrades(s).filter((g) => gradeWhere.has(g));
      for (const g of mine) add(s, `${gradeWhere.get(g)}: ${g}학년`, !allGrades);
    }
  }
  // 승인해서 연 첨부 명단에 나온 선생님 (학교 확인이 안 된 사람은 체크하지 않음)
  for (const h of attachHits) add(h.staff, h.orgUnverified ? '첨부 명단 (학교 확인 필요)' : '첨부 명단', !h.orgUnverified);
  // 본문 명단에 이름이 나온 선생님
  for (const s of namesInText(body ?? '', staff)) add(s, '본문 명단', true);
  for (const s of namesInText(doc.title + ' ' + (doc.attachments || []).join(' '), staff)) add(s, '제목·첨부에 이름', true);

  const candidates = [...byKey.values()].sort(
    (a, b) => Number(b.preselect) - Number(a.preselect) ||
      (staffGrades(a.staff)[0] ?? 9) - (staffGrades(b.staff)[0] ?? 9) ||
      a.staff.name.localeCompare(b.staff.name, 'ko'),
  );
  return { grades, gradeWhere, allGrades, candidates };
}
