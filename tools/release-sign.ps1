<#
  업데이트 서명 도구 (2026-12-14)

  왜: GitHub 계정을 빼앗겨도 가짜 설치 파일이 학교 PC에 자동 설치되지 않게 한다.
      프로그램은 GitHub의 설치 파일을 받을 때, 여기서 만든 서명(.sig)이 프로그램 안의 공개 열쇠와 맞을 때만 설치한다.
      서명에 쓰는 비밀 열쇠는 GitHub·저장소에 두지 않고, 암호로 잠근 파일로 따로(USB 권장) 보관한다.

  처음 한 번 (열쇠 만들기):
      tools\release-sign.bat -New -KeyFile E:\GongmunHelper-release.key
      → 암호를 두 번 묻고, 잠근 비밀 열쇠 파일을 만들고, src\App\UpdateKey.cs 에 공개 열쇠를 쓴다.
      → 열쇠 파일은 USB 두 개에 복사해 두기. 잃어버리면 그 뒤로 자동 업데이트를 못 하고 새 버전을 직접 설치해야 한다.

  릴리스마다 (빌드한 뒤, GitHub에 올리기 전):
      tools\release-sign.bat -KeyFile E:\GongmunHelper-release.key
      → installer\Output\release 의 GongmunHelper-Setup-<버전>.exe 에 대한 .sig 파일을 만든다.

  암호는 화면에 나오지 않고, 어디에도 저장하지 않는다.
#>
param(
    [switch]$New,
    [Parameter(Mandatory = $true)][string]$KeyFile,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$root = Split-Path -Parent $PSScriptRoot
$keyCs = Join-Path $root 'src\App\UpdateKey.cs'
$iterations = 600000

function Read-Pass([string]$prompt) {
    $sec = Read-Host -AsSecureString $prompt
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}

function Get-Keys([string]$pass, [byte[]]$salt, [int]$iter) {
    $kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($pass, $salt, $iter, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    try { return , $kdf.GetBytes(64) } finally { $kdf.Dispose() }
}

function Get-Mac([byte[]]$key, [byte[]]$data) {
    $h = New-Object System.Security.Cryptography.HMACSHA256(, $key)
    try { return , $h.ComputeHash($data) } finally { $h.Dispose() }
}

function Same-Bytes([byte[]]$a, [byte[]]$b) {
    if ($a.Length -ne $b.Length) { return $false }
    $d = 0
    for ($i = 0; $i -lt $a.Length; $i++) { $d = $d -bor ($a[$i] -bxor $b[$i]) }
    return $d -eq 0
}

if ($New) {
    if (Test-Path $KeyFile) { throw "이미 열쇠 파일이 있어요: $KeyFile  (덮어쓰지 않아요. 다른 이름을 쓰거나 직접 지운 뒤 다시 하세요)" }
    $p1 = Read-Pass '열쇠 파일 암호 (12자 이상, 다른 곳에 쓰지 않는 것)'
    if ($p1.Length -lt 12) { throw '암호는 12자 이상이어야 해요.' }
    $p2 = Read-Pass '한 번 더'
    if ($p1 -ne $p2) { throw '두 암호가 달라요.' }

    $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider(3072)
    $rsa.PersistKeyInCsp = $false
    $privXml = $rsa.ToXmlString($true)
    $pubXml = $rsa.ToXmlString($false)
    $rsa.Dispose()

    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $salt = New-Object byte[] 32; $rng.GetBytes($salt)
    $keys = Get-Keys $p1 $salt $iterations
    $aes = [System.Security.Cryptography.Aes]::Create()
    $aes.KeySize = 256; $aes.Mode = 'CBC'; $aes.Padding = 'PKCS7'
    $aes.Key = $keys[0..31]; $aes.GenerateIV()
    $plain = [Text.Encoding]::UTF8.GetBytes($privXml)
    $enc = $aes.CreateEncryptor().TransformFinalBlock($plain, 0, $plain.Length)
    [Array]::Clear($plain, 0, $plain.Length)
    $mac = Get-Mac ([byte[]]$keys[32..63]) ([byte[]]($aes.IV + $enc))

    $obj = [ordered]@{
        v = 1; kdf = 'pbkdf2-sha256'; iter = $iterations
        salt = [Convert]::ToBase64String($salt); iv = [Convert]::ToBase64String($aes.IV)
        data = [Convert]::ToBase64String($enc); mac = [Convert]::ToBase64String($mac)
        pub = $pubXml
    }
    $aes.Dispose()
    $dir = Split-Path -Parent ([IO.Path]::GetFullPath($KeyFile))
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($KeyFile), ($obj | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))

    $cs = @"
namespace GongmunHelper.App
{
    /// <summary>
    /// 업데이트 서명 확인용 공개 열쇠 (RSA 3072비트). tools/release-sign.ps1 -New 가 이 파일을 새로 쓴다.
    /// 비밀 열쇠는 저장소에 없고 개발자가 암호로 잠가 따로 보관한다. 비어 있으면(개발 중) 서명 없이 해시만 확인한다. 열쇠를 넣으면 그 버전부터 서명이 꼭 있어야 한다.
    /// </summary>
    internal static class UpdateKey
    {
        public const string PublicKeyXml = "$pubXml";

        public static bool IsSet => PublicKeyXml.Length > 0;
    }
}
"@
    [IO.File]::WriteAllText($keyCs, $cs, (New-Object Text.UTF8Encoding($true)))
    Write-Host ''
    Write-Host "열쇠 파일을 만들었어요: $KeyFile" -ForegroundColor Green
    Write-Host "공개 열쇠를 넣었어요: $keyCs"
    Write-Host '열쇠 파일을 USB 두 개에 복사해 두고, 이 PC에는 남기지 않는 걸 권해요.' -ForegroundColor Yellow
    exit 0
}

# ── 서명 ──
if (-not (Test-Path $KeyFile)) { throw "열쇠 파일이 없어요: $KeyFile" }
if (-not $Version) {
    $props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8
    if ($props -notmatch '<Version>([0-9.]+)</Version>') { throw '버전을 찾지 못했어요. -Version 0.4.35 처럼 주세요.' }
    $Version = $Matches[1]
}
$v = [Version]$Version
$ver3 = '{0}.{1}.{2}' -f $v.Major, $v.Minor, [Math]::Max(0, $v.Build)
$asset = "GongmunHelper-Setup-$Version.exe"
$exe = Join-Path $root "installer\Output\release\$asset"
if (-not (Test-Path $exe)) { throw "설치 파일이 없어요: $exe  (먼저 tools\build-installer.ps1)" }

$k = Get-Content $KeyFile -Raw -Encoding UTF8 | ConvertFrom-Json
if ($k.v -ne 1) { throw '모르는 열쇠 파일 형식이에요.' }

# 프로그램에 들어간 공개 열쇠와 이 열쇠 파일이 짝인지 먼저 확인
$csText = Get-Content $keyCs -Raw -Encoding UTF8
if ($csText -notmatch [Regex]::Escape($k.pub)) { throw 'src\App\UpdateKey.cs 의 공개 열쇠가 이 열쇠 파일과 짝이 아니에요. 이 상태로 빌드한 프로그램은 서명을 받아들이지 않아요.' }

$pass = Read-Pass '열쇠 파일 암호'
$salt = [Convert]::FromBase64String($k.salt)
$iv = [Convert]::FromBase64String($k.iv)
$enc = [Convert]::FromBase64String($k.data)
$keys = Get-Keys $pass $salt ([int]$k.iter)
$pass = $null
$mac = Get-Mac ([byte[]]$keys[32..63]) ([byte[]]($iv + $enc))
if (-not (Same-Bytes $mac ([Convert]::FromBase64String($k.mac)))) { throw '암호가 틀렸거나 열쇠 파일이 바뀌었어요.' }
$aes = [System.Security.Cryptography.Aes]::Create()
$aes.KeySize = 256; $aes.Mode = 'CBC'; $aes.Padding = 'PKCS7'
$aes.Key = $keys[0..31]; $aes.IV = $iv
$plain = $aes.CreateDecryptor().TransformFinalBlock($enc, 0, $enc.Length)
$aes.Dispose()

$sha = [System.Security.Cryptography.SHA256]::Create()
$fs = [IO.File]::OpenRead($exe)
try { $hash = -join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') }) } finally { $fs.Dispose(); $sha.Dispose() }
$size = (Get-Item $exe).Length
# Updater.Manifest 와 똑같이
$manifest = "GongmunHelper-Update/1`n$ver3`n$asset`n$hash`n$size"
$bytes = [Text.Encoding]::UTF8.GetBytes($manifest)

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
try {
    $rsa.FromXmlString([Text.Encoding]::UTF8.GetString($plain))
    [Array]::Clear($plain, 0, $plain.Length)
    $sig = $rsa.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
} finally { $rsa.Dispose() }

# 공개 열쇠로 다시 확인
$chk = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$chk.PersistKeyInCsp = $false
$chk.FromXmlString($k.pub)
$ok = $chk.VerifyData($bytes, $sig, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
$chk.Dispose()
if (-not $ok) { throw '서명 확인에 실패했어요.' }

$sigPath = "$exe.sig"
[IO.File]::WriteAllText($sigPath, [Convert]::ToBase64String($sig), (New-Object Text.UTF8Encoding($false)))
Write-Host ''
Write-Host "서명했어요: $sigPath" -ForegroundColor Green
Write-Host "  버전 $ver3 · SHA-256 $hash · $size 바이트"
