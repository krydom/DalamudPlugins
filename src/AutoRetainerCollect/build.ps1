param([string]$DalamudLibPath = "")
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
Push-Location $PSScriptRoot
try {
    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnetExecutable = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path ([Environment]::GetFolderPath("ProgramFiles")) "dotnet/dotnet.exe" }
    if (-not (Test-Path $dotnetExecutable)) { throw "Install the .NET 10 SDK before building." }
    if (-not $DalamudLibPath) {
        foreach ($launcher in @("XIVLauncherCN", "XIVLauncher")) {
            $candidate = Join-Path $env:APPDATA "$launcher/addon/Hooks/dev"
            if (Test-Path (Join-Path $candidate "Dalamud.dll")) { $DalamudLibPath = $candidate; break }
        }
    }
    if (-not $DalamudLibPath -or -not (Test-Path (Join-Path $DalamudLibPath "Dalamud.dll"))) {
        throw "Supply -DalamudLibPath with your installed Dalamud API 15 Hooks directory."
    }
    function Invoke-Dotnet([string[]]$Arguments) {
        $process = Start-Process -FilePath $dotnetExecutable -NoNewWindow -PassThru -ArgumentList $Arguments
        $null = $process.Handle
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "dotnet failed (exit $($process.ExitCode))." }
    }
    Invoke-Dotnet @("build", "AutoRetainerCollect.csproj", "-c", "Release", "--nologo", "-warnaserror", ('"-p:DalamudLibPath=' + $DalamudLibPath + '"'))
    Invoke-Dotnet @("build", "tests/AutoRetainerCollect.Checks.csproj", "-c", "Release", "--nologo", "-warnaserror")
    Invoke-Dotnet @("run", "--project", "tests/AutoRetainerCollect.Checks.csproj", "-c", "Release", "--no-build", "--", ('"' + (Join-Path $PSScriptRoot "verification.json") + '"'))

    $manifest = Get-Content "AutoRetainerCollect.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    $version = ([Version]$manifest.AssemblyVersion).ToString(3)
    $output = Join-Path $PSScriptRoot "bin/Release/net10.0-windows"
    $assemblyVersion = [System.Reflection.AssemblyName]::GetAssemblyName((Join-Path $output "AutoRetainerCollect.dll")).Version
    if ($assemblyVersion.ToString() -ne $manifest.AssemblyVersion) { throw "Assembly and manifest versions differ." }

    # The main DLL triggers Dalamud's development-plugin reload. Write metadata first.
    foreach ($name in @("AutoRetainerCollect.deps.json", "AutoRetainerCollect.pdb", "AutoRetainerCollect.dll")) {
        Copy-Item (Join-Path $output $name) (Join-Path $PSScriptRoot $name) -Force
    }

    $staging = Join-Path ([System.IO.Path]::GetTempPath()) ("AutoRetainerCollect-package-" + [Guid]::NewGuid())
    try {
        $source = Join-Path $staging "Source"
        $null = New-Item $source -ItemType Directory -Force
        foreach ($file in @("AutoRetainerCollect.csproj", "AutoRetainerCollect.json", "build.ps1", "README.md", "NOTICE.md", "LICENSE", ".gitignore", "verification.json")) {
            Copy-Item $file (Join-Path $source $file)
        }
        Copy-Item "src" (Join-Path $source "src") -Recurse
        Copy-Item "LICENSES" (Join-Path $source "LICENSES") -Recurse
        $null = New-Item (Join-Path $source "tests") -ItemType Directory
        Copy-Item "tests/*.cs", "tests/*.csproj" (Join-Path $source "tests")
        $sourceZip = "AutoRetainerCollect-$version-source.zip"
        Compress-Archive -Path (Join-Path $source "*") -DestinationPath $sourceZip -Force
        foreach ($file in @("AutoRetainerCollect.dll", "AutoRetainerCollect.json", "AutoRetainerCollect.pdb", "AutoRetainerCollect.deps.json", "README.md", "NOTICE.md", "LICENSE", "verification.json")) {
            Copy-Item $file (Join-Path $staging $file)
        }
        Copy-Item "LICENSES" (Join-Path $staging "LICENSES") -Recurse
        $package = "AutoRetainerCollect-$version.zip"
        Compress-Archive -Path (Join-Path $staging "*") -DestinationPath $package -Force
    } finally {
        if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
    }
    $hashes = @{}
    foreach ($file in @("AutoRetainerCollect.dll", "AutoRetainerCollect.json", "AutoRetainerCollect.deps.json", $package, $sourceZip)) {
        $hashes[$file] = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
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
        version = $manifest.AssemblyVersion
        sdk = $sdkVersion
        dalamud_path = $DalamudLibPath
        dalamud_api = 15
        target_framework = "net10.0-windows"
        build_warnings = 0
        tests = (Get-Content "verification.json" -Raw | ConvertFrom-Json)
        game_tested = $false
        sha256 = $hashes
    } | ConvertTo-Json -Depth 6 | Set-Content "build-info.json" -Encoding UTF8
    Write-Host "Built: $PSScriptRoot/AutoRetainerCollect.dll"
    Write-Host "Package: $PSScriptRoot/$package"
    Write-Host "Source: $PSScriptRoot/$sourceZip"
} finally { Pop-Location }
