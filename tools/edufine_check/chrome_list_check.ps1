# ──────────────────────────────────────────────────────────────
#  크롬 K-에듀파인 접수대기 목록 구조 점검 — 읽기 전용 (UI 자동화)
#  · 클릭·입력·창 활성화를 전혀 하지 않습니다. 화면의 구조만 읽습니다.
#  · MASK = $true 이면 표 안 글자는 글자 수만 남깁니다 (머리글 제외).
#  · 결과는 이 폴더의 크롬점검_*.txt 에 저장합니다. 인터넷으로 아무것도 보내지 않습니다.
# ──────────────────────────────────────────────────────────────
param([switch]$NoMask)
$MASK = -not $NoMask
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$out = New-Object System.Collections.Generic.List[string]
function L($s) { $out.Add($s) }
function M($s) { if ($null -eq $s) { return '' }; if ($MASK) { return "[$($s.Length)자]" } else { return $s } }

$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, 'Chrome_WidgetWin_1')
$wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
L "# 크롬 접수대기 목록 점검 $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') (MASK=$MASK)"
$tw = [System.Windows.Automation.TreeWalker]::ControlViewWalker

foreach ($w in $wins) {
  $name = $w.Current.Name
  if ($name -notmatch '에듀파인') { continue }
  L "[창] $name  pid=$($w.Current.ProcessId)"
  # 크롬은 처음 UIA 질의 때 접근성 트리를 만든다 → 표가 보일 때까지 조금 기다림
  $tables = $null
  for ($i = 0; $i -lt 20; $i++) {
    $tc = New-Object System.Windows.Automation.OrCondition(
      (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Table)),
      (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataGrid)))
    $tables = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tc)
    if ($tables.Count -gt 0) { break }
    Start-Sleep -Milliseconds 300
  }
  L "  표 개수: $($tables.Count)"
  $ti = 0
  foreach ($t in $tables) {
    $ti++
    $rows = New-Object System.Collections.Generic.List[object]
    $c = $tw.GetFirstChild($t)
    while ($c -ne $null) { $rows.Add($c); $c = $tw.GetNextSibling($c) }
    L "  ── 표#$ti 종류=$($t.Current.ControlType.ProgrammaticName) id=$($t.Current.AutomationId) 이름=$($t.Current.Name) 자식=$($rows.Count)"
    $ri = 0
    foreach ($r in $rows) {
      $ri++; if ($ri -gt 6) { L "    …"; break }
      $cells = New-Object System.Collections.Generic.List[object]
      $cc = $tw.GetFirstChild($r)
      while ($cc -ne $null) { $cells.Add($cc); $cc = $tw.GetNextSibling($cc) }
      $isHead = ($cells | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::HeaderItem -or $_.Current.LocalizedControlType -match 'header|머리' }).Count -gt 0
      $parts = foreach ($x in $cells) {
        $nm = $x.Current.Name
        $sub = ''
        $link = $x.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
          (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Hyperlink)))
        if ($link) {
          $pats = ($link.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers.Pattern','' }) -join ','
          $sub = " <링크 $(M $link.Current.Name) 패턴=$pats>"
        }
        $cb = $x.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
          (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)))
        if ($cb) { $sub += ' <체크칸>' }
        $shown = if ($isHead) { $nm } else { M $nm }
        "$($x.Current.ControlType.ProgrammaticName -replace 'ControlType.','')($shown)$sub"
      }
      L "    줄$ri $($r.Current.ControlType.ProgrammaticName -replace 'ControlType.',''): $($parts -join ' | ')"
    }
  }
}
$f = Join-Path $PSScriptRoot ("크롬점검_" + (Get-Date -Format 'yyyyMMdd_HHmmss') + ".txt")
$out | Out-File -FilePath $f -Encoding utf8
Write-Output $f
