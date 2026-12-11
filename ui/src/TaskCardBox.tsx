import { useMemo, useState } from 'preact/hooks';
import { rankTaskCards, rankTaskCardsMulti, splitName, type CardConfidence } from './taskcard.ts';
import type { StepInfo, TaskCard, TaskCardRecord } from './types.ts';

/** 과제카드 편철 상태 (공문 창마다) */
export type TaskCardState =
  /** 본인 접수: 내가 업무관리자로 들어와 있으면 결재경로에서 업무담당자로 바꾸는 중 (확인부터) */
  | { status: 'role'; cardId: string; label?: string; mode?: 'save' | 'direct'; viewers?: boolean }
  /** 본인 접수 '저장 후 편철': 과제카드(name)를 편철한 뒤 💾 PC저장을 기다리는 중 */
  | { status: 'saving'; cardId: string; name: string; message?: string }
  | { status: 'reading'; cardId: string }
  /** cached = 저장해 둔 목록으로 추천 (과제카드 창은 누를 때 연다) */
  /** titles = 일괄과제결재: 함께 편철할 공문 제목들 (있으면 여러 제목을 합쳐 추천) */
  | { status: 'list'; cardId: string; title: string; origDept: string; current: string; cards: TaskCard[]; cached?: string; titles?: string[] }
  | { status: 'running'; cardId: string; name: string; steps: StepInfo[] }
  /** draft = 기안 문서관리카드 (편철·문서처리 같은 마무리 없이 과제카드만 넣음) */
  | { status: 'done'; cardId: string; name: string; manual?: boolean; draft?: boolean; batch?: boolean }
  | { status: 'stopped'; cardId: string; message: string; canRetry: boolean }
  | { status: 'failed'; cardId: string; message: string };

const CONF_TEXT: Record<CardConfidence, string> = {
  strong: '이 과제카드가 유력해요',
  several: '비슷한 과제카드가 여럿이에요',
  unsure: '제목과 비슷한 과제카드를 찾지 못했어요',
};

/**
 * 과제카드 창이 열려 있을 때: 추천 1~5순위 또는 전체 목록에서 고르면 바로 편철한다.
 * 편철은 과제카드 창에서 그 줄을 고르고 [확인]까지 누른 뒤 문서관리카드에 들어갔는지 확인한다.
 */
export function TaskCardBox(props: {
  tk: TaskCardState;
  records: TaskCardRecord[];
  finish: FinishState | null;
  onFinishRead: () => void;
  onFinishProcess: () => void;
  /** wordsEach = 공문마다 편철 기록에 남길 제목 낱말 (보통 한 건, 일괄과제결재면 여러 건) */
  onApply: (card: TaskCard, wordsEach: string[][], dept: string) => void;
  /** 저장 후 편철: [이번엔 저장 없음] */
  onSaveSkip: () => void;
  /** 저장해 둔 목록 대신 과제카드 창을 열어 목록을 새로 읽기 */
  onRefreshList: () => void;
  onRetry: () => void;
  onClose: () => void;
}) {
  const { tk } = props;
  return (
    <section class="tkbox" aria-label="과제카드">
      <div class="tkhead">
        <b>과제카드 편철</b>
        {tk.status !== 'running' && tk.status !== 'role' && <button class="link" onClick={props.onClose}>닫기</button>}
      </div>
      {tk.status === 'saving' && (
        <div class="finish">
          {tk.name && <p class="ok">✓ 「{splitName(tk.name).card}」에 편철했어요.</p>}
          <p class="muted" role="status">💾 {tk.message || 'PC저장 창을 여는 중이에요…'}</p>
          <p class="muted small">저장을 마치고 저장 창이 모두 닫히면 공개 여부를 보여 드려요.</p>
          <div class="actions"><button class="secondary" onClick={props.onSaveSkip}>이번엔 저장 없음</button></div>
        </div>
      )}
      {tk.status === 'role' && (
        <div class="finish">
          {tk.viewers ? (
            <>
              <p class="muted" role="status">공람을 지정하고 있어요{tk.label ? ` — ${tk.label}` : '…'}</p>
              <p class="muted small">공람지정 창에서 고른 그룹·선생님을 넣고 [확인]까지 눌러요. 공문 창을 누르지 말고 잠시 기다려 주세요.</p>
            </>
          ) : (
            <>
              <p class="muted" role="status">결재경로를 확인하고 있어요{tk.label ? ` — ${tk.label}` : '…'}</p>
              <p class="muted small">업무관리자로 들어와 있으면 결재경로설정에서 나를 업무담당자로 바꾼 뒤 과제카드를 띄워요. 공문 창을 누르지 말고 잠시 기다려 주세요.</p>
            </>
          )}
        </div>
      )}
      {tk.status === 'reading' && <p class="muted">과제카드 창을 열고 목록을 읽고 있어요…</p>}
      {tk.status === 'list' && <Pick tk={tk} records={props.records} onApply={props.onApply} onRefreshList={props.onRefreshList} />}
      {tk.status === 'running' && (
        <>
          <p class="muted small">과제카드 창을 닫거나 누르지 말고 잠시 기다려 주세요.</p>
          <ol class="steps">
            {tk.steps.map((s) => (
              <li key={s.index} class={`st-${s.state}`}>
                <span class="mk" aria-hidden="true">{s.state === 'running' ? '' : s.state === 'stopped' ? '✕' : s.state === 'skipped' ? '–' : '✓'}</span>
                {s.label}
              </li>
            ))}
            {tk.steps.length === 0 && <li class="st-running"><span class="mk" />준비하는 중</li>}
          </ol>
        </>
      )}
      {tk.status === 'done' && (
        <p class="ok">
          ✓ 「{splitName(tk.name).card}」{tk.manual ? ' 과제카드를 직접 고르셨네요. 다음에 비슷한 공문이 오면 먼저 추천할게요.'
            : tk.batch ? ' 과제카드를 일괄과제결재 창에 넣었어요. 창에서 내용을 확인하고 [결재]는 직접 눌러 주세요.'
            : tk.draft ? ' 과제카드를 넣었어요.' : '에 편철했어요.'}
        </p>
      )}
      {tk.status === 'done' && !tk.draft && !tk.batch && props.finish && props.finish.cardId === tk.cardId && (
        <FinishBox f={props.finish} onRead={props.onFinishRead} onProcess={props.onFinishProcess} />
      )}
      {(tk.status === 'stopped' || tk.status === 'failed') && (
        <>
          <p class="warn" role="alert">{tk.message}</p>
          {tk.status === 'stopped' && tk.canRetry && <button class="secondary" onClick={props.onRetry}>다시 고르기</button>}
        </>
      )}
    </section>
  );
}

function Pick(props: {
  tk: Extract<TaskCardState, { status: 'list' }>;
  records: TaskCardRecord[];
  onApply: (card: TaskCard, wordsEach: string[][], dept: string) => void;
  onRefreshList: () => void;
}) {
  const { tk } = props;
  const batch = !!tk.titles;
  const rank = useMemo(
    () => batch ? rankTaskCardsMulti(tk.titles ?? [], tk.cards, props.records) : { ...rankTaskCards(tk.title, tk.origDept, tk.cards, props.records), wordsEach: null, common: [] as string[] },
    [tk, props.records],
  );
  const others = useMemo(
    () => [...tk.cards].sort((a, b) => a.name.localeCompare(b.name, 'ko')),
    [tk.cards],
  );
  // 누르면 바로 편철 (한 번만)
  const [sent, setSent] = useState(false);
  const apply = (id: string) => {
    const card = tk.cards.find((c) => c.id === id);
    if (!card || sent) return;
    setSent(true);
    props.onApply(card, rank.wordsEach ?? [rank.words], tk.origDept);
  };
  const titles = tk.titles ?? [];

  return (
    <>
      {!batch && tk.title && <p class="tktitle" title={tk.title}>{tk.title}</p>}
      {batch && (titles.length > 0 ? (
        <details class="tkbatch">
          <summary>일괄과제결재 · 고른 공문 <b>{titles.length}건</b>을 함께 보고 추천했어요{rank.common.length > 0 && <> (공통: {rank.common.slice(0, 3).join('·')})</>}</summary>
          <ul>{titles.map((t) => <li key={t} title={t}>{t}</li>)}</ul>
        </details>
      ) : (
        <p class="muted small">일괄과제결재 창에서 고른 공문 제목을 읽지 못했어요. 아래 목록에서 골라 주세요.</p>
      ))}
      {tk.current.trim() && <p class="muted">지금 들어 있는 과제카드: {tk.current.trim()}</p>}
      {tk.cached && (
        <p class="muted small">
          저장해 둔 과제카드 목록({shortDate(tk.cached)})으로 바로 추천했어요. 누르면 과제카드 창을 열어 골라 드려요.{' '}
          <button class="link small" disabled={sent} onClick={props.onRefreshList}>목록 새로 읽기</button>
        </p>
      )}
      <p class={'conf conf-' + rank.confidence}><span class="dot" />{CONF_TEXT[rank.confidence]}</p>
      {rank.picks.length > 0 && (
        <ul class="tklist">
          {rank.picks.map((p, i) => {
            const n = splitName(p.card.name);
            return (
              <li key={p.card.id}>
                <button type="button" class={'tkpick' + (i === 0 ? ' on' : '')} disabled={sent} onClick={() => apply(p.card.id)}
                  title="누르면 이 과제카드로 바로 편철해요">
                  <span class="rank">{i + 1}</span>
                  <span class="tkname">
                    <b>{n.card}</b>
                    <small>{[n.unit && n.unit !== n.card ? n.unit : '', p.card.period ? `보존 ${p.card.period}` : ''].filter(Boolean).join(' · ')}</small>
                    {p.reasons.length > 0 && <span class="chips">{p.reasons.map((r) => <span class="chip" key={r}>{r}</span>)}</span>}
                  </span>
                </button>
              </li>
            );
          })}
        </ul>
      )}
      <label class="field">
        <span>{rank.picks.length ? '다른 과제카드' : '과제카드 고르기'}</span>
        <select value="" disabled={sent} onChange={(e) => apply((e.target as HTMLSelectElement).value)}>
          <option value="">{rank.picks.length ? '— 전체 목록에서 고르기 —' : '— 골라 주세요 —'}</option>
          {others.map((c) => <option key={c.id} value={c.id}>{c.name}{c.period ? ` (${c.period})` : ''}</option>)}
        </select>
      </label>
      <p class="muted small">과제카드를 누르면 과제카드 창에서 그 카드를 골라 [확인]까지 바로 눌러요. 관리과제카드는 고르지 않아요.</p>
    </>
  );
}

function shortDate(iso: string): string {
  const d = new Date(iso);
  return isNaN(d.getTime()) ? '이전' : `${d.getMonth() + 1}/${d.getDate()}`;
}

/** 마무리 상태 (공문 창마다) */
export interface FinishState {
  cardId: string;
  status: 'reading' | 'ready' | 'processing' | 'result';
  kind?: string | null;
  basis?: string[];
  reason?: string;
  canProcess?: boolean;
  problem?: string | null;
  result?: { state: string; message: string };
  /** 설정에 따라 묻지 않고 바로 문서처리 중 */
  auto?: boolean;
}

/**
 * 편철 뒤 마무리: 대국민공개여부를 한 번 보여 주고 [문서처리]를 누른다.
 * 그 뒤 뜨는 문서처리 창의 마지막 [확인]은 사람이 누른다.
 */
export function FinishBox(props: { f: FinishState; onRead: () => void; onProcess: () => void }) {
  const { f } = props;
  if (f.status === 'reading') return <p class="muted">공개 여부를 읽고 있어요…</p>;
  const closed = f.kind && f.kind !== '공개';
  return (
    <div class="finish">
      {f.kind ? (
        <dl class="disc">
          <dt>대국민공개</dt>
          <dd class={closed ? 'notopen' : 'open'}>
            <b>{f.kind}</b>{f.basis && f.basis.length > 0 && <> ({f.basis.join('·')})</>}
          </dd>
          {closed && f.reason && (<><dt>제한사유</dt><dd>{f.reason}</dd></>)}
        </dl>
      ) : (
        <p class="warn">{f.problem ?? '공개 여부를 읽지 못했어요.'}</p>
      )}
      {f.status === 'result' && f.result ? (
        <p class={f.result.state === 'failed' || f.result.state === 'none' || f.result.state === 'alert' ? 'warn' : f.result.state === 'confirming' ? 'muted' : 'ok'} role="status">
          {f.result.state === 'done' ? '✓ ' : ''}{f.result.message}
        </p>
      ) : (
        <>
          {f.auto && f.status === 'processing' && <p class="muted small" role="status">설정에 따라 이 공개 여부 그대로 문서처리하고 있어요…</p>}
          <p class="muted small">공개 여부가 맞지 않으면 문서관리카드에서 고친 뒤 [다시 읽기]를 눌러 주세요. 누르면 [문서처리]와 문서처리 창의 [확인]까지 눌러 드려요(의견을 적었거나 공개 여부가 바뀌면 멈춰요).</p>
          <div class="actions">
            <button class="primary" disabled={!f.canProcess || f.status === 'processing'} onClick={props.onProcess}>
              {f.status === 'processing' ? '문서처리 누르는 중…' : '이대로 문서처리 (확인까지)'}
            </button>
            <button class="secondary" disabled={f.status === 'processing'} onClick={props.onRead}>다시 읽기</button>
          </div>
          {f.canProcess === false && <p class="muted small">이 공문 창에는 [문서처리] 버튼이 없어요.</p>}
        </>
      )}
    </div>
  );
}

/** 공문 창이 열려 있고 과제카드 창은 아직일 때: [과제카드 추천받기] */
export function TaskCardBar(props: { onOpen: () => void }) {
  return (
    <div class="tkbar">
      <span>과제카드</span>
      <button class="secondary small" onClick={props.onOpen}>추천받기</button>
    </div>
  );
}
