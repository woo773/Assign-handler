// 추천 정확도 평가 (개발용, 읽기 전용).
// 문서등록대장(접수) CSV의 실제 배부(결재권자)와 추천 결과를 비교한다.
//
//   node tools/eval/eval.ts docs/eval/sanggye.staff.json [docs/eval/changdo.staff.json ...]
//
// 명단 파일(JSON): { school, register(문서등록대장 파일 이름, 명단 파일 기준 상대 경로는 ../), clerk(접수 주무관 이름), staff: [...] }
// 실명이 들어 있으므로 명단·대장은 docs/ 아래에만 두고 저장소에 올리지 않는다(.gitignore).
// 결과에는 숫자만 찍는다 (이름·제목 없음). --show N 을 주면 틀린 예 N개를 보여 준다(개발 PC 화면에서만).

import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { historyVotes, recommend, staffKey, tokenize } from '../../ui/src/recommend.ts';
import { classifyRoute, SELF, suggestSelf } from '../../ui/src/roles.ts';
import { parseRegister, registerToHistory } from '../../ui/src/register.ts';
import type { DeptDict, DutyDict, HistoryRecord, Staff } from '../../ui/src/types.ts';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const dict = JSON.parse(readFileSync(join(root, 'data', 'dept-dictionary.json'), 'utf8')) as DeptDict;
let duty: DutyDict | null = JSON.parse(readFileSync(join(root, 'data', 'duty-dictionary.json'), 'utf8')) as DutyDict;

const args = process.argv.slice(2);
const show = args.includes('--show') ? Number(args[args.indexOf('--show') + 1]) || 10 : 0;
if (args.includes('--no-duty')) duty = null;
if (args.includes('--duty')) duty = JSON.parse(readFileSync(args[args.indexOf('--duty') + 1], 'utf8')) as DutyDict;
const files = args.filter((a, i) => a.endsWith('.json') && args[i - 1] !== '--show' && args[i - 1] !== '--duty');

interface Fixture { school: string; register: string; clerk: string; staff: (Omit<Staff, 'userId' | 'headId'>)[] }

function decode(buf: Buffer): string {
  const utf = new TextDecoder('utf-8', { fatal: false }).decode(buf);
  if (!utf.includes('�')) return utf;
  return new TextDecoder('euc-kr').decode(buf);
}

for (const f of files) {
  const fx = JSON.parse(readFileSync(f, 'utf8')) as Fixture;
  const staff: Staff[] = fx.staff.map((s) => ({ ...s, userId: '', headId: '' }));
  const csv = decode(readFileSync(join(dirname(f), '..', fx.register)));
  const reg = parseRegister(csv);
  if (!reg.ok) { console.log(fx.school, '대장을 읽지 못함:', reg.problem); continue; }
  const rows = reg.rows.slice().reverse(); // 대장은 최신순 → 시간순으로
  const byName = new Map(staff.map((s) => [s.name, s]));
  const vp = staff.find((s) => s.position === '교감');

  let n = 0, unknown = 0;
  const cnt = { top1: 0, top3: 0, top1h: 0, top3h: 0, n: 0 };
  const route = { vpTrue: 0, vpPred: 0, vpHit: 0, postTrue: 0, postPred: 0, postHit: 0, total: 0, vp2Pred: 0, vp2Hit: 0 };
  /** 교감 입장의 기록 (교감이 처리한 공문은 '직접 처리'로) */
  const vpHistory: HistoryRecord[] = [];
  const strong = { n: 0, hit: 0 };
  const history: HistoryRecord[] = [];
  const misses: string[] = [];

  for (const r of rows) {
    if (!r.handler) continue;
    n++;
    const doc = { title: r.title, origDept: r.sender, senderInst: '', attachments: [] as string[] };
    const isPost = r.handler === fx.clerk;
    const isVp = !!vp && r.handler === vp.name;
    const target = byName.get(r.handler);

    // 갈래(교감 직접·게시 종결) 판단
    const rt = classifyRoute(doc, duty);
    route.total++;
    if (isVp) route.vpTrue++;
    if (isPost) route.postTrue++;
    if (rt.route === 'vp') { route.vpPred++; if (isVp) route.vpHit++; }
    if (rt.route === 'post') { route.postPred++; if (isPost) route.postHit++; }
    // 화면과 같은 규칙: 사전이 '교감 직접'이라 하거나, 내 기록의 '직접 처리' 몫이 8점 이상
    if (!isPost) {
      const self = historyVotes(tokenize(r.title), r.sender, vpHistory).get(SELF)?.score ?? 0;
      if (suggestSelf(rt.route === 'vp', self, vpHistory)) { route.vp2Pred++; if (isVp) route.vp2Hit++; }
    }

    if (!target || isPost || isVp) {
      if (!target) unknown++;
    } else {
      const pool = staff.filter((s) => s !== vp);
      const a = recommend(doc, pool, [], 1.6, dict, [], duty);
      const b = recommend(doc, pool, history, 1.6, dict, [], duty);
      const k = staffKey(target);
      cnt.n++;
      if (a.candidates[0]?.key === k) cnt.top1++;
      if (a.candidates.slice(0, 3).some((c) => c.key === k)) cnt.top3++;
      if (b.candidates[0]?.key === k) cnt.top1h++;
      else if (show && misses.length < show) misses.push(`${r.title.slice(0, 50)} | ${r.sender.slice(-12)} → 실제 ${target.name}(${target.dept}) / 추천 ${b.candidates.slice(0, 3).map((c) => c.staff.name).join(',')}`);
      if (b.candidates.slice(0, 3).some((c) => c.key === k)) cnt.top3h++;
      if (b.confidence === 'strong') { strong.n++; if (b.candidates[0]?.key === k) strong.hit++; }
    }
    // 배부 기록 쌓기 (실제 운영처럼 지난 공문만 보고 다음 공문을 추천)
    history.push(...registerToHistory([r], staff));
    if (!isPost) vpHistory.push(...registerToHistory([r], staff, vp?.name ?? ''));
  }

  const pct = (a: number, b: number) => (b ? ((a / b) * 100).toFixed(1) + '%' : '-');
  console.log(`\n■ ${fx.school}  대장 ${n}건 (명단 밖 ${unknown}건)`);
  console.log(`  담당자 추천 ${cnt.n}건  기록 없이: 1순위 ${pct(cnt.top1, cnt.n)} · 3순위 안 ${pct(cnt.top3, cnt.n)}`);
  console.log(`                    기록 쌓으며: 1순위 ${pct(cnt.top1h, cnt.n)} · 3순위 안 ${pct(cnt.top3h, cnt.n)}`);
  console.log(`  '유력' 표시 ${pct(strong.n, cnt.n)} · 그중 맞은 비율 ${pct(strong.hit, strong.n)}`);
  console.log(`  교감 직접: 실제 ${route.vpTrue} · 예측 ${route.vpPred} · 정밀도 ${pct(route.vpHit, route.vpPred)} · 재현율 ${pct(route.vpHit, route.vpTrue)}`);
  console.log(`  교감 직접(사전+기록): 예측 ${route.vp2Pred} · 정밀도 ${pct(route.vp2Hit, route.vp2Pred)} · 재현율 ${pct(route.vp2Hit, route.vpTrue)}`);
  console.log(`  게시 종결: 실제 ${route.postTrue} · 예측 ${route.postPred} · 정밀도 ${pct(route.postHit, route.postPred)} · 재현율 ${pct(route.postHit, route.postTrue)}`);
  if (misses.length) { console.log('  틀린 예:'); for (const m of misses) console.log('   ', m); }
}
