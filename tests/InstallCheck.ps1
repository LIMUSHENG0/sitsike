# Temporary installation with an empty per-user sitsike profile. Does not start the client.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$payload = Join-Path $root 'payload'
$exe = Join-Path $root 'dist\sitsike-Setup.exe'
$testPath = Join-Path $PSScriptRoot ('install-check-' + [guid]::NewGuid().ToString('N'))
$normal = Join-Path $env:LOCALAPPDATA 'Programs\sitsike-oss'
$profilePath = Join-Path $env:LOCALAPPDATA 'sitsike-oss'
$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\sitsike.OpenSource.x64_is1'
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$desktopIcon = if ($desktop) { Join-Path $desktop 'sitsike-oss.lnk' }
$programsFolder = Join-Path ([Environment]::GetFolderPath('Programs')) 'sitsike-oss'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$expected = @(
    'sitsike.exe', 'xray.exe', 'sing-box.exe', 'geoip.dat', 'geosite.dat',
    'LICENSE-Xray.txt', 'LICENSE-sing-box.txt', 'SOURCE-sing-box.txt',
    'LICENSE-Rules.txt', '使用说明.txt'
)

function Assert-SitsikeProfileUnused {
    foreach ($path in @($normal, $profilePath, $desktopIcon, $programsFolder)) {
        if ($path -and (Test-Path -LiteralPath $path)) { throw "已有 sitsike-oss 安装或用户数据，停止安装测试。$path" }
    }
    if (Get-Process -Name 'sitsike' -ErrorAction SilentlyContinue) { throw 'sitsike 正在运行，停止安装测试。' }
    if ((Test-Path -LiteralPath $runKey) -and ((Get-Item -LiteralPath $runKey).GetValueNames() -contains 'sitsike-oss')) {
        throw '已有 sitsike 启动项，停止安装测试。'
    }
}

function Assert-SitsikeNoInstall {
    Assert-SitsikeProfileUnused
    foreach ($path in @($registration, $testPath)) {
        if (Test-Path -LiteralPath $path) { throw "检测到现有的注册项或安装目录。$path" }
    }
}

Assert-SitsikeNoInstall
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$original = @{}
foreach ($name in $expected) {
    $original[$name] = (Get-FileHash -LiteralPath (Join-Path $payload $name) -Algorithm SHA256).Hash
}
$setupArgs = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS="!desktopicon" /DIR="' + $testPath + '"'
$setup = Start-Process -FilePath $exe -ArgumentList $setupArgs -PassThru -WindowStyle Hidden -Wait
if ($setup.ExitCode -ne 0) { throw "安装失败，退出码 $($setup.ExitCode)" }
$uninstaller = Join-Path $testPath 'unins000.exe'
if (!(Test-Path -LiteralPath $uninstaller -PathType Leaf)) { throw "找不到临时卸载程序 $uninstaller" }
if ((Resolve-Path -LiteralPath $testPath).Path -ne $testPath) { throw '无法确认临时安装路径，停止测试。' }
$installed = @{}
try {
    $entries = @(Get-ChildItem -LiteralPath $testPath -Force | Where-Object { $_.Name -notmatch '^unins000\.(exe|dat|msg)$' })
    if ($entries.Count -ne $expected.Count) { throw '安装文件数量异常。' }
    foreach ($name in $expected) {
        $installed[$name] = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $testPath $name)).Hash
        if ($installed[$name] -ne $original[$name]) { throw "安装文件与构建目录不一致。$name" }
    }
} finally {
    Assert-SitsikeProfileUnused
    $current = Get-ItemProperty -LiteralPath $registration
    if (!$current.InstallLocation -or $current.InstallLocation.TrimEnd('\') -ne $testPath) {
        throw '注册表中的安装位置与临时路径不一致，停止卸载。'
    }
    $cleanup = Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru -WindowStyle Hidden -Wait
}
if ($cleanup.ExitCode -ne 0) { throw "卸载失败，退出码 $($cleanup.ExitCode)" }
for ($n=0; $n -lt 30 -and (Test-Path -LiteralPath $testPath); $n++) {
    Start-Sleep -Milliseconds 250
}
Assert-SitsikeNoInstall
$report = [pscustomobject]@{
    InstallerSHA256 = $hash
    SetupExitCode = $setup.ExitCode
    InstalledSHA256 = $installed
    UninstallExitCode = $cleanup.ExitCode
    TemporaryDirRemoved = $true
    UserProfileUnchanged = $true
}
$report | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'installer-check.json')
$report
