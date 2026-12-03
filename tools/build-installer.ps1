# 설치 파일 만들기: Release 빌드 → 시험 → Inno Setup 컴파일
#   powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
#   결과: installer\Output\공문배부도우미_설치_v(버전).exe
# 필요: .NET SDK, Node.js(ui 빌드), Inno Setup 6  (winget install JRSoftware.InnoSetup --scope user)
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

# 버전: Directory.Build.props의 <Version>
$version = ([xml](Get-Content Directory.Build.props -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'Directory.Build.props에서 Version을 찾지 못했어요.' }
Write-Host "버전 $version"

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
  Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6을 찾지 못했어요. winget install JRSoftware.InnoSetup --scope user 로 설치해 주세요.' }

if (-not (Test-Path 'ui\node_modules')) {
  Write-Host 'ui 패키지 설치'
  Push-Location ui; npm ci; if ($LASTEXITCODE) { throw 'npm ci 실패' }; Pop-Location
}

$out = Join-Path $root 'src\App\bin\Release\net48'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }   # 지난 빌드 찌꺼기가 설치 파일에 섞이지 않게

Write-Host 'Release 빌드'
dotnet build GongmunHelper.sln -c Release -nologo -v q
if ($LASTEXITCODE) { throw '빌드 실패' }

if (-not $SkipTests) {
  Write-Host '시험'
  dotnet test GongmunHelper.sln -c Release --no-build -nologo
  if ($LASTEXITCODE) { throw 'C# 시험 실패' }
  Push-Location ui; npm test; $code = $LASTEXITCODE; Pop-Location
  if ($code) { throw 'UI 시험 실패' }
}

foreach ($must in 'GongmunHelper.exe', 'ui\index.html', 'data\selectors.json', 'data\alerts.json', 'data\dept-dictionary.json', 'data\duty-dictionary.json') {
  if (-not (Test-Path (Join-Path $out $must))) { throw "빌드 결과에 $must 가 없어요." }
}

Write-Host '설치 파일 만들기'
& $iscc "/DAppVersion=$version" "/DSourceDir=$out" (Join-Path $root 'installer\GongmunHelper.iss')
if ($LASTEXITCODE) { throw 'Inno Setup 컴파일 실패' }

$setup = Get-ChildItem (Join-Path $root 'installer\Output') -Filter "*v$version.exe" | Select-Object -First 1
$hash = (Get-FileHash $setup.FullName -Algorithm SHA256).Hash

# GitHub 릴리스에 올릴 파일: 영문 이름 사본 + 해시 파일 (GitHub는 한글 자산 이름을 바꿔 버릴 수 있음.
# 프로그램의 자동 업데이트는 'GongmunHelper-Setup-버전.exe'라는 이름의 자산만 찾는다)
$release = Join-Path $root 'installer\Output\release'
if (Test-Path $release) { Remove-Item $release -Recurse -Force }
New-Item -ItemType Directory -Force $release | Out-Null
$asset = Join-Path $release "GongmunHelper-Setup-$version.exe"
Copy-Item $setup.FullName $asset
[IO.File]::WriteAllText("$asset.sha256", "$($hash.ToLowerInvariant())  GongmunHelper-Setup-$version.exe`n", (New-Object Text.UTF8Encoding $false))

Write-Host ''
Write-Host "완료: $($setup.FullName)"
Write-Host ("크기: {0:N1} MB" -f ($setup.Length / 1MB))
Write-Host "SHA-256: $hash"
Write-Host ''
Write-Host "GitHub 릴리스(태그 v$version)에 올릴 파일: $release"
Write-Host "  GongmunHelper-Setup-$version.exe"
Write-Host "  GongmunHelper-Setup-$version.exe.sha256"
