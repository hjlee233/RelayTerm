#requires -Version 7.2
[CmdletBinding()]
param([string] $OpenSshZip, [switch] $Preview, [switch] $IncludeStandard)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseLayout.ps1')
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'RelayTerm\RelayTerm.csproj'
$dist = Join-Path $root 'dist'
$build = Join-Path $root '.build'
$version = [version]([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$tag = Get-RelayTermTag $version
$portable = "RelayTerm-Portable-$tag"

function Invoke-ReleaseDotnet {
    $homeBefore = $env:DOTNET_CLI_HOME
    $cacheBefore = $env:NUGET_PACKAGES
    try {
        if (!$homeBefore) { $env:DOTNET_CLI_HOME = $build }
        $cache = Join-Path $build 'packages'
        if (!$cacheBefore -and (Test-Path -LiteralPath $cache -PathType Container)) { $env:NUGET_PACKAGES = $cache }
        & dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) 실패 ($LASTEXITCODE)" }
    } finally {
        $env:DOTNET_CLI_HOME = $homeBefore
        $env:NUGET_PACKAGES = $cacheBefore
    }
}

# Build from the working files, including new source and assets that are not committed yet.
function Copy-RelayTermPreviewSource([string] $Source, [string] $Destination) {
    $paths = @('RelayTerm','RelayTerm.Tests','RelayTerm.UiTests','scripts','docs','LICENSE','README.md','AGENTS.md','.gitignore','.gitattributes')
    $files = git -C $Source -c core.quotepath=false ls-files --cached --others --exclude-standard -- @paths
    if ($LASTEXITCODE -ne 0 -or !$files) { throw '테스트본 작업 사본에 포함할 파일을 확인할 수 없습니다.' }
    foreach ($file in $files) {
        $path = Join-Path $Source $file
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $copy = [IO.Path]::GetFullPath((Join-Path $Destination $file))
        if (!$copy.StartsWith("$Destination\", 'OrdinalIgnoreCase')) { throw "작업 사본 경로 오류. $file" }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy))
        [IO.File]::Copy($path, $copy)
    }
}

# Import only the pinned client and its notices. Never copy local session data into a release.
function Add-RelayTermPortableAssets([string] $Source, [string] $Output) {
    if (!$Source) {
        $Source = Join-Path $build 'OpenSSH-Win64-10.4.0.0p1.zip'
        if (!(Test-Path -LiteralPath $Source)) {
            $uri = 'https://github.com/PowerShell/Win32-OpenSSH/releases/download/10.4.0.0p1-Preview/OpenSSH-Win64.zip'
            Invoke-WebRequest -Uri $uri -OutFile $Source
        }
    }
    $Source = (Resolve-Path -LiteralPath $Source).Path
    if ((Get-FileHash -LiteralPath $Source).Hash -ne 'B67FF8BECD203502190EC42AC7787C24C2CD3325ED7700485FE7A1C83D2A7957') {
        throw 'OpenSSH-Win64.zip SHA-256 mismatch.'
    }
    $ssh = New-Item -ItemType Directory -Path (Join-Path $Output 'OpenSSH')
    $zip = [IO.Compression.ZipFile]::OpenRead($Source)
    try {
        foreach ($file in 'ssh.exe','libcrypto.dll','LICENSE.txt','NOTICE.txt') {
            $entry = $zip.GetEntry("OpenSSH-Win64/$file")
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $ssh.FullName $file), $false)
        }
    } finally { $zip.Dispose() }

    $assets = Get-Content -Raw -LiteralPath (Join-Path $root 'RelayTerm/obj/project.assets.json') | ConvertFrom-Json -AsHashtable
    $runtime = $assets.project.frameworks.Values.downloadDependencies |
        Where-Object name -EQ 'Microsoft.NETCore.App.Runtime.win-x64' | Select-Object -First 1
    if (!$runtime -or $runtime.version -notmatch '^\[([0-9.]+),') { throw 'Cannot identify .NET runtime.' }
    $runtimeId = "microsoft.netcore.app.runtime.win-x64/$($Matches[1])"
    $package = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $runtimeId } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$package) { throw 'Runtime notices missing from NuGet cache.' }
    foreach ($name in 'LICENSE','THIRD-PARTY-NOTICES') {
        Copy-Item -LiteralPath (Join-Path $package "$name.TXT") -Destination (Join-Path $Output "DOTNET-$name.txt")
    }
    Set-Content -LiteralPath (Join-Path $Output 'portable.flag') -Value 'RelayTerm Portable' -Encoding ascii
    [void][IO.Directory]::CreateDirectory((Join-Path $Output 'Config'))
    [void][IO.Directory]::CreateDirectory((Join-Path $Output 'Keys'))
}

function New-VerifiedReleaseZip([string] $Folder) {
    Assert-RelayTermTree $Folder
    $exe = Get-Item -LiteralPath (Join-Path $Folder 'RelayTerm.exe')
    if ([version]$exe.VersionInfo.FileVersion -ne (ConvertTo-RelayTermVersion $version.ToString())) {
        throw '실행 파일 버전이 프로젝트와 다릅니다.'
    }
    $files = @(Get-ChildItem -LiteralPath $Folder -File -Recurse -Force)
    if ($files | Where-Object { $_.Name -match '^(Theme|MatrixText)\.txt$|^(RelayTerm|KeyLinks)\.json$|\.(pem|key|ppk|dpapi|pdb|bak|ini|pfx|log|tmp)$' }) {
        throw '배포할 수 없는 개인 설정이나 파일이 포함되어 있습니다.'
    }
    $themes = @('Themes/Enterprise.json','Themes/Cyberpunk.json','Themes/Matrix.json',
        'Themes/Jarvis.json','Themes/Jarvis.png','docs/Jarvis-preview.png',
        'docs/DesignGuide.md','docs/Vanguard.json','docs/Vanguard-preview.png')
    foreach ($required in @('LICENSE','README.md','THIRD-PARTY-NOTICES.txt') + $themes) {
        if (!(Test-Path -LiteralPath (Join-Path $Folder $required) -PathType Leaf)) { throw "Missing $required" }
    }
    if ($Folder -eq $portableOut) {
        $allowed = @('RelayTerm.exe','LICENSE','THIRD-PARTY-NOTICES.txt','README.md','portable.flag',
            'DOTNET-LICENSE.txt','DOTNET-THIRD-PARTY-NOTICES.txt','docs/Cyberpunk.png','OpenSSH/ssh.exe','OpenSSH/libcrypto.dll',
            'OpenSSH/LICENSE.txt','OpenSSH/NOTICE.txt') + $themes
        $names = @($files | ForEach-Object { [IO.Path]::GetRelativePath($Folder, $_.FullName).Replace('\','/') })
        if (Compare-Object $allowed $names) { throw 'Unexpected or missing portable files.' }
    }
    $zipPath = "$Folder-win-x64.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($Folder, $zipPath, 'Optimal', $true, [Text.Encoding]::UTF8)
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        if (@($zip.Entries | Where-Object Name -NE '').Count -ne $files.Count) { throw 'ZIP 파일 수 불일치' }
        foreach ($file in $files) {
            $entry = $zip.GetEntry([IO.Path]::GetRelativePath((Split-Path $Folder -Parent), $file.FullName).Replace('\','/'))
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw 'ZIP 파일 내용 불일치' }
        }
        Write-Host "$(Split-Path $zipPath -Leaf) 검증 완료 ($($files.Count)개 파일)"
    } finally { $zip.Dispose() }
}

foreach ($dir in $dist, $build) {
    if ((Test-Path -LiteralPath $dir) -and (Get-Item -LiteralPath $dir -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "배포 작업 폴더에 링크를 사용할 수 없습니다. $dir"
    }
}
$target = ConvertTo-RelayTermVersion $version.ToString()
if ($IncludeStandard) {
    $previous = @(if (Test-Path -LiteralPath $dist) { Get-RelayTermArtifacts $dist })
    $blocked = @($previous | Where-Object Version -GE $target)
} else {
    $dist = $build
    $previous = @(Get-RelayTermPreviewArtifacts $build)
    $blocked = @($previous | Where-Object { $_.IsPreview -and $_.Version -ge $target })
    $previous = @($previous | Where-Object Version -LT $target)
}
if ($Preview) {
    Write-Host "예정 버전 $tag / 대상 $dist"
    if ($blocked.Count) { Write-Host '같거나 더 높은 버전이 이미 있습니다. 배포 및 이동을 하지 않습니다.'; return }
    if ($IncludeStandard) {
        Write-Host "생성 예정  $portable-win-x64.zip"
        Write-Host "생성 예정  RelayTerm-$tag-win-x64.zip"
    } else { Write-Host "생성 예정  preview-$tag\$portable-win-x64.zip 및 실행 폴더" }
    foreach ($entry in $previous) { Write-Host "old로 이동 예정  $($entry.Item.Name)" }
    return
}
if ($blocked.Count) { throw "같거나 더 높은 버전이 있습니다. RelayTerm.csproj의 Version을 확인하세요. $dist" }
$stage = (New-Item -ItemType Directory -Path (Join-Path $build ("release-" + [guid]::NewGuid().ToString('N')))).FullName
try {
    if (!$IncludeStandard) {
        $snapshot = Join-Path $stage 'source'
        Copy-RelayTermPreviewSource $root $snapshot
        $root = $snapshot
        $project = Join-Path $root 'RelayTerm\RelayTerm.csproj'
    }
    $portableOut = Join-Path $stage $portable
    Write-Host "RelayTerm $tag 배포 준비  $stage"
    $common = @('-c','Release','--no-restore','-r','win-x64','-p:UseSharedCompilation=false')
    Invoke-ReleaseDotnet restore $project -r win-x64 '-p:SelfContained=true' --locked-mode
    if ($IncludeStandard) {
        $normalOut = Join-Path $stage "RelayTerm-$tag"
        Invoke-ReleaseDotnet publish $project @common --self-contained false -o $normalOut
        New-VerifiedReleaseZip $normalOut
    }
    Invoke-ReleaseDotnet publish $project @common --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableSingleFileAnalyzer=false' '-p:EnableCompressionInSingleFile=false' -o $portableOut
    Add-RelayTermPortableAssets $OpenSshZip $portableOut
    New-VerifiedReleaseZip $portableOut

    if ($IncludeStandard) {
        [void][IO.Directory]::CreateDirectory($dist)
        Complete-RelayTermRelease -Dist $dist -Stage $stage -Version $version -IncludeStandard
    } else {
        $ready = (New-Item -ItemType Directory -Path (Join-Path $stage "preview-$tag")).FullName
        $copy = Join-Path $ready "$portable-win-x64.zip"
        Copy-Item -LiteralPath "$portableOut-win-x64.zip" -Destination $copy
        $hash = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
        if ($hash -ne (Get-FileHash -LiteralPath "$portableOut-win-x64.zip" -Algorithm SHA256).Hash) {
            throw '테스트본 ZIP 복사본의 SHA-256이 일치하지 않습니다.'
        }
        [IO.Compression.ZipFile]::ExtractToDirectory($copy, $ready)
        Complete-RelayTermRelease -Dist $build -Stage $stage -Version $version -TestBuild
        Write-Host "테스트본  $build\preview-$tag\$portable-win-x64.zip"
        Write-Host "SHA-256  $hash"
    }
} finally {
    # Never remove a prior build, its archive or another invocation's workspace.
    if (!$IncludeStandard) {
        try {
            $resolved = (Resolve-Path -LiteralPath $stage).Path
            if ([IO.Path]::GetDirectoryName($resolved) -ne $build -or
                [IO.Path]::GetFileName($resolved) -notmatch '^release-[0-9a-f]{32}$' -or
                (Get-Item -LiteralPath $build -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw "임시 작업 경로를 확인하세요. $resolved"
            }
            Assert-RelayTermTree $resolved
            Remove-Item -LiteralPath $resolved -Recurse -Force
        } catch { Write-Warning "테스트본 임시 작업 폴더를 정리하지 못했습니다. $stage ($_)" }
    }
}
