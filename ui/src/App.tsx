import type { ComponentChildren } from 'preact';
import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { inHost, onHost, send } from './bridge.ts';
import { headOf, needsUserId, positionOf, recommend, staffKey, type Candidate, type Confidence } from './recommend.ts';
import type {
  AssignDone, AssignStopped, BodyState, DeptDict, DocInfo, DutyDict, HistoryRecord, ImportedStaff, ListPage, ListState, OrgKind, HostMessage, LinePerson, Role, Settings, Staff, StepInfo, TaskCardCache, UpdateState, ViewerPayload, WebRow, ListsState,
} from './types.ts';

/** 본인 접수할 때: save = 과제카드 편철 뒤 💾 PC저장, direct = 과제카드만 */
type SelfMode = 'save' | 'direct';

type UpdateInfo = { state: UpdateState; current: string; latest?: string | null; message?: string | null };
import { infoFromRow, suggestLine, titleOf } from './suggest.ts';
import { HeadToggle, ReceiptList, type BatchItem } from './ReceiptList.tsx';
import { StaffEditor } from './StaffEditor.tsx';
import { groupGrade, pickGroups, recommendViewers } from './viewers.ts';
import type { ViewerGroup } from './viewers.ts';

/** 공람지정 창의 공람그룹 목록 상태 */
type VGroups = { state: 'reading' | 'ok' | 'failed' | 'none'; groups: ViewerGroup[] };
import { analyzeTables, likelyListAttachments, type AttachHit, type AttachmentCandidate } from './attachments.ts';
import { assigns, checksMine, fileRole, findMe, homeTabLabel, isAdminStaff, isVp, officeRole, ROLE_AS, ROLE_DESC, ROLE_LABEL, ROLES, SELF } from './roles.ts';
import { RegisterImport } from './RegisterImport.tsx';
import { TaskCardBar, TaskCardBox, type FinishState, type TaskCardState } from './TaskCardBox.tsx';
import { batchTitles, cardFromShown, titleWords } from './taskcard.ts';
import type { TaskCard, TaskCardRecord } from './types.ts';

type Phase =
  | { kind: 'none' }
  | { kind: 'reading'; cardId: string }
  | { kind: 'ready'; cardId: string; info: DocInfo }
  | { kind: 'running'; cardId: string; steps: StepInfo[] }
  | { kind: 'done'; cardId: string; result: AssignDone; summary: string; viewers: string[]; receipt: boolean }
  | { kind: 'stopped'; stop: AssignStopped; cardId: string; info: DocInfo | null };

type View = 'home' | 'staff' | 'settings' | 'setup';

interface Body { cardId: string; state: BodyState; text: string | null; message: string | null }

/** 첨부 명단 읽기 상태 (공문마다). 표 내용은 메모리에만 */
interface AttachState {
  cardId: string;
  status: 'ask' | 'opening' | 'declined' | 'done';
  files: { name: string; ok: boolean; problem: string | null; tables: string[][][]; pick?: boolean }[];
}

const DEFAULT_SETTINGS: Settings = { autoConfirm: false, confidentRatio: 1.6, historyDays: 365, orgKind: 'school', autoBody: false, autoUpdate: true, tkSave: 'direct', autoFinish: false, orgName: '', role: '', me: '' };

const CONF_TEXT: Record<Confidence, string> = {
  strong: '유력한 담당자예요',
  several: '후보가 여럿이에요',
  unsure: '담당자를 확인해 주세요',
};

export function App() {
  const [version, setVersion] = useState('');
  const [demo, setDemo] = useState(false);
  const [staff, setStaff] = useState<Staff[]>([]);
  const [history, setHistory] = useState<HistoryRecord[]>([]);
  const [settings, setSettings] = useState<Settings>(DEFAULT_SETTINGS);
  const [update, setUpdate] = useState<UpdateInfo | null>(null);
  const [dict, setDict] = useState<DeptDict | null>(null);
  const [duty, setDuty] = useState<DutyDict | null>(null);
  /** 불러온 문서등록대장 글 (메모리에만, 배우기·취소하면 버림) */
  const [register, setRegister] = useState<{ fileName: string; text: string | null; problem: string | null; seq: number } | null>(null);
  const [ready, setReady] = useState(false);
  const [imported, setImported] = useState<{ rows: ImportedStaff[]; problem: string | null; fileName: string; kind: OrgKind; seq: number } | null>(null);
  const [view, setView] = useState<View>('home');
  const [phase, setPhase] = useState<Phase>({ kind: 'none' });
  const [error, setError] = useState<string | null>(null);
  /** 저장해 둔 과제카드·공람그룹 목록 상태 */
  const [lists, setLists] = useState<ListsState | null>(null);
  const [body, setBody] = useState<Body | null>(null);
  /** 공람지정 창의 공람그룹 (실행 중 한 번 읽음) */
  const [vgroups, setVgroups] = useState<VGroups>({ state: 'none', groups: [] });
  const [attach, setAttach] = useState<AttachState | null>(null);
  const lastDoc = useRef<{ cardId: string; info: DocInfo } | null>(null);
  const pendingSummary = useRef('');
  const pendingViewers = useRef<string[]>([]);
  /** 담당자 탭에서 바로 보여 줄 사람 (사용자ID를 넣어야 할 때) */
  const [staffFocus, setStaffFocus] = useState<{ key: string; seq: number } | null>(null);
  /** 주무관: 크롬 [접수대기] 목록 (메모리에만) */
  const [listRows, setListRows] = useState<WebRow[]>([]);
  const [listState, setListState] = useState<ListState>('none');
  const [listPage, setListPage] = useState<ListPage>('receipt');
  /** 지금(또는 방금) 지정이 목록에서 시작됐는가 */
  const listFlow = useRef(false);
  const listPageRef = useRef<ListPage>('receipt');
  listPageRef.current = listPage;
  /** 과제카드 편철 (공문 창마다 하나) */
  const [tk, setTk] = useState<TaskCardState | null>(null);
  const tkRef = useRef<TaskCardState | null>(null);
  tkRef.current = tk;
  const [tkRecords, setTkRecords] = useState<TaskCardRecord[]>([]);
  const [tkOn, setTkOn] = useState(false);
  /** 마지막으로 읽은 과제카드 목록 (사람이 직접 고른 카드를 알아보고 배우려고) */
  const tkLast = useRef<{ cardId: string; title: string; origDept: string; cards: TaskCard[]; titles?: string[] } | null>(null);
  /** 일괄과제결재 창의 고른 공문을 찾을 때 쓰는 결재대기 목록 (메시지 처리에서 최신 값을 보려고) */
  const listRowsRef = useRef<WebRow[]>([]);
  /** 주무관 일괄 배부: 남은 건 · 진행 중인가 · 화면 표시 */
  const batchQ = useRef<BatchItem[]>([]);
  const batchOn = useRef(false);
  const [batch, setBatch] = useState<{ total: number; done: number; current: string; state: 'running' | 'finished' | 'stopped'; left: number } | null>(null);
  /** 목록 줄의 체크 상태만 바꾼다 (크롬과 패널을 연동) */
  const applyChecks = (on: (r: WebRow) => boolean) => {
    const rows = listRowsRef.current.map((r) => (on(r) === !!r.checked ? r : { ...r, checked: on(r) }));
    listRowsRef.current = rows;
    setListRows(rows);
  };
  /** 패널에서 체크 → 바로 패널에 보이고, 크롬 목록 체크박스도 맞춘다 */
  const listCheck = (items: { key: string; on: boolean }[]) => {
    if (!items.length) return;
    const want = new Map(items.map((x) => [x.key, x.on]));
    applyChecks((r) => (want.has(r.key) ? want.get(r.key)! : !!r.checked));
    send({ type: 'list:check', items });
  };
  const listAssign = (row: WebRow, people: LinePerson[], record: HistoryRecord, summary: string) => {
    listFlow.current = true;
    pendingSummary.current = summary;
    pendingViewers.current = [];
    setPhase({ kind: 'running', cardId: 'list', steps: [] });
    send({ type: 'list:assign', key: row.key, people, record });
  };
  const runNextRef = useRef<() => void>(() => {});
  runNextRef.current = () => {
    if (!batchOn.current) return;
    const it = batchQ.current.shift();
    if (!it) {
      batchOn.current = false;
      setBatch((b) => (b ? { ...b, state: 'finished', current: '' } : b));
      return;
    }
    setBatch((b) => (b ? { ...b, current: it.row.title } : b));
    listAssign(it.row, it.people, it.record, it.summary);
  };
  /**
   * 하나씩 차례로 열면서 처리하기: 목록 맨 위부터 한 건씩 연다. 그 공문의 접수·편철(문서처리)·배부를 마치거나
   * 공문 창이 닫히면 목록을 새로 읽고 아직 열지 않은 다음 공문을 연다 (이번에 연 공문은 다시 열지 않음).
   */
  const seqOn = useRef(false);
  /** 목록을 새로 읽어 다음 공문을 열려는 중 */
  const seqWait = useRef(false);
  const seqVisited = useRef<Set<string>>(new Set());
  /** 지금 차례 공문 창 (열린 뒤 알게 됨) */
  const seqCard = useRef<string | null>(null);
  const seqOpenedAt = useRef(0);
  const seqCount = useRef(0);
  const [seq, setSeq] = useState<{ state: 'running' | 'finished' | 'stopped'; count: number; title: string; message?: string } | null>(null);
  const seqStop = (message?: string) => {
    if (!seqOn.current) return;
    seqOn.current = false; seqWait.current = false; seqCard.current = null;
    setSeq((q) => (q ? { ...q, state: 'stopped', message } : q));
  };
  const seqStart = () => {
    seqOn.current = true; seqWait.current = true; seqCard.current = null;
    seqVisited.current = new Set(); seqCount.current = 0;
    setSeq({ state: 'running', count: 0, title: '' });
    send({ type: 'list:refresh' });
  };
  /** 지금 공문을 마쳤다(또는 [다음 공문]) → 잠시 뒤 목록을 새로 읽고 다음 공문을 연다 */
  const seqNextRef = useRef<() => void>(() => {});
  seqNextRef.current = () => {
    if (!seqOn.current || seqWait.current) return;
    seqWait.current = true; seqCard.current = null;
    setTimeout(() => { if (seqOn.current) send({ type: 'list:refresh' }); }, 1200);
  };
  /** 새로 읽은 목록에서 아직 열지 않은 맨 위 공문을 연다 */
  const seqOpenRef = useRef<(rows: WebRow[], state: ListState, page: ListPage) => void>(() => {});
  seqOpenRef.current = (rows, state, page) => {
    if (!seqOn.current || !seqWait.current || state === 'reading') return;
    if (state !== 'ok') { seqStop('크롬 K-에듀파인 목록을 찾지 못했어요. 목록 화면을 연 뒤 다시 눌러 주세요.'); return; }
    const next = rows.find((r) => !seqVisited.current.has(r.key));
    if (!next) {
      seqOn.current = false; seqWait.current = false;
      setSeq((q) => (q ? { ...q, state: 'finished', title: '' } : q));
      return;
    }
    seqVisited.current.add(next.key);
    seqWait.current = false;
    seqCount.current += 1;
    const n = seqCount.current;
    seqOpenedAt.current = Date.now();
    setSeq({ state: 'running', count: n, title: next.title });
    listOpened.current = { row: next, page, at: Date.now() };
    send({ type: 'list:open', key: next.key });
    // 1분이 지나도 공문 창이 열리지 않으면 멈춘다 (알림창·로그인 등)
    setTimeout(() => {
      if (seqOn.current && !seqWait.current && seqCount.current === n && seqCard.current === null)
        seqStop('공문 창이 열리지 않아서 멈췄어요. 크롬에 알림창이 떴는지 확인해 주세요.');
    }, 60000);
  };
  /** 편철 뒤 마무리 (공개 여부 확인 → 문서처리) */
  const [finish, setFinish] = useState<FinishState | null>(null);
  const finishRef = useRef<FinishState | null>(null);
  finishRef.current = finish;
  const readFinish = (cardId: string) => {
    setFinish({ cardId, status: 'reading' });
    send({ type: 'finish:read', cardId });
  };
  const settingsRef = useRef<Settings>(DEFAULT_SETTINGS);
  settingsRef.current = settings;
  /** 저장 후 편철: 과제카드를 편철하면 이 공문 창에서 💾 PC저장을 연다 */
  const saveAfter = useRef<string | null>(null);
  /**
   * 본인 접수 → 과제카드. '저장 후 편철'이면 과제카드를 편철한 뒤 💾 PC저장을 열어 저장을 마칠(또는 건너뛸) 때까지 기다린다.
   */
  const startSelf = (cardId: string, receipt: boolean, mode?: SelfMode) => {
    const st = settingsRef.current;
    saveAfter.current = null;
    // 결재대기 공문: 먼저 결재경로에서 내가 업무관리자면 업무담당자로 바꾼다 (본체가 self:prepared로 알려 주면 이어 감)
    if (!receipt && st.role !== 'clerk') {
      setTk({ status: 'role', cardId, mode });
      send({ type: 'self:prepare', cardId });
      return;
    }
    withViewers(cardId, mode, () => afterRole(cardId, receipt, mode));
  };
  /** 본인 접수에서 고른 공람 (2026-12-11): 과제카드·[문서처리] 전에 공람지정 창에서 넣는다 */
  const selfViewers = useRef<{ cardId: string; payload: ViewerPayload } | null>(null);
  const viewersNext = useRef<{ cardId: string; next: () => void } | null>(null);
  const withViewers = (cardId: string, mode: SelfMode | undefined, next: () => void) => {
    const v = selfViewers.current;
    selfViewers.current = null;
    if (!v || v.cardId !== cardId || (!v.payload.groups.length && !v.payload.people.length)) { next(); return; }
    viewersNext.current = { cardId, next };
    setTk({ status: 'role', cardId, mode, viewers: true });
    send({ type: 'viewers:apply', cardId, viewers: v.payload });
  };
  const withViewersRef = useRef(withViewers);
  withViewersRef.current = withViewers;
  /**
   * 본인 접수: (업무담당자가 된 뒤) 과제카드 추천. '저장 후 편철'이면 편철을 마친 뒤 💾 PC저장.
   * 업무담당자는 과제카드가 없으면 에듀파인이 PC저장 전에 과제카드선택 창을 먼저 띄운다 → 저장부터 하면 과제카드를 두 번 고르게 된다 (2026-12-09 요청).
   */
  const afterRole = (cardId: string, receipt: boolean, mode?: SelfMode) => {
    const st = settingsRef.current;
    saveAfter.current = (mode ?? st.tkSave) === 'save' && !receipt && fileRole(st.role) ? cardId : null;
    showTaskCards(cardId, false);
  };
  /** 과제카드를 편철했다 → '저장 후 편철'이면 💾 PC저장, 아니면 마무리(공개 여부 → 문서처리) */
  const afterFiled = (cardId: string, name: string) => {
    if (saveAfter.current === cardId) {
      saveAfter.current = null;
      setTk({ status: 'saving', cardId, name });
      send({ type: 'doc:savepc', cardId });
      return;
    }
    readFinish(cardId);
  };
  /** 기안 문서 결재 (공문 창마다) */
  const [draftRun, setDraftRun] = useState<DraftRun | null>(null);
  const draftRunRef = useRef<DraftRun | null>(null);
  draftRunRef.current = draftRun;
  const phaseRef = useRef<Phase>(phase);
  phaseRef.current = phase;
  const approveDraft = (cardId: string) => {
    const r = draftRunRef.current;
    if (r && r.cardId === cardId && (r.status === 'running' || r.status === 'done')) return;
    setDraftRun({ cardId, status: 'running', steps: [] });
    send({ type: 'draft:approve', cardId });
  };
  const afterRoleRef = useRef(afterRole);
  afterRoleRef.current = afterRole;
  /** 저장해 둔 과제카드 목록 (창을 열지 않고 바로 추천) */
  const tkCacheRef = useRef<TaskCardCache | null>(null);
  /**
   * 과제카드 추천 보여 주기: 저장해 둔 목록이 있으면 창을 열지 않고 바로, 없거나 refresh면 과제카드 창을 열어 목록을 읽는다.
   */
  const showTaskCards = (cardId: string, refresh: boolean) => {
    const cache = tkCacheRef.current;
    const doc = lastDoc.current && lastDoc.current.cardId === cardId ? lastDoc.current.info : null;
    // 설정에서 [새로 불러오기]를 눌렀으면(stale) 이번에는 과제카드 창을 열어 새로 읽는다 (2026-12-11)
    if (!refresh && cache && !cache.stale && cache.cards.length > 0 && doc && doc.title.trim()) {
      tkLast.current = { cardId, title: doc.title, origDept: doc.origDept, cards: cache.cards };
      setTk({ status: 'list', cardId, title: doc.title, origDept: doc.origDept, current: '', cards: cache.cards, cached: cache.at });
      return;
    }
    setTk({ status: 'reading', cardId });
    send({ type: 'tkcrd:open', cardId });
  };
  /** 결재대기 목록에서 [본인 접수] → 그 공문이 열리면 바로 과제카드 추천 */
  const selfOpen = useRef<{ title: string; at: number } | null>(null);
  /** 목록에서 연 공문 (암호 걸린 공문은 창에서 제목을 못 읽을 수 있어 목록의 제목을 쓴다) */
  const listOpened = useRef<{ row: WebRow; page: ListPage; at: number } | null>(null);
  /** 인증서 암호 저장 상태 (암호 자체는 받지 않음) */
  const [cert, setCert] = useState<{ saved: boolean; paused: boolean; available: boolean }>({ saved: false, paused: false, available: false });

  useEffect(() => {
    onHost((m: HostMessage) => {
      switch (m.type) {
        case 'init':
          setVersion(m.version); setDemo(m.demo); setStaff(m.staff); setHistory(m.history);
          setSettings({ ...DEFAULT_SETTINGS, ...m.settings }); setDict(m.dict); setDuty(m.duty ?? null);
          setTkRecords(m.taskCards ?? []); setTkOn(!!m.taskCardOn);
          tkCacheRef.current = m.tkCache ?? null;
          setReady(true);
          if (!m.settings?.role) setView('setup');
          break;
        case 'register:loaded':
          setRegister({ fileName: m.fileName, text: m.text, problem: m.problem, seq: Date.now() });
          setView('settings');
          break;
        case 'list': setListRows(m.rows); listRowsRef.current = m.rows; setListState(m.state); setListPage(m.page); seqOpenRef.current(m.rows, m.state, m.page); break;
        case 'list:reading': setListState('reading'); break;
        case 'self:step': setTk((t) => (t && t.status === 'role' && t.cardId === m.cardId ? { ...t, label: m.label } : t)); break;
        case 'self:prepared': {
          const t = tkRef.current;
          if (!t || t.status !== 'role' || t.cardId !== m.cardId) break;
          if (m.state === 'failed') setTk({ status: 'failed', cardId: m.cardId, message: m.message || '업무담당자로 바꾸지 못했어요.' });
          else { const id = m.cardId, mode = t.mode; withViewersRef.current(id, mode, () => afterRoleRef.current(id, false, mode)); }
          break;
        }
        case 'viewers:step': setTk((t) => (t && t.status === 'role' && t.viewers && t.cardId === m.cardId ? { ...t, label: m.label } : t)); break;
        case 'viewers:result': {
          const nx = viewersNext.current;
          if (!nx || nx.cardId !== m.cardId) break;
          viewersNext.current = null;
          if (m.state === 'failed') { setTk({ status: 'failed', cardId: m.cardId, message: m.message || '공람을 지정하지 못했어요.' }); break; }
          if (m.notFound && m.notFound.length) setError(`공람할 선생님을 찾지 못해 빼고 지정했어요: ${m.notFound.join(', ')}`);
          nx.next();
          break;
        }
        case 'list:checks': { const on = new Set(m.keys); applyChecks((r) => on.has(r.key)); break; }
        case 'list:opened': setPhase((p) => (p.kind === 'running' ? { ...p, cardId: m.cardId } : p)); break;
        case 'doc:reading':
          if (seqOn.current && !seqWait.current && seqCard.current === null && Date.now() - seqOpenedAt.current < 120000) seqCard.current = m.cardId;
          listFlow.current = false; setPhase({ kind: 'reading', cardId: m.cardId }); setView((v) => (v === 'setup' ? v : 'home')); break;
        case 'doc': {
          // 창에서 제목을 못 읽었고, 방금 목록에서 연 공문이면 목록의 제목·보낸 곳으로 채운다
          const lo = listOpened.current;
          if (lo && Date.now() - lo.at < 120000) {
            if (!m.info.title.trim()) {
              const fb = infoFromRow(lo.row, lo.page);
              m.info = { ...m.info, title: fb.title, origDept: m.info.origDept || fb.origDept, senderInst: m.info.senderInst || fb.senderInst };
            } else listOpened.current = null;
          }
          lastDoc.current = { cardId: m.cardId, info: m.info };
          setBody(null);
          setAttach({ cardId: m.cardId, status: 'ask', files: [] });
          setPhase({ kind: 'ready', cardId: m.cardId, info: m.info }); setView((v) => (v === 'setup' ? v : 'home'));
          // 목록에서 [본인 접수]로 연 공문이면 바로 과제카드 창을 열어 추천 (2분 안, 제목이 같을 때만)
          const so = selfOpen.current;
          if (so && Date.now() - so.at < 120000 && sameTitle(so.title, m.info.title) && !m.info.receipt && !m.info.draft) {
            selfOpen.current = null;
            startSelf(m.cardId, !!m.info.receipt);
          }
          break;
        }
        case 'doc:body':
          setBody({ cardId: m.cardId, state: m.state, text: m.text ?? null, message: m.message ?? null });
          break;
        case 'vgroups':
          // 한 번 읽은 목록은 프로그램이 켜져 있는 동안 그대로 쓴다
          setVgroups((v) => (m.state === 'ok' ? { state: 'ok', groups: m.groups ?? [] } : v.state === 'ok' ? v : { state: m.state, groups: [] }));
          break;
        case 'attach:result':
          setAttach((a) => {
            if (!a || a.cardId !== m.cardId) return a;
            if (m.cancelled) return { ...a, status: a.files.length ? 'done' : 'ask' };
            // 직접 고른 파일을 읽었으면 '고르기' 버튼은 거둔다
            const rest = a.files.filter((f) => f.name !== m.name).map((f) => (m.ok && f.pick ? { ...f, pick: false } : f));
            return { ...a, status: 'done', files: [...rest, { name: m.name, ok: m.ok, problem: m.problem ?? null, tables: m.tables ?? [], pick: !!m.pick }] };
          });
          break;
        case 'doc:closed':
          if (seqOn.current && seqCard.current === m.cardId) seqNextRef.current();   // 차례 공문 창을 닫음 → 다음
          setPhase((p) => ('cardId' in p && p.cardId === m.cardId && p.kind !== 'running' ? { kind: 'none' } : p));
          setTk((t) => (t && t.cardId === m.cardId && t.status !== 'running' ? null : t));
          break;
        case 'tkcrd:reading': setTk({ status: 'reading', cardId: m.cardId }); setView((v) => (v === 'setup' ? v : 'home')); break;
        case 'tkcrd:list': {
          // 일괄과제결재: 창에서 읽은 글자 줄 중 결재대기 목록의 제목과 맞는 것 = 함께 편철할 공문
          const titles = m.batch ? batchTitles(m.lines ?? [], listRowsRef.current) : undefined;
          tkLast.current = { cardId: m.cardId, title: m.title, origDept: m.origDept, cards: m.cards, titles };
          setTk({ status: 'list', cardId: m.cardId, title: m.title, origDept: m.origDept, current: m.current, cards: m.cards, titles });
          break;
        }
        case 'tkcrd:failed': setTk({ status: 'failed', cardId: m.cardId, message: m.message }); break;
        case 'tkcrd:closed':
          setTk((t) => (t && t.cardId === m.cardId && (t.status === 'list' || t.status === 'reading' || t.status === 'failed') ? null : t));
          break;
        case 'tkcrd:picked': {
          // 사람이 과제카드 창에서 직접 골라 [확인]함 → 그 카드를 배운다 (제목 낱말과 카드만)
          const last = tkLast.current;
          if (!last || last.cardId !== m.cardId) break;
          const card = cardFromShown(m.text, last.cards);
          if (!card) break;
          send({ type: 'tkcrd:learn', record: { words: titleWords(last.title), dept: last.origDept, cardId: card.id, name: card.name, at: '' } });
          setTk({ status: 'done', cardId: m.cardId, name: card.name, manual: true, draft: !!m.draft });
          if (!m.draft) afterFiled(m.cardId, card.name);   // 기안은 과제카드만 넣고 끝 (문서처리 없음)
          break;
        }
        case 'tkcrd:step':
          setTk((t) => {
            if (!t || t.status !== 'running' || t.cardId !== m.cardId) return t;
            const steps = t.steps.filter((s) => s.index !== m.step.index);
            steps.push(m.step);
            steps.sort((a, b) => a.index - b.index);
            return { ...t, steps };
          });
          break;
        case 'tkcrd:done':
          setTk({ status: 'done', cardId: m.cardId, name: m.name, draft: !!m.draft, batch: !!m.batch });
          // 기안은 과제카드만 넣고 끝 (문서처리 없음). 일괄과제결재의 [결재]도 사람이 누른다
          if (!m.draft && !m.batch) afterFiled(m.cardId, m.name);
          break;
        case 'finish:info': {
          // 설정 '접수한 공개·비공개 설정으로 바로 접수': 공개 여부를 읽었고 [문서처리]를 누를 수 있으면 묻지 않고 바로
          const mine = finishRef.current?.cardId === m.cardId && finishRef.current.status === 'reading';
          const auto = mine && settingsRef.current.autoFinish && !!m.canProcess && !m.problem && !!m.kind;
          setFinish((f) => (f && f.cardId === m.cardId
            ? { cardId: m.cardId, status: auto ? 'processing' : 'ready', kind: m.kind, basis: m.basis ?? [], reason: m.reason ?? '', canProcess: !!m.canProcess, problem: m.problem ?? null, auto }
            : f));
          if (auto) send({ type: 'finish:process', cardId: m.cardId, kind: m.kind ?? null, basis: m.basis ?? [] });
          break;
        }
        case 'savepc:result':
          // 저장 후 편철: 저장 창이 닫혔거나(또는 건너뜀·실패) → 마무리 (공개 여부 → 문서처리). 과제카드는 이미 편철함
          {
            const t = tkRef.current;
            if (!t || t.status !== 'saving' || t.cardId !== m.cardId) break;
            if (m.state === 'waiting') { setTk({ ...t, message: m.message }); break; }
            if (m.state === 'failed') setError(m.message);
            setTk({ status: 'done', cardId: m.cardId, name: t.name });
            readFinish(m.cardId);
          }
          break;
        case 'draft:hotkey': {
          // F7: 지금 보고 있는 기안 문서일 때만 [결재하기]와 같이
          const p = phaseRef.current;
          if (p.kind === 'ready' && p.cardId === m.cardId && p.info.draft) { setView('home'); approveDraft(m.cardId); }
          break;
        }
        case 'assign:hotkey':
          // 공문 창에서 Enter → 보고 있는 추천 화면의 [지정하기]와 같이 (그 화면이 처리)
          window.dispatchEvent(new CustomEvent(ASSIGN_EVENT, { detail: m.cardId }));
          break;
        case 'draft:step':
          setDraftRun((r) => {
            if (!r || r.cardId !== m.cardId || r.status !== 'running') return r;
            const steps = r.steps.filter((s) => s.index !== m.step.index);
            steps.push(m.step);
            steps.sort((a, b) => a.index - b.index);
            return { ...r, steps };
          });
          break;
        case 'draft:result':
          setDraftRun((r) => (r && r.cardId === m.cardId ? { ...r, status: m.state, message: m.message } : r));
          if (m.state === 'done' && seqOn.current && seqCard.current === m.cardId) seqNextRef.current();
          break;
        case 'tkcrd:cache': tkCacheRef.current = { at: m.at, cards: m.cards, stale: !!m.stale }; break;
        case 'lists:state': setLists({ tk: m.tk, vg: m.vg }); break;
        case 'cert:state': setCert({ saved: m.saved, paused: m.paused, available: m.available }); break;
        case 'finish:result':
          if (seqOn.current && seqCard.current === m.cardId && (m.state === 'done' || m.state === 'closed')) seqNextRef.current();
          setFinish((f) => (f && f.cardId === m.cardId ? { ...f, status: 'result', result: { state: m.state, message: m.message } } : f));
          break;
        case 'tkcrd:stopped': setTk({ status: 'stopped', cardId: m.cardId, message: m.message, canRetry: tkLast.current?.cardId === m.cardId }); break;
        case 'tkcrd:history': setTkRecords(m.records); break;
        case 'assign:step':
          setPhase((p) => {
            if (p.kind !== 'running') return p;
            const steps = p.steps.filter((s) => s.index !== m.step.index);
            steps.push(m.step);
            steps.sort((a, b) => a.index - b.index);
            return { ...p, steps };
          });
          break;
        case 'assign:done':
          setPhase((p) => ({
            kind: 'done', cardId: 'cardId' in p ? p.cardId : '', result: m.result, summary: pendingSummary.current, viewers: pendingViewers.current,
            receipt: listFlow.current ? listPageRef.current === 'receipt' : !!lastDoc.current?.info.receipt,
          }));
          // 차례로 처리: 접수·문서처리까지 마쳤으면 다음 공문 (아니면 사람이 마무리하고 창을 닫을 때)
          if (seqOn.current && seqCard.current && m.result.received) seqNextRef.current();
          if (batchOn.current) {
            // 일괄 배부: [접수]까지 마쳤으면 다음 건. 그렇지 않으면(사람이 마무리할 차례) 멈춘다
            if (m.result.received) {
              setBatch((b) => (b ? { ...b, done: b.done + 1 } : b));
              setTimeout(() => runNextRef.current(), 1200);
            } else {
              batchOn.current = false;
              setBatch((b) => (b ? { ...b, state: 'stopped', left: batchQ.current.length } : b));
              batchQ.current = [];
            }
          }
          break;
        case 'assign:stopped':
          if (batchOn.current) {
            batchOn.current = false;
            setBatch((b) => (b ? { ...b, state: 'stopped', left: batchQ.current.length } : b));
            batchQ.current = [];
          }
          setPhase((p) => ({
            kind: 'stopped', stop: m.stop,
            cardId: 'cardId' in p ? p.cardId : lastDoc.current?.cardId ?? '',
            info: listFlow.current ? null : lastDoc.current?.info ?? null,
          }));
          break;
        case 'staff:saved': setStaff(m.staff); break;
        case 'staff:imported':
          setImported({ rows: m.rows, problem: m.problem, fileName: m.fileName, kind: m.kind, seq: Date.now() });
          setView('staff');
          break;
        case 'history:saved': setHistory(m.history); break;
        case 'settings:saved': setSettings({ ...DEFAULT_SETTINGS, ...m.settings }); break;
        case 'show': setView(m.view); break;
        case 'update': setUpdate({ state: m.state, current: m.current, latest: m.latest, message: m.message }); break;
        case 'error': setError(m.message); break;
      }
    });
    send({ type: 'ready' });
    const onEsc = (e: KeyboardEvent) => { if (e.key === 'Escape') send({ type: 'panel:hide' }); };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, []);

  return (
    <div class="shell">
      <header class="top">
        <div class="brand">
          {/* 제목 글자는 빼고 로고만 (탭 이름이 길어져 머리가 두 줄로 접혔음) */}
          <span class="logo" title="공문 배부 도우미" aria-label="공문 배부 도우미">✦</span>
          {demo && <span class="tag">시연</span>}
          {settings.role && <span class="tag role" title="설정에서 바꿀 수 있어요">{ROLE_LABEL[settings.role]}</span>}
        </div>
        <nav class="tabs" role="tablist">
          <button role="tab" aria-selected={view === 'home'} onClick={() => setView(settings.role ? 'home' : 'setup')}>
            {homeTabLabel(settings.role)}
          </button>
          <button role="tab" aria-selected={view === 'staff'} onClick={() => setView('staff')}>담당자</button>
          <button role="tab" aria-selected={view === 'settings'} onClick={() => setView('settings')}>설정</button>
          <button class="icon" title="패널 숨기기 (Esc·F8)" aria-label="패널 숨기기" onClick={() => send({ type: 'panel:hide' })}>✕</button>
        </nav>
      </header>

      {error && (
        <div class="banner error" role="alert">
          {error} <button class="link" onClick={() => setError(null)}>닫기</button>
        </div>
      )}

      <main class="body">
        {view === 'setup' && ready && (
          <Setup settings={settings} onSave={(s) => { send({ type: 'settings:save', settings: s }); setSettings(s); setView('home'); }} />
        )}
        {view === 'home' && batch && (
          <div class="batch-run" role="status">
            {batch.state === 'running' && <>일괄 배부 중 <b>{Math.min(batch.done + 1, batch.total)}/{batch.total}</b> — {batch.current}</>}
            {batch.state === 'finished' && <>✓ 일괄 배부 {batch.total}건을 모두 마쳤어요. <button class="link" onClick={() => setBatch(null)}>닫기</button></>}
            {batch.state === 'stopped' && (
              <>일괄 배부를 멈췄어요 ({batch.done}건 마침{batch.left ? `, 남은 ${batch.left}건은 시작하지 않았어요` : ''}). 이 공문을 마무리한 뒤 목록에서 다시 골라 주세요.{' '}
                <button class="link" onClick={() => setBatch(null)}>닫기</button></>
            )}
          </div>
        )}
        {view === 'home' && seq && (
          <div class="batch-run" role="status">
            {seq.state === 'running' && (
              <>차례로 처리 중 <b>{seq.count || 1}번째</b>{seq.title ? <> — {seq.title}</> : ' — 목록 읽는 중…'}{' '}
                <span class="row">
                  <button class="link" onClick={() => seqNextRef.current()} title="이 공문은 그대로 두고 다음 공문을 열어요">다음 공문</button>
                  <button class="link" onClick={() => { seqStop(); setSeq(null); }}>그만하기</button>
                </span></>
            )}
            {seq.state === 'finished' && <>✓ 목록의 공문을 모두 열었어요 ({seq.count}건). <button class="link" onClick={() => setSeq(null)}>닫기</button></>}
            {seq.state === 'stopped' && <>차례로 처리를 멈췄어요. {seq.message ?? ''} <button class="link" onClick={() => setSeq(null)}>닫기</button></>}
          </div>
        )}
        {view === 'home' && tk && (
          <TaskCardBox
            key={tk.cardId + ':' + tk.status + (tk.status === 'list' ? tk.cards.length : '')}
            tk={tk} records={tkRecords}
            finish={finish}
            onFinishRead={() => readFinish(tk.cardId)}
            onFinishProcess={() => {
              setFinish((f) => (f ? { ...f, status: 'processing' } : f));
              send({ type: 'finish:process', cardId: tk.cardId, kind: finish?.kind ?? null, basis: finish?.basis ?? [] });
            }}
            onSaveSkip={() => send({ type: 'doc:savepc:skip' })}
            onRefreshList={() => showTaskCards(tk.cardId, true)}
            onApply={(card, wordsEach, dept) => {
              setTk({ status: 'running', cardId: tk.cardId, name: card.name, steps: [] });
              const records = wordsEach.filter((w) => w.length > 0).map((words) => ({ words, dept, cardId: card.id, name: card.name, at: '' }));
              send({
                type: 'tkcrd:apply', cardId: tk.cardId, id: card.id, name: card.name,
                record: records[0] ?? { words: [], dept, cardId: card.id, name: card.name, at: '' },
                records: records.length > 1 ? records : undefined,
              });
            }}
            onRetry={() => {
              const last = tkLast.current;
              if (last && last.cardId === tk.cardId) setTk({ status: 'list', cardId: last.cardId, title: last.title, origDept: last.origDept, current: '', cards: last.cards, titles: last.titles });
            }}
            onClose={() => setTk(null)}
          />
        )}
        {view === 'home' && !tk && tkOn && activeCard(phase) && (
          <TaskCardBar onOpen={() => { const id = activeCard(phase); if (id) showTaskCards(id, false); }} />
        )}
        {view === 'home' && (
          <Home
            phase={phase} staff={staff} history={history} settings={settings} dict={dict} duty={duty} body={body}
            attach={attach} vgroups={vgroups}
            draftRun={draftRun} onDraftApprove={approveDraft}
            goSettings={() => setView('settings')}
            onSelf={(record, mode, viewers) => {
              // 본인 접수·직접 처리 → 바로 과제카드 창을 열어 추천 (접수 전 공문은 돋보기가 없어 빼기)
              const id = activeCard(phase);
              // 같은 공문에서 다시 누른 것은 기록을 또 남기지 않는다
              if (!tk || tk.cardId !== id) send({ type: 'history:add', record });
              // 과제카드 추천이 이미 떠 있어도(목록·실패·멈춤) 버튼을 누르면 다시 시작. 진행 중(결재경로·저장·읽기·편철)일 때만 막는다
              const busy = !!tk && tk.cardId === id && ['role', 'saving', 'reading', 'running'].includes(tk.status);
              selfViewers.current = id && viewers ? { cardId: id, payload: viewers } : null;
              if (tkOn && id && !busy) startSelf(id, !!(lastDoc.current?.cardId === id && lastDoc.current.info.receipt), mode);
            }}
            onAttachOpen={(cardId, names) => { setAttach({ cardId, status: 'opening', files: [] }); send({ type: 'attach:open', cardId, names }); }}
            onAttachDecline={(cardId) => setAttach({ cardId, status: 'declined', files: [] })}
            onAttachPick={(cardId, names) => send({ type: 'attach:pick', cardId, names })}
            onAssign={(cardId, people, record, summary, viewers, payload) => {
              pendingSummary.current = summary;
              pendingViewers.current = viewers;
              setPhase({ kind: 'running', cardId, steps: [] });
              send({ type: 'assign', cardId, people, autoConfirm: settings.autoConfirm, record, viewers: payload });
            }}
            onRetry={() => lastDoc.current && setPhase({ kind: 'ready', ...lastDoc.current })}
            list={{ rows: listRows, state: listState, page: listPage }}
            onListAssign={listAssign}
            onBatch={(items) => {
              if (!items.length) return;
              batchQ.current = items.slice(1);
              batchOn.current = true;
              setBatch({ total: items.length, done: 0, current: items[0].row.title, state: 'running', left: 0 });
              listAssign(items[0].row, items[0].people, items[0].record, items[0].summary);
            }}
            onListOpen={(row) => { listOpened.current = { row, page: listPage, at: Date.now() }; send({ type: 'list:open', key: row.key }); }}
            onListSelf={(row, record) => {
              send({ type: 'history:add', record });
              // 교감·부장 결재대기: 그 공문을 바로 열고, 열리면 과제카드를 추천한다
              if (listPage === 'sanctn' && tkOn) {
                selfOpen.current = { title: row.title, at: Date.now() };
                listOpened.current = { row, page: listPage, at: Date.now() };
                send({ type: 'list:open', key: row.key });
              }
            }}
            onListRefresh={() => send({ type: 'list:refresh' })}
            onListCheck={listCheck}
            onSeq={seqStart}
            seqBusy={!!seq && seq.state === 'running' || !!batch && batch.state === 'running'}
            backToList={() => { listFlow.current = false; setPhase({ kind: 'none' }); send({ type: 'list:refresh' }); setBatch((b) => (b && b.state !== 'running' ? null : b)); }}
            goStaff={() => setView('staff')}
            fixId={(key) => { setStaffFocus({ key, seq: Date.now() }); setView('staff'); }}
          />
        )}
        {view === 'staff' && (
          <StaffEditor staff={staff} orgKind={settings.orgKind} imported={imported} focus={staffFocus}
            onImport={() => send({ type: 'staff:import' })}
            onSave={(s) => send({ type: 'staff:save', staff: s })} />
        )}
        {view === 'settings' && (
          <SettingsView
            settings={settings} history={history} staff={staff} register={register} update={update} version={version}
            cert={cert} onCertSave={(password) => send({ type: 'cert:save', password })} onCertClear={() => send({ type: 'cert:clear' })}
            onUpdateCheck={() => send({ type: 'update:check' })}
            onUpdateInstall={() => send({ type: 'update:install' })}
            onSave={(s) => send({ type: 'settings:save', settings: s })}
            onClearHistory={() => send({ type: 'history:clear' })}
            lists={lists} onListsRefresh={() => send({ type: 'lists:refresh' })}
            onRegisterOpen={() => send({ type: 'register:open' })}
            onRegisterDone={(records) => { if (records) send({ type: 'history:import', records }); setRegister(null); }}
            goSetup={() => setView('setup')}
            goStaff={() => setView('staff')}
          />
        )}
      </main>

      <footer class="foot">
        <span>v{version || '-'}</span>
        <span>{!inHost ? '브라우저 미리보기' : assigns(settings.role) ? (settings.role === 'clerk' && !settings.autoConfirm ? '[접수]·[결재올림]은 직접 눌러 주세요' : '[결재올림]은 직접 눌러 주세요') : '추천만 보여 드려요'}</span>
      </footer>
    </div>
  );
}

/** 과제카드를 고를 수 있는 열린 공문 창 (접수 전 공문·목록 흐름의 '공문 여는 중'은 빼고) */
function activeCard(phase: Phase): string | null {
  if (phase.kind === 'ready') return phase.info.receipt || phase.info.draft ? null : phase.cardId;
  if ((phase.kind === 'done' || phase.kind === 'stopped') && phase.cardId && phase.cardId !== 'list') return phase.cardId;
  return null;
}

// ── 배부 화면 ─────────────────────────────────────────────

function Home(props: {
  phase: Phase; staff: Staff[]; history: HistoryRecord[]; settings: Settings; dict: DeptDict | null; duty: DutyDict | null; body: Body | null;
  attach: AttachState | null; vgroups: VGroups;
  draftRun: DraftRun | null;
  onDraftApprove: (cardId: string) => void;
  onAttachOpen: (cardId: string, names: string[]) => void;
  onAttachDecline: (cardId: string) => void;
  onAttachPick: (cardId: string, names: string[]) => void;
  onAssign: (cardId: string, people: LinePerson[], record: HistoryRecord, summary: string, viewers: string[], payload: ViewerPayload) => void;
  onSelf: (record: HistoryRecord, mode?: SelfMode, viewers?: ViewerPayload) => void;
  onRetry: () => void;
  goStaff: () => void;
  /** 담당자 탭을 열고 이 사람(staffKey)의 사용자ID 칸을 보여 줌 */
  fixId: (key: string) => void;
  goSettings: () => void;
  list: { rows: WebRow[]; state: ListState; page: ListPage };
  onListAssign: (row: WebRow, people: LinePerson[], record: HistoryRecord, summary: string) => void;
  onBatch: (items: BatchItem[]) => void;
  onListOpen: (row: WebRow) => void;
  onListSelf: (row: WebRow, record: HistoryRecord) => void;
  onListRefresh: () => void;
  /** 목록 줄 체크 (크롬 목록 체크박스와 연동) */
  onListCheck: (items: { key: string; on: boolean }[]) => void;
  onSeq: () => void;
  seqBusy: boolean;
  backToList: () => void;
}) {
  const { phase } = props;
  /** 크롬 목록에서 배부하는 역할 (주무관: 접수대기, 교감: 결재대기) */
  const clerk = props.settings.role === 'clerk' || props.settings.role === 'vp' || props.settings.role === 'head';
  const back = clerk && (phase.kind === 'done' || phase.kind === 'stopped') ? (
    <div class="center back"><button class="secondary" onClick={props.backToList}>{props.settings.role !== 'clerk' ? '결재대기' : '접수대기'} 목록으로</button></div>
  ) : null;
  if (phase.kind === 'none') {
    if (clerk && props.staff.length > 0) {
      return (
        <ReceiptList rows={props.list.rows} state={props.list.state} page={props.settings.role === 'clerk' ? 'receipt' : 'sanctn'} staff={props.staff} history={props.history}
          settings={props.settings} dict={props.dict} duty={props.duty}
          onAssign={props.onListAssign} onBatch={props.onBatch} onOpen={props.onListOpen} onSelf={props.onListSelf} onRefresh={props.onListRefresh} goStaff={props.goStaff}
          onCheck={props.onListCheck} onSeq={props.onSeq} seqBusy={props.seqBusy} />
      );
    }
    // 교사: 결재대기 목록을 읽었으면 제목 열기와 [하나씩 차례로 열면서 처리하기]만
    if (checksMine(props.settings.role) && props.list.rows.length > 0) {
      return (
        <ReceiptList rows={props.list.rows} state={props.list.state} page="sanctn" staff={props.staff} history={props.history}
          settings={props.settings} dict={props.dict} duty={props.duty} simple
          onAssign={props.onListAssign} onOpen={props.onListOpen} onSelf={props.onListSelf} onRefresh={props.onListRefresh} goStaff={props.goStaff}
          onSeq={props.onSeq} seqBusy={props.seqBusy} />
      );
    }
    return <Idle {...props} />;
  }
  if (phase.kind === 'reading') return <Skeleton />;
  if (phase.kind === 'ready' && phase.info.draft) {
    return <DraftApprove cardId={phase.cardId} info={phase.info} run={props.draftRun} onApprove={() => props.onDraftApprove(phase.cardId)} />;
  }
  if (phase.kind === 'ready') return <Recommend {...props} cardId={phase.cardId} info={phase.info} />;
  if (phase.kind === 'running') return <Running steps={phase.steps} />;
  if (phase.kind === 'done') return <>{<Done result={phase.result} summary={phase.summary} viewers={phase.viewers} receipt={phase.receipt} />}{back}</>;
  return <>{<Stopped stop={phase.stop} canRetry={!!phase.info} onRetry={props.onRetry} staff={props.staff} fixId={props.fixId} />}{back}</>;
}

/** 본체가 받은 Enter 단축키를 추천 화면에 넘기는 창 이벤트 */
const ASSIGN_EVENT = 'gh-assign-hotkey';

/** 기안 문서 결재 진행 (공문 창마다) */
type DraftRun = { cardId: string; status: 'running' | 'done' | 'failed'; steps: StepInfo[]; message?: string };

/**
 * 기안 문서(우리 기관에서 기안해 결재를 받는 문서): 담당자를 추천하지 않고 [결재하기]만 (2026-12-10 사용자 지시).
 * 누르면(또는 F7) [문서처리] → 문서처리 창(처리구분 '결재') [확인] → 결재 확인까지. [결재올림]은 누르지 않는다.
 */
function DraftApprove(props: { cardId: string; info: DocInfo; run: DraftRun | null; onApprove: () => void }) {
  const { info } = props;
  const run = props.run && props.run.cardId === props.cardId ? props.run : null;
  const busy = run?.status === 'running';
  // 패널에 포커스가 있을 때의 F7 (공문 창이 앞에 있을 때는 본체 단축키가 받는다)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'F7') return;
      e.preventDefault();
      if (!busy && run?.status !== 'done') props.onApprove();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  });
  return (
    <section class="rec">
      <p class="doc-title" title="문서 제목">{info.title || '(제목을 읽지 못했어요)'}</p>
      <p class="doc-meta"><span>기안 문서</span>{info.attachments.length > 0 && <span>첨부 {info.attachments.length}개</span>}</p>
      <div class="card main">
        <div class="label">결재할 기안 문서예요</div>
        <p class="small">배부할 공문이 아니라서 담당자를 추천하지 않아요. 내용을 확인한 뒤 결재해 주세요.</p>
        {busy && (
          <ol class="steps">
            {run!.steps.map((s) => (
              <li key={s.index} class={`st-${s.state}`}>
                <span class="mk" aria-hidden="true">{s.state === 'running' ? '' : s.state === 'stopped' ? '✕' : s.state === 'skipped' ? '–' : '✓'}</span>
                {s.label}
              </li>
            ))}
            {run!.steps.length === 0 && <li class="st-running"><span class="mk" />준비하는 중</li>}
          </ol>
        )}
        {run?.status === 'done' && <p class="ok" role="status">✓ {run.message}</p>}
        {run?.status === 'failed' && <p class="warn" role="alert">{run.message}</p>}
        <div class="row">
          <button class="primary" disabled={busy || run?.status === 'done'} onClick={props.onApprove}>
            {busy ? '결재하는 중…' : <>결재하기 <kbd>F7</kbd></>}
          </button>
        </div>
        <p class="muted small">
          누르면(또는 문서 창에서 F7) [문서처리] → 문서처리 창의 [확인] → 결재 확인까지 눌러요.
          처리구분이 '결재'가 아니거나 의견을 적었으면 멈춰요. [결재올림]은 누르지 않아요.
        </p>
      </div>
    </section>
  );
}

function Idle(props: { staff: Staff[]; history: HistoryRecord[]; settings: Settings; goStaff: () => void; goSettings: () => void }) {
  const { staff, settings } = props;
  const role = settings.role || 'vp';
  const me = findMe(staff, settings.me);
  const learned = props.history.filter((h) => h.src === 'register').length;
  const needMe = (role === 'head' || checksMine(role)) && !me;
  const needVp = role === 'clerk' && settings.orgKind === 'school' && staff.length > 0 && !staff.some(isVp);
  const todo = [
    staff.length === 0 && { text: '업무분장표를 불러와 담당자 명단을 만들어요.', act: '담당자 등록하기', go: props.goStaff },
    needMe && staff.length > 0 && { text: role === 'head' ? '명단에서 나를 골라 주세요. 우리 부서 선생님 중에서 추천해요.' : '명단에서 나를 골라 주세요. 내 업무가 맞는지 알려 드려요.', act: '나 고르기', go: props.goSettings },
    needVp && { text: '명단에 교감 선생님이 없어요. 교무 업무 공문을 교감에게 보내려면 직위를 "교감"으로 넣어 주세요.', act: '담당자 탭', go: props.goStaff },
    learned === 0 && staff.length > 0 && assigns(role) && { text: '문서등록대장(접수)을 불러오면 지난 배부 기록으로 바로 배워요. (선택)', act: '대장 불러오기', go: props.goSettings },
  ].filter((x): x is { text: string; act: string; go: () => void } => !!x);

  return (
    <section class="empty">
      <div class="empty-mark" aria-hidden="true">📄</div>
      <h2>{checksMine(role) ? '공문을 열면 내 업무인지 알려 드려요' : '공문을 열면 담당자를 추천해요'}</h2>
      <p>에듀파인에서 접수 공문 제목을 누르면 이 패널이 문서관리카드 옆에 나타나요.</p>
      {todo.length > 0 && (
        <div class="card todo">
          <div class="label">먼저 해 주세요</div>
          <ol class="plain">
            {todo.map((t) => <li>{t.text} <button class="link" onClick={t.go}>{t.act}</button></li>)}
          </ol>
        </div>
      )}
      {staff.length > 0 && (
        <p class="muted">
          {ROLE_AS[role]} 쓰는 중 · 담당자 {staff.length}명{me ? ` · 나: ${me.name}` : ''}
          {learned > 0 ? ` · 대장에서 배운 기록 ${learned}건` : ''}
        </p>
      )}
    </section>
  );
}

function Skeleton() {
  return (
    <section aria-busy="true" aria-label="공문 정보를 읽는 중이에요">
      <div class="sk sk-line w60" />
      <div class="card">
        <div class="sk sk-line w80" />
        <div class="sk sk-line w40" />
        <div class="sk-chips"><span class="sk sk-chip" /><span class="sk sk-chip" /><span class="sk sk-chip" /></div>
      </div>
      <div class="sk sk-btn" />
    </section>
  );
}

function Recommend(props: {
  cardId: string; info: DocInfo; staff: Staff[]; history: HistoryRecord[]; settings: Settings; dict: DeptDict | null; duty: DutyDict | null; body: Body | null;
  attach: AttachState | null; vgroups: VGroups;
  onAttachOpen: (cardId: string, names: string[]) => void;
  onAttachDecline: (cardId: string) => void;
  onAttachPick: (cardId: string, names: string[]) => void;
  onAssign: (cardId: string, people: LinePerson[], record: HistoryRecord, summary: string, viewers: string[], payload: ViewerPayload) => void;
  onSelf: (record: HistoryRecord, mode?: SelfMode, viewers?: ViewerPayload) => void;
  goStaff: () => void;
  fixId: (key: string) => void;
  goSettings: () => void;
}) {
  const { info, staff, history, settings, duty } = props;
  /** 교감·부장 결재대기 공문: 본인 접수 대신 '저장 후 편철'·'바로 편철' 버튼 */
  const canFile = fileRole(settings.role) && !info.receipt;

  const attach = props.attach && props.attach.cardId === props.cardId ? props.attach : null;
  const likely = useMemo(() => likelyListAttachments(info.attachments), [info]);
  const attachHits: AttachHit[] = useMemo(() => {
    const all = (attach?.files ?? []).filter((f) => f.ok).flatMap((f) => analyzeTables(f.name, f.tables, staff, settings.orgName || ''));
    const seen = new Set<string>();
    return all.filter((h) => (seen.has(h.key) ? false : (seen.add(h.key), true)));
  }, [attach, staff, settings.orgName]);

  // 추천·갈래·기본 담당자 (주무관 접수대기 목록과 같은 규칙)
  const sug = useMemo(
    () => suggestLine(info, staff, history, settings, props.dict, duty, attachHits),
    [info, staff, history, settings, props.dict, duty, attachHits],
  );
  const { role, me, rec, suggestSelf, selfReasons, clerkSchool, headOptional, vpStaff, top, toVp, defaultKey, choices } = sug;
  /** 교감: 이 공문만 '부장을 관리자로' (공문마다 처음엔 꺼짐) */
  const [headOn, setHeadOn] = useState(false);
  useEffect(() => { setHeadOn(false); }, [props.cardId]);
  const withHead = sug.withHead || (headOptional && headOn);
  const meKey = me ? staffKey(me) : '';
  // 부장: 학교 전체로 보면 다른 부서 업무가 뚜렷한가
  const recAll = useMemo(
    () => (role !== 'head' ? rec : recommend(info, staff, history, settings.confidentRatio, props.dict, attachHits, duty)),
    [role, staff, rec, info, history, settings.confidentRatio, props.dict, attachHits, duty],
  );
  const otherDept = role === 'head' && me && recAll.confidence === 'strong' && recAll.candidates[0]
    && recAll.candidates[0].staff.dept !== me.dept ? recAll.candidates[0].staff : null;
  const byKey = (k: string | null) => (k ? staff.find((s) => staffKey(s) === k) ?? null : null);
  const [handlerId, setHandlerId] = useState(defaultKey);   // staffKey
  const handler = byKey(handlerId);
  const defaultHead = withHead && handler ? headOf(handler, staff) : null;
  const [headChoice, setHeadChoice] = useState<string | null>(null); // null = 기본(명단의 부장), '' = 부장 없이
  const head = !withHead ? null : headChoice === null ? defaultHead : byKey(headChoice);
  const heads = staff.filter((s) => s.isHead && staffKey(s) !== handlerId);
  const handlerIsMe = !!handler && !!meKey && staffKey(handler) === meKey;
  const [selfDone, setSelfDone] = useState<string | null>(null);

  useEffect(() => { setHandlerId(defaultKey); setHeadChoice(null); setSelfDone(null); }, [props.cardId, defaultKey]);
  useEffect(() => { setHeadChoice(null); }, [handlerId]);

  // 사용자ID가 없으면 이름으로 찾는다. 명단에 동명이인이 있는 사람만 ID가 꼭 있어야 한다.
  const line = [head && head !== handler ? head : null, handler].filter((x): x is Staff => !!x);
  const noId = line.filter((s) => needsUserId(s, staff));
  const body = props.body && props.body.cardId === props.cardId ? props.body : null;
  const bodyReading = body?.state === 'reading';
  const canAssign = assigns(role) && !!handler && !handlerIsMe && noId.length === 0 && !bodyReading;

  // 공람 추천 (결재선에 들어가는 사람은 뺌)
  const lineSig = line.map(staffKey).join(',');
  const viewers = useMemo(
    () => recommendViewers(info, body?.state === 'ok' ? body.text : null, staff, new Set(lineSig ? lineSig.split(',') : []), attachHits),
    [info, body, staff, lineSig, attachHits],
  );
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const viewerSig = viewers.candidates.map((c) => c.key + (c.preselect ? '+' : '')).join(',');
  useEffect(() => { setPicked(new Set(viewers.candidates.filter((c) => c.preselect).map((c) => c.key))); }, [viewerSig]);
  // 공람그룹: 공문에 나온 학년 그룹은 처음부터 체크
  const groups = props.vgroups.groups;
  const [pickedGroups, setPickedGroups] = useState<Set<string>>(new Set());
  const groupSig = props.cardId + '|' + groups.map((g) => g.id).join(',') + '|' + viewers.grades.join(',') + (viewers.allGrades ? '*' : '');
  useEffect(() => { setPickedGroups(pickGroups(groups, viewers)); }, [groupSig]);
  const toggleGroup = (id: string) => { const n = new Set(pickedGroups); if (n.has(id)) n.delete(id); else n.add(id); setPickedGroups(n); };
  const toggleViewer = (k: string) => { const n = new Set(picked); if (n.has(k)) n.delete(k); else n.add(k); setPicked(n); };
  const viewerBox = (
    <ViewerBox rec={viewers} body={body} picked={picked} autoBody={settings.autoBody} onToggle={toggleViewer}
      vgroups={props.vgroups} pickedGroups={pickedGroups} onToggleGroup={toggleGroup} />
  );

  /** 패널에서 체크한 공람 → 공람지정 창에 넣을 것 */
  const viewerPayload = (): ViewerPayload => ({
    groups: groups.filter((g) => pickedGroups.has(g.id)).map((g) => ({ id: g.id, name: g.name })),
    people: viewers.candidates.filter((c) => picked.has(c.key)).map((c) => ({ userId: c.staff.userId || '', name: c.staff.name })),
  });

  const record = (handlerKey: string, corrected: boolean): HistoryRecord => ({
    words: rec.words, dept: info.origDept || '', handlerId: handlerKey, corrected, at: new Date().toISOString(),
  });

  const assign = () => {
    if (!handler || !canAssign) return;
    const people: LinePerson[] = line.map((s) => ({
      userId: s.userId, key: staffKey(s), expectedTitle: titleOf(s), role: s === handler ? 'Handler' : 'Manager',
    }));
    props.onAssign(props.cardId, people, record(staffKey(handler), !!defaultKey && defaultKey !== staffKey(handler)),
      line.map((s) => s.name).join(' → '),
      [...groups.filter((g) => pickedGroups.has(g.id)).map((g) => `[그룹] ${g.name}`),
        ...viewers.candidates.filter((c) => picked.has(c.key)).map((c) => c.staff.name)],
      viewerPayload());
  };

  /** 배부하지 않고 내가 처리 (교감: 직접 처리·공람, 주무관: 게시·종결, 부장: 내 업무) */
  const keepSelf = (key: string, label: string, mode?: SelfMode) => {
    props.onSelf(record(key, key === SELF ? !suggestSelf : defaultKey !== key), mode, viewerPayload());
    setSelfDone(label);
  };
  /** 저장 후 편철 · 바로 편철 (본인 접수로 기억하고 과제카드로) */
  // 설정에서 고른 방식(기본 바로 편철)을 앞에, 큰 버튼으로
  const fileButtons = (key: string, primary: boolean) => {
    const save = (main: boolean) => (
      <button class={main ? 'primary' : 'secondary'} disabled={!!selfDone} onClick={() => keepSelf(key, '본인 접수로', 'save')}
        title="과제카드를 추천해요. 고른 카드로 편철하면 💾 PC저장 창을 열어요">저장 후 편철</button>
    );
    const direct = (main: boolean) => (
      <button class={main ? 'primary' : 'secondary'} disabled={!!selfDone} onClick={() => keepSelf(key, '본인 접수로', 'direct')}
        title="바로 과제카드를 추천해요">바로 편철</button>
    );
    return settings.tkSave === 'save' ? <>{save(primary)}{direct(false)}</> : <>{direct(primary)}{save(false)}</>;
  };

  // 공문 창이 앞에 있을 때도 Enter로 지정하도록: 지금 [지정하기]를 누를 수 있는지 본체에 알린다 (본체가 Enter 단축키를 켜고 끔)
  useEffect(() => {
    send({ type: 'assign:ready', cardId: props.cardId, on: canAssign });
  }, [props.cardId, canAssign]);
  useEffect(() => () => send({ type: 'assign:ready', cardId: props.cardId, on: false }), [props.cardId]);
  useEffect(() => {
    const onHotkey = (e: Event) => { if ((e as CustomEvent).detail === props.cardId && canAssign) assign(); };
    window.addEventListener(ASSIGN_EVENT, onHotkey);
    return () => window.removeEventListener(ASSIGN_EVENT, onHotkey);
  });

  // 키보드: Enter 지정, 1~3 후보 선택
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement)?.tagName;
      // '직접 고르기'(SELECT)에서 사람을 고른 뒤 바로 Enter를 눌러도 지정되게 (닫힌 선택칸에서 Enter는 하는 일이 없다)
      if (e.key === 'Enter' && canAssign && tag !== 'INPUT' && tag !== 'TEXTAREA') { e.preventDefault(); assign(); return; }
      if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
      const n = Number(e.key);
      if (!checksMine(role) && n >= 1 && n <= choices.length) setHandlerId(choices[n - 1].key);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  });

  const chosen = rec.candidates.find((c) => c.key === handlerId);
  const selfLabel = role === 'clerk' ? '본인 접수 · 게시·종결할게요' : '본인 접수할게요';
  const selfTitle = role === 'clerk' ? '게시하고 종결할 공문 같아요'
    : role === 'head' ? '지난번에도 직접 처리한 공문 같아요'
    : '교감 선생님이 직접 처리하는 공문 같아요';
  const selfDesc = role === 'clerk' ? '교육청 밖 기관의 홍보·안내처럼 보통 배부하지 않고 게시하는 공문이에요.'
    : role === 'head' ? '비슷한 공문을 부서 선생님께 배부하지 않고 직접 처리하셨어요.'
    : '가정통신문 일괄 발송·연수 안내·인사처럼 보통 배부하지 않고 직접 처리하거나 공람하는 공문이에요.';

  return (
    <section class="rec">
      <p class="doc-title" title="공문 제목">{info.title || '(제목을 읽지 못했어요)'}</p>
      <p class="doc-meta">
        {info.origDept && <span>{info.origDept}</span>}
        {info.senderInst && <span>{info.senderInst}</span>}
        {info.attachments.length > 0 && <span>첨부 {info.attachments.length}개</span>}
      </p>
      {rec.dept && (
        <p class="dict-hit" title="교육청 부서 사전에서 찾은 원기안부서">
          {[rec.dept.dept.parent, rec.dept.dept.name, rec.dept.team?.name].filter(Boolean).join(' › ')}
        </p>
      )}

      {selfDone && (
        <div class="banner info" role="status">
          {selfDone} 기억해 둘게요. 비슷한 공문은 다음에도 그렇게 알려 드려요. 공문 창에서 마무리해 주세요.
        </div>
      )}

      {suggestSelf && !selfDone && (
        <div class="card self">
          <div class="label">{selfTitle}</div>
          <p class="small">{selfDesc}</p>
          {selfReasons.length > 0 && <Chips reasons={selfReasons} />}
          <div class="row">
            {canFile ? fileButtons(SELF, false) : <button class="secondary" onClick={() => keepSelf(SELF, '본인 접수로')}>{selfLabel} (배부 안 함)</button>}
            <span class="muted small">배부하려면 아래에서 담당자를 고르세요.</span>
          </div>
        </div>
      )}

      {!checksMine(role) && (
        <div class={`conf conf-${rec.confidence}`}>
          <span class="dot" aria-hidden="true" />{CONF_TEXT[rec.confidence]}
        </div>
      )}

      {staff.length === 0 ? (
        <div class="banner warn">
          담당자 명단이 비어 있어요. <button class="link" onClick={props.goStaff}>담당자 등록하기</button>
        </div>
      ) : checksMine(role) ? (
        <TeacherCheck rec={rec} me={me} meKey={meKey} goSettings={props.goSettings}
          done={!!selfDone} onReceive={() => keepSelf(meKey, '내 업무로')}
          // 팀장: 결재대기 공문은 '저장 후 편철'·'바로 편철'로 본인 접수 (결재는 사용자가 직접)
          file={canFile ? (primary) => fileButtons(meKey, primary) : undefined}>
          {viewerBox}
        </TeacherCheck>
      ) : (
        <>
          {role === 'head' && !me && (
            <div class="banner warn">명단에서 나를 고르면 우리 부서 선생님 중에서 추천해요. <button class="link" onClick={props.goSettings}>나 고르기</button></div>
          )}
          {otherDept && (
            <div class="banner warn">
              다른 부서({otherDept.dept}) {otherDept.name} 선생님 업무로 보여요. 우리 부서 일이 아니면 문서관리카드의 [재지정요청]으로 교감 선생님께 알려 주세요.
            </div>
          )}
          {clerkSchool && !vpStaff && top && !isAdminStaff(top.staff) && (
            <div class="banner warn">교무 업무로 보이는데 명단에 교감 선생님이 없어요. <button class="link" onClick={props.goStaff}>담당자 탭에서 교감 추가하기</button></div>
          )}

          <div class="card main">
            {handler ? (
              <>
                <div class="line">
                  {head && <><span class="person">{head.name} <small>{positionOf(head)}</small></span><span class="arrow">→</span></>}
                  <span class="person strong">{handler.name} <small>{positionOf(handler)}</small></span>
                  {handlerIsMe && <span class="tag">나</span>}
                </div>
                <div class="sub">{[handler.dept, firstDuty(handler)].filter(Boolean).join(' · ')}</div>
                {toVp && handler === vpStaff && (
                  <p class="small">교무 업무로 보여서 교감 선생님께 보내요.{top ? ` 실제 담당은 ${top.staff.name} 선생님(${top.staff.dept || '부서 없음'})으로 보여요.` : ''}</p>
                )}
                {chosen && <Chips reasons={chosen.reasons} />}
                {headOptional && (
                  <HeadToggle on={headOn} head={handler ? headOf(handler, staff) : null} self={handler} onChange={setHeadOn} />
                )}
                {withHead && (
                  <div class="head-pick">
                    <label>
                      결재 부장
                      <select value={headChoice ?? (defaultHead ? staffKey(defaultHead) : '')} onChange={(e) => setHeadChoice((e.target as HTMLSelectElement).value)}>
                        <option value="">부장 없이 (담당자만)</option>
                        {heads.map((h) => <option value={staffKey(h)}>{h.name} {positionOf(h)}{h.dept ? ` · ${h.dept}` : ''}</option>)}
                      </select>
                    </label>
                  </div>
                )}
              </>
            ) : (
              <p class="muted">추천할 담당자를 찾지 못했어요. 아래에서 직접 골라 주세요.</p>
            )}
          </div>

          {choices.length > 1 && (
            <div class="others">
              <span class="label">다른 후보</span>
              {choices.map((c, i) => (
                <CandidateChip c={c} n={i + 1} active={c.key === handlerId} onPick={() => setHandlerId(c.key)} />
              ))}
            </div>
          )}

          <label class="pick">
            직접 고르기
            <select value={handlerId} onChange={(e) => setHandlerId((e.target as HTMLSelectElement).value)}>
              <option value="">— 담당자 선택 —</option>
              {[...staff].sort((a, b) => a.name.localeCompare(b.name, 'ko')).map((s) => (
                <option value={staffKey(s)}>{s.name} {positionOf(s)}{s.dept ? ` · ${s.dept}` : ''}{needsUserId(s, staff) ? ' (동명이인 · ID 필요)' : ''}</option>
              ))}
            </select>
          </label>

          {likely.length > 0 && (
            <AttachBox likely={likely} attach={attach} hits={attachHits} orgNameSet={!!settings.orgName}
              onOpen={(names) => props.onAttachOpen(props.cardId, names)}
              onDecline={() => props.onAttachDecline(props.cardId)}
              onPick={(names) => props.onAttachPick(props.cardId, names)} />
          )}

          {viewerBox}

          <div class="hint">
            {!withHead && '담당자만 결재선에 넣어요. 지금 업무담당자(나)는 업무관리자로 바뀌어요. '}
            {settings.autoConfirm
              ? (props.info.receipt && settings.role === 'clerk' ? '결재경로설정 [확인]과 [접수]까지 자동으로 눌러요.' : !props.info.receipt && (settings.role === 'vp' || settings.role === 'head') ? '결재경로설정 [확인]과 [문서처리]까지 자동으로 눌러요.' : '결재경로설정 [확인]까지 자동으로 눌러요.')
              : '결재경로설정 [확인] 직전에 멈춰요. 확인 후 직접 눌러 주세요.'}
          </div>

          {noId.length > 0 && !handlerIsMe && (
            <div class="banner warn">
              명단에 {noId.map((s) => s.name).join(', ')}님과 이름이 같은 사람이 있어요. 누구인지 알 수 있게 에듀파인 사용자ID를 넣어 주세요.{' '}
              <button class="link" onClick={() => props.fixId(staffKey(noId[0]))}>담당자 탭에서 입력하기</button>
            </div>
          )}
          {handlerIsMe ? (
            canFile ? <div class="row">{fileButtons(meKey, true)}</div>
              : <button class="primary" disabled={!!selfDone} onClick={() => keepSelf(meKey, '본인 접수로')}>본인 접수할게요 (배부 안 함)</button>
          ) : (
            <div class="row">
              <button class="primary" disabled={!canAssign} onClick={assign}>
                {bodyReading ? '본문 확인 중…' : <>지정하기 <kbd>Enter</kbd></>}
              </button>
              {canFile ? fileButtons(SELF, false) : (
                <button class="secondary" disabled={!!selfDone} onClick={() => keepSelf(SELF, '본인 접수로')}
                  title="배부하지 않고 내가 처리해요. 공문 창에서 직접 마무리해 주세요.">
                  {role === 'clerk' ? '본인 접수 (게시·종결)' : '본인 접수'}
                </button>
              )}
            </div>
          )}
        </>
      )}
    </section>
  );
}

/** 교사: 받은 공문이 내 업무가 맞는지 */
function TeacherCheck(props: {
  rec: ReturnType<typeof recommend>; me: Staff | null; meKey: string; goSettings: () => void;
  /** 배부하지 않고 내 업무로 접수 (기록만 남김. 에듀파인 [접수]는 사용자가 직접 누름) */
  done: boolean; onReceive: () => void; children: ComponentChildren;
  /** 팀장: [내 업무로 접수] 대신 '저장 후 편철'·'바로 편철' 버튼 (primary = 내 업무가 유력) */
  file?: (primary: boolean) => ComponentChildren;
}) {
  const { rec, me, meKey } = props;
  const rank = rec.candidates.findIndex((c) => c.key === meKey);
  const top = rec.candidates[0] ?? null;
  const receive = me && (
    <div class="row">
      {props.file
        ? props.file(rank === 0)
        : <button class={rank === 0 ? 'primary' : 'secondary'} disabled={props.done} onClick={props.onReceive}>내 업무로 접수할게요</button>}
      <span class="muted small">비슷한 공문이 오면 내 업무로 알려 드려요.</span>
    </div>
  );
  return (
    <>
      {!me && (
        <div class="banner warn">명단에서 나를 고르면 내 업무가 맞는지 알려 드려요. <button class="link" onClick={props.goSettings}>나 고르기</button></div>
      )}
      {me && rank === 0 && (
        <div class="card main mine">
          <div class="line"><span class="big-check" aria-hidden="true">✓</span><span class="person strong">내 업무가 맞아요</span></div>
          <Chips reasons={rec.candidates[0].reasons} />
          {receive}
        </div>
      )}
      {me && rank !== 0 && (
        <div class="card main">
          {top ? (
            <>
              <p><b>{top.staff.name}</b> 선생님{top.staff.dept ? `(${top.staff.dept})` : ''} 업무로 보여요.</p>
              <Chips reasons={top.reasons} />
              {rank > 0 && <p class="small">내 업무일 수도 있어요 ({rank + 1}순위).</p>}
            </>
          ) : (
            <p class="muted">업무분장표에서 이 공문의 담당자를 찾지 못했어요.</p>
          )}
          <p class="muted small">내 업무가 아니면 문서관리카드의 [재지정요청]으로 배부한 분께 알려 주세요.</p>
          {receive}
        </div>
      )}
      {props.children}
    </>
  );
}

function CandidateChip({ c, n, active, onPick }: { c: Candidate; n: number; active: boolean; onPick: () => void }) {
  return (
    <button class={`cand ${active ? 'on' : ''}`} onClick={onPick} title={c.reasons.join(', ')}>
      <kbd>{n}</kbd> {c.staff.name}
    </button>
  );
}

function Chips({ reasons }: { reasons: string[] }) {
  if (reasons.length === 0) return null;
  return <div class="chips">{reasons.slice(0, 4).map((r) => <span class="chip">{r}</span>)}</div>;
}

function Running({ steps }: { steps: StepInfo[] }) {
  const total = steps[0]?.total ?? 0;
  const doneCount = steps.filter((s) => s.state === 'done' || s.state === 'skipped').length;
  const current = steps.find((s) => s.state === 'running');
  return (
    <section class="run" aria-live="polite">
      <h2>결재선을 지정하고 있어요</h2>
      <p class="muted">공문 창을 닫거나 누르지 말고 잠시 기다려 주세요.</p>
      <div class="bar" role="progressbar" aria-valuemin={0} aria-valuemax={total} aria-valuenow={doneCount}>
        <span style={{ width: total ? `${(doneCount / total) * 100}%` : '8%' }} />
      </div>
      <ol class="steps">
        {steps.map((s) => (
          <li class={`st-${s.state}`}>
            <span class="mk" aria-hidden="true">{s.state === 'running' ? '' : s.state === 'stopped' ? '✕' : s.state === 'skipped' ? '–' : '✓'}</span>
            {s.label}
          </li>
        ))}
        {!current && steps.length === 0 && <li class="st-running"><span class="mk" />준비하는 중</li>}
      </ol>
    </section>
  );
}

function Done({ result, summary, viewers, receipt }: { result: AssignDone; summary: string; viewers: string[]; receipt: boolean }) {
  return (
    <section class="done">
      <div class="big ok" aria-hidden="true">✓</div>
      <h2>{result.received ? (receipt ? '지정하고 접수까지 마쳤어요' : '지정하고 문서처리까지 마쳤어요') : result.applied ? '결재선을 지정했어요' : '[확인] 직전까지 마쳤어요'}</h2>
      {summary && <p class="line center">{summary}</p>}
      <p class="muted">
        {result.received
          ? (receipt ? '결재경로 [확인]과 [접수]를 눌렀어요. 담당자에게 공문이 넘어갔어요.' : '결재경로 [확인]과 [문서처리]를 눌렀어요. 다음 결재자에게 공문이 넘어갔어요.')
          : result.applied
          ? `문서관리카드에서 결재선을 확인한 뒤 ${receipt ? '[접수]를' : '[결재올림]을'} 직접 눌러 주세요.`
          : '결재경로설정 창에서 순서와 업무역할을 확인하고 [확인]을 직접 눌러 주세요.'}
      </p>
      {viewers.length > 0 && (
        <div class="card">
          <div class="label">고른 공람 ({viewers.length})</div>
          <p class="small">{viewers.join(', ')}</p>
          {result.viewers ? (
            <>
              <p class="muted small">✓ 공람지정 창에 넣고 [확인]까지 눌렀어요{result.viewers.added ? ` (새로 ${result.viewers.added}명)` : ''}.{result.received ? '' : ' 공람은 [문서처리]·[접수] 때 함께 저장돼요.'}</p>
              {result.viewers.notFound.length > 0 && <p class="small warn-text">찾지 못해 뺀 선생님: {result.viewers.notFound.join(', ')} — 문서관리카드 [공람] 탭에서 직접 넣어 주세요.</p>}
            </>
          ) : (
            <p class="muted small">공람을 지정하지 못했어요. 문서관리카드 [공람] 탭에서 직접 지정해 주세요.</p>
          )}
        </div>
      )}
      {result.alerts.length > 0 && (
        <div class="card">
          <div class="label">자동으로 처리한 알림</div>
          <ul class="plain">{result.alerts.map((a) => <li>{a}</li>)}</ul>
        </div>
      )}
      <p class="muted small">걸린 시간 {(result.ms / 1000).toFixed(1)}초</p>
    </section>
  );
}

function Stopped({ stop, canRetry, onRetry, staff, fixId }: {
  stop: AssignStopped; canRetry: boolean; onRetry: () => void; staff: Staff[]; fixId: (key: string) => void;
}) {
  // 동명이인이거나 에듀파인에서 못 찾은 사람: 담당자 탭에서 그 사람의 사용자ID를 넣게 이끈다
  const who = stop.personKey ? staff.find((s) => staffKey(s) === stop.personKey) ?? null : null;
  const askId = !!who && ['Ambiguous', 'NotFound', 'VerifyTimeout'].includes(stop.code);
  return (
    <section class="stopped" role="alert">
      <div class="big warn" aria-hidden="true">!</div>
      <h2>멈췄어요</h2>
      <p>{who ? stop.message.replace(/^\d+번째 사람/, `${who.name} 선생님`) : stop.message}</p>
      {stop.detail && <blockquote>{stop.detail}</blockquote>}
      {askId && who && (
        <div class="row">
          <button class="primary" onClick={() => fixId(staffKey(who))}>{who.name} 선생님 사용자ID 넣기</button>
        </div>
      )}
      <p class="muted">화면은 그대로 두었어요. 직접 마무리하거나 상태를 확인한 뒤 다시 시도해 주세요.</p>
      <p class="muted small">단계 {stop.step || '-'} · 사유 {stop.code}</p>
      <div class="row">
        {canRetry && <button class="secondary" onClick={onRetry}>다시 시도</button>}
        <button class="secondary" onClick={() => send({ type: 'panel:hide' })}>직접 할게요</button>
      </div>
    </section>
  );
}

// ── 첨부 명단 ─────────────────────────────────────────────

function AttachBox(props: {
  likely: AttachmentCandidate[]; attach: AttachState | null; hits: AttachHit[]; orgNameSet: boolean;
  onOpen: (names: string[]) => void; onDecline: () => void;
  /** 자동으로 못 읽은 첨부를 저장해 둔 파일에서 직접 고르기 */
  onPick: (names: string[]) => void;
}) {
  const readable = props.likely.filter((a) => a.readable);
  const [chosen, setChosen] = useState<Set<string>>(new Set(readable.map((a) => a.fileName)));
  const sig = props.likely.map((a) => a.fileName).join('|');
  useEffect(() => setChosen(new Set(readable.map((a) => a.fileName))), [sig]);
  const status = props.attach?.status ?? 'ask';

  return (
    <div class="card attach">
      <div class="label">명단이 들어 있을 것 같은 첨부</div>
      <ul class="vlist">
        {props.likely.map((a) => (
          <li>
            <label class="inline">
              <input type="checkbox" disabled={!a.readable || status !== 'ask'} checked={a.readable && chosen.has(a.fileName)}
                onChange={() => { const n = new Set(chosen); if (n.has(a.fileName)) n.delete(a.fileName); else n.add(a.fileName); setChosen(n); }} />
              <span class={a.readable ? '' : 'muted'}>{a.fileName}</span>
            </label>
            {a.readable
              ? <span class="chips inline-chips">{a.matched.map((w) => <span class="chip">{w}</span>)}</span>
              : <span class="muted small">(.{a.ext || '?'} 형식은 열 수 없어요)</span>}
          </li>
        ))}
      </ul>

      {status === 'ask' && readable.length > 0 && (
        <>
          <p class="small">이 첨부를 열어서 명단에 있는 선생님을 찾아볼까요? 내용은 추천에만 쓰고 저장하지 않아요.</p>
          <div class="row">
            <button class="secondary" disabled={chosen.size === 0} onClick={() => props.onOpen([...chosen])}>열어서 확인</button>
            <button class="link" onClick={props.onDecline}>열지 않기</button>
          </div>
        </>
      )}
      {status === 'opening' && <p class="muted small" role="status">공문 창에서 첨부를 체크하고 [파일읽기]로 여는 중이에요. 열린 파일을 찾아 명단을 읽어요…</p>}
      {status === 'declined' && <p class="muted small">첨부는 열지 않았어요.</p>}
      {status === 'done' && (
        <div class="small">
          {(props.attach?.files ?? []).map((f) => (
            <p class={f.ok ? '' : 'err'}>{f.name}: {f.ok ? '읽었어요' : f.problem}</p>
          ))}
          {(props.attach?.files ?? []).some((f) => f.pick) && (
            <div class="row">
              <button class="secondary sm" onClick={() => props.onPick((props.attach?.files ?? []).filter((f) => f.pick).map((f) => f.name))}>
                저장해 둔 파일 고르기
              </button>
              <span class="muted small">첨부를 PC에 저장해 두셨다면 직접 골라 읽을 수 있어요.</span>
            </div>
          )}
          {props.hits.length > 0
            ? <p>명단에서 {props.hits.length}명을 찾았어요: {props.hits.map((h) => h.staff.name + (h.selected ? '(선정)' : '')).join(', ')}
                {props.hits.length === 1 ? ' → 담당자로 추천했어요.' : ' → 담당자 후보와 공람에 반영했어요.'}</p>
            : (props.attach?.files ?? []).some((f) => f.ok) && <p class="muted">명단에서 우리 담당자를 찾지 못했어요.</p>}
          {props.hits.some((h) => h.orgUnverified) && !props.orgNameSet &&
            <p class="muted">여러 학교가 섞인 명단이에요. 설정에 우리 학교 이름을 넣으면 우리 학교 줄만 골라요.</p>}
        </div>
      )}
    </div>
  );
}

// ── 공람 추천 ─────────────────────────────────────────────

function ViewerBox(props: {
  rec: ReturnType<typeof recommendViewers>; body: Body | null; picked: Set<string>; autoBody: boolean;
  onToggle: (key: string) => void;
  vgroups: VGroups; pickedGroups: Set<string>; onToggleGroup: (id: string) => void;
}) {
  const { rec, body, vgroups } = props;
  const status = !props.autoBody ? '제목·첨부만 봤어요'
    : !body || body.state === 'reading' ? '본문 확인 중…'
    : body.state === 'failed' ? (body.message || '본문을 읽지 못해 제목·첨부만 봤어요.')
    : '제목·첨부·본문을 봤어요';
  const gradeText = rec.allGrades ? '전 학년' : rec.grades.map((g) => g + '학년').join(', ');
  return (
    <div class="card viewers">
      <div class="row between">
        <span class="label">공람 추천{gradeText ? ' · ' + gradeText : ''}</span>
        <span class={'small ' + (body?.state === 'failed' ? 'err' : 'muted')}>{status}</span>
      </div>
      {vgroups.state === 'ok' && vgroups.groups.length > 0 ? (
        <>
          <div class="label small">공람그룹</div>
          <ul class="vlist">
            {vgroups.groups.map((g) => (
              <li>
                <label class="inline">
                  <input type="checkbox" checked={props.pickedGroups.has(g.id)} onChange={() => props.onToggleGroup(g.id)} />
                  <span>{g.name}</span>
                </label>
                {props.pickedGroups.has(g.id) && groupGrade(g.name) !== null && (
                  <span class="chips inline-chips"><span class="chip">{groupGrade(g.name)}학년 공문</span></span>
                )}
              </li>
            ))}
          </ul>
        </>
      ) : vgroups.state === 'reading' ? (
        <p class="muted small">공람그룹 목록을 읽는 중이에요…</p>
      ) : vgroups.state === 'failed' ? (
        <p class="muted small">공람그룹 목록을 읽지 못했어요. 다음 공문을 열 때 다시 읽어요.</p>
      ) : null}
      {(vgroups.state === 'ok' && vgroups.groups.length > 0) && rec.candidates.length > 0 && <div class="label small">선생님</div>}
      {rec.candidates.length === 0 ? (
        <p class="muted small">공람할 학년이나 명단을 찾지 못했어요.</p>
      ) : (
        <ul class="vlist">
          {rec.candidates.map((c) => (
            <li>
              <label class="inline">
                <input type="checkbox" checked={props.picked.has(c.key)} onChange={() => props.onToggle(c.key)} />
                <span>{c.staff.name}</span>
              </label>
              <span class="chips inline-chips">{c.reasons.map((r) => <span class="chip">{r}</span>)}</span>
            </li>
          ))}
        </ul>
      )}
      {rec.allGrades && <p class="muted small">전 학년 대상이라 학년 선생님은 체크하지 않았어요. 필요하면 골라 주세요.</p>}
      <p class="muted small">체크한 그룹·선생님은 [지정하기]·본인 접수 때 공람지정 창에 넣고 [확인]까지 눌러요.</p>
    </div>
  );
}

// ── 설정 화면 ─────────────────────────────────────────────

/** 처음 실행: 역할 고르기 */
function Setup(props: { settings: Settings; onSave: (s: Settings) => void }) {
  const [role, setRole] = useState<Role | ''>(props.settings.role);
  const [office, setOffice] = useState(props.settings.orgKind === 'office');
  const roles = ROLES;
  return (
    <section class="setup">
      <h2>어떤 역할로 쓰시나요?</h2>
      <p class="muted small">역할에 맞게 추천과 화면이 달라져요. 설정에서 언제든 바꿀 수 있어요.</p>
      <div class="role-grid" role="radiogroup" aria-label="역할">
        {roles.map((r) => (
          <button class={`role-card ${role === r ? 'on' : ''}`} role="radio" aria-checked={role === r} onClick={() => setRole(r)}>
            <b>{ROLE_LABEL[r]}</b>
            <span>{ROLE_DESC[r]}</span>
          </button>
        ))}
      </div>
      {role === 'clerk' && (
        <fieldset class="kind">
          <legend>어디에서 공문을 나누시나요?</legend>
          <label class="inline"><input type="radio" name="where" checked={!office} onChange={() => setOffice(false)} /> 학교 행정실</label>
          <label class="inline"><input type="radio" name="where" checked={office} onChange={() => setOffice(true)} /> 교육청·교육지원청 부서</label>
          <small class="muted">
            {office
              ? '부서 업무분장표로 담당자를 추천하고, 팀장 → 담당자 순으로 결재선을 넣어요.'
              : '행정실 업무는 행정실 담당에게 바로, 교무 업무는 교감 선생님께 보내도록 추천하고, 홍보물은 게시·종결을 권해요.'}
          </small>
        </fieldset>
      )}
      <div class="row">
        <button class="primary" disabled={!role} onClick={() => role && props.onSave({
          // 장학사·팀장은 교육지원청 부서 업무분장표로 배운다
          ...props.settings, role, orgKind: (role === 'clerk' && office) || officeRole(role) ? 'office' : 'school',
        })}>시작하기</button>
      </div>
    </section>
  );
}

function SettingsView(props: {
  settings: Settings; history: HistoryRecord[]; staff: Staff[];
  register: { fileName: string; text: string | null; problem: string | null; seq: number } | null;
  onSave: (s: Settings) => void; onClearHistory: () => void;
  onRegisterOpen: () => void; onRegisterDone: (records: HistoryRecord[] | null) => void;
  goSetup: () => void; goStaff: () => void;
  update: UpdateInfo | null; version: string; onUpdateCheck: () => void; onUpdateInstall: () => void;
  cert: { saved: boolean; paused: boolean; available: boolean }; onCertSave: (password: string) => void; onCertClear: () => void;
  lists: ListsState | null; onListsRefresh: () => void;
}) {
  const [s, setS] = useState(props.settings);
  useEffect(() => setS(props.settings), [props.settings]);
  const dirty = JSON.stringify(s) !== JSON.stringify(props.settings);
  const historyCount = props.history.length;
  const fromRegister = props.history.filter((h) => h.src === 'register').length;
  const role = s.role || 'vp';
  const sorted = [...props.staff].sort((a, b) => a.name.localeCompare(b.name, 'ko'));
  return (
    <section class="settings">
      <h2>설정</h2>
      <fieldset class="kind">
        <legend>내 역할</legend>
        {ROLES.map((r) => (
          <label class="inline"><input type="radio" name="role" checked={s.role === r} onChange={() => setS({
            ...s, role: r,
            // 장학사·팀장으로 바꾸면 업무분장표도 교육지원청 부서로 (아래에서 다시 바꿀 수 있음)
            orgKind: officeRole(r) && !officeRole(s.role) ? 'office' : s.orgKind,
          })} /> {ROLE_LABEL[r]}</label>
        ))}
        <small class="muted">{ROLE_DESC[role]}</small>
      </fieldset>
      <label class="field">
        명단에서 나
        <select value={s.me} onChange={(e) => setS({ ...s, me: (e.target as HTMLSelectElement).value })}>
          <option value="">— 고르지 않음 —</option>
          {sorted.map((p) => <option value={staffKey(p)}>{p.name} {positionOf(p)}{p.dept ? ` · ${p.dept}` : ''}</option>)}
        </select>
        <small class="muted" style={{ display: 'block' }}>
          {props.staff.length === 0
            ? <>명단이 비어 있어요. <button class="link" onClick={props.goStaff}>담당자 등록하기</button></>
            : role === 'head' ? '우리 부서 선생님 중에서 추천해요.' : checksMine(role) ? '공문이 내 업무가 맞는지 알려 드려요.' : '교감은 추천 후보에서 나를 빼요.'}
        </small>
      </label>
      <label class="field">
        우리 학교·부서 이름
        <input type="text" style={{ maxWidth: '220px' }} placeholder="예: 서울북부초" value={s.orgName}
          onInput={(e) => setS({ ...s, orgName: (e.target as HTMLInputElement).value })} />
        <small class="muted" style={{ display: 'block' }}>여러 학교가 섞인 첨부 명단에서 우리 학교 줄만 고를 때 써요.</small>
      </label>
      <fieldset class="kind">
        <legend>학습할 업무분장표</legend>
        <label class="inline"><input type="radio" name="kind" checked={s.orgKind === 'school'} onChange={() => setS({ ...s, orgKind: 'school' })} /> 학교 업무분장표</label>
        <label class="inline"><input type="radio" name="kind" checked={s.orgKind === 'office'} onChange={() => setS({ ...s, orgKind: 'office' })} /> 교육청·교육지원청 부서 업무분장표</label>
        <small class="muted">담당자는 여기서 고른 업무분장표로만 배워요. 교육청 부서 사전은 원기안부서의 업무 분야를 알아보는 데만 써요.</small>
      </fieldset>
      <label class="toggle">
        <input type="checkbox" checked={s.autoConfirm} onChange={(e) => setS({ ...s, autoConfirm: (e.target as HTMLInputElement).checked })} />
        <span>
          결재경로설정 [확인]도 자동으로 누르기
          <small>켜면 [확인]까지 누르고, 주무관은 접수대기 공문의 [접수]까지, 교감·부장은 결재대기 공문의 [문서처리]까지 눌러요. 끄면 [확인] 직전에 멈추고 직접 확인해요. [결재올림]·[담당확인요청]은 어떤 경우에도 누르지 않아요.</small>
        </span>
      </label>
      <label class="field">
        '유력' 판단 기준 (1순위 점수가 2순위의 몇 배 이상)
        <input type="number" min={1.1} max={5} step={0.1} value={s.confidentRatio}
          onInput={(e) => setS({ ...s, confidentRatio: Number((e.target as HTMLInputElement).value) || 1.6 })} />
      </label>
      <label class="field">
        배부 기록 보존 기간 (일)
        <input type="number" min={30} max={1825} step={1} value={s.historyDays}
          onInput={(e) => setS({ ...s, historyDays: Math.round(Number((e.target as HTMLInputElement).value)) || 365 })} />
      </label>
      {s.role !== 'clerk' && (
        <fieldset class="kind">
          <legend>본인 접수할 때</legend>
          {/* 기본은 바로 편철 (2026-12-10 사용자 지시) */}
          <label class="inline"><input type="radio" name="tkSave" checked={s.tkSave !== 'save'} onChange={() => setS({ ...s, tkSave: 'direct' })} /> 바로 편철 (기본)</label>
          <label class="inline"><input type="radio" name="tkSave" checked={s.tkSave === 'save'} onChange={() => setS({ ...s, tkSave: 'save' })} /> 저장 후 편철</label>
          <small class="muted">{s.tkSave !== 'save'
            ? '공문이 열리면 바로 과제카드를 추천해요. 과제카드를 누르면 바로 편철해요.'
            : '과제카드를 추천해요. 고른 카드로 편철하면 💾 PC저장 창을 열어 드려요. 저장을 마치면(또는 [이번엔 저장 없음]) 공개 여부를 보여 드려요.'}</small>
        </fieldset>
      )}
      {s.role !== 'clerk' && (
        <label class="toggle">
          <input type="checkbox" checked={!!s.autoFinish} onChange={(e) => setS({ ...s, autoFinish: (e.target as HTMLInputElement).checked })} />
          <span>
            접수한 공개·비공개 설정으로 바로 접수
            <small>켜면 편철한 뒤 대국민공개 여부를 묻지 않고, 문서관리카드에 들어 있는 공개·비공개(호수) 그대로 [문서처리]와 문서처리 창의 [확인]까지 눌러요. 의견이 적혀 있거나 처리구분·공개 여부가 다르면 멈춰요.</small>
          </span>
        </label>
      )}
      <label class="toggle">
        <input type="checkbox" checked={s.autoUpdate} onChange={(e) => setS({ ...s, autoUpdate: (e.target as HTMLInputElement).checked })} />
        <span>
          새 버전이 나오면 자동으로 업데이트하기
          <small>켜면 새 버전을 받아 두었다가, 공문 창과 이 화면이 닫혀 있을 때 설치하고 다시 켜요. 끄면 새 버전이 나왔다고 알려 드리기만 해요.</small>
        </span>
      </label>
      <div class="row">
        <button class="primary" disabled={!dirty} onClick={() => props.onSave(s)}>저장</button>
      </div>
      <hr />
      <ListsBox lists={props.lists} onRefresh={props.onListsRefresh} />
      <hr />
      {props.cert.available && <CertBox cert={props.cert} onSave={props.onCertSave} onClear={props.onCertClear} />}
      {props.cert.available && <hr />}
      <UpdateBox info={props.update} version={props.version} onCheck={props.onUpdateCheck} onInstall={props.onUpdateInstall} />
      <hr />
      <RegisterImport staff={props.staff} me={findMe(props.staff, props.settings.me)} role={props.settings.role || 'vp'}
        register={props.register} learned={fromRegister}
        onOpen={props.onRegisterOpen} onDone={props.onRegisterDone} />
      <hr />
      <p class="muted">
        배부 기록 {historyCount}건{fromRegister ? ` (문서등록대장에서 ${fromRegister}건)` : ''} · 제목 낱말·원기안부서·담당자만 이 PC에 암호화해 저장해요. 공문 제목 원문과 본문은 저장하지 않아요.
      </p>
      <button class="secondary danger" disabled={historyCount === 0}
        onClick={() => { if (confirm('배부 기록을 모두 지울까요? 추천 학습 내용도 사라져요.')) props.onClearHistory(); }}>
        배부 기록 모두 지우기
      </button>
    </section>
  );
}

/**
 * 과제카드·공람그룹 목록 (2026-12-11): 한 번 읽은 목록은 저장해 두고 재실행해도 그대로 쓴다.
 * [새로 불러오기]를 누르면 다음 업무 때(과제카드 추천·결재대기 공문 열기) 창에서 새로 읽는다.
 */
function ListsBox(props: { lists: ListsState | null; onRefresh: () => void }) {
  const l = props.lists;
  const when = (at: string) => {
    if (!at) return '';
    const d = new Date(at);
    return isNaN(d.getTime()) ? '' : `${d.getMonth() + 1}월 ${d.getDate()}일`;
  };
  const line = (label: string, x: { at: string; count: number; stale: boolean } | undefined, first: string) => (
    <li>
      <b>{label}</b>{' '}
      {!x || x.count === 0
        ? <span class="muted">아직 불러오지 않았어요 — {first}</span>
        : <span class="muted">{x.count}개 · {when(x.at)} 불러옴{x.stale ? ' · 다음 업무 때 새로 불러와요' : ''}</span>}
    </li>
  );
  const pending = !!l && l.tk.stale && l.vg.stale;
  return (
    <div class="lists-box">
      <div class="label">과제카드·공람그룹 목록</div>
      <ul class="plain small">
        {line('과제카드', l?.tk, '처음 본인 접수할 때 과제카드 창을 열어 읽어요.')}
        {line('공람그룹', l?.vg, '처음 결재대기 공문을 열 때 공람지정 창을 잠깐 열어 읽어요.')}
      </ul>
      <p class="muted small">한 번 불러온 목록은 저장해 두고 프로그램을 다시 켜도 그대로 써요. 과제카드나 공람그룹을 새로 만들었거나 바꿨으면 아래 버튼을 눌러 주세요.</p>
      <button class="secondary" disabled={pending} onClick={props.onRefresh}>
        {pending ? '다음 업무 때 새로 불러와요' : '목록 새로 불러오기'}
      </button>
    </div>
  );
}

/** 인증서 암호: 공문을 열 때 묻는 창에 자동으로 넣는다. 저장한 암호는 화면으로 다시 받지 않는다 */
function CertBox(props: { cert: { saved: boolean; paused: boolean }; onSave: (pw: string) => void; onClear: () => void }) {
  const [pw, setPw] = useState('');
  const [show, setShow] = useState(false);
  const status = !props.cert.saved ? '저장된 암호가 없어요. 공문을 열 때 암호 창이 뜨면 직접 넣어요.'
    : props.cert.paused ? '지난번에 넣은 암호로 창이 닫히지 않아 자동 입력을 멈췄어요. 암호를 다시 저장해 주세요.'
    : '저장돼 있어요. 공문을 열 때 인증서 암호 창이 뜨면 넣고 [확인]까지 눌러요.';
  return (
    <div>
      <p><b>인증서 암호 자동 입력</b></p>
      <p class={props.cert.paused ? 'warn small' : 'muted small'}>{status}</p>
      <div class="row">
        <input type={show ? 'text' : 'password'} autocomplete="off" style={{ maxWidth: '200px' }} placeholder="개인 인증서 암호"
          value={pw} onInput={(e) => setPw((e.target as HTMLInputElement).value)} />
        <button class="link small" onClick={() => setShow(!show)}>{show ? '숨기기' : '보기'}</button>
      </div>
      <div class="row">
        <button class="primary" disabled={!pw} onClick={() => { props.onSave(pw); setPw(''); setShow(false); }}>암호 저장</button>
        <button class="secondary" disabled={!props.cert.saved} onClick={() => { if (confirm('저장한 인증서 암호를 지울까요?')) props.onClear(); }}>지우기</button>
      </div>
      <small class="muted">이 Windows 계정에서만 풀리게 암호화해 이 PC에만 저장해요. 인증서가 하나만 있을 때만 넣고, 한 번이라도 창이 안 닫히면(틀린 암호) 다시 넣지 않아요. 결재·서명 때 뜨는 인증서 창에는 넣지 않아요.</small>
    </div>
  );
}

function UpdateBox(props: { info: UpdateInfo | null; version: string; onCheck: () => void; onInstall: () => void }) {
  const u = props.info;
  const st = u?.state ?? 'idle';
  const latest = u?.latest ? `v${u.latest}` : '새 버전';
  const text =
    st === 'checking' ? '새 버전이 있는지 확인하고 있어요…'
    : st === 'latest' ? (u?.message || '지금 최신 버전이에요.')
    : st === 'available' ? `${latest}이 나왔어요.`
    : st === 'downloading' ? `${latest}을 받고 있어요…`
    : st === 'ready' ? `${latest}을 받아 두었어요. 설치하면 프로그램이 잠깐 꺼졌다가 다시 켜져요.`
    : st === 'installing' ? `${latest}을 설치하고 있어요. 잠시 뒤 다시 켜져요.`
    : st === 'failed' ? (u?.message || '업데이트를 확인하지 못했어요.')
    : '';
  const busy = st === 'checking' || st === 'downloading' || st === 'installing';
  return (
    <div>
      <p><b>업데이트</b> · 지금 버전 v{u?.current || props.version || '-'}</p>
      {text && <p class="muted">{text}</p>}
      <div class="row">
        <button class="secondary" disabled={busy} onClick={props.onCheck}>지금 확인</button>
        {(st === 'available' || st === 'ready') && <button class="primary" onClick={props.onInstall}>업데이트 설치</button>}
      </div>
    </div>
  );
}

// ── 도우미 ───────────────────────────────────────────────

/** 공백 차이는 무시하고 제목이 같은가 */
function sameTitle(a: string, b: string): boolean {
  const n = (x: string) => (x || '').split(/\s+/).filter(Boolean).join(' ');
  return n(a).length > 0 && n(a) === n(b);
}

/** 결재경로설정 라디오 title과 맞춰 볼 '이름(직위)' */
function firstDuty(s: Staff): string {
  return (s.duties || '').split(/[,，、]/)[0]?.trim() ?? '';
}
