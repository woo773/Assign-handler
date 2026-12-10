// 크롬 공문 목록을 보고 제목·보낸 곳만으로 담당자를 추천한다 (주무관: [접수대기], 교감: [결재대기]).
// [지정]을 누르면 본체가 그 공문을 열고 결재경로에서 담당자를 찾아 넣는다. [접수]·[결재올림]은 사용자가 직접 누른다.
// 애매하면 [열기]로 공문을 열어 평소처럼(본문·첨부까지 보고) 배부한다.

import { useMemo, useState } from 'preact/hooks';
import { headOf, needsUserId, positionOf, staffKey, type Confidence } from './recommend.ts';
import { SELF } from './roles.ts';
import { infoFromRow, lineOf, suggestLine, titleOf, type LineSuggestion } from './suggest.ts';
import type { DeptDict, DutyDict, HistoryRecord, LinePerson, ListPage, ListState, Settings, Staff, WebRow } from './types.ts';

const PAGE_TEXT: Record<ListPage, { name: string; path: string; finish: string; selfTag: string; selfDone: string }> = {
  receipt: { name: '접수대기', path: '[문서관리 › 접수함 › 접수대기]', finish: '[접수]는', selfTag: '게시·종결 같아요', selfDone: '본인 접수로 기억해 둘게요. [열기]로 공문을 열어 처리해 주세요.' },
  sanctn: { name: '결재대기', path: '[문서관리 › 결재함 › 결재대기]', finish: '[결재올림]은', selfTag: '직접 처리 같아요', selfDone: '본인 접수로 기억해 둘게요. 공문을 열어 과제카드를 추천해요.' },
};

const CONF_SHORT: Record<Confidence, string> = { strong: '유력', several: '후보 여럿', unsure: '확인 필요' };

/** 목록 한 줄을 지금 고른 담당자로 지정할 때의 결재선 */
function assignOf(s: LineSuggestion, pick: string | undefined, staff: Staff[], headOn: boolean) {
  // 게시·종결(주무관)·직접 처리(교감)가 권해지는 공문은 담당자를 미리 고르지 않는다
  const fallback = s.suggestSelf ? '' : s.defaultKey;
  const key = pick ?? fallback;
  const handler = key ? staff.find((x) => staffKey(x) === key) ?? null : null;
  // 교감은 이 공문에서 '부장을 관리자로'를 켰을 때만 부장 → 담당자
  const line = lineOf(handler, staff, s.withHead || (s.headOptional && headOn));
  const noId = line.filter((x) => needsUserId(x, staff));
  const isMe = !!handler && !!s.me && staffKey(handler) === staffKey(s.me);
  const canAssign = !!handler && !isMe && noId.length === 0;
  return { key, handler, line, noId, canAssign, corrected: !!s.defaultKey && s.defaultKey !== key };
}

/**
 * 교감: 이 공문만 '부장을 관리자로' (끄면 담당자만 업무담당자로 넣는다).
 * needHead: 명단에 담당자의 부장이 없으면 고를 수 없게 (목록 카드처럼 부장을 따로 고르는 칸이 없을 때)
 */
export function HeadToggle(props: { on: boolean; head: Staff | null; self: Staff | null; needHead?: boolean; onChange: (on: boolean) => void }) {
  const head = props.head && props.head !== props.self ? props.head : null;
  const disabled = !!props.needHead && !head;
  /** 담당자를 아직 안 골랐는지 (부장이 없는 것과 구분해 안내) */
  const noHandler = !props.self;
  return (
    <label class={`head-toggle ${props.on ? 'on' : ''} ${disabled ? 'off' : ''}`}
      title={noHandler ? '담당자를 고르면 그 부서 부장이 나와요' : disabled ? '명단에 이 담당자의 부장이 없어요 (담당자 탭에서 부장 지정)' : '켜면 부장을 업무관리자(순번 2), 담당자를 업무담당자(순번 3)로 넣어요'}>
      <input type="checkbox" checked={props.on && !disabled} disabled={disabled}
        onChange={(e) => props.onChange((e.target as HTMLInputElement).checked)} />
      <span>부장을 관리자로{head
        ? <> <b>{head.name}</b> <small>{positionOf(head)}{head.dept ? ` · ${head.dept}` : ''}</small></>
        : noHandler ? ' (담당자를 고르면 나와요)' : disabled ? ' (부장 없음)' : ''}</span>
    </label>
  );
}

/** 일괄 배부 한 건 */
export interface BatchItem { row: WebRow; people: LinePerson[]; record: HistoryRecord; summary: string }

function batchItem(row: WebRow, origDept: string, s: LineSuggestion, a: ReturnType<typeof assignOf>): BatchItem | null {
  if (!a.canAssign || !a.handler) return null;
  const handler = a.handler;
  return {
    row,
    people: a.line.map((x) => ({ userId: x.userId, key: staffKey(x), expectedTitle: titleOf(x), role: x === handler ? 'Handler' : 'Manager' })),
    record: { words: s.rec.words, dept: origDept, handlerId: staffKey(handler), corrected: a.corrected, at: new Date().toISOString() },
    summary: a.line.map((x) => x.name).join(' → '),
  };
}

export function ReceiptList(props: {
  rows: WebRow[]; state: ListState; page: ListPage;
  staff: Staff[]; history: HistoryRecord[]; settings: Settings; dict: DeptDict | null; duty: DutyDict | null;
  /** 일괄 배부 (주무관 접수대기, [확인] 자동이 켜져 있을 때) */
  onBatch?: (items: BatchItem[]) => void;
  onAssign: (row: WebRow, people: LinePerson[], record: HistoryRecord, summary: string) => void;
  onOpen: (row: WebRow) => void;
  onSelf: (row: WebRow, record: HistoryRecord) => void;
  onRefresh: () => void;
  goStaff: () => void;
  /** 줄 체크를 바꿈 → 크롬 목록 선택 체크박스도 맞춤 (체크 상태는 rows[].checked로 돌아옴) */
  onCheck?: (items: { key: string; on: boolean }[]) => void;
  /** [하나씩 차례로 열면서 처리하기] (없으면 버튼 숨김) */
  onSeq?: () => void;
  /** 차례로 처리하는 중 (버튼 잠금) */
  seqBusy?: boolean;
  /** 교사: 지정 없이 목록과 [열기]만 */
  simple?: boolean;
}) {
  const { state, staff, page } = props;
  const simple = !!props.simple;
  /** 배부할 공문 (결재대기의 내부결재 등 '결재할 문서'는 빼고) */
  const rows = useMemo(() => props.rows.filter((r) => !r.approval), [props.rows]);
  /** 결재할 문서 (내부결재): 배부하지 않고 [열어서 결재]만 — 열면 [결재하기]·F7 */
  const approvals = useMemo(() => props.rows.filter((r) => r.approval), [props.rows]);
  const T = PAGE_TEXT[page];
  /** 줄마다 사용자가 바꾼 담당자 (staffKey, '' = 고르지 않음) */
  const [picks, setPicks] = useState<Record<string, string>>({});
  /** 본인 접수로 기록한 줄 */
  const [selfDone, setSelfDone] = useState<Set<string>>(new Set());
  /** 일괄 배부로 고른 줄: 크롬 목록 선택 체크박스와 연동 (onCheck가 없으면 패널 안에서만, 브라우저 미리보기) */
  const [localChecked, setLocalChecked] = useState<Set<string>>(new Set());
  const checked = props.onCheck ? new Set(rows.filter((r) => r.checked).map((r) => r.key)) : localChecked;
  const approvalBox = approvals.length > 0 && (
    <div class="card approvals">
      <div class="label">결재할 문서 {approvals.length}건 <span class="muted small">(내부결재)</span></div>
      <ul class="plain rlist-items">
        {approvals.map((row) => (
          <li key={row.key} class="ritem">
            <div class="ritem-top">
              {simple
                ? <TitleLink row={row} onOpen={props.onOpen} hint="눌러서 문서를 열어요. 내용을 확인한 뒤 [결재하기]나 F7을 누르면 문서처리까지 해요" />
                : <p class="doc-title" title={row.title}>{row.title}</p>}
            </div>
            <p class="doc-meta">
              {row.kind && <span>{row.kind}</span>}
              {row.drafter && <span>{row.drafter}</span>}
              {row.dept && <span>{row.dept}</span>}
            </p>
            {!simple && (
              <div class="row">
                <button class="secondary sm" onClick={() => props.onOpen(row)} title="문서를 열어요. 내용을 확인한 뒤 [결재하기]나 F7을 누르면 문서처리까지 해요">열어서 결재</button>
              </div>
            )}
          </li>
        ))}
      </ul>
      <p class="muted small">문서를 열면 패널의 [결재하기]나 <kbd>F7</kbd>로 [문서처리] → [확인]까지 눌러요.</p>
    </div>
  );
  const setChecks = (items: { key: string; on: boolean }[]) => {
    if (props.onCheck) { props.onCheck(items); return; }
    const n = new Set(localChecked);
    for (const it of items) { if (it.on) n.add(it.key); else n.delete(it.key); }
    setLocalChecked(n);
  };
  /** 교감: '부장을 관리자로'를 켠 줄 */
  const [heads, setHeads] = useState<Set<string>>(new Set());
  const canBatch = !!props.onBatch && !simple;

  const sugs = useMemo(
    () => rows.map((r) => {
      const info = infoFromRow(r, page);
      return { row: r, info, s: suggestLine(info, staff, props.history, props.settings, props.dict, props.duty) };
    }),
    [rows, page, staff, props.history, props.settings, props.dict, props.duty],
  );
  const sorted = useMemo(() => [...staff].sort((a, b) => a.name.localeCompare(b.name, 'ko')), [staff]);
  // 줄마다 지금 고른 담당자로 만든 일괄 배부 항목 (지정할 수 없는 줄은 null)
  const items = sugs.map(({ row, info, s }) => ({ key: row.key, item: selfDone.has(row.key) ? null : batchItem(row, info.origDept, s, assignOf(s, picks[row.key], staff, heads.has(row.key))) }));
  const ready = items.filter((x) => x.item && checked.has(x.key)).map((x) => x.item!) as BatchItem[];
  /** 체크했지만 담당자가 없거나 지정할 수 없어 일괄 배부에서 빠지는 줄 */
  const skipped = items.filter((x) => !x.item && checked.has(x.key) && !selfDone.has(x.key)).length;
  /** 체크할 수 있는 줄 (본인 접수로 넘긴 줄 빼고 모두) */
  const checkable = rows.filter((r) => !selfDone.has(r.key)).map((r) => r.key);
  const allOn = checkable.length > 0 && checkable.every((k) => checked.has(k));

  if (state === 'noBrowser' || state === 'notOnPage' || (state === 'none' && props.rows.length === 0)) {
    return (
      <section class="empty">
        <div class="empty-mark" aria-hidden="true">📥</div>
        <h2>{simple ? `${T.name} 공문을 차례로 열어요` : `${T.name} 목록에서 바로 배부해요`}</h2>
        <p>{state === 'noBrowser'
          ? '크롬에서 K-에듀파인을 열어 주세요.'
          : simple ? `크롬 K-에듀파인에서 ${T.path}를 열면 목록을 읽어요.` : `크롬 K-에듀파인에서 ${T.path}를 열면 제목만 보고 담당자를 추천해요.`}</p>
        {page === 'sanctn' && <p class="muted small">공문을 열어도 지금처럼 문서관리카드 옆에서 {simple ? '도와 드려요' : '추천해요'}.</p>}
        <button class="secondary" onClick={props.onRefresh}>목록 다시 읽기</button>
      </section>
    );
  }

  return (
    <section class="rlist">
      <div class="row between rlist-head">
        <span class="label">{T.name} {page === 'sanctn' ? '수신 공문 ' : ''}{rows.length}건</span>
        <span class="row">
          {canBatch && checkable.length > 0 && (
            <button class="link" onClick={() => setChecks(checkable.filter((k) => checked.has(k) === allOn).map((k) => ({ key: k, on: !allOn })))}>
              {allOn ? '선택 해제' : '모두 선택'}
            </button>
          )}
          <button class="link" onClick={props.onRefresh} disabled={state === 'reading'}>{state === 'reading' ? '읽는 중…' : '새로 읽기'}</button>
        </span>
      </div>
      {staff.length === 0 && (
        <div class="banner warn">담당자 명단이 비어 있어요. <button class="link" onClick={props.goStaff}>담당자 등록하기</button></div>
      )}
      {props.onSeq && props.rows.length > 0 && (
        <div class="seq-start">
          <button class="primary" disabled={!!props.seqBusy || state === 'reading'} onClick={props.onSeq}>하나씩 차례로 열면서 처리하기</button>
          <p class="muted small">맨 위 공문부터 하나씩 열어요. {simple ? '처리를 마치거나' : '접수·편철·배부를 마치거나'} 공문 창을 닫으면 다음 공문이 저절로 열려요.</p>
        </div>
      )}
      {approvalBox}
      {rows.length === 0 && <p class="muted center">{simple ? (approvals.length ? '받은 공문은 없어요.' : '결재대기 공문이 없어요.') : '배부할 공문이 없어요.'}</p>}
      <ul class="plain rlist-items">
        {sugs.map(({ row, info, s }) => simple ? (
          <li key={row.key} class="ritem">
            {/* 교사·장학사: [열기] 버튼 없이 제목을 누르면 열린다 (2026-12-10 사용자 요청) */}
            <div class="ritem-top"><TitleLink row={row} onOpen={props.onOpen} hint="눌러서 공문을 열어요" /></div>
            <p class="doc-meta">
              {row.dept && <span>{row.dept}</span>}
              {row.docNo && <span>{row.docNo}</span>}
            </p>
          </li>
        ) : (
          <Item key={row.key} row={row} s={s} selfTag={T.selfTag} selfDone={T.selfDone} staff={staff} sorted={sorted}
            pick={picks[row.key]} done={selfDone.has(row.key)}
            headOn={heads.has(row.key)}
            onHead={(on) => { const n = new Set(heads); if (on) n.add(row.key); else n.delete(row.key); setHeads(n); }}
            check={canBatch ? {
              on: checked.has(row.key), enabled: !selfDone.has(row.key), ready: items.some((x) => x.key === row.key && !!x.item),
              toggle: () => setChecks([{ key: row.key, on: !checked.has(row.key) }]),
            } : null}
            onPick={(k) => setPicks({ ...picks, [row.key]: k })}
            onAssign={(handler, line, corrected) => {
              const people: LinePerson[] = line.map((x) => ({
                userId: x.userId, key: staffKey(x), expectedTitle: titleOf(x), role: x === handler ? 'Handler' : 'Manager',
              }));
              props.onAssign(row, people,
                { words: s.rec.words, dept: info.origDept, handlerId: staffKey(handler), corrected, at: new Date().toISOString() },
                line.map((x) => x.name).join(' → '));
            }}
            onSelf={() => {
              props.onSelf(row, { words: s.rec.words, dept: info.origDept, handlerId: SELF, corrected: !s.suggestSelf, at: new Date().toISOString() });
              setSelfDone(new Set(selfDone).add(row.key));
            }}
            onOpen={() => props.onOpen(row)} />
        ))}
      </ul>
      {props.onBatch && !simple && (
        <div class="batch-bar">
          {props.settings.autoConfirm ? (
            <>
              <button class="primary" disabled={ready.length === 0} onClick={() => { props.onBatch!(ready); if (!props.onCheck) setLocalChecked(new Set()); }}>
                선택한 공문 바로 배부하기{ready.length ? ` (${ready.length}건)` : ''}
              </button>
              {skipped > 0 && <p class="small warn-text">체크한 공문 중 담당자를 고르지 않은 {skipped}건은 빠져요. 담당자를 고르면 함께 배부해요.</p>}
              <p class="muted small">고른 공문을 위에서부터 차례로 열어 결재경로 지정 → [확인] → {page === 'receipt' ? '[접수]' : '[문서처리]'}까지 해요. 한 건이라도 멈추면 거기서 멈춰요.</p>
            </>
          ) : (
            <p class="muted small">여러 건을 한 번에 배부하려면 [설정]에서 "결재경로설정 [확인]도 자동으로 누르기"를 켜 주세요.</p>
          )}
        </div>
      )}
      {!simple && <p class="hint">
        [지정]을 누르면 공문을 열고 결재경로에 담당자를 넣어요.{' '}
        {props.settings.autoConfirm
          ? <>결재경로설정 [확인]과 <b>{props.page === 'receipt' ? '[접수]' : '[문서처리]'}까지</b> 눌러요. </>
          : <>{props.settings.autoConfirm ? '결재경로설정 [확인]까지 눌러요.' : '결재경로설정 [확인] 직전에 멈춰요.'}{' '}<b>{T.finish} 직접</b> 눌러 주세요. </>}
        애매하면 [열기]로 읽어 보고 배부하세요.
      </p>}
    </section>
  );
}

function Item(props: {
  row: WebRow; s: LineSuggestion; selfTag: string; selfDone: string; staff: Staff[]; sorted: Staff[];
  pick: string | undefined; done: boolean;
  /** 교감: 이 공문만 '부장을 관리자로' */
  headOn: boolean;
  onHead: (on: boolean) => void;
  /** 일괄 배부 체크박스 (없으면 숨김) */
  check: { on: boolean; enabled: boolean; ready: boolean; toggle: () => void } | null;
  onPick: (key: string) => void;
  onAssign: (handler: Staff, line: Staff[], corrected: boolean) => void;
  onSelf: () => void;
  onOpen: () => void;
}) {
  const { row, s, staff } = props;
  const { key, handler, line, noId, canAssign } = assignOf(s, props.pick, staff, props.headOn);
  const chosen = s.rec.candidates.find((c) => c.key === key);
  const choiceKeys = new Set(s.choices.slice(0, 3).map((c) => c.key));

  return (
    <li class={`ritem ${props.done ? 'done' : ''} ${props.check?.on ? 'checked' : ''}`}>
      <div class="ritem-top">
        {props.check && (
          <input type="checkbox" class="ritem-check" aria-label="일괄 배부에 넣기" checked={props.check.on} disabled={!props.check.enabled}
            title={!props.check.enabled ? '본인 접수로 넘긴 공문이에요' : props.check.ready ? '일괄 배부에 넣기 (크롬 목록 체크와 함께 바뀌어요)' : '담당자를 고르면 일괄 배부에 들어가요'}
            onChange={props.check.toggle} />
        )}
        <p class="doc-title" title={row.title}>{row.title}</p>
      </div>
      <p class="doc-meta">
        {row.dept && <span>{row.dept}</span>}
        {row.docNo && <span>{row.docNo}</span>}
      </p>

      {props.done ? (
        <p class="small ok-text">{props.selfDone}</p>
      ) : (
        <>
          <div class="row ritem-line">
            {s.suggestSelf ? (
              <span class="tag" title={s.selfReasons.join(', ')}>{props.selfTag}</span>
            ) : (
              <span class={`conf conf-${s.rec.confidence} conf-sm`}><span class="dot" aria-hidden="true" />{CONF_SHORT[s.rec.confidence]}</span>
            )}
            {line.length > 0 && <span class="ritem-who">{line.map((x) => x.name).join(' → ')}</span>}
            {s.toVp && handler === s.vpStaff && s.top && (
              <span class="muted small">교무 업무 (실제 담당 {s.top.staff.name})</span>
            )}
          </div>
          {chosen && chosen.reasons.length > 0 && <p class="muted small ritem-why">{chosen.reasons.slice(0, 3).join(' · ')}</p>}
          <div class="ritem-pick">
            <select aria-label="담당자" value={key} onChange={(e) => props.onPick((e.target as HTMLSelectElement).value)}>
              <option value="">— 담당자 —</option>
              {s.choices.slice(0, 3).length > 0 && (
                <optgroup label="추천">
                  {s.choices.slice(0, 3).map((c) => <option value={c.key}>{c.staff.name} {positionOf(c.staff)}</option>)}
                </optgroup>
              )}
              <optgroup label="전체">
                {props.sorted.filter((x) => !choiceKeys.has(staffKey(x))).map((x) => (
                  <option value={staffKey(x)}>{x.name} {positionOf(x)}{x.dept ? ` · ${x.dept}` : ''}</option>
                ))}
              </optgroup>
            </select>
            {s.headOptional && (
              <HeadToggle on={props.headOn} head={handler ? headOf(handler, staff) : null} self={handler} needHead onChange={props.onHead} />
            )}
          </div>
          <div class="ritem-actions">
            <button class="primary sm" disabled={!canAssign} onClick={() => handler && props.onAssign(handler, line, !!s.defaultKey && s.defaultKey !== key)}
              title={noId.length ? `${noId.map((x) => x.name).join(', ')}님은 동명이인이 있어 사용자ID가 필요해요` : '공문을 열고 결재경로에 넣어요'}>
              지정
            </button>
            <button class="secondary sm" onClick={props.onOpen} title="공문을 열어 본문·첨부까지 보고 배부해요">열기</button>
            {s.suggestSelf && <button class="secondary sm" onClick={props.onSelf} title="배부하지 않고 직접 처리해요">본인 접수</button>}
          </div>
          {noId.length > 0 && <p class="small warn-text">동명이인이 있어 사용자ID가 필요해요 (담당자 탭).</p>}
        </>
      )}
    </li>
  );
}

/** 교사·장학사 목록: [열기] 버튼 대신 하이퍼링크처럼 누르는 제목 */
function TitleLink(props: { row: WebRow; onOpen: (row: WebRow) => void; hint: string }) {
  const { row } = props;
  return (
    <button type="button" class="doc-title title-link" title={`${row.title}\n${props.hint}`} onClick={() => props.onOpen(row)}>
      {row.title}
    </button>
  );
}
