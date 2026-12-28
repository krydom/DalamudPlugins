param([string]$DalamudLibPath = "", [string]$DailyRoutinesPath = "")
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
Push-Location $PSScriptRoot
try {
    $found = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnetExecutable = if ($found) { $found.Source } else { Join-Path ([Environment]::GetFolderPath("ProgramFiles")) "dotnet/dotnet.exe" }
    if (-not (Test-Path $dotnetExecutable)) { throw "Install the .NET 10 SDK." }
    if (-not $DalamudLibPath) {
        $DalamudLibPath = @(
            (Join-Path $env:APPDATA "XIVLauncherCN/addon/Hooks/dev"),
            (Join-Path $env:APPDATA "XIVLauncher/addon/Hooks/dev")
        ) | Where-Object { Test-Path (Join-Path $_ "Dalamud.dll") } | Select-Object -First 1
    }
    if (-not $DalamudLibPath -or -not (Test-Path (Join-Path $DalamudLibPath "Dalamud.dll"))) {
        throw "Supply -DalamudLibPath pointing at the installed API 15 Hooks directory."
    }
    function Invoke-Dotnet([string[]]$Arguments) {
        $process = Start-Process -FilePath $dotnetExecutable -NoNewWindow -PassThru -ArgumentList $Arguments
        $null = $process.Handle
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "dotnet failed with exit code $($process.ExitCode)." }
    }
    Invoke-Dotnet @("build", "AutoCarrot.csproj", "-c", "Release", "--nologo", "-warnaserror", ('"-p:DalamudLibPath=' + $DalamudLibPath + '"'))
    $checkArguments = @("run", "--project", "tests/AutoCarrot.Checks.csproj", "-c", "Release", "--", ('"' + (Join-Path $PSScriptRoot "verification.json") + '"'))
    if ($DailyRoutinesPath) {
        $DailyRoutinesPath = (Resolve-Path $DailyRoutinesPath).Path
        $checkArguments += @(('"' + $DailyRoutinesPath + '"'), ('"' + $DalamudLibPath + '"'))
    }
    Invoke-Dotnet $checkArguments
    $output = "bin/Release/net10.0-windows"
    foreach ($name in @("AutoCarrot.dll", "AutoCarrot.pdb", "AutoCarrot.deps.json")) {
        Copy-Item (Join-Path $output $name) $name -Force
    }
    $manifest = Get-Content "AutoCarrot.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    $version = ([Version]$manifest.AssemblyVersion).ToString(3)
    $sourcePackage = "AutoCarrot-$version-source.zip"
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    function Write-Package([string]$Destination, [string[]]$Paths) {
        if (Test-Path $Destination) { Remove-Item $Destination -Force }
        $archive = [System.IO.Compression.ZipFile]::Open((Join-Path $PSScriptRoot $Destination), [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($relative in $Paths) {
                $item = Get-Item (Join-Path $PSScriptRoot $relative)
                $files = if ($item.PSIsContainer) { Get-ChildItem $item.FullName -File -Recurse } else { @($item) }
                foreach ($file in $files) {
                    $entry = $file.FullName.Substring($PSScriptRoot.Length + 1).Replace('\', '/')
                    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry) | Out-Null
                }
            }
        } finally { $archive.Dispose() }
    }
    Write-Package $sourcePackage @("src", "Data", "tools/optimize-route.py", "tools/optimize-treasure-route.py", "tools/route-requirements.txt", "tests/Program.cs", "tests/TreasureChecks.cs", "tests/CarrotLandingChecks.cs", "tests/CarrotDetourChecks.cs", "tests/GroundDetourChecks.cs", "tests/CarrotReadinessChecks.cs", "tests/EntryTreasureChecks.cs", "tests/AetheryteApproachChecks.cs", "tests/AutoCarrot.Checks.csproj", "AutoCarrot.csproj", "AutoCarrot.json", "build.ps1", "README.md", "NOTICE.md", "LICENSE", "LICENSES")
    $package = "AutoCarrot-$version.zip"
    Write-Package $package @("AutoCarrot.dll", "AutoCarrot.pdb", "AutoCarrot.deps.json", "AutoCarrot.json", "README.md", "NOTICE.md", "LICENSE", "LICENSES", "verification.json", $sourcePackage)
    $hashes = [ordered]@{}
    foreach ($file in @("AutoCarrot.dll", "AutoCarrot.json", "Data/south-horn.carrots.json", "Data/south-horn.route.json", "Data/south-horn.treasures.json", "Data/south-horn.treasure-route.json", $package, $sourcePackage)) {
        $hashes[$file] = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $checks = Get-Content "verification.json" -Raw | ConvertFrom-Json
    [ordered]@{
        built_at_utc = [DateTime]::UtcNow.ToString("o")
        dalamud_path = $DalamudLibPath
        inspected_dr_path = $DailyRoutinesPath
        dalamud_api = 15
        target_framework = "net10.0-windows"
        version = $manifest.AssemblyVersion
        build_warnings = 0
        scenarios = $checks.scenarios
        assertions = $checks.assertions
        skipped_checks = @($checks.skipped_checks)
        game_tested = $false
        sha256 = $hashes
    } | ConvertTo-Json -Depth 5 | Set-Content "build-info.json" -Encoding UTF8
    Write-Host "Built $package and $sourcePackage"
} finally { Pop-Location }
