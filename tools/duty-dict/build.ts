// 학교 업무 분야 사전 만들기 (개발 PC에서만).
//
//   node tools/duty-dict/build.ts docs/eval/sanggye.staff.json docs/eval/changdo.staff.json [--out data/duty-dictionary.json]
//
// 입력: tools/duty-dict/areas.json(사람이 정한 분야·match·seed) + 학교별 명단(업무분장표)과 문서등록대장.
// 하는 일:
//   1. 명단의 업무 글로 사람마다 맡은 분야를 정한다 (areas.json의 match).
//   2. 대장에서 그 사람이 받은 공문 제목 낱말을 모아, 어떤 분야에 몰리는 낱말인지 가중치를 뽑는다.
//   3. 교감이 직접 처리한 공문, 접수 주무관이 스스로 종결한 공문의 낱말로 갈래(routes) 가중치를 뽑는다.
// 개인정보: 이름·제목 원문은 결과에 넣지 않는다. 낱말은 학교가 둘 이상이면 '모든 학교에 나온 낱말'만 쓴다
// (학교 이름·동네 이름·사람 이름 같은 한 학교에만 나오는 말이 빠진다).

import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { staffAreas, tokenize } from '../../ui/src/recommend.ts';
import { senderKind } from '../../ui/src/roles.ts';
import { parseRegister } from '../../ui/src/register.ts';
import type { DutyArea, DutyDict, DutyRoute, SenderKind, Staff } from '../../ui/src/types.ts';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '..', '..');
const args = process.argv.slice(2);
const outPath = args.includes('--out') ? args[args.indexOf('--out') + 1] : join(root, 'data', 'duty-dictionary.json');
const files = args.filter((a, i) => a.endsWith('.json') && args[i - 1] !== '--out');
if (files.length === 0) { console.error('명단 파일을 주세요.'); process.exit(1); }

interface Seed { id: string; name: string; match: string[]; seed: string[] }
const seeds = (JSON.parse(readFileSync(join(here, 'areas.json'), 'utf8')) as { areas: Seed[] }).areas;
const seedDict: DutyDict = {
  version: '', areas: seeds.map((s) => ({ id: s.id, name: s.name, match: s.match, words: {} })),
  routes: null as unknown as DutyDict['routes'],
};

const decode = (buf: Buffer) => {
  const u = new TextDecoder('utf-8').decode(buf);
  return u.includes('�') ? new TextDecoder('euc-kr').decode(buf) : u;
};

// ── 모으기 ──────────────────────────────────────────────────
const minSchools = files.length >= 2 ? 2 : 1;
const tokSchools = new Map<string, Set<number>>();                 // 낱말 → 나온 학교
const areaTok = new Map<string, Map<string, number>>();            // 분야 → 낱말 → 몫
const tokAll = new Map<string, number>();                          // 배부된 공문에서 낱말 수
type Lab = { tokens: string[]; kind: SenderKind; vp: boolean; post: boolean };
const labeled: Lab[] = [];
let assigned = 0;

files.forEach((f, si) => {
  const fx = JSON.parse(readFileSync(f, 'utf8')) as { school: string; register: string; clerk: string; staff: Staff[] };
  const reg = parseRegister(decode(readFileSync(join(dirname(f), '..', fx.register))));
  if (!reg.ok) throw new Error(reg.problem);
  const byName = new Map(fx.staff.map((s) => [s.name, s]));
  const vpName = fx.staff.find((s) => s.position === '교감')?.name;
  for (const r of reg.rows) {
    if (!r.handler) continue;
    const tokens = tokenize(r.title);
    for (const t of tokens) {
      const set = tokSchools.get(t) ?? new Set<number>();
      set.add(si); tokSchools.set(t, set);
    }
    const isVp = r.handler === vpName;
    const isPost = r.handler === fx.clerk && r.receiver === fx.clerk;
    labeled.push({ tokens, kind: senderKind(r.sender), vp: isVp, post: isPost });

    const s = byName.get(r.handler);
    if (!s || isVp || isPost) continue;
    const areas = staffAreas(s, seedDict);
    if (areas.length === 0) continue;
    assigned++;
    for (const t of tokens) {
      tokAll.set(t, (tokAll.get(t) ?? 0) + 1);
      for (const a of areas) {
        const m = areaTok.get(a.id) ?? new Map<string, number>();
        m.set(t, (m.get(t) ?? 0) + 1 / areas.length);
        areaTok.set(a.id, m);
      }
    }
  }
});

const general = (t: string) => (tokSchools.get(t)?.size ?? 0) >= minSchools;
const round = (x: number) => Math.round(x * 100) / 100;

// ── 분야 낱말 ───────────────────────────────────────────────
const areas: DutyArea[] = seeds.map((s) => {
  const words: Record<string, number> = {};
  const m = areaTok.get(s.id) ?? new Map<string, number>();
  const cands: [string, number, number][] = [];
  for (const [t, share] of m) {
    const all = tokAll.get(t) ?? 0;
    if (all < 4 || !general(t) || /^\d/.test(t)) continue;
    const p = share / all;
    if (p >= 0.45) cands.push([t, p, all]);
  }
  cands.sort((a, b) => b[1] * Math.log(b[2]) - a[1] * Math.log(a[2]));
  for (const [t, p] of cands.slice(0, 40)) words[t] = round(1 + 2 * p);
  for (const w of s.seed) words[w] = Math.max(words[w] ?? 0, 2);
  return { id: s.id, name: s.name, match: s.match, words };
});

// ── 갈래 (나이브 베이즈, 있음/없음 중 '있음'만) ───────────────
function route(pick: (l: Lab) => boolean, targetPrecision: number): DutyRoute {
  const pos = labeled.filter(pick), neg = labeled.filter((l) => !pick(l));
  const cPos = new Map<string, number>(), cNeg = new Map<string, number>();
  for (const l of pos) for (const t of l.tokens) cPos.set(t, (cPos.get(t) ?? 0) + 1);
  for (const l of neg) for (const t of l.tokens) cNeg.set(t, (cNeg.get(t) ?? 0) + 1);
  const words: Record<string, number> = {};
  for (const t of new Set([...cPos.keys(), ...cNeg.keys()])) {
    const a = cPos.get(t) ?? 0, b = cNeg.get(t) ?? 0;
    if (a + b < 5 || !general(t) || /^\d/.test(t)) continue;
    const w = Math.log((a + 0.5) / (pos.length + 1)) - Math.log((b + 0.5) / (neg.length + 1));
    if (Math.abs(w) >= 1) words[t] = round(Math.max(-3, Math.min(3, w)));
  }
  const senders = {} as Record<SenderKind, number>;
  for (const k of ['office', 'school', 'external'] as SenderKind[]) {
    const a = pos.filter((l) => l.kind === k).length, b = neg.filter((l) => l.kind === k).length;
    senders[k] = round(Math.log((a + 1) / (pos.length + 3)) - Math.log((b + 1) / (neg.length + 3)));
  }
  const prior = round(Math.log(pos.length / neg.length));
  const score = (l: Lab) => prior + senders[l.kind] + l.tokens.reduce((s, t) => s + (words[t] ?? 0), 0);
  // 기준값: 목표 정밀도를 넘는 가장 낮은 값 (재현율 최대)
  const scored = labeled.map((l) => ({ s: score(l), y: pick(l) })).sort((a, b) => b.s - a.s);
  let threshold = scored[0]?.s ?? 0, tp = 0;
  for (let i = 0; i < scored.length; i++) {
    if (scored[i].y) tp++;
    if (i >= 20 && tp / (i + 1) >= targetPrecision) threshold = scored[i].s;
  }
  return { prior, threshold: round(threshold), words, senders };
}

const dict: DutyDict = {
  version: new Date().toISOString().slice(0, 10),
  areas,
  routes: { vp: route((l) => l.vp, 0.8), post: route((l) => l.post, 0.85) },
};
const out = {
  comment: '학교 업무 분야 사전. tools/duty-dict/build.ts로 만든다(areas.json + 학교 문서등록대장). 이름·제목 원문은 들어 있지 않다.',
  source: `초등학교 ${files.length}곳 문서등록대장(접수) 공문 ${labeled.length}건 중 담당자 배부 ${assigned}건`,
  ...dict,
};
writeFileSync(outPath, JSON.stringify(out, null, 1) + '\n', 'utf8');
console.log(`분야 ${areas.length}개, 분야 낱말 ${areas.reduce((a, x) => a + Object.keys(x.words).length, 0)}개, ` +
  `교감 직접 낱말 ${Object.keys(dict.routes.vp.words).length}개, 게시 종결 낱말 ${Object.keys(dict.routes.post.words).length}개 → ${outPath}`);
