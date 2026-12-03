// 첨부 명단 읽기 논리.
//   1) 열어 볼 첨부 고르기: 이름에 명단·명부·대상자·대상·결과 등 '명단이 있을 것 같은' 말이 있는 것만
//   2) 사용자가 승인한 파일의 표에서 명단 속 사람 찾기 (미선정·탈락 줄은 빼고, 다른 학교 줄도 뺌)
//   3) 찾은 사람 → 담당자 가산(1명이면 강하게) + 공람 추천
// 표 내용은 메모리에서만 쓰고 저장하지 않는다.

import { staffKey } from './recommend.ts';
import type { Staff } from './types.ts';

/** 첨부 이름에 이 말이 있으면 명단이 들어 있을 것으로 본다 */
export const LIST_WORDS = [
  '명단', '명부', '대상자', '대상', '결과', '선정', '선발', '합격', '추천자', '참가자', '참석자',
  '수강자', '연수자', '위원', '배정', '현황', '대상교', '지원자', '신청자',
];

/** 이 말만 맞은 경우는 약한 신호: 이름에 양식·서식 등이 있으면 빈 양식으로 보고 빼다 */
const WEAK_WORDS = new Set(['결과', '현황', '대상', '배정', '위원']);
const FORM_WORDS = /(양식|서식|신청서|계획서|계획|안내|매뉴얼|설명서|예시|작성\s?요령)/;

/** 내용을 읽을 수 있는 형식 */
export const READABLE = ['xlsx', 'hwpx', 'hwp', 'csv'];

export interface AttachmentCandidate {
  /** 첨부 칸에 보이는 글자 그대로 (파일 고르기 기본 이름으로도 씀) */
  label: string;
  /** 파일 이름 (크기 표기 등 뺀 것) */
  fileName: string;
  ext: string;
  readable: boolean;
  /** 이름에서 찾은 말 */
  matched: string[];
}

/** 첨부 칸 한 줄에서 파일 이름만 뽑는다: '1. 연수 대상자 명단.xlsx (12KB)' → '1. 연수 대상자 명단.xlsx' */
export function fileNameOf(label: string): { fileName: string; ext: string } {
  const m = (label || '').match(/([^\\/:*?"<>|\r\n]+?\.([A-Za-z0-9]{2,5}))(?=\s*(\(|\[|$|\s{2,}|\d+(\.\d+)?\s?[KMG]?B))/);
  if (!m) return { fileName: (label || '').trim(), ext: '' };
  return { fileName: m[1].trim(), ext: m[2].toLowerCase() };
}

export function likelyListAttachments(attachments: string[]): AttachmentCandidate[] {
  const out: AttachmentCandidate[] = [];
  for (const label of attachments || []) {
    const { fileName, ext } = fileNameOf(label);
    const base = fileName.replace(/\.[^.]+$/, '');
    const matched = LIST_WORDS.filter((w) => base.includes(w));
    // '대상'은 '대상자'에 포함되므로 겹치는 말은 긴 것만
    const uniq = matched.filter((w) => !matched.some((o) => o !== w && o.includes(w)));
    if (uniq.length === 0) continue;
    if (uniq.every((w) => WEAK_WORDS.has(w)) && FORM_WORDS.test(base)) continue;   // '결과 보고 양식' 같은 빈 양식
    out.push({ label, fileName, ext, readable: READABLE.includes(ext), matched: uniq });
  }
  return out;
}

// ── 표 읽기 ─────────────────────────────────────────────

export type Table = string[][];

export interface AttachHit {
  staff: Staff;
  key: string;
  file: string;
  /** 선정·합격 같은 긍정 표시가 같은 줄에 있었는지 */
  selected: boolean;
  /** 같은 줄에 학교명이 있었는데 우리 학교인지 확인하지 못함 (설정의 학교 이름이 비어 있음) */
  orgUnverified: boolean;
}

const NEGATIVE = /^(미\s?선정|미\s?선발|탈락|불합격|제외|불참|미참석|미대상|해당\s?없음|X|×|✕)$/;
const POSITIVE = /(선정|선발|합격|대상|참석|참가|확정|^O$|^○$|^◯$|^●$)/;
const SCHOOL_CELL = /([가-힣]{2,}(초등학교|초|중학교|중|고등학교|고|유치원|교육지원청|학교))$/;

const compact = (s: string) => (s || '').replace(/\s+/g, '');

/** '서울북부초등학교' ↔ '북부초' 같은 표기 차이를 맞춘다 */
export function sameOrg(cell: string, orgName: string): boolean {
  const norm = (s: string) => compact(s).replace(/^서울(특별시)?/, '').replace(/초등학교$/, '초').replace(/중학교$/, '중').replace(/고등학교$/, '고');
  const a = norm(cell), b = norm(orgName);
  return !!a && !!b && (a === b || a.includes(b) || b.includes(a));
}

/** 칸 하나에서 사람 이름 후보들 ('홍길동', '홍길동 교사', '홍길동(교사)', '홍길동, 김철수') */
function namesInCell(cell: string): string[] {
  const c = (cell || '').trim();
  if (!c || c.length > 60) return [];
  return c
    .split(/[,，、/·\n]+/)
    .map((x) => x.trim().replace(/\s*(\(.*?\)|교사|선생님|선생|부장|교감|교장|강사|님)$/, '').replace(/\s+/g, ''))
    .filter((x) => /^[가-힣]{2,5}$/.test(x));
}

export function analyzeTables(file: string, tables: Table[], staff: Staff[], orgName: string): AttachHit[] {
  const byName = new Map<string, Staff[]>();
  for (const s of staff) {
    const n = compact(s.name);
    if (n.length >= 2) byName.set(n, [...(byName.get(n) ?? []), s]);
  }
  const hits = new Map<string, AttachHit>();

  for (const table of tables) {
    for (const row of table) {
      const cells = (row || []).map((c) => (c ?? '').trim());
      if (cells.every((c) => !c)) continue;
      if (cells.some((c) => NEGATIVE.test(compact(c)))) continue;   // 미선정·탈락 줄

      // 학교명 칸이 있으면 우리 학교 줄만
      const schoolCells = cells.filter((c) => SCHOOL_CELL.test(compact(c)) && c.length <= 30);
      let orgUnverified = false;
      if (schoolCells.length > 0) {
        if (orgName.trim()) { if (!schoolCells.some((c) => sameOrg(c, orgName))) continue; }
        else orgUnverified = true;
      }
      const selected = cells.some((c) => POSITIVE.test(compact(c)) && c.length <= 10);

      for (const c of cells) {
        for (const n of namesInCell(c)) {
          for (const s of byName.get(n) ?? []) {
            const key = staffKey(s);
            const prev = hits.get(key);
            hits.set(key, {
              staff: s, key, file,
              selected: (prev?.selected ?? false) || selected,
              orgUnverified: (prev ? prev.orgUnverified : true) && orgUnverified,
            });
          }
        }
      }
    }
  }
  return [...hits.values()];
}

/** 담당자 점수 가산: 명단에 1명이면 강하게, 여러 명이면 조금. 학교 확인이 안 된 사람은 절반. */
export function handlerBoost(hit: AttachHit, totalHits: number): number {
  const base = totalHits === 1 ? 8 : 3;
  return (hit.selected ? base : base * 0.7) * (hit.orgUnverified ? 0.5 : 1);
}
