import { useEffect, useMemo, useState } from 'preact/hooks';
import { frequentNames, importRegister, parseRegister } from './register.ts';
import type { HistoryRecord, Role, Staff } from './types.ts';

/**
 * 문서등록대장(접수) 불러오기 → 미리보기 → [배우기].
 * 대장 글은 메모리에만 두고, 배우기·취소하면 버린다. 저장하는 것은 제목 낱말·보낸 곳·담당자뿐이다.
 */
export function RegisterImport(props: {
  staff: Staff[];
  me: Staff | null;
  role: Role;
  register: { fileName: string; text: string | null; problem: string | null; seq: number } | null;
  /** 이미 대장에서 배운 기록 수 */
  learned: number;
  onOpen: () => void;
  onDone: (records: HistoryRecord[] | null) => void;
}) {
  const { register, staff } = props;
  const parsed = useMemo(() => (register?.text ? parseRegister(register.text) : null), [register?.seq]);
  const rows = parsed?.ok ? parsed.rows : [];

  // '대장에서 내 이름' 기본값: 명단의 나 → (주무관) 가장 많이 접수한 사람 → (교감) 명단에 없는 사람 중 가장 많이 처리한 사람
  const guess = useMemo(() => {
    if (!rows.length) return '';
    if (props.me && rows.some((r) => r.handler === props.me!.name)) return props.me.name;
    if (props.role === 'clerk') return frequentNames(rows, 'receiver', 1)[0]?.[0] ?? '';
    if (props.role === 'vp') {
      const names = new Set(staff.map((s) => s.name));
      const receiver = frequentNames(rows, 'receiver', 1)[0]?.[0];
      return frequentNames(rows, 'handler', 10).find(([n]) => !names.has(n) && n !== receiver)?.[0] ?? '';
    }
    return '';
  }, [rows, props.me, props.role, staff]);
  const [selfName, setSelfName] = useState('');
  useEffect(() => setSelfName(guess), [guess, register?.seq]);

  const result = useMemo(() => (rows.length ? importRegister(rows, staff, selfName) : null), [rows, staff, selfName]);
  const topHandlers = useMemo(() => frequentNames(rows, 'handler', 12), [rows]);
  const unmatched = result ? [...result.unmatched].sort((a, b) => b[1] - a[1]) : [];
  const unmatchedCount = unmatched.reduce((a, x) => a + x[1], 0);

  return (
    <div class="register">
      <div class="row between">
        <span class="label">문서등록대장으로 배우기</span>
        {props.learned > 0 && <span class="muted small">배운 기록 {props.learned}건</span>}
      </div>
      <p class="muted small">
        에듀파인 [문서등록대장]에서 접수 문서를 CSV로 내려받아 불러오면, 지난 배부(결재권자)를 기록으로 바로 배워요.
        제목 원문은 저장하지 않고 낱말만 남겨요. 다시 불러오면 예전에 대장에서 배운 기록은 새것으로 바뀌어요.
      </p>

      {!register && (
        <button class="secondary" disabled={staff.length === 0} onClick={props.onOpen}
          title={staff.length === 0 ? '먼저 업무분장표를 불러와 주세요' : ''}>문서등록대장 불러오기 (.csv)</button>
      )}
      {!register && staff.length === 0 && <p class="small err">먼저 업무분장표를 불러와 담당자 명단을 만들어 주세요.</p>}

      {register && (register.problem || (parsed && !parsed.ok)) && (
        <div class="banner warn">
          {register.fileName}: {register.problem || (parsed && !parsed.ok ? parsed.problem : '')}
          <button class="link" onClick={() => props.onDone(null)}>닫기</button>
        </div>
      )}

      {register && result && (
        <div class="card">
          <p class="small"><b>{register.fileName}</b> · 접수 {rows.length}건{result.from ? ` (${result.from} ~ ${result.to})` : ''}</p>
          <label class="field">
            대장에서 내 이름
            <input type="text" list="register-names" style={{ maxWidth: '140px' }} value={selfName}
              onInput={(e) => setSelfName((e.target as HTMLInputElement).value)} />
            <datalist id="register-names">{topHandlers.map(([n, c]) => <option value={n}>{c}건</option>)}</datalist>
            <small class="muted" style={{ display: 'block' }}>
              결재권자가 나인 공문은 배부하지 않고 직접 처리한 것으로 배워요
              {props.role === 'clerk' ? ' (게시·종결).' : props.role === 'vp' ? ' (직접 처리·공람).' : '.'}
            </small>
          </label>
          <ul class="plain small">
            <li>배울 수 있는 기록 <b>{result.records.length}건</b>{result.self ? ` (직접 처리 ${result.self}건 포함)` : ''}</li>
            {unmatchedCount > 0 && (
              <li>명단에 없는 이름이라 뺀 {unmatchedCount}건: {unmatched.slice(0, 6).map(([n, c]) => `${n} ${c}건`).join(', ')}{unmatched.length > 6 ? ' …' : ''}</li>
            )}
            {result.ambiguous > 0 && <li>명단에 같은 이름이 둘 이상이라 뺀 {result.ambiguous}건</li>}
            <li class="muted">결재권자가 비어 있는(진행 중) {rows.length - result.total}건은 빼요.</li>
          </ul>
          {unmatchedCount > result.records.length && (
            <p class="small err">명단에 없는 이름이 많아요. 업무분장표가 이 대장과 같은 해의 것인지 확인해 주세요.</p>
          )}
          <div class="row">
            <button class="primary" disabled={result.records.length === 0} onClick={() => props.onDone(result.records)}>{result.records.length}건 배우기</button>
            <button class="secondary" onClick={() => props.onDone(null)}>취소</button>
          </div>
        </div>
      )}
    </div>
  );
}
