#Requires AutoHotkey v2.0
#SingleInstance Force
; ──────────────────────────────────────────────────────────────
;  에듀파인 공문 창(WXSClient) 화면 구조 점검 — 읽기 전용
;  · 클릭, 입력, 값 변경, 페이지 스크립트 실행을 전혀 하지 않습니다.
;  · 열려 있는 WXSClient 창(문서관리카드, 결재경로설정, 공람지정, 과제카드 등)의
;    버튼·입력칸·목록의 ID와 이름만 읽어서 이 폴더에 텍스트 파일로 저장합니다.
;  · 인터넷으로 아무것도 보내지 않습니다.
;  · MASK := true 이면 표 안의 글자(사람 이름 등), 입력칸의 값,
;    onclick 안의 따옴표 값(사용자 ID 등)을 가려서 저장합니다.
; ──────────────────────────────────────────────────────────────
MASK   := true
MAXTXT := 60
KEEP_TAGS := "|A|BUTTON|INPUT|SELECT|TEXTAREA|IFRAME|FRAME|TABLE|TH|LABEL|IMG|"

global gOut := "", gCount := 0

wins := WinGetList("ahk_exe WXSClient.exe")
if (wins.Length = 0) {
    MsgBox "열려 있는 에듀파인 공문 창(WXSClient)이 없어요.`n결재경로설정 창을 연 상태에서 다시 실행해 주세요.", "화면 점검", 262144
    ExitApp
}

Line("# 에듀파인 화면 점검 결과  " FormatTime(, "yyyy-MM-dd HH:mm:ss") "  (MASK=" (MASK ? "켜짐" : "꺼짐") ")")
Line("# 창 개수: " wins.Length)
for hwnd in wins {
    title := "", cls := ""
    try title := WinGetTitle("ahk_id " hwnd)
    try cls := WinGetClass("ahk_id " hwnd)
    Line("")
    Line("==================================================================")
    Line("[창] 제목=" title " | 클래스=" cls)
    ctrls := []
    try ctrls := WinGetControlsHwnd("ahk_id " hwnd)
    n := 0
    for c in ctrls {
        cc := ""
        try cc := WinGetClass("ahk_id " c)
        if (cc != "Internet Explorer_Server")
            continue
        n++
        doc := GetIEDoc(c)
        if !doc {
            Line("  (IE 화면 #" n " 을 읽지 못함)")
            continue
        }
        DumpDoc(doc, "IE#" n, 0)
    }
    if (n = 0)
        Line("  (이 창에는 IE 화면이 없음)")
}

outFile := A_ScriptDir "\점검결과_" FormatTime(, "yyyyMMdd_HHmmss") ".txt"
FileAppend gOut, outFile, "UTF-8"
MsgBox "점검을 마쳤어요.`n요소 " gCount "개를 기록했어요.`n`n저장 위치:`n" outFile, "화면 점검", 262144
ExitApp

; ── 문서 하나를 훑기 (iframe 안쪽까지) ─────────────────────────
DumpDoc(doc, path, depth) {
    global gCount, MASK, KEEP_TAGS
    if (depth > 4)
        return
    url := ""
    try url := doc.URL
    url := RegExReplace(url, "[?#].*$", "")   ; 주소의 ? 뒤(세션값 등)는 지움
    dtitle := ""
    try dtitle := doc.title
    Line("  ── [" path "] 문서제목=" dtitle " | 주소=" url)
    all := 0
    try all := doc.all
    if !all
        return
    total := 0
    try total := all.length
    Loop total {
        el := 0
        try el := all.item(A_Index - 1)
        if !el
            continue
        tag := StrUpper(P(el, "tagName"))
        id := P(el, "id"), nm := P(el, "name")
        oc := ""
        try oc := String(el.getAttribute("onclick"))
        if (oc = "null" || oc = "0")
            oc := ""
        if !(id != "" || nm != "" || oc != "" || InStr(KEEP_TAGS, "|" tag "|"))
            continue
        gCount++
        ; 마스킹 모드: 표 안 요소의 id·title(사용자 ID, 이름이 들어 있음)은 가림
        inb := MASK && InBody(el)
        if (inb && id != "")
            id := "[id " StrLen(id) "자]"
        s := "    " tag
        if (id != "")
            s .= " #" id
        if (nm != "" && nm != id)
            s .= " name=" nm
        cl := P(el, "className")
        if (cl != "")
            s .= " class=" Cut(cl, 40)
        ty := P(el, "type")
        if (tag = "INPUT" && ty != "")
            s .= " type=" ty
        ti := P(el, "title")
        if (ti != "")
            s .= inb ? " title=[" StrLen(ti) "자]" : " title=" Cut(ti, 40)
        ; 보이는지 여부
        try {
            if (el.currentStyle.display = "none" || el.currentStyle.visibility = "hidden")
                s .= " [숨김]"
        }
        ; 글자
        if (tag = "INPUT" || tag = "TEXTAREA") {
            v := P(el, "value")
            if (ty = "button" || ty = "submit")
                s .= " 글자=" Cut(v, 30)
            else if (v != "")
                s .= MASK ? " 값=[" StrLen(v) "자]" : " 값=" Cut(v, 60)
            try s .= el.checked ? " [체크됨]" : ""
        } else if (tag = "SELECT") {
            opts := ""
            try {
                oc2 := el.options
                Loop Min(oc2.length, 15)
                    opts .= (opts = "" ? "" : " / ") P(oc2.item(A_Index - 1), "text")
                s .= " 선택=" el.selectedIndex " 선택지={" opts "}"
            }
        } else if (tag = "TABLE") {
            r := 0
            try r := el.rows.length
            s .= " 행수=" r
        } else if (tag != "IFRAME" && tag != "FRAME") {
            t := Trim(RegExReplace(P(el, "innerText"), "\s+", " "))
            ; 마스킹 모드: 버튼·라벨·탭 같은 짧은 글자만 남기고, 묶음 요소(DIV·TR·TBODY 등)의 글자는 기록하지 않음
            if (MASK && !InStr("|A|BUTTON|LABEL|TH|LI|OPTION|SPAN|", "|" tag "|"))
                t := ""
            if (t != "") {
                if (MASK && InBody(el))
                    s .= " 글자=[표 안 " StrLen(t) "자]"
                else
                    s .= " 글자=" Cut(t, 40)
            }
        }
        if (oc != "") {
            if MASK
                oc := RegExReplace(RegExReplace(oc, "'[^']*'", "'…'"), '"[^"]*"', '"…"')
            s .= " onclick=" Cut(RegExReplace(oc, "\s+", " "), 160)
        }
        Line(s)
        ; iframe 안쪽도 읽기 (같은 사이트일 때만 읽힘)
        if (tag = "IFRAME" || tag = "FRAME") {
            sub := 0
            try sub := el.contentWindow.document
            if sub
                DumpDoc(sub, path " > " (id != "" ? id : tag), depth + 1)
            else
                Line("      (이 iframe 안쪽은 읽을 수 없음)")
        }
    }
}

; 표의 몸통(TBODY 안 TD) 안에 있는 요소인지 — 사람 이름 등이 주로 여기 있음
InBody(el) {
    cur := el
    Loop 12 {
        tg := StrUpper(P(cur, "tagName"))
        if (tg = "TD")
            return true
        if (tg = "TH" || tg = "BODY" || tg = "")
            return false
        try cur := cur.parentElement
        catch
            return false
        if !cur
            return false
    }
    return false
}

P(el, prop) {
    r := ""
    try r := String(el.%prop%)
    return RegExReplace(r, "[\r\n\t]+", " ")
}
Cut(s, n) => StrLen(s) > n ? SubStr(s, 1, n) "…" : s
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
