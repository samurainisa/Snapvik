param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$project = 'Windows/Snapvik.csproj'
$version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
New-Item -ItemType Directory -Force .build | Out-Null
if ($env:GITHUB_ACTIONS -eq 'true') { New-Item -ItemType Directory -Force package | Out-Null }

foreach ($arch in @('x64','x86')) {
    $out = ".build/Snapvik-$version-windows-$arch.exe"
    $folder = ".build/publish-$arch"
    dotnet publish $project --configuration Release --runtime "win-$arch" --self-contained true --output $folder `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $arch" }
    Copy-Item "$folder/Snapvik.exe" $out -Force
    if ($Test) {
        if (Test-Path 'self-test-error.txt') { Remove-Item 'self-test-error.txt' }
        $testProcess = Start-Process -FilePath $out -ArgumentList '--self-test' -PassThru
        if (-not $testProcess.WaitForExit(90000)) { $testProcess.Kill(); throw "Test timeout for $arch" }
        if ($testProcess.ExitCode -ne 0) {
            if (Test-Path 'self-test-error.txt') { Get-Content -Raw 'self-test-error.txt' }
            throw "Tests failed for $arch with code $($testProcess.ExitCode)"
        }
        Write-Host "PASS $arch - WPF, shortcuts, settings migration, pins, capture geometry, editor and PNG"
    }
    $hash = (Get-FileHash $out -Algorithm SHA256).Hash
    Write-Host "SHA256 $arch $hash"
    if ($env:GITHUB_ACTIONS -eq 'true') { Copy-Item $out package/ -Force }
}
