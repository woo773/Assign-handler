#Requires AutoHotkey v2.0
#SingleInstance Force
; ──────────────────────────────────────────────────────────────
;  공람지정 창 함수 점검 — 읽기 전용
;  · 클릭, 입력, 값 변경을 하지 않습니다. 페이지 함수의 '글자(소스)'만 읽습니다.
;  · 공람지정 창(retrieveCnrsAppn.do)을 직접 열어 둔 상태에서 실행하세요.
;  · 사람 이름·ID가 들어가는 값은 저장하지 않습니다 (함수 소스와 표 머리만).
; ──────────────────────────────────────────────────────────────
FUNCS := ["fncSetGroupTable", "fncSetTable", "fncSetDeptTable", "fncRetrieveOrgnztUpperListByUserSearch", "fncRetrieveRecptnGroupTreeList", "closeWnd", "D$", "fncDefaultOrgnztChk", "fncUserChk", "fncNodeUserOnClick"]

global gOut := ""
found := false
; 공람지정 창이 없으면 결재대기 문서관리카드의 [공람지정]을 비동기로 눌러 연다
; (프로그램이 공람그룹을 읽을 때와 같은 동작, CLAUDE.md 2026-12-08 예외). 체크·이동·확인은 하지 않는다.
if (A_Args.Length && A_Args[1] = "open" && !FindCnrs()) {
    for hwnd in WinGetList("ahk_exe WXSClient.exe") {
        for c in WinGetControlsHwnd("ahk_id " hwnd) {
            cc := ""
            try cc := WinGetClass("ahk_id " c)
            if (cc != "Internet Explorer_Server")
                continue
            d := GetIEDoc(c)
            if (d && InStr(d.url, "retrieveDoccrdSanctn.do") && d.getElementById("btnCnrsAppn")) {
                d.parentWindow.execScript("setTimeout(function(){document.getElementById('btnCnrsAppn').click();},0);")
                break 2
            }
        }
    }
    Loop 100 {
        Sleep 150
        if FindCnrs()
            break
    }
    Sleep 1500
}
for hwnd in WinGetList("ahk_exe WXSClient.exe") {
    for c in WinGetControlsHwnd("ahk_id " hwnd) {
        cc := ""
        try cc := WinGetClass("ahk_id " c)
        if (cc != "Internet Explorer_Server")
            continue
        doc := GetIEDoc(c)
        if !doc
            continue
        url := ""
        try url := doc.url
        if !InStr(url, "retrieveCnrsAppn.do")
            continue
        found := true
        win := doc.parentWindow
        for f in FUNCS {
            src := ""
            ; 함수 소스 글자만 임시 속성에 옮겨 읽고 바로 지운다 (화면·값 변화 없음)
            try {
                win.execScript("try{document.documentElement.setAttribute('data-gh-src', typeof window['" f "']=='function'?String(window['" f "']):'');}catch(e){}")
                src := String(doc.documentElement.getAttribute("data-gh-src"))
                doc.documentElement.removeAttribute("data-gh-src")
            }
            Line("===== " f " =====")
            Line(src = "" ? "(없음)" : src)
        }
        ; 값·구조 (사람 정보 없음)
        for ex in ["typeof rInfo=='object'?String(rInfo.appType):'-'", "typeof batchAccetpAt!='undefined'?String(batchAccetpAt):'-'", "typeof _type!='undefined'?String(_type):'-'"
                 , "typeof PubshowList=='object'?(function(){var k=[];for(var x in PubshowList)k.push(x+':'+typeof PubshowList[x]);return k.join(',');})():'-'"
                 , "typeof PubshowList=='object'&&PubshowList.add?String(PubshowList.add):'-'"
                 , "typeof PubshowList=='object'&&PubshowList.remove?String(PubshowList.remove):'-'"
                 , "(function(){var o=[],s=document.getElementsByTagName('script');for(var i=0;i<s.length;i++){var t=s[i].text||'';var j=t.indexOf('PartGroup');while(j>=0){o.push(t.substring(Math.max(0,j-400),j+400));j=t.indexOf('PartGroup',j+400);}var k=t.indexOf('tabarea');if(k>=0)o.push('TAB:'+t.substring(Math.max(0,k-300),k+500));}return o.join('\n-----\n');})()"
                 , "D$('PartOrgTree-tab').className+' / '+D$('PartGroup-tab').className"] {
            v := ""
            try {
                win.execScript("try{document.documentElement.setAttribute('data-gh-src', String(" ex "));}catch(e){document.documentElement.setAttribute('data-gh-src','ERR '+e.message);}")
                v := String(doc.documentElement.getAttribute("data-gh-src"))
                doc.documentElement.removeAttribute("data-gh-src")
            }
            Line("===== EX " SubStr(ex, 1, 60) " =====")
            Line(v)
        }
        ; 탭 머리 onclick (공람그룹 탭을 어떻게 여는지)
        for id in ["PartOrgTree-tab", "PartGroup-tab"] {
            el := doc.getElementById(id)
            if !el
                continue
            a := el.getElementsByTagName("a")
            Line("===== #" id " =====")
            try Line("li.onclick=" String(el.getAttribute("onclick")))
            if a.length
                try Line("a.onclick=" String(a.item(0).getAttribute("onclick")) " href=" String(a.item(0).getAttribute("href")))
        }
        ; 이동 버튼과 확인 버튼 부모 링크
        for id in ["btnRight", "btnLeft"] {
            el := doc.getElementById(id)
            if el
                try Line("===== #" id " parent onclick=" String(el.parentNode.getAttribute("onclick")))
        }
        ; 공람자 표: 행 수와 첫 줄의 칸 구조(글자는 빼고 태그·ID·name만)
        t := doc.getElementById("IDC_HDUAGENT_VIEWERS")
        if t {
            Line("===== IDC_HDUAGENT_VIEWERS rows=" t.rows.length " =====")
            Loop t.rows.length {
                r := t.rows.item(A_Index - 1)
                Line("row " (A_Index - 1) " id=" r.id " cells=" r.cells.length)
                inputs := r.getElementsByTagName("input")
                Loop inputs.length {
                    i := inputs.item(A_Index - 1)
                    Line("   input type=" i.type " id=" i.id " name=" i.name " valueLen=" StrLen(i.value))
                }
            }
        }
        ; 그룹 체크박스 하나의 onclick 인자 개수와 모양 (값은 길이만)
        q := doc.getElementsByName("recptnGroup")
        Line("===== recptnGroup count=" q.length " =====")
        if q.length {
            oc := String(q.item(0).getAttribute("onclick"))
            Line("onclick shape=" RegExReplace(oc, "'[^']*'", "'…'"))
        }
        ; 스크립트 파일 목록 (주소만)
        s := doc.getElementsByTagName("script")
        Line("===== scripts " s.length " =====")
        Loop s.length {
            e := s.item(A_Index - 1)
            if e.src
                Line("src=" e.src)
        }
    }
}
if !found {
    FileAppend "공람지정 창을 찾지 못했어요.`r`n", A_ScriptDir "\공람점검_없음.txt", "UTF-8"
    ExitApp
}
outFile := A_ScriptDir "\공람점검_" FormatTime(, "yyyyMMdd_HHmmss") ".txt"
FileAppend gOut, outFile, "UTF-8"
ExitApp

Line(s) {
    global gOut
    gOut .= s "`r`n"
}

GetIEDoc(hwnd) {
    static msg := DllCall("RegisterWindowMessage", "Str", "WM_HTML_GETOBJECT")
    res := 0
    DllCall("SendMessageTimeout", "Ptr", hwnd, "UInt", msg, "Ptr", 0, "Ptr", 0
        , "UInt", 2, "UInt", 1000, "Ptr*", &res)
    if !res
        return 0
    guid := Buffer(16, 0)
    DllCall("ole32\CLSIDFromString", "Str", "{332C4425-26CB-11D0-B483-00C04FD90119}", "Ptr", guid)
    pdoc := 0
    if DllCall("oleacc\ObjectFromLresult", "Ptr", res, "Ptr", guid, "Ptr", 0, "Ptr*", &pdoc) != 0
        return 0
    return ComObjFromPtr(pdoc)
}

FindCnrs() {
    for hwnd in WinGetList("ahk_exe WXSClient.exe") {
        for c in WinGetControlsHwnd("ahk_id " hwnd) {
            cc := ""
            try cc := WinGetClass("ahk_id " c)
            if (cc != "Internet Explorer_Server")
                continue
            d := GetIEDoc(c)
            try if (d && InStr(d.url, "retrieveCnrsAppn.do") && d.readyState = "complete")
                return true
        }
    }
    return false
}
