#requires -Version 7.6
[CmdletBinding()]
param(
    [string]$DalamudLibPath = (Join-Path $env:APPDATA 'XIVLauncherCN/addon/Hooks/dev')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path "$PSScriptRoot/..").Path
$hooks = (Resolve-Path -LiteralPath $DalamudLibPath).Path
$api = [Reflection.AssemblyName]::GetAssemblyName("$hooks/Dalamud.dll").Version.Major
$rawRoot = 'https://raw.githubusercontent.com/krydom/DalamudPlugins/main'
$index = Join-Path $root 'pluginmaster.json'
$previous = @{}
if (Test-Path -LiteralPath $index) {
    foreach ($item in (Get-Content $index -Raw -Encoding UTF8 | ConvertFrom-Json)) {
        $previous[$item.InternalName] = $item
    }
}

function Invoke-ProjectChecks([string]$name, [string]$directory) {
    Push-Location -LiteralPath $directory
    try {
        & dotnet build "$name.csproj" -c Release --nologo -warnaserror "-p:DalamudLibPath=$hooks" "-p:PathMap=$directory=/_/$name" -p:DebugType=None -p:DebugSymbols=false
        if ($LASTEXITCODE -ne 0) { throw "Build failed for $name." }
        & dotnet run --project "tests/$name.Checks.csproj" -c Release "-p:DalamudLibPath=$hooks" -- "$directory/verification.json"
        if ($LASTEXITCODE -ne 0) { throw "Checks failed for $name." }
    } finally {
        Pop-Location
    }
}

function New-InstallArchive([string]$name, [string]$version, [string]$directory, [string]$output) {
    $bin = "$directory/bin/Release/net10.0-windows"
    $assembly = [Reflection.AssemblyName]::GetAssemblyName("$bin/$name.dll")
    if ($assembly.Name -cne $name -or $assembly.Version.ToString() -ne $version) {
        throw "$name manifest and assembly disagree."
    }
    # Only runtime files and license notices go into the installer.
    $files = [ordered]@{
        "$name.dll"       = "$bin/$name.dll"
        "$name.deps.json" = "$bin/$name.deps.json"
        "$name.json"      = "$directory/$name.json"
        'LICENSE'         = "$directory/LICENSE"
        'NOTICE.md'       = "$directory/NOTICE.md"
    }
    foreach ($file in (Get-ChildItem "$directory/LICENSES" -File | Sort-Object Name)) {
        if ($file.Extension -notin @('.txt','.LICENSE')) { throw "Unexpected license file $file" }
        $files["LICENSES/$($file.Name)"] = $file.FullName
    }

    $stream = [IO.MemoryStream]::new()
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, 'Create', $true)
        try {
            foreach ($path in $files.Keys) {
                $entry = $archive.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $sink = $entry.Open()
                try {
                    $data = [IO.File]::ReadAllBytes($files[$path])
                    $sink.Write($data, 0, $data.Length)
                } finally { $sink.Dispose() }
            }
        } finally { $archive.Dispose() }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
        if (Test-Path -LiteralPath $output) {
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream.ToArray()))
            if ($hash -ne (Get-FileHash -LiteralPath $output).Hash) { throw "$output already exists with different content. Increment the version." }
        } else {
            [IO.File]::WriteAllBytes($output, $stream.ToArray())
        }
    } finally { $stream.Dispose() }
}

$entries = @()
$hashes = @()
foreach ($name in @('AutoCarrot','AutoMarket','AutoRetainerCollect','AutoBeastmaster')) {
    $directory = (Resolve-Path -LiteralPath "$root/src/$name").Path
    $manifest = Get-Content "$directory/$name.json" -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    $version = $manifest.AssemblyVersion
    if ($manifest.InternalName -cne $name -or $version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or $manifest.DalamudApiLevel -ne $api) {
        throw "Invalid $name manifest or incompatible Dalamud API."
    }
    $path = "plugins/$name/$version.zip"
    $output = "$root/$path"
    $old = $previous[$name]
    if ($old -and [version]$version -lt [version]$old.AssemblyVersion) { throw "Version rollback for $name." }
    if ($old -and $old.AssemblyVersion -eq $version) {
        # Never replace published ZIPs with a rebuild of the same version.
        if (!(Test-Path -LiteralPath $output)) { throw "Missing archive $path." }
        $changedAt = $old.LastUpdate
    } else {
        Invoke-ProjectChecks $name $directory
        New-InstallArchive $name $version $directory $output
        $changedAt = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    }
    $manifest.DownloadLinkInstall = "$rawRoot/$path"
    $manifest.DownloadLinkUpdate = "$rawRoot/$path"
    $manifest.DownloadCount = 0
    $manifest.LastUpdate = $changedAt
    $entries += $manifest
    $hashes += (Get-FileHash -LiteralPath $output).Hash.ToLowerInvariant() + "  $path"
}

$json = (ConvertTo-Json -InputObject $entries -Depth 10).Replace([Environment]::NewLine, "`n")
[IO.File]::WriteAllText($index, $json + "`n")
[IO.File]::WriteAllText("$root/SHA256SUMS", ($hashes -join "`n") + "`n")
& "$PSScriptRoot/Test-Repository.ps1" -DalamudLibPath $hooks
