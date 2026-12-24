# Windows x64. Uses isolated state, loopback and mocked proxy APIs only.
param([switch]$WithCores)
$ErrorActionPreference = 'Stop'
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
function Invoke-CheckedProcess {
    param([string]$Program, [string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE" }
}
function Invoke-ClientTest {
    param([string]$Output, [string[]]$Sources)
    $options = @('/nologo','/optimize+','/codepage:65001','/platform:x64','/target:exe',
                 '/r:System.Web.Extensions.dll','/r:System.Net.Http.dll',"/out:$Output")
    Invoke-CheckedProcess $compiler ($options + $Sources)
    Invoke-CheckedProcess ".\$Output" @()
}
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    Invoke-CheckedProcess python @('-B','-X','utf8','build.py','--compile')
    Invoke-CheckedProcess python @('-B','-X','utf8','build.py','--test')
    Invoke-CheckedProcess '.\payload\QA.exe' @()
    Invoke-CheckedProcess python @('-B','-X','utf8','tests/ProxyTests.py')
    Invoke-ClientTest 'tests\DeploymentTests.exe' @('src\Deployment.cs','src\UpdateKey.cs','src\Updater.cs','tests\DeploymentTests.cs')
    Invoke-ClientTest 'tests\UpdateTests.exe' @('/define:UPDATE_MOCK','src\Deployment.cs','src\Updater.cs','tests\UpdateTests.cs')
    Invoke-ClientTest 'tests\TcpTests.exe' @('src\Deployment.cs','src\TcpRelay.cs','tests\tcp-isolated\MockTest.cs')
    if ($WithCores) {
        Invoke-CheckedProcess python @('-B','-X','utf8','-c','import build; build.check_installer()')
        Invoke-ClientTest 'payload\RouteTests.exe' @('/define:ROUTES_ONLY','src\Routes.cs','tests\RouteTests.cs')
        Invoke-ClientTest 'tests\TunTests.exe' @('src\Deployment.cs','src\Tun.cs','tests\TunTests.cs')
    }
} finally {
    Pop-Location
}
