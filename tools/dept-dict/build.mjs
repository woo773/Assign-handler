// 교육청 부서 사전 만들기
//
// 출처: 서울시교육청 「부서별 업무검색」(전체 보기) + 「조직도」
//   1) 아래 주소를 내려받아 html 파일로 저장 (개발 PC에서만, 프로그램은 이 주소에 접속하지 않음)
//      https://www.sen.go.kr/user/mngrdept/BD_selectMngrDeptList.do?q_rowPerPage=1000&q_currPage=1&q_deptList=
//   2) node tools/dept-dict/build.mjs <내려받은.html> [data/dept-dictionary.json]
//
// 개인정보: 이름·전화번호·직급은 사전에 넣지 않는다. 부서·팀·업무 글만 남긴다.

import { readFileSync, writeFileSync } from 'node:fs';

const [, , input, output = 'data/dept-dictionary.json'] = process.argv;
if (!input) {
  console.error('사용법: node tools/dept-dict/build.mjs <부서별업무.html> [출력.json]');
  process.exit(2);
}

// 조직도(https://www.sen.go.kr/www/office/org/org_1.jsp, 2026-11-27 확인)의 상위 조직
const PARENT = {
  교육감실: '', 부교육감실: '', 대변인: '', 감사관: '', 총무과: '', 안전총괄담당관: '', 유보통합추진단: '',
  기획조정실: '', 정책기획관: '기획조정실', 예산담당관: '기획조정실', 행정관리담당관: '기획조정실',
  학생맞춤지원담당관: '기획조정실', 노사협력담당관: '기획조정실', 교육협력담당관: '기획조정실',
  교육정책국: '', 창의미래교육과: '교육정책국', 유아교육과: '교육정책국', 초등교육과: '교육정책국',
  중등교육과: '교육정책국', '학생역량·혁신교육과': '교육정책국',
  평생진로교육국: '', 평생교육과: '평생진로교육국', 민주시민교육과: '평생진로교육국', 진로직업교육과: '평생진로교육국',
  체육건강예술교육과: '평생진로교육국', 특수교육과: '평생진로교육국',
  교육행정국: '', 학교지원과: '교육행정국', 교육재정과: '교육행정국', 교육시설안전과: '교육행정국', 미래학교추진단: '교육행정국',
};

// 어느 부서에나 나오는 말 (부서를 가리는 데 도움이 안 됨)
const GENERIC = new Set(`
업무 관련 운영 지원 총괄 관리 계획 추진 사업 기타 업무지원 서무 담당 및 등 관한 사항 관련업무 분야
팀장 과장 주무관 장학사 장학관 사무관 연구사 연구관 행정 행정업무 부서 부서운영 부서서무 일반 일반서무
예산 회계 결산 집행 예산편성 예산집행 국회 시의회 의회 감사 자료 자료제출 민원 민원처리 정보공개 기록물 문서
복무 인사 근무 직원 직원복무 소관 소관업무 각종 위원회 운영위원회 협의회 계약 물품 용역 보조 보조금 교육청
교육 학교 서울 서울시 서울특별시 총괄업무 업무총괄 지도 점검 평가 개선 대응 추진계획 기본계획 실태조사 조사
`.split(/\s+/).filter(Boolean));

const decode = (s) =>
  s.replace(/<[^>]+>/g, ' ')
    .replace(/&nbsp;/g, ' ').replace(/&amp;/g, '&').replace(/&lt;/g, '<').replace(/&gt;/g, '>')
    .replace(/&#39;|&apos;/g, "'").replace(/&quot;/g, '"').replace(/&middot;/g, '·')
    .replace(/&#(\d+);/g, (_, n) => String.fromCharCode(Number(n)))
    .replace(/\s+/g, ' ').trim();

const normDept = (s) => s.replace(/[‧∙・]/g, '·').trim();

const html = readFileSync(input, 'utf8');
const body = html.slice(html.indexOf('<tbody'), html.lastIndexOf('</tbody>'));
const rows = [...body.matchAll(/<tr>([\s\S]*?)<\/tr>/g)].map((m) => m[1]);

/** @type {Map<string, Map<string, Set<string>>>} 부서 → 팀 → 업무 */
const depts = new Map();
let total = 0;
for (const r of rows) {
  const dept = normDept(decode((r.match(/<td class="dept">([\s\S]*?)<\/td>/) || [])[1] || ''));
  const team = decode((r.match(/data-name="팀명"[^>]*>([\s\S]*?)<\/td>/) || [])[1] || '');
  const work = (r.match(/data-name="업무내용"[^>]*>([\s\S]*?)<\/td>/) || [])[1] || '';
  const duties = [...work.matchAll(/<li>([\s\S]*?)<\/li>/g)].map((m) => decode(m[1])).filter(Boolean);
  if (!dept) continue;
  total++;
  if (!depts.has(dept)) depts.set(dept, new Map());
  const teams = depts.get(dept);
  if (!teams.has(team)) teams.set(team, new Set());
  for (const d of duties) teams.get(team).add(d.replace(/^[-·•○◦▪\s]+/, ''));
}

/** 업무 글 → 낱말 (한글·영문·숫자 덩어리, 2글자 이상, 흔한 말 제외) */
const tokens = (s) =>
  s.split(/[^0-9A-Za-z가-힣]+/)
    .map((w) => w.replace(/(의|에|및|과|와|을|를|등)$/, ''))
    .filter((w) => w.length >= 2 && !GENERIC.has(w) && !/^\d+$/.test(w));

// 부서별 낱말 빈도와, 낱말이 나오는 부서 수
const tf = new Map();
const df = new Map();
for (const [dept, teams] of depts) {
  const c = new Map();
  for (const set of teams.values()) for (const d of set) for (const w of tokens(d)) c.set(w, (c.get(w) || 0) + 1);
  tf.set(dept, c);
  for (const w of c.keys()) df.set(w, (df.get(w) || 0) + 1);
}
const N = depts.size;

const out = [];
for (const [dept, teams] of depts) {
  const c = tf.get(dept);
  const keywords = [...c.entries()]
    .map(([w, n]) => [w, n * Math.log((N + 1) / df.get(w))])
    .filter(([, s]) => s > 0)
    .sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0], 'ko'))
    .slice(0, 60)
    .map(([w]) => w);
  out.push({
    name: dept,
    parent: PARENT[dept] ?? PARENT[dept.replace(/실$/, '')] ?? '',
    keywords,
    teams: [...teams.entries()]
      .map(([team, set]) => ({ name: team, duties: [...set] }))
      .filter((t) => t.duties.length > 0),
  });
}

const dict = {
  version: new Date().toISOString().slice(0, 10).replace(/-/g, '.') + '-1',
  comment:
    '교육청 부서 사전. 원기안부서 → 업무 분야. 출처: 서울시교육청 부서별 업무검색·조직도. 이름·전화번호·직급은 넣지 않음. tools/dept-dict/build.mjs로 다시 만든다.',
  source: [
    'https://www.sen.go.kr/www/office/org/org_1.jsp',
    'https://www.sen.go.kr/user/mngrdept/BD_selectMngrDeptList.do',
  ],
  departments: out,
};
writeFileSync(output, JSON.stringify(dict, null, 1) + '\n', 'utf8');
console.log(`업무 ${total}줄 → 부서 ${out.length}개, 팀 ${out.reduce((n, d) => n + d.teams.length, 0)}개 → ${output}`);
