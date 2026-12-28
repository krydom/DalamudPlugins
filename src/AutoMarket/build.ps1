param(
    [string]$DalamudLibPath = "",
    [switch]$SkipTests
)
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
Push-Location $PSScriptRoot
try {
    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnetExecutable = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path ([Environment]::GetFolderPath("ProgramFiles")) "dotnet/dotnet.exe" }
    if (-not (Test-Path $dotnetExecutable)) { throw "Install the .NET 10 SDK before building." }
    if (-not $DalamudLibPath) {
        $candidates = @(
            (Join-Path $env:APPDATA "XIVLauncherCN/addon/Hooks/dev"),
            (Join-Path $env:APPDATA "XIVLauncher/addon/Hooks/dev")
        )
        $DalamudLibPath = $candidates | Where-Object { Test-Path (Join-Path $_ "Dalamud.dll") } | Select-Object -First 1
    }
    if (-not $DalamudLibPath -or -not (Test-Path (Join-Path $DalamudLibPath "Dalamud.dll"))) {
        throw "Supply -DalamudLibPath with the installed Dalamud API 15 Hooks directory."
    }
    # Wait for dotnet itself, not its persistent compiler server. Cache its handle
    # before waiting so Windows PowerShell retains the native exit code.
    $buildProcess = Start-Process -FilePath $dotnetExecutable -NoNewWindow -PassThru -ArgumentList @(
        "build", "AutoMarket.csproj", "-c", "Release", "--nologo", "-warnaserror", ('"-p:DalamudLibPath=' + $DalamudLibPath + '"')
    )
    $null = $buildProcess.Handle
    $buildProcess.WaitForExit()
    if ($buildProcess.ExitCode -ne 0) { throw "Plugin build failed." }
    if (-not $SkipTests) {
        $testProcess = Start-Process -FilePath $dotnetExecutable -NoNewWindow -PassThru -ArgumentList @(
            "run", "--project", "tests/AutoMarket.Checks.csproj", "-c", "Release", ('"-p:DalamudLibPath=' + $DalamudLibPath + '"'), "--", ('"' + (Join-Path $PSScriptRoot "verification.json") + '"')
        )
        $null = $testProcess.Handle
        $testProcess.WaitForExit()
        if ($testProcess.ExitCode -ne 0) { throw "Core checks failed." }
    }
    $output = Join-Path $PSScriptRoot "bin/Release/net10.0-windows"
    # The DLL triggers Dalamud's reload. Finish its dependency metadata first so
    # the loader never opens a deps.json that is still being overwritten.
    foreach ($name in @("AutoMarket.deps.json", "AutoMarket.pdb", "AutoMarket.dll")) {
        Copy-Item (Join-Path $output $name) (Join-Path $PSScriptRoot $name) -Force
    }
    $files = @("AutoMarket.dll", "AutoMarket.json", "AutoMarket.pdb", "AutoMarket.deps.json", "README.md", "LICENSE", "NOTICE.md", "LICENSES")
    $manifest = Get-Content "AutoMarket.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    $packageName = "AutoMarket-$(([Version]$manifest.AssemblyVersion).ToString(3)).zip"
    Compress-Archive -Path $files -DestinationPath $packageName -Force
    $hashes = @{}
    foreach ($name in @("AutoMarket.dll", "AutoMarket.json", $packageName)) {
        $hashes[$name] = (Get-FileHash $name -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $sdkOutput = [System.IO.Path]::GetTempFileName()
    try {
        $sdkProcess = Start-Process -FilePath $dotnetExecutable -NoNewWindow -PassThru -ArgumentList "--version" -RedirectStandardOutput $sdkOutput
        $null = $sdkProcess.Handle
        $sdkProcess.WaitForExit()
        if ($sdkProcess.ExitCode -ne 0) { throw "Could not read the .NET SDK version." }
        $sdkVersion = (Get-Content $sdkOutput -Raw).Trim()
    } finally { Remove-Item $sdkOutput -Force }
    [ordered]@{
        built_at_utc = [DateTime]::UtcNow.ToString("o")
        sdk = $sdkVersion
        dalamud_path = $DalamudLibPath
        dalamud_api = 15
        target_framework = "net10.0-windows"
        build_warnings = 0
        tests_run = (-not $SkipTests)
        game_tested = $false
        sha256 = $hashes
    } | ConvertTo-Json -Depth 5 | Set-Content -Path "build-info.json" -Encoding UTF8
    Write-Host "Built: $PSScriptRoot/AutoMarket.dll"
    Write-Host "Package: $PSScriptRoot/$packageName"
} finally { Pop-Location }
