# 설치 파일 만들기
#   pwsh installer\build.ps1
# 결과: installer\Output\BookViewer-Setup-<버전>.exe
#
# 버전은 Book-Viewer.csproj의 <Version>을 따른다. 배포할 때마다 올린다.

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "Book-Viewer.csproj"
$publish = Join-Path $root "bin\installer-publish"

[xml]$xml = Get-Content $project
$version = @($xml.Project.PropertyGroup.Version | Where-Object { $_ })[0]
if (-not $version) { throw "Book-Viewer.csproj에 <Version>이 없습니다." }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6이 없습니다: winget install JRSoftware.InnoSetup --scope user" }

# 이전 publish 찌꺼기가 설치 파일에 섞이지 않도록 비우고 시작한다
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Write-Host "== publish $version (self-contained, win-x64)"
dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패" }

Write-Host "== installer"
& $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot "BookViewer.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC 실패" }

Get-ChildItem (Join-Path $PSScriptRoot "Output") -Filter "BookViewer-Setup-$version.exe" |
    ForEach-Object { Write-Host ("== done: {0} ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) }
