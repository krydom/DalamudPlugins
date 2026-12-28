#requires -Version 7.6
[CmdletBinding()]
param(
    [switch]$Online,
    [string]$DalamudLibPath = (Join-Path $env:APPDATA 'XIVLauncherCN/addon/Hooks/dev')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path "$PSScriptRoot/..").Path
$base = 'https://raw.githubusercontent.com/krydom/DalamudPlugins/main'
$hooks = (Resolve-Path -LiteralPath $DalamudLibPath).Path
$assembly = [Reflection.Assembly]::LoadFrom("$hooks/Dalamud.dll")
[void][Reflection.Assembly]::LoadFrom("$hooks/Mono.Cecil.dll")

function Read-Artifact([string]$path) {
    $bytes = [IO.File]::ReadAllBytes("$root/$path")
    if ($Online) {
        $web = Invoke-WebRequest -Uri "$base/$path" -TimeoutSec 30
        $remote = $web.RawContentStream.ToArray()
        if ([Linq.Enumerable]::SequenceEqual[byte]($bytes, $remote) -eq $false) {
            throw "Remote $path differs from this checkout."
        }
        $bytes = $remote
    }
    return ,$bytes
}

# Use the installed CN client's own manifest parser, validator and search scoring.
# This runs outside the game and never loads a plugin DLL for execution.
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$remoteType = $assembly.GetType('Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest', $true)
$repositoryType = $assembly.GetType('Dalamud.Plugin.Internal.Types.PluginRepository', $true)
$searchType = $assembly.GetType('Dalamud.Interface.Internal.Windows.PluginInstaller.PluginSearchQuery', $true)
$httpType = $assembly.GetType('Dalamud.Networking.Http.HappyHttpClient', $true)
$http = $httpType.GetConstructors($flags)[0].Invoke(@())
$repo = $repositoryType.GetConstructors($flags)[0].Invoke(@($http, "$base/pluginmaster.json", $true))
$validate = $repositoryType.GetMethod('IsValidManifest', $flags)
$score = $searchType.GetMethod('GetScore', $flags)
$json = [Text.Encoding]::UTF8.GetString((Read-Artifact 'pluginmaster.json'))
$items = [Newtonsoft.Json.JsonConvert]::DeserializeObject($json, $remoteType.MakeArrayType())
$expected = @{
    AutoCarrot = '新月岛'
    AutoMarket = '改价'
    AutoRetainerCollect = '自动收放'
    AutoBeastmaster = @('驯兽师', '练级', '抓怪', '图鉴')
}
$sums = [Text.Encoding]::UTF8.GetString((Read-Artifact 'SHA256SUMS')) -split '\r?\n'
if ($items.Length -ne $expected.Count) { throw 'Incorrect number of plugins.' }

foreach ($p in $items) {
    $id = $p.InternalName
    $version = $p.AssemblyVersion.ToString()
    $path = "plugins/$id/$version.zip"
    if (!$expected.ContainsKey($id) -or !$validate.Invoke($repo, @($p)) -or $p.IsHide -or $p.IsTestingExclusive -or
        $p.DalamudApiLevel -ne $assembly.GetName().Version.Major -or $p.ApplicableVersion.ToString() -ne 'any' -or
        $p.DownloadLinkInstall -cne "$base/$path" -or $p.DownloadLinkUpdate -cne "$base/$path") {
        throw "Invalid entry for $id."
    }
    $queries = @('krydom', $id) + @($expected[$id])
    foreach ($term in $queries) {
        $query = $searchType.GetConstructors($flags)[0].Invoke(@($term))
        if ($score.Invoke($query, @($p)) -le 0) { throw "No search match for $term in $id." }
    }
    $expected.Remove($id)
    $bytes = Read-Artifact $path
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    if ("$hash  $path" -cnotin $sums) { throw "SHA-256 mismatch for $id." }

    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes), 'Read')
    try {
        $required = @("$id.dll", "$id.deps.json", "$id.json", 'LICENSE', 'NOTICE.md')
        $required += Get-ChildItem "$root/src/$id/LICENSES" -File | ForEach-Object { "LICENSES/$($_.Name)" }
        if (Compare-Object $required $zip.Entries.FullName -CaseSensitive) { throw "Unexpected ZIP contents for $id." }
        foreach ($entry in $zip.Entries) {
            $ms = [IO.MemoryStream]::new()
            $stream = $entry.Open()
            try { $stream.CopyTo($ms) } finally { $stream.Dispose() }
            if ($entry.FullName -eq "$id.dll") {
                $ms.Position = 0
                $dll = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ms)
                try {
                    if ($dll.Name.Name -cne $id -or $dll.Name.Version -ne $p.AssemblyVersion) { throw "Wrong assembly for $id." }
                    $apiRef = $dll.MainModule.AssemblyReferences | Where-Object Name -eq 'Dalamud'
                    if ($apiRef.Version.Major -ne $p.DalamudApiLevel) { throw "API mismatch for $id." }
                    if ($id -eq 'AutoBeastmaster') {
                        foreach ($file in @('Bestiary.json', 'Camps.json')) {
                            $resource = $dll.MainModule.Resources | Where-Object Name -CEQ "ABM.$file"
                            $data = [IO.File]::ReadAllBytes("$root/src/$id/Data/$file")
                            if (!$resource -or ![Linq.Enumerable]::SequenceEqual[byte]($data, $resource.GetResourceData())) {
                                throw "Packaged $file does not match source."
                            }
                        }
                    }
                } finally { $dll.Dispose() }
            } elseif ($entry.FullName -eq "$id.deps.json") {
                $deps = [Text.Encoding]::UTF8.GetString($ms.ToArray()) | ConvertFrom-Json -AsHashtable
                if (!$deps.libraries.Contains("$id/$version")) { throw "Dependency version mismatch for $id." }
            } else {
                $source = [IO.File]::ReadAllBytes("$root/src/$id/$($entry.FullName)")
                if (![Linq.Enumerable]::SequenceEqual[byte]($source, $ms.ToArray())) { throw "Packaged $($entry.FullName) does not match source." }
            }
            $ms.Dispose()
        }
    } finally { $zip.Dispose() }
    Write-Host "OK  $id $version  API $($p.DalamudApiLevel)  $($queries -join ' / ')  $hash"
}
$http.SharedHttpClient.Dispose()
