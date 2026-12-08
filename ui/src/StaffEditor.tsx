import { useEffect, useState } from 'preact/hooks';
import { linkHeads, needsUserId, staffKey } from './recommend.ts';
import type { ImportedStaff, OrgKind, Staff } from './types.ts';

const EMPTY: Staff = { userId: '', name: '', position: '교사', dept: '', duties: '', isHead: false, headId: '' };

/** 사용자ID에 쓸 수 없는 글자 (결재선 지정 계획 검증과 같은 규칙) */
const BAD_ID = /['"<>\\\s]/;

/** 저장 전 확인. 사용자ID는 비어 있어도 되지만(지정할 때 입력), 있으면 올바르고 겹치지 않아야 한다. */
export function validateStaff(list: Staff[]): string | null {
  const ids = new Set<string>();
  for (const s of list) {
    if (!s.name.trim()) return '이름이 비어 있는 줄이 있어요.';
    if (!s.userId) continue;
    if (BAD_ID.test(s.userId)) return `${s.name}: 사용자ID에 쓸 수 없는 글자가 있어요.`;
    const k = s.userId.trim().toLowerCase();
    if (ids.has(k)) return `${s.name}: 같은 사용자ID가 두 번 있어요.`;
    ids.add(k);
  }
  return null;
}

/**
 * 엑셀·한글 표에서 복사한 내용(탭으로 구분)을 명단으로 바꾼다.
 * 열 순서: 이름 · 직위 · 부서 · 사용자ID · 업무 · 부장(O 또는 빈칸)
 */
export function parsePasted(text: string): Staff[] {
  const rows = text
    .split(/\r?\n/)
    .map((l) => l.split('\t').map((c) => c.trim()))
    .filter((c) => c.length >= 2 && c[0] && c[0] !== '이름' && c[0] !== '성명');
  return linkHeads(rows.map((c) => {
    const isHead = /^(o|ㅇ|부장|y|yes|1|true)$/i.test(c[5] || '') || (c[1] || '').includes('부장');
    const position = isHead && (c[1] || '교사') === '교사' ? '부장교사' : c[1] || '교사';
    return {
      name: c[0], position, dept: c[2] || '', userId: c[3] || '',
      duties: (c[4] || '').replace(/\s*;\s*/g, ', '), isHead, headId: '',
    };
  }));
}

/**
 * 업무분장표 파일에서 읽은 명단을 지금 명단과 합친다.
 * 파일이 기준(파일에 없는 사람은 빠짐)이고, 이미 입력한 사용자ID와 직접 고친 부장 연결은 이름으로 찾아 이어 간다.
 */
export function mergeImported(current: Staff[], rows: ImportedStaff[]): { list: Staff[]; kept: number; dropped: number } {
  const used = new Set<Staff>();
  const find = (r: ImportedStaff) => {
    const same = current.filter((c) => !used.has(c) && c.name === r.name);
    return same.find((c) => c.dept === r.dept) ?? (same.length === 1 ? same[0] : undefined);
  };
  let kept = 0;
  const pairs = rows.map((r) => {
    const old = find(r);
    if (old) { used.add(old); kept++; }
    const s: Staff = {
      name: r.name, position: r.position || old?.position || '', dept: r.dept || old?.dept || '',
      duties: r.duties || old?.duties || '', isHead: r.isHead, userId: r.userId || old?.userId || '', headId: '',
    };
    return { s, old };
  });
  // 예전 부장 연결(열쇠가 바뀌었을 수 있음)을 새 열쇠로 옮김
  const keyMap = new Map<string, string>();
  for (const p of pairs) if (p.old) keyMap.set(staffKey(p.old), staffKey(p.s));
  for (const p of pairs) if (p.old?.headId && keyMap.has(p.old.headId)) p.s.headId = keyMap.get(p.old.headId)!;
  return { list: linkHeads(pairs.map((p) => p.s)), kept, dropped: current.length - used.size };
}

export function StaffEditor(props: {
  staff: Staff[];
  orgKind: OrgKind;
  imported: { rows: ImportedStaff[]; problem: string | null; fileName: string; kind: OrgKind; seq: number } | null;
  /** 이 사람을 찾아 보여 줌 (결재선 지정이 동명이인 때문에 멈췄을 때) */
  focus?: { key: string; seq: number } | null;
  onImport: () => void;
  onSave: (s: Staff[]) => void;
}) {
  const { staff, orgKind } = props;
  const [rows, setRows] = useState<Staff[]>(staff);
  const [paste, setPaste] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [q, setQ] = useState('');
  const [onlyNoId, setOnlyNoId] = useState(false);
  useEffect(() => setRows(staff), [staff]);

  // 사용자ID를 넣어야 할 사람으로 바로 이동
  useEffect(() => {
    const f = props.focus;
    if (!f) return;
    const who = staff.find((s) => staffKey(s) === f.key);
    if (!who) return;
    setOnlyNoId(false);
    setQ(who.name);
    setMsg(`${who.name} 선생님의 에듀파인 사용자ID를 넣고 [저장]을 눌러 주세요. ` +
      '에듀파인 결재경로설정 창에서 이름으로 검색하면 부서와 함께 사용자ID를 볼 수 있어요.');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.focus?.seq]);

  // 파일을 불러오면 미리보기로 합쳐 둔다 ([저장]해야 반영)
  useEffect(() => {
    const im = props.imported;
    if (!im) return;
    if (im.problem) { setMsg(im.problem); return; }
    const { list, kept, dropped } = mergeImported(rows, im.rows);
    setRows(list);
    setMsg(`${im.fileName}에서 ${list.length}명을 읽었어요.` +
      (kept ? ` 기존 ${kept}명의 사용자ID는 그대로 이어요.` : '') +
      (dropped ? ` 파일에 없는 ${dropped}명은 빠져요.` : '') +
      ' 확인 후 [저장]을 눌러 주세요.');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.imported?.seq]);

  const dirty = JSON.stringify(rows) !== JSON.stringify(staff);
  const err = validateStaff(rows);
  const heads = rows.filter((r) => r.isHead);
  // 사용자ID는 동명이인일 때만 꼭 필요 (그 밖에는 이름으로 찾고, 찾은 ID는 자동으로 저장됨)
  const noIdCount = rows.filter((r) => needsUserId(r, rows)).length;

  const update = (i: number, patch: Partial<Staff>) => {
    const before = rows[i];
    const after = { ...before, ...patch };
    const oldKey = staffKey(before), newKey = staffKey(after);
    setRows(rows.map((r, j) => {
      if (j === i) return after;
      // 부장의 열쇠(사용자ID·이름·부서)가 바뀌면 그 부장에 연결된 사람도 따라 바꿈
      if (oldKey !== newKey && r.headId === oldKey) return { ...r, headId: newKey };
      return r;
    }));
  };

  const shown = rows
    .map((r, i) => ({ r, i }))
    .filter(({ r }) => (!onlyNoId || needsUserId(r, rows)) && (!q || [r.name, r.dept, r.duties].join(' ').includes(q)));

  const kindLabel = orgKind === 'office' ? '부서 업무분장표' : '학교 업무분장표';

  return (
    <section class="staff">
      <div class="row between">
        <h2>담당자 명단 <small class="muted">{rows.length}명</small></h2>
        <div class="row">
          <button class="primary" onClick={props.onImport} title="엑셀(.xlsx)·한글(.hwp·.hwpx)·PDF·CSV">{kindLabel} 불러오기</button>
        </div>
      </div>
      <p class="muted small">
        담당자는 {kindLabel}로만 배워요 (설정에서 바꿀 수 있어요). 이 PC에만 암호화해서 저장해요.
        결재선을 지정할 때 에듀파인에서 이름으로 찾아요. 찾은 사용자ID는 자동으로 저장돼요.
        이름이 같은 선생님(동명이인)이 있을 때만 사용자ID를 직접 넣어 주세요.
      </p>
      <div class="row">
        <button class="secondary" onClick={() => setPaste('')}>표 붙여넣기</button>
        <button class="secondary" onClick={() => setRows([...rows, { ...EMPTY }])}>+ 추가</button>
        {noIdCount > 0 && (
          <label class="inline small">
            <input type="checkbox" checked={onlyNoId} onChange={(e) => setOnlyNoId((e.target as HTMLInputElement).checked)} />
            사용자ID가 필요한 {noIdCount}명만 보기 (동명이인)
          </label>
        )}
      </div>

      {paste !== null && (
        <div class="card">
          <p class="small">엑셀이나 한글 표에서 아래 순서의 열을 복사해 붙여 넣어 주세요.<br />
            <b>이름 · 직위 · 부서 · 사용자ID · 업무(쉼표로 구분) · 부장(O)</b></p>
          <textarea rows={6} value={paste} onInput={(e) => setPaste((e.target as HTMLTextAreaElement).value)}
            placeholder={'김부장\t교사\t생활교육부\tkimbj01\t생활교육 총괄\tO\n이선생\t교사\t생활교육부\t\t학교폭력, 생활지도\t'} />
          <div class="row">
            <button class="primary" onClick={() => {
              const list = parsePasted(paste);
              if (list.length === 0) { setMsg('읽은 줄이 없어요. 열이 탭으로 나뉘어 있는지 확인해 주세요.'); return; }
              setRows(list); setPaste(null); setMsg(`${list.length}명을 읽었어요. 확인 후 [저장]을 눌러 주세요.`);
            }}>명단 바꾸기</button>
            <button class="secondary" onClick={() => setPaste(null)}>취소</button>
          </div>
        </div>
      )}

      {msg && <div class="banner info">{msg} <button class="link" onClick={() => setMsg(null)}>닫기</button></div>}

      {(rows.length > 6 || q) && (
        <input class="search" type="search" placeholder="이름·부서·업무로 찾기" value={q} onInput={(e) => setQ((e.target as HTMLInputElement).value)} />
      )}

      <datalist id="position-list">
        {['교감', '부장교사', '교사', '실무사', '장학사', '주무관', '팀장'].map((p) => <option value={p} />)}
      </datalist>

      <div class="staff-list">
        {shown.map(({ r, i }) => (
          <div class={`staff-row card ${needsUserId(r, rows) ? 'no-id' : ''}`} key={i}>
            <div class="grid2">
              <input aria-label="이름" placeholder="이름" value={r.name} onInput={(e) => update(i, { name: (e.target as HTMLInputElement).value })} />
              <input aria-label="직위" placeholder="직위" list="position-list" value={r.position}
                onInput={(e) => {
                  const position = (e.target as HTMLInputElement).value;
                  // 직위를 '부장교사'로 고르면 부장 체크도 같이
                  update(i, position.trim() === '부장교사' ? { position, isHead: true, headId: '' } : { position });
                }} />
              <input aria-label="부서" placeholder="부서" value={r.dept} onInput={(e) => update(i, { dept: (e.target as HTMLInputElement).value })} />
              <input aria-label="사용자ID" placeholder={needsUserId(r, rows) ? '에듀파인 사용자ID (필요)' : '에듀파인 사용자ID (동명이인만)'} value={r.userId} spellcheck={false}
                onInput={(e) => update(i, { userId: (e.target as HTMLInputElement).value.trim() })} />
            </div>
            <input aria-label="업무 키워드" placeholder="업무 키워드 (쉼표로 구분)" value={r.duties}
              onInput={(e) => update(i, { duties: (e.target as HTMLInputElement).value })} />
            <div class="row between">
              <label class="inline">
                <input type="checkbox" checked={r.isHead} onChange={(e) => {
                  const isHead = (e.target as HTMLInputElement).checked;
                  // 교사 ↔ 부장교사 직위도 같이 바꾼다
                  const p = r.position.trim();
                  const position = isHead && p === '교사' ? '부장교사' : !isHead && p === '부장교사' ? '교사' : r.position;
                  update(i, { isHead, headId: '', position });
                }} /> 부장
              </label>
              {!r.isHead && (
                <select aria-label="결재 부장" value={r.headId} onChange={(e) => update(i, { headId: (e.target as HTMLSelectElement).value })}>
                  <option value="">부장 없음</option>
                  {heads.filter((h) => staffKey(h) !== staffKey(r)).map((h) => (
                    <option value={staffKey(h)}>{h.name}{h.dept ? ` · ${h.dept}` : ''}</option>
                  ))}
                </select>
              )}
              <button class="link danger" onClick={() => setRows(rows.filter((_, j) => j !== i))}>삭제</button>
            </div>
            {needsUserId(r, rows) && <span class="id-warn">이름이 같은 선생님이 있어서 에듀파인 사용자ID가 꼭 필요해요.</span>}
          </div>
        ))}
        {rows.length === 0 && <p class="muted center">[{kindLabel} 불러오기]로 담당자를 등록해 주세요.</p>}
      </div>

      <div class="sticky-save">
        {err && dirty && <span class="err small">{err}</span>}
        <button class="secondary" disabled={!dirty} onClick={() => { setRows(staff); setMsg(null); }}>되돌리기</button>
        <button class="primary" disabled={!dirty || !!err} onClick={() => { props.onSave(linkHeads(rows)); setMsg('저장했어요.'); }}>저장</button>
      </div>
    </section>
  );
}
