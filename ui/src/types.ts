// 본체(C#)와 주고받는 데이터. 필드 이름은 C# 쪽 Bridge 모델과 같아야 한다.

/** 교직원 한 명 (업무분장표 한 줄) */
export interface Staff {
  /** 에듀파인 사용자ID (업무분장표에는 대개 없어서 비어 있을 수 있음, 지정 전에 입력) */
  userId: string;
  name: string;
  /** 직위 (예: 교사, 교감). 결재경로설정 라디오 title '이름(직위)' 확인에 쓴다 */
  position: string;
  /** 부서 (예: 생활교육부) */
  dept: string;
  /** 업무 키워드, 쉼표로 구분 (예: 학교폭력, 생활지도, 성교육) */
  duties: string;
  /** 부장이면 참 */
  isHead: boolean;
  /** 이 사람의 부장 사용자ID (없으면 빈칸) */
  headId: string;
}

/** 문서관리카드에서 읽은 정보 (메모리에서만 씀) */
export interface DocInfo {
  /** 접수대기(접수 전) 공문. 주무관만 받는다. 지정 뒤 에듀파인 [접수]는 사용자가 직접 누름 */
  receipt?: boolean;
  /** 기안 문서 (결재선에 '기안' 줄, '접수' 줄 없음): 배부할 공문이 아니라 결재할 문서 → 추천 대신 [결재하기] */
  draft?: boolean;
  title: string;
  origDept: string;
  senderInst: string;
  attachments: string[];
  apprLines: string[];
  missing: string[];
  readMs: number;
}

/** 배부 기록 한 건 (제목 낱말만, 제목 원문은 저장 안 함) */
export interface HistoryRecord {
  words: string[];
  dept: string;
  handlerId: string;
  /** 추천 1순위를 고쳐서 배부했으면 참 (강한 학습) */
  corrected: boolean;
  at: string;
  /** 'register' = 문서등록대장에서 불러온 기록 (없으면 이 프로그램으로 배부한 기록) */
  src?: string;
}

/**
 * 사용자 역할.
 *  vp     교감: 학교 전체 공문을 배부 (부장 → 담당자)
 *  head   부장: 실무를 많이 하고, 우리 부서 안에서만 조금 배부
 *  teacher 교사: 실무 담당. 배부하지 않고, 내 업무가 맞는지 확인
 *  clerk  주무관: 접수 공문을 처음 나누는 사람 (학교 행정실 또는 교육청 부서 서무)
 *  officer 장학사: 교육지원청 실무 담당. 교사처럼 배부하지 않고, 내 업무가 맞는지 확인하고 접수
 *  lead   팀장: 교감과 교사 사이. 결재하거나 본인이 접수(저장 후 편철·바로 편철). 배부하지 않음
 */
export type Role = 'vp' | 'head' | 'teacher' | 'clerk' | 'officer' | 'lead';

export interface Settings {
  /** 결재경로설정 [확인]까지 자동으로 누름. 끄면 [확인] 직전에 멈추고 사람이 누른다 */
  autoConfirm: boolean;
  /** 이 점수 차이(배) 이상이면 '유력' */
  confidentRatio: number;
  /** 배부 기록 보존 일수 */
  historyDays: number;
  /** 학습할 업무분장표 종류: 학교 / 교육청·교육지원청 부서 */
  orgKind: OrgKind;
  /** 공문을 열 때마다 [본문복사]로 본문을 읽어 공람 추천에 씀 */
  autoBody: boolean;
  /** 새 버전을 자동으로 받아 쉬고 있을 때 설치 (끄면 알려 주기만) */
  autoUpdate: boolean;
  /** 본인 접수할 때: save = 과제카드를 편철한 뒤 💾 PC저장, direct = 과제카드만 (저장 없이) */
  tkSave: 'save' | 'direct';
  /** 본인 접수 편철 뒤 공개 여부를 묻지 않고 그대로 [문서처리]·[확인]까지 */
  autoFinish: boolean;
  /** 우리 학교·부서 이름 (여러 학교가 섞인 첨부 명단에서 우리 학교 줄만 고름) */
  orgName: string;
  /** 사용자 역할. 빈칸이면 아직 고르지 않음 → 처음 설정 화면을 보여 준다 */
  role: Role | '';
  /** 명단에서 '나' (staffKey). 부장·교사 역할에서 내 부서·내 업무를 알 때 씀 */
  me: string;
}

export type UpdateState = 'idle' | 'checking' | 'latest' | 'available' | 'downloading' | 'ready' | 'installing' | 'failed';

export type BodyState = 'reading' | 'ok' | 'failed';

export type OrgKind = 'school' | 'office';

/** 교육청 부서 사전 (data/dept-dictionary.json) */
export interface DeptTeam { name: string; duties: string[] }
export interface DeptEntry { name: string; parent: string; keywords: string[]; teams: DeptTeam[] }
export interface DeptDict { version: string; departments: DeptEntry[] }

/**
 * 학교 업무 분야 사전 (data/duty-dictionary.json). 이름은 들어 있지 않다.
 *  areas  업무 분야: match(업무분장표 글에 이 말이 있으면 그 분야 담당) · words(공문 제목에 나오면 그 분야일 가능성, 가중치)
 *  routes 갈래 판단(나이브 베이즈 낱말 가중치): vp = 교감이 직접 처리·공람, post = 주무관이 게시하고 종결
 */
export interface DutyArea { id: string; name: string; match: string[]; words: Record<string, number> }
export interface DutyRoute { prior: number; threshold: number; words: Record<string, number>; senders: Record<SenderKind, number> }
export type SenderKind = 'office' | 'school' | 'external';
export interface DutyDict { version: string; areas: DutyArea[]; routes: { vp: DutyRoute; post: DutyRoute } }

/** 업무분장표에서 읽은 한 사람 (사용자ID는 대개 비어 있음) */
export interface ImportedStaff { name: string; position: string; dept: string; duties: string; isHead: boolean; userId: string }

export type StepState = 'running' | 'done' | 'skipped' | 'stopped';

export interface StepInfo {
  index: number;
  total: number;
  label: string;
  state: StepState;
}

export interface AssignDone {
  applied: boolean;
  stoppedBeforeConfirm: boolean;
  alerts: string[];
  ms: number;
  /** 주무관: 결재경로 [확인] 뒤 [접수]까지 눌렀는가 */
  received?: boolean;
  /** 공람 지정 결과 (공람을 고르지 않았으면 없음) */
  viewers?: ViewerDone | null;
}

/** 공람으로 넣을 것: 공람지정 창의 그룹(체크박스 ID·이름)과 사람(사용자ID·이름) */
export interface ViewerPayload {
  groups: { id: string; name: string }[];
  people: { userId: string; name: string }[];
}

/** 공람 지정 결과: 공람자 표에 새로 들어간 사람 수, 찾지 못해 빠진 사람 */
export interface ViewerDone { added: number; notFound: string[] }

export interface AssignStopped {
  message: string;
  step: string;
  code: string;
  detail: string | null;
  /** 이 사람 때문에 멈춤 (staffKey). 동명이인·못 찾음이면 담당자 탭에서 ID를 넣게 안내 */
  personKey?: string | null;
}

export interface LinePerson {
  /** 비어 있으면 본체가 명단의 이름으로 찾는다 */
  userId: string;
  /** 명단에서 이 사람 (staffKey) */
  key: string;
  expectedTitle: string;
  role: 'Manager' | 'Handler';
}

/** 크롬 목록 화면: receipt = 접수대기(주무관), sanctn = 결재대기(교감) */
export type ListPage = 'receipt' | 'sanctn';

/** 크롬 목록 한 줄 (주무관: 접수대기, 교감: 결재대기). 메모리에서만 씀 */
export interface WebRow {
  /** 문서번호 + 제목 */
  key: string;
  title: string;
  docNo: string;
  /** 접수대기: '기안부서'(보낸 기관) / 결재대기: '기안(발송)부서'(기관 부서) */
  dept: string;
  drafter: string;
  received: string;
  /** 문서종류 (결재대기: 수신) */
  kind?: string;
  /** 크롬 목록에서 줄 맨 앞 선택 체크박스가 체크되어 있는가 */
  checked?: boolean;
  /** 배부할 공문이 아니라 결재할 문서 (결재대기의 내부결재 등). 제목을 눌러 열기만 */
  approval?: boolean;
}

/** 목록 상태: 읽는 중 / 읽음 / 크롬 에듀파인 창 없음 / 접수대기 화면이 아님 / 아직 안 읽음 */
export type ListState = 'reading' | 'ok' | 'noBrowser' | 'notOnPage' | 'none';

/** 과제카드선택 창의 단위과제카드 한 줄 */
/** 저장해 둔 과제카드 목록 (창을 열지 않고 바로 추천) */
/** stale = 설정에서 [새로 불러오기]를 눌러 다음 업무 때 과제카드 창에서 새로 읽을 목록 */
export interface TaskCardCache { at: string; cards: TaskCard[]; stale?: boolean }

/** 저장해 둔 과제카드·공람그룹 목록 상태 (설정 화면) */
export interface ListsState {
  tk: { at: string; count: number; stale: boolean };
  vg: { at: string; count: number; stale: boolean };
}

export interface TaskCard {
  id: string;
  /** '[단위과제명] 과제카드명' */
  name: string;
  /** 보존기간 */
  period: string;
}

/** 과제카드 편철 기록 (제목 낱말과 카드만) */
export interface TaskCardRecord {
  words: string[];
  dept: string;
  cardId: string;
  name: string;
  at: string;
}

/** 본체 → UI */
export type HostMessage =
  | { type: 'init'; version: string; demo: boolean; staff: Staff[]; history: HistoryRecord[]; settings: Settings; dict: DeptDict | null; duty: DutyDict | null; taskCards?: TaskCardRecord[]; taskCardOn?: boolean; tkCache?: TaskCardCache | null }
  /** 과제카드 창이 떠서 목록을 읽는 중 / 다 읽음 / 못 읽음 / 사람이 닫음 / 사람이 직접 골라 문서관리카드 칸이 바뀜 */
  | { type: 'tkcrd:reading'; cardId: string }
  /** batch = 결재대기 [일괄과제결재] 창에서 연 과제카드 창 (lines = 그 창에서 읽은 글자 줄, 고른 공문 제목을 찾는 데 씀) */
  | { type: 'tkcrd:list'; cardId: string; title: string; origDept: string; current: string; cards: TaskCard[]; batch?: boolean; lines?: string[] }
  | { type: 'tkcrd:failed'; cardId: string; message: string }
  | { type: 'tkcrd:closed'; cardId: string }
  | { type: 'tkcrd:picked'; cardId: string; text: string; draft?: boolean }
  | { type: 'tkcrd:step'; cardId: string; step: StepInfo }
  | { type: 'tkcrd:done'; cardId: string; name: string; ms: number; draft?: boolean; batch?: boolean }
  | { type: 'tkcrd:stopped'; cardId: string; message: string }
  | { type: 'tkcrd:history'; records: TaskCardRecord[] }
  /** 마무리: 대국민공개여부 읽음 / [문서처리] 뒤 화면 (window = 문서처리 창이 뜸, alert = 알림창, closed = 공문 창 닫힘) */
  | { type: 'finish:info'; cardId: string; kind: string | null; basis?: string[]; reason?: string; canProcess?: boolean; problem?: string | null }
  | { type: 'finish:result'; cardId: string; state: 'window' | 'alert' | 'closed' | 'none' | 'failed' | 'confirming' | 'done'; message: string }
  | { type: 'register:loaded'; fileName: string; text: string | null; problem: string | null }
  | { type: 'doc:reading'; cardId: string }
  | { type: 'doc'; cardId: string; info: DocInfo }
  | { type: 'doc:body'; cardId: string; state: BodyState; text?: string | null; message?: string | null }
  | { type: 'vgroups'; state: 'reading' | 'ok' | 'failed' | 'none'; at?: string; groups?: { id: string; name: string; tree: string }[] }
  /** pick = 자동으로 열어 읽지 못함 → 저장해 둔 파일을 직접 고를 수 있음 */
  | { type: 'attach:result'; cardId: string; name: string; ok: boolean; tables?: string[][][] | null; problem?: string | null; cancelled?: boolean; pick?: boolean }
  | { type: 'doc:closed'; cardId: string }
  | { type: 'assign:step'; step: StepInfo }
  | { type: 'assign:done'; result: AssignDone }
  | { type: 'assign:stopped'; stop: AssignStopped }
  | { type: 'staff:saved'; staff: Staff[] }
  | { type: 'staff:imported'; rows: ImportedStaff[]; problem: string | null; fileName: string; kind: OrgKind }
  | { type: 'history:saved'; history: HistoryRecord[] }
  | { type: 'settings:saved'; settings: Settings }
  | { type: 'show'; view: 'staff' | 'settings' | 'home' }
  | { type: 'list'; page: ListPage; state: Exclude<ListState, 'reading' | 'none'>; rows: WebRow[] }
  | { type: 'list:reading' }
  /** 본인 접수 전 결재경로 확인: ok = 이미 업무담당자(또는 해당 없음), changed = 업무관리자 → 업무담당자로 바꿈, failed = 멈춤 */
  | { type: 'self:prepared'; cardId: string; state: 'ok' | 'changed' | 'failed'; message?: string | null }
  | { type: 'self:step'; cardId: string; label: string }
  /** 본인 접수 전 공람 지정 진행·결과 */
  | { type: 'viewers:step'; cardId: string; label: string; state: StepState }
  | { type: 'viewers:result'; cardId: string; state: 'ok' | 'failed' | 'skipped'; added?: number; notFound?: string[]; message?: string | null }
  /** 크롬 목록에서 체크된 줄 (크롬에서 체크를 바꿨거나, 패널 체크를 크롬에 맞춘 뒤) */
  | { type: 'list:checks'; keys: string[] }
  /** 목록에서 지정 → 공문 창이 열려 이 창에서 결재경로를 지정하기 시작함 */
  | { type: 'list:opened'; cardId: string }
  | { type: 'update'; state: UpdateState; current: string; latest?: string | null; message?: string | null }
  | { type: 'cert:state'; saved: boolean; paused: boolean; available: boolean }
  /** PC저장: waiting = 저장 창이 떠서 사람이 저장하는 중, done = 저장 창이 모두 닫힘, skipped = 기다리지 않고 넘어감 */
  | { type: 'savepc:result'; cardId: string; state: 'waiting' | 'done' | 'skipped' | 'failed'; message: string }
  /** 과제카드 창에서 목록을 새로 읽어 저장함 */
  | { type: 'tkcrd:cache'; at: string; cards: TaskCard[]; stale?: boolean }
  | ({ type: 'lists:state' } & ListsState)
  /** 기안 문서 결재: F7을 누름 / 단계 / 결과 */
  | { type: 'draft:hotkey'; cardId: string }
  /** 공문 창이 앞에 있을 때 Enter → 패널의 [지정하기] */
  | { type: 'assign:hotkey'; cardId: string }
  | { type: 'draft:step'; cardId: string; step: StepInfo }
  | { type: 'draft:result'; cardId: string; state: 'done' | 'failed'; message: string }
  | { type: 'error'; message: string };

/** UI → 본체 */
export type UiMessage =
  | { type: 'ready' }
  | { type: 'assign'; cardId: string; people: LinePerson[]; autoConfirm: boolean; record: HistoryRecord; viewers?: ViewerPayload }
  | { type: 'staff:save'; staff: Staff[] }
  | { type: 'staff:import' }
  | { type: 'attach:open'; cardId: string; names: string[] }
  /** 자동으로 못 읽은 첨부: 저장해 둔 파일을 직접 고르기 */
  | { type: 'attach:pick'; cardId: string; names: string[] }
  | { type: 'settings:save'; settings: Settings }
  | { type: 'history:clear' }
  | { type: 'lists:refresh' }
  | { type: 'update:check' }
  | { type: 'cert:save'; password: string }
  | { type: 'cert:clear' }
  | { type: 'doc:savepc'; cardId: string }
  | { type: 'doc:savepc:skip' }
  | { type: 'update:install' }
  | { type: 'register:open' }
  | { type: 'history:import'; records: HistoryRecord[] }
  /** 배부하지 않고 처리한 공문(직접 처리·게시 종결·내 업무)을 기록 */
  | { type: 'history:add'; record: HistoryRecord }
  | { type: 'panel:hide' }
  /** 주무관 접수대기 목록 */
  | { type: 'list:refresh' }
  | { type: 'list:open'; key: string }
  /** 본인 접수 전: 내가 업무관리자면 결재경로에서 업무담당자로 바꿈 */
  | { type: 'self:prepare'; cardId: string }
  | { type: 'viewers:apply'; cardId: string; viewers: ViewerPayload }
  /** 기안 문서 [결재하기]: [문서처리] → 문서처리 창(처리구분 '결재') [확인]까지 */
  | { type: 'draft:approve'; cardId: string }
  /** [지정하기]를 지금 누를 수 있는가 (공문 창에서 Enter 단축키를 켜고 끔) */
  | { type: 'assign:ready'; cardId: string; on: boolean }
  /** 패널에서 체크한 줄을 크롬 목록 선택 체크박스에도 맞춤 */
  | { type: 'list:check'; items: { key: string; on: boolean }[] }
  | { type: 'list:assign'; key: string; people: LinePerson[]; record: HistoryRecord }
  /** 과제카드: 돋보기 눌러 창 열기 / 이 카드로 편철 / 사람이 직접 고른 카드 배우기 */
  | { type: 'tkcrd:open'; cardId: string }
  /** records = 일괄과제결재에서 공문마다 남길 편철 기록 (있으면 record 대신) */
  | { type: 'tkcrd:apply'; cardId: string; id: string; name: string; record: TaskCardRecord; records?: TaskCardRecord[] }
  | { type: 'tkcrd:learn'; record: TaskCardRecord }
  /** 마무리: 공개 여부 읽기 / [문서처리] 누르기 (뜬 창의 마지막 확인은 사람이) */
  | { type: 'finish:read'; cardId: string }
  | { type: 'finish:process'; cardId: string; kind: string | null; basis: string[] };
