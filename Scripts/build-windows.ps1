param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
if (-not $vs) { throw 'Install Visual Studio Build Tools with the .NET desktop build tools workload.' }
$csc = Join-Path $vs 'MSBuild\Current\Bin\Roslyn\csc.exe'
$refs = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if (-not (Test-Path $refs)) { throw 'Install the .NET Framework 4.8 targeting pack.' }
$assemblies = 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms'
$flags = foreach ($dll in $assemblies) { '/reference:' + (Join-Path $refs "$dll.dll") }
$sources = Get-ChildItem 'Windows\*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
New-Item -ItemType Directory -Force -Path .build | Out-Null
foreach ($arch in @('x64','x86')) {
    $out = ".build\Snapvik-1.1.0-windows-$arch.exe"
    & $csc /nologo /noconfig /nostdlib /target:winexe /langversion:7.3 /deterministic+ /warnaserror+ /optimize+ /codepage:65001 "/platform:$arch" "/out:$out" /win32manifest:Windows/app.manifest /win32icon:Windows/Snapvik.ico '/resource:Resources/Welcome.png,Snapvik.Welcome.png' @flags @sources
    if ($LASTEXITCODE -ne 0) { throw "Compile failed for $arch" }
    if ($Test) {
        $testProcess = Start-Process -FilePath $out -ArgumentList '--self-test' -PassThru
        if (-not $testProcess.WaitForExit(60000)) { $testProcess.Kill(); throw "Test timeout for $arch" }
        if ($testProcess.ExitCode -ne 0) {
            if (Test-Path 'self-test-error.txt') { Get-Content -Raw 'self-test-error.txt' }
            throw "Tests failed for $arch with code $($testProcess.ExitCode)"
        }
        Write-Host "PASS $arch - preferences, keyboard bindings, capture geometry, pins, markup, export and welcome"
    }
    Get-FileHash $out -Algorithm SHA256 | Format-List
}
