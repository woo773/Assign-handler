// 과제카드 추천: 공문 제목 ↔ 내 단위과제카드 이름 + 이 PC의 편철 기록.
//   ① 이름 겹침: 제목과 카드 이름을 두·세 글자 조각으로 나눠 겹치는 조각을 센다.
//      여러 카드에 흔한 조각(지원·관리·운영…)은 가볍게, 드문 조각(수석·영재…)은 무겁게 (IDF).
//   ② 편철 기록: 예전에 비슷한 제목의 공문을 어느 카드에 편철했는지 (사람이 직접 고른 것도 배움).
// 외부로 아무것도 보내지 않는다.

import { compact, tokenize } from './recommend.ts';
import type { TaskCard, TaskCardRecord } from './types.ts';

export type CardConfidence = 'strong' | 'several' | 'unsure';

export interface CardPick {
  card: TaskCard;
  score: number;
  /** 근거 칩 (예: '제목: 수석교사', '지난번 비슷한 공문 2건') */
  reasons: string[];
}

export interface CardRanking {
  picks: CardPick[];
  confidence: CardConfidence;
  /** 편철 기록에 남길 제목 낱말 */
  words: string[];
}

/** '[단위과제명] 과제카드명' → 둘로 나누기 */
export function splitName(name: string): { unit: string; card: string } {
  const m = /^\s*\[([^\]]*)\]\s*(.*)$/.exec(name || '');
  if (!m) return { unit: '', card: (name || '').trim() };
  return { unit: m[1].trim(), card: (m[2] || m[1]).trim() };
}

/** 공문 제목에서 흔히 쓰는 말 → 과제카드 이름에서 쓰는 말 (제목 뒤에 덧붙여 함께 비교) */
const SYNONYMS: [RegExp, string][] = [
  [/교과서/, '교과용도서'],
  [/육아휴직|질병휴직|휴직/, '휴직'],
  [/표창|훈장|포상/, '포상'],
  [/늘봄/, '방과후학교'],
  [/학폭/, '학교폭력'],
];

/** 제목 머리의 (○○초-추가)·[재안내] 같은 괄호 말과 연도·숫자를 뺀다 */
export function cleanTitle(title: string): string {
  let t = (title || '').trim();
  for (let i = 0; i < 3; i++) {
    const n = t.replace(/^[(\[【<〈「][^)\]】>〉」]*[)\]】>〉」]\s*/, '');
    if (n === t) break;
    t = n;
  }
  return t.replace(/\d+\s*(학년도|년도|학년|학기|년|월|일|차|회|기|명|부|호)?/g, ' ');
}

/** 비교용 제목: 정리한 제목 + 같은 뜻의 카드 쪽 말 */
function matchText(title: string): string {
  const t = cleanTitle(title);
  const extra = SYNONYMS.filter(([re]) => re.test(t)).map(([, w]) => w);
  return extra.length ? t + ' ' + extra.join(' ') : t;
}

/** 편철 기록에 남길 제목 낱말 */
export function titleWords(title: string): string[] {
  return tokenize(cleanTitle(title));
}

/** 한글·영문 덩어리 */
function chunks(text: string): string[] {
  return (text || '').split(/[^0-9A-Za-z가-힣]+/).filter((c) => c.length >= 2);
}

/** 두 글자·세 글자 조각 (세 글자는 '3:' 표시) */
function grams(text: string): Set<string> {
  const out = new Set<string>();
  for (const c of chunks(text)) {
    for (let i = 0; i + 2 <= c.length; i++) out.add(c.slice(i, i + 2));
    for (let i = 0; i + 3 <= c.length; i++) out.add('3:' + c.slice(i, i + 3));
  }
  return out;
}

const gramWeight = (g: string) => (g.startsWith('3:') ? 1.5 : 1);

/** 두 낱말 묶음이 얼마나 겹치는가 (자카드) */
function overlap(a: string[], b: string[]): number {
  if (!a.length || !b.length) return 0;
  const sa = new Set(a);
  let both = 0;
  for (const w of new Set(b)) if (sa.has(w)) both++;
  return both / (sa.size + new Set(b).size - both);
}

/** 기록의 카드가 지금 목록의 어느 카드인가 (ID가 같거나, ID가 바뀌었으면 이름이 같은 것) */
function cardOfRecord(r: TaskCardRecord, byId: Map<string, TaskCard>, byName: Map<string, TaskCard>): TaskCard | undefined {
  return byId.get(r.cardId) ?? byName.get(compact(r.name));
}

/** 제목 낱말 중 카드 이름에 (일부라도 세 글자 이상) 들어 있는 것 */
function matchedWords(words: string[], cardText: string): string[] {
  const out: string[] = [];
  for (const w of words) {
    if (cardText.includes(w)) { out.push(w); continue; }
    if (w.length >= 4) {
      for (let len = w.length - 1; len >= 3; len--) {
        let hit = '';
        for (let i = 0; i + len <= w.length; i++) if (cardText.includes(w.slice(i, i + len))) { hit = w.slice(i, i + len); break; }
        if (hit) { out.push(hit); break; }
      }
    }
  }
  return [...new Set(out)];
}

/**
 * 과제카드 추천. picks는 점수 높은 순 (점수 0인 카드는 빠짐, 최대 5개).
 * 확신(strong): 1순위가 2순위보다 뚜렷이 높고 근거가 충분할 때.
 */
export function rankTaskCards(title: string, dept: string, cards: TaskCard[], history: TaskCardRecord[]): CardRanking {
  const words = titleWords(title);
  if (!cards.length) return { picks: [], confidence: 'unsure', words };

  // ① 이름 겹침 (IDF 가중)
  const tg = grams(matchText(title));
  // 카드 조각 → 무게. 과제카드명 조각은 1, 단위과제명에만 있는 조각은 0.5 (같은 단위과제의 카드끼리는 과제카드명으로 가린다)
  const cg = cards.map((c) => {
    const { unit, card } = splitName(c.name);
    const m = new Map<string, number>();
    for (const g of grams(unit)) m.set(g, 0.5);
    for (const g of grams(card)) m.set(g, 1);
    return m;
  });
  const df = new Map<string, number>();
  for (const s of cg) for (const g of s.keys()) df.set(g, (df.get(g) ?? 0) + 1);
  const idf = (g: string) => Math.log(1 + cards.length / (df.get(g) ?? cards.length));
  const nameScore = cg.map((s) => {
    let hit = 0, all = 0;
    for (const [g, part] of s) {
      const w = idf(g) * gramWeight(g) * part;
      all += w;
      if (tg.has(g)) hit += w;
    }
    // 긴 이름에 너무 불리하지 않게 약하게만 나눈다 (겹친 조각이 많은 카드가 앞서도록)
    return all > 0 ? hit / Math.pow(all, 0.3) : 0;
  });
  const maxName = Math.max(0, ...nameScore);

  // ② 편철 기록
  const byId = new Map(cards.map((c) => [c.id, c]));
  const byName = new Map(cards.map((c) => [compact(c.name), c]));
  const hist = new Map<string, { vote: number; n: number }>();
  for (const r of history) {
    const card = cardOfRecord(r, byId, byName);
    if (!card) continue;
    const j = overlap(words, r.words);
    if (j < 0.3) continue;
    const v = hist.get(card.id) ?? { vote: 0, n: 0 };
    v.vote += j + (dept && r.dept && compact(r.dept) === compact(dept) ? 0.2 : 0);
    v.n++;
    hist.set(card.id, v);
  }

  const picks: CardPick[] = [];
  cards.forEach((card, i) => {
    const name = maxName > 0 ? nameScore[i] / maxName : 0;
    const h = hist.get(card.id);
    const score = name + (h ? Math.min(h.vote, 3) * 0.8 : 0);
    if (score <= 0.05) return;
    const reasons: string[] = [];
    if (h) reasons.push(`지난번 비슷한 공문 ${h.n}건`);
    const mw = matchedWords(tokenize(matchText(title)), compact(card.name));
    if (mw.length) reasons.push('제목: ' + mw.slice(0, 3).join('·'));
    picks.push({ card, score, reasons });
  });
  picks.sort((a, b) => b.score - a.score || a.card.name.localeCompare(b.card.name, 'ko'));
  const top = picks.slice(0, 5);

  let confidence: CardConfidence = 'unsure';
  if (top.length) {
    const second = top[1]?.score ?? 0;
    const solid = hist.has(top[0].card.id) || nameScore[cards.indexOf(top[0].card)] >= 1.2;
    confidence = solid && top[0].score >= second * 1.4 ? 'strong' : 'several';
  }
  return { picks: top, confidence, words };
}

/**
 * 문서관리카드 과제카드 칸 글자 → 목록의 카드 (사람이 직접 골랐을 때 배우려고).
 * 카드 이름(과제카드명)이 칸 글자에 들어 있는 카드 중 가장 긴 이름. 같은 길이가 여럿이면 모름(null).
 */
export function cardFromShown(text: string, cards: TaskCard[]): TaskCard | null {
  const t = compact(text);
  if (!t) return null;
  let best: TaskCard[] = [];
  let bestLen = 0;
  for (const c of cards) {
    const full = compact(c.name);
    const core = compact(splitName(c.name).card);
    const len = t.includes(full) ? full.length + 1000 : t.includes(core) ? core.length : 0;
    if (len === 0) continue;
    if (len > bestLen) { best = [c]; bestLen = len; } else if (len === bestLen) best.push(c);
  }
  return best.length === 1 ? best[0] : null;
}
