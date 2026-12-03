// K-에듀파인 문서등록대장(접수) CSV → 배부 기록.
// 대장의 '결재권자'가 그 공문을 마지막으로 처리한 담당자다. 제목 원문은 저장하지 않고 낱말만 남긴다.

import type { HistoryRecord, Staff } from './types.ts';
import { staffKey, tokenize } from './recommend.ts';
import { SELF } from './roles.ts';

export interface RegisterRow {
  title: string;
  /** 기안(접수)자: 접수한 사람 (대개 행정실 주무관) */
  receiver: string;
  /** 결재권자: 마지막으로 처리한 담당자 (진행 중이면 빈칸) */
  handler: string;
  /** 등록일자 YYYY-MM-DD */
  date: string;
  /** 수신(발신)자: 보낸 기관·부서 */
  sender: string;
  /** 게시여부 Y */
  posted: boolean;
}

export type RegisterResult = { ok: true; rows: RegisterRow[] } | { ok: false; problem: string };

/** 따옴표·줄바꿈이 든 칸까지 읽는 CSV 해석 */
export function parseCsv(text: string): string[][] {
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = '';
  let q = false;
  const s = text.replace(/^﻿/, '');
  for (let i = 0; i < s.length; i++) {
    const ch = s[i];
    if (q) {
      if (ch === '"') {
        if (s[i + 1] === '"') { cell += '"'; i++; } else q = false;
      } else cell += ch;
    } else if (ch === '"') q = true;
    else if (ch === ',') { row.push(cell); cell = ''; }
    else if (ch === '\n' || ch === '\r') {
      if (ch === '\r' && s[i + 1] === '\n') i++;
      row.push(cell); cell = '';
      if (row.some((c) => c !== '')) rows.push(row);
      row = [];
    } else cell += ch;
  }
  row.push(cell);
  if (row.some((c) => c !== '')) rows.push(row);
  return rows;
}

const ENT: Record<string, string> = { '&apos;': "'", '&quot;': '"', '&lt;': '<', '&gt;': '>', '&amp;': '&', '&nbsp;': ' ' };
const unescape = (s: string) => s.replace(/&(apos|quot|lt|gt|amp|nbsp);/g, (m) => ENT[m] ?? m).trim();

/** 열 이름을 찾는다 (괄호·띄어쓰기 차이 무시) */
function col(header: string[], ...names: string[]): number {
  const h = header.map((x) => x.replace(/[\s()]/g, ''));
  for (const n of names) {
    const i = h.findIndex((x) => x === n.replace(/[\s()]/g, ''));
    if (i >= 0) return i;
  }
  for (const n of names) {
    const i = h.findIndex((x) => x.includes(n.replace(/[\s()]/g, '')));
    if (i >= 0) return i;
  }
  return -1;
}

export function parseRegister(text: string): RegisterResult {
  const all = parseCsv(text);
  const hi = all.findIndex((r) => r.some((c) => c.trim() === '제목') && r.some((c) => c.includes('결재권자')));
  if (hi < 0) return { ok: false, problem: '문서등록대장 모양이 아니에요. 첫 줄에 "제목"과 "결재권자" 칸이 있어야 해요.' };
  const h = all[hi];
  const c = {
    kind: col(h, '결재유형'),
    title: col(h, '제목'),
    receiver: col(h, '기안(접수)자', '접수자'),
    handler: col(h, '결재권자'),
    date: col(h, '등록일자', '접수일자'),
    sender: col(h, '수신(발신)자', '발신자', '발신기관'),
    posted: col(h, '게시여부'),
  };
  const at = (r: string[], i: number) => (i >= 0 ? (r[i] ?? '').trim() : '');
  const rows: RegisterRow[] = [];
  for (const r of all.slice(hi + 1)) {
    const kind = at(r, c.kind);
    if (kind && kind !== '접수') continue;   // 생산 문서는 배부 기록이 아님
    const title = unescape(at(r, c.title));
    if (!title) continue;
    rows.push({
      title,
      receiver: at(r, c.receiver),
      handler: at(r, c.handler).replace(/^미지정$/, ''),
      date: at(r, c.date),
      sender: unescape(at(r, c.sender)),
      posted: /^y/i.test(at(r, c.posted)),
    });
  }
  if (rows.length === 0) return { ok: false, problem: '접수 공문 줄을 찾지 못했어요.' };
  return { ok: true, rows };
}

export interface RegisterImport {
  records: HistoryRecord[];
  /** 대장 줄 수 (결재권자가 있는 것) */
  total: number;
  /** 명단에 없어서 뺀 결재권자 이름별 건수 (화면에만 보여 주고 저장하지 않음) */
  unmatched: Map<string, number>;
  /** 이름이 같은 사람이 명단에 둘 이상이라 뺀 건수 */
  ambiguous: number;
  /** 가장 이른·늦은 등록일 */
  from: string;
  to: string;
  /** '직접 처리'로 바꾼 건수 */
  self: number;
}

/** 대장 줄을 배부 기록으로. 결재권자 이름이 명단에 딱 한 명일 때만 쓴다. */
export function registerToHistory(rows: RegisterRow[], staff: Staff[], selfName = ''): HistoryRecord[] {
  return importRegister(rows, staff, selfName).records;
}

/** 대장에서 가장 자주 나온 이름 (접수자·결재권자). '대장에서 내 이름'의 기본값을 고를 때 씀 */
export function frequentNames(rows: RegisterRow[], field: 'receiver' | 'handler', limit = 8): [string, number][] {
  const c = new Map<string, number>();
  for (const r of rows) if (r[field]) c.set(r[field], (c.get(r[field]) ?? 0) + 1);
  return [...c].sort((a, b) => b[1] - a[1]).slice(0, limit);
}

/**
 * selfName: 대장에서 '나'의 이름. 결재권자가 나인 공문은 배부하지 않고 직접 처리한 것이므로
 * 담당자가 아니라 '직접 처리'(SELF) 기록으로 바꾼다. (교감: 직접 처리·공람, 주무관: 게시·종결)
 */
export function importRegister(rows: RegisterRow[], staff: Staff[], selfName = ''): RegisterImport {
  const byName = new Map<string, Staff[]>();
  for (const s of staff) {
    const n = s.name.trim();
    if (!n) continue;
    byName.set(n, [...(byName.get(n) ?? []), s]);
  }
  const out: RegisterImport = { records: [], total: 0, unmatched: new Map(), ambiguous: 0, from: '', to: '', self: 0 };
  const me = selfName.trim();
  for (const r of rows) {
    if (!r.handler) continue;
    out.total++;
    const isSelf = !!me && r.handler === me;
    const found = byName.get(r.handler) ?? [];
    if (!isSelf && found.length === 0) { out.unmatched.set(r.handler, (out.unmatched.get(r.handler) ?? 0) + 1); continue; }
    if (!isSelf && found.length > 1) { out.ambiguous++; continue; }
    if (isSelf) out.self++;
    const d = /^\d{4}-\d{2}-\d{2}$/.test(r.date) ? r.date : '';
    if (d && (!out.from || d < out.from)) out.from = d;
    if (d && (!out.to || d > out.to)) out.to = d;
    out.records.push({
      words: tokenize(r.title).slice(0, 30),
      dept: r.sender,
      handlerId: isSelf ? SELF : staffKey(found[0]),
      corrected: false,
      at: d ? `${d}T09:00:00.000Z` : new Date().toISOString(),
      src: 'register',
    });
  }
  return out;
}
