[CmdletBinding()]
param(
    [string] $DalamudLibPath = (Join-Path $env:APPDATA 'XIVLauncherCN/addon/Hooks/dev'),
    [string] $SqPack
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $lib = (Resolve-Path -LiteralPath $DalamudLibPath).Path
    if (-not (Test-Path -LiteralPath (Join-Path $lib 'Dalamud.dll'))) { throw '缺少国服卫月 API 15 依赖' }
    dotnet build AutoBeastmaster.csproj -c Release --nologo -warnaserror "-p:DalamudLibPath=$lib"
    if ($LASTEXITCODE -ne 0) { throw '编译失败' }
    dotnet run -c Release --project tests/AutoBeastmaster.Checks.csproj
    if ($LASTEXITCODE -ne 0) { throw '离线回归测试失败' }
    if ($SqPack) {
        $dataDir=(Resolve-Path -LiteralPath $SqPack).Path
        dotnet run -c Release --project tools/CheckGame.csproj "-p:DalamudLibPath=$lib" -- $dataDir
        if ($LASTEXITCODE -ne 0) { throw '国服客户端表校验未通过' }
    }
    $manifest=Get-Content -Raw -Encoding utf8 AutoBeastmaster.json | ConvertFrom-Json
    $release='bin/Release/net10.0-windows'
    $dll=[System.Reflection.AssemblyName]::GetAssemblyName((Resolve-Path "$release/AutoBeastmaster.dll").Path)
    if ($dll.Name -ne $manifest.InternalName -or $dll.Version.ToString() -ne $manifest.AssemblyVersion -or $manifest.DalamudApiLevel -ne 15) {
        throw '名称、版本或 API 不一致'
    }
    $runtime=@('AutoBeastmaster.dll','AutoBeastmaster.json','AutoBeastmaster.deps.json')
    foreach ($file in $runtime) {
        if ($file -ne 'AutoBeastmaster.json') {Copy-Item -LiteralPath "$release/$file" -Destination $PSScriptRoot -Force}
    }
    $common=@('README.md','NOTICE.md','LICENSE')+@(Get-ChildItem -LiteralPath LICENSES -File -Filter '*.txt' | ForEach-Object {"LICENSES/$($_.Name)"})
    $source=@('AutoBeastmaster.csproj','AutoBeastmaster.json','build.ps1','.gitignore','.editorconfig','tests/Program.cs','tests/AutoBeastmaster.Checks.csproj','tools/build_data.py','tools/CheckGame.cs','tools/CheckGame.csproj','Data/Bestiary.json','Data/Camps.json')
    $source+=@(Get-ChildItem -LiteralPath src -Recurse -File -Filter '*.cs' | ForEach-Object {[IO.Path]::GetRelativePath($PSScriptRoot,$_.FullName).Replace('\','/')})
    $name="AutoBeastmaster-$($manifest.AssemblyVersion)"
    function Write-PluginArchive([string] $FileName,[string[]] $Entries) {
        $out=Join-Path $PSScriptRoot $FileName
        $stream=[IO.File]::Create($out)
        try {
            $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
            try {
                foreach ($entry in ($Entries | Sort-Object -Unique)) {
                    $src=(Resolve-Path -LiteralPath $entry).Path
                    $added=$zip.CreateEntry($entry,[IO.Compression.CompressionLevel]::Optimal)
                    $added.LastWriteTime=[DateTimeOffset]::new([DateTime]::SpecifyKind((Get-Item -LiteralPath AutoBeastmaster.json).LastWriteTime,[DateTimeKind]::Unspecified),[TimeSpan]::Zero)
                    $dest=$added.Open()
                    try {
                        $inputFile=[IO.File]::OpenRead($src)
                        try { $inputFile.CopyTo($dest) } finally { $inputFile.Dispose() }
                    } finally { $dest.Dispose() }
                }
            } finally { $zip.Dispose() }
        } finally { $stream.Dispose() }
        $check=[IO.Compression.ZipFile]::OpenRead($out)
        try {
            if ($check.Entries.Count -ne $Entries.Count) {throw "文件数量不一致 $FileName"}
            foreach ($item in $check.Entries) {
                if ($item.FullName -notin $Entries) {throw "打包范围错误 $($item.FullName)"}
                $read=$item.Open()
                try { $hash=[Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($read)) }
                finally { $read.Dispose() }
                if ($hash -ne (Get-FileHash -Algorithm SHA256 -LiteralPath $item.FullName).Hash) {throw "内容不一致 $($item.FullName)"}
            }
        } finally { $check.Dispose() }
        Write-Host "Verified $FileName ($($Entries.Count) files)"
    }
    Write-PluginArchive "$name.zip" ($runtime+$common)
    Write-PluginArchive "$name-source.zip" ($source+$common)
    @("$name.zip","$name-source.zip",'AutoBeastmaster.dll') | ForEach-Object {
        $hash=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $_"
    } | Set-Content -Encoding ascii SHA256SUMS
    Get-Content SHA256SUMS
} finally { Pop-Location }
