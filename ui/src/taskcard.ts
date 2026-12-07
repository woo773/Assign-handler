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
  const s = scoreCards(title, dept, cards, history);
  const picks: CardPick[] = [];
  cards.forEach((card, i) => { if (s.score[i] > 0.05) picks.push({ card, score: s.score[i], reasons: s.reasons[i] }); });
  picks.sort((a, b) => b.score - a.score || a.card.name.localeCompare(b.card.name, 'ko'));
  const top = picks.slice(0, 5);

  let confidence: CardConfidence = 'unsure';
  if (top.length) {
    const second = top[1]?.score ?? 0;
    confidence = s.solid[cards.indexOf(top[0].card)] && top[0].score >= second * 1.4 ? 'strong' : 'several';
  }
  return { picks: top, confidence, words: s.words };
}

/** 카드마다 점수·근거·확실한 근거가 있는가 (제목 하나 기준) */
function scoreCards(title: string, dept: string, cards: TaskCard[], history: TaskCardRecord[]) {
  const words = titleWords(title);
  if (!cards.length) return { words, score: [] as number[], reasons: [] as string[][], solid: [] as boolean[] };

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

  const titleTokens = tokenize(matchText(title));
  const score: number[] = [];
  const reasons: string[][] = [];
  const solid: boolean[] = [];
  cards.forEach((card, i) => {
    const name = maxName > 0 ? nameScore[i] / maxName : 0;
    const h = hist.get(card.id);
    score.push(name + (h ? Math.min(h.vote, 3) * 0.8 : 0));
    solid.push(!!h || nameScore[i] >= 1.2);
    const rs: string[] = [];
    if (h) rs.push(`지난번 비슷한 공문 ${h.n}건`);
    if (score[i] > 0.05) {
      const mw = matchedWords(titleTokens, compact(card.name));
      if (mw.length) rs.push('제목: ' + mw.slice(0, 3).join('·'));
    }
    reasons.push(rs);
  });
  return { words, score, reasons, solid };
}

/** 여러 공문을 한꺼번에 편철할 때의 추천 */
export interface MultiRanking extends CardRanking {
  /** 공문마다 편철 기록에 남길 제목 낱말 */
  wordsEach: string[][];
  /** 여러 공문에 함께 들어 있는 말 */
  common: string[];
}

/**
 * 일괄과제결재: 고른 공문 여러 건에 맞는 과제카드 하나를 추천한다.
 *   ① 공문마다 따로 점수를 매겨 그 공문의 1등 점수로 나눈다 (공문마다 한 표씩 같은 무게).
 *   ② 여러 공문에 함께 나오는 말(절반 이상)만 모은 '공통 제목'도 한 표 (더 무겁게).
 *   한 표의 평균이 높고, 많은 공문과 맞는 카드가 앞선다.
 * 제목이 하나뿐이면 rankTaskCards와 같다.
 */
export function rankTaskCardsMulti(titles: string[], cards: TaskCard[], history: TaskCardRecord[]): MultiRanking {
  const list = [...new Set(titles.map((t) => (t || '').trim()).filter(Boolean))];
  const wordsEach = list.map(titleWords);
  if (list.length <= 1) {
    const r = rankTaskCards(list[0] ?? '', '', cards, history);
    return { ...r, wordsEach, common: [] };
  }
  // 함께 나오는 말: 절반 이상(2건 이상)의 공문 제목에 들어 있는 낱말
  const need = Math.max(2, Math.ceil(list.length / 2));
  const freq = new Map<string, number>();
  for (const ws of wordsEach) for (const w of new Set(ws)) freq.set(w, (freq.get(w) ?? 0) + 1);
  const common = [...freq].filter(([, n]) => n >= need).sort((a, b) => b[1] - a[1]).map(([w]) => w);
  if (!cards.length) return { picks: [], confidence: 'unsure', words: common, wordsEach, common };

  const votes: { s: ReturnType<typeof scoreCards>; weight: number }[] = list.map((t) => ({ s: scoreCards(t, '', cards, history), weight: 1 }));
  if (common.length) votes.push({ s: scoreCards(common.join(' '), '', cards, history), weight: 1.5 });
  const totalWeight = votes.reduce((a, v) => a + v.weight, 0);

  const agg = cards.map(() => 0);
  const support = cards.map(() => 0);   // 이 카드가 (거의) 1등인 공문 수
  const solid = cards.map(() => false);
  const reasons = cards.map(() => new Set<string>());
  votes.forEach((v, k) => {
    const max = Math.max(0, ...v.s.score);
    if (max <= 0.05) return;
    cards.forEach((_, i) => {
      const n = v.s.score[i] / max;
      agg[i] += (n * v.weight) / totalWeight;
      if (k < list.length && n >= 0.7) support[i]++;
      if (n >= 0.7 && v.s.solid[i]) solid[i] = true;
      for (const r of v.s.reasons[i]) if (!r.startsWith('제목:') || k === list.length) reasons[i].add(r);
    });
  });

  const picks: CardPick[] = [];
  cards.forEach((card, i) => {
    if (agg[i] <= 0.05) return;
    const rs: string[] = [];
    if (support[i] > 0) rs.push(`고른 공문 ${list.length}건 중 ${support[i]}건과 맞음`);
    // 공통 말과 겹치는 낱말 (없으면 첫 공문의 근거)
    const mw = matchedWords(common, compact(card.name));
    if (mw.length) rs.push('공통: ' + mw.slice(0, 3).join('·'));
    for (const r of reasons[i]) if (r.startsWith('지난번')) { rs.push(r); break; }
    picks.push({ card, score: agg[i] + support[i] * 0.05, reasons: rs });
  });
  picks.sort((a, b) => b.score - a.score || a.card.name.localeCompare(b.card.name, 'ko'));
  const top = picks.slice(0, 5);

  let confidence: CardConfidence = 'unsure';
  if (top.length) {
    const i0 = cards.indexOf(top[0].card);
    const second = top[1]?.score ?? 0;
    confidence = solid[i0] && support[i0] >= need && top[0].score >= second * 1.3 ? 'strong' : 'several';
  }
  return { picks: top, confidence, words: common, wordsEach, common };
}

/**
 * 일괄과제결재 창에서 읽은 글자 줄 → 고른 공문 제목들.
 * 결재대기 목록(크롬)을 읽어 둔 게 있으면 그 제목·문서번호가 창에 보이는 공문만 (가장 정확).
 * 목록이 없거나 하나도 안 맞으면 제목처럼 보이는 줄을 쓴다.
 */
export function batchTitles(lines: string[], rows: { title: string; docNo: string }[]): string[] {
  const ls = lines.map((l) => (l || '').trim()).filter(Boolean);
  const lc = ls.map((l) => compact(l.replace(/(\.\.\.|…)\s*$/, '')));
  const all = lc.join('\n');
  const found: string[] = [];
  for (const r of rows) {
    const t = compact(r.title);
    if (t.length < 4) continue;
    const no = compact(r.docNo);
    const hit = all.includes(t)
      || (no.length >= 5 && lc.some((l) => l === no || l.endsWith(no)))
      // 창에서 제목이 잘려 보일 때 (앞부분 12글자 이상 같음)
      || lc.some((l) => l.length >= 12 && t.startsWith(l));
    if (hit && !found.includes(r.title)) found.push(r.title);
  }
  if (found.length) return found;
  return ls.filter(looksLikeTitle).slice(0, 30);
}

/** 화면 이름표·안내문·날짜·이름이 아니라 공문 제목처럼 보이는 줄 */
function looksLikeTitle(l: string): boolean {
  if (l.length < 10 || l.length > 200) return false;
  const hangul = (l.match(/[가-힣]/g) || []).length;
  if (hangul < 5) return false;
  if (/(니다|세요|해요)[.!]?$/.test(l)) return false;   // 안내문
  if (/^[\d\s\-.:/()]+$/.test(l)) return false;
  if (/^[▶•※*]/.test(l)) return false;
  return true;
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
