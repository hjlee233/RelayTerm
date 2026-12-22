#requires -Version 7.2
# Shared by the publisher and isolated filesystem tests.
function Get-RelayTermTag([version] $Version) {
    if ($Version.Revision -gt 0) { return "$Version" }
    if ($Version.Build -gt 0) { return $Version.ToString(3) }
    if ($Version.Minor -gt 0) { return $Version.ToString(2) }
    return $Version.Major.ToString()
}

function ConvertTo-RelayTermVersion([string] $Number) {
    $parts = $Number.Split('.')
    while ($parts.Count -lt 4) { $parts += '0' }
    return [version]($parts -join '.')
}

function Get-RelayTermArtifacts([string] $Dist) {
    # Only recognize product folders and the specific ZIP naming schemes we have shipped.
    foreach ($item in Get-ChildItem -LiteralPath $Dist -Force) {
        $name = $item.Name
        if ($item.PSIsContainer) {
            if ($name -notmatch '^RelayTerm(?:-Portable)?-v?\d+(?:\.\d+){0,3}$' -and
                $name -notin 'RelayTerm','RelayTerm-PEM','RelayTerm-Standalone','RelayTerm-Portable') { continue }
            if (!(Test-Path -LiteralPath (Join-Path $item.FullName 'RelayTerm.exe') -PathType Leaf)) { continue }
        } elseif ($name -notmatch '^RelayTerm(?:-Portable)?-v?\d+(?:\.\d+){0,3}-win-x64\.zip$' -and
            $name -notmatch '^RelayTerm(?:-Portable-(?:win-x64-(?:OpenSSH(?:-PEM)?|Sessions))|-win-x64)\.zip$') {
            continue
        }
        $version = if ($name -match '-v?(\d+(?:\.\d+){0,3})') { ConvertTo-RelayTermVersion $Matches[1] }
                   else { [version]'1.0.0.0' }
        [pscustomobject]@{
            Item = $item
            Version = $version
            Portable = $name.StartsWith('RelayTerm-Portable', [StringComparison]::OrdinalIgnoreCase)
        }
    }
}

# Only versioned outputs at the top of .build are managed. Never scan caches or old.
function Get-RelayTermPreviewArtifacts([string] $Build) {
    if (!(Test-Path -LiteralPath $Build)) { return }
    foreach ($item in Get-ChildItem -LiteralPath $Build -Force) {
        $number = '[0-9]+(?:\.[0-9]+){0,3}'
        if ($item.PSIsContainer) {
            if ($item.Name -notmatch "^preview-($number)$" -and
                $item.Name -notmatch "^(?:package|smoke)-($number)-[0-9a-f]{8}$") { continue }
        } elseif ($item.Name -notmatch "^github-($number)-verify\.zip$" -and
                  $item.Name -notmatch "^release-notes-($number)\.md$") { continue }
        $version = ConvertTo-RelayTermVersion $Matches[1]
        [pscustomobject]@{
            Item = $item
            Version = $version
            IsPreview = $item.Name -like 'preview-*'
        }
    }
}

function Assert-RelayTermTree([string] $Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        ($item.PSIsContainer -and (Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes ReparsePoint |
                                 Select-Object -First 1))) {
        throw "연결된 폴더 또는 파일을 이동할 수 없습니다. $Path"
    }
}

function Complete-RelayTermRelease {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Dist,
        [Parameter(Mandatory)] [string] $Stage,
        [Parameter(Mandatory)] [version] $Version,
        [switch] $IncludeStandard,
        [switch] $TestBuild
    )
    $ErrorActionPreference = 'Stop'
    $dist = (Resolve-Path -LiteralPath $Dist).Path
    $stage = (Resolve-Path -LiteralPath $Stage).Path
    $root = Split-Path $PSScriptRoot -Parent
    $build = Join-Path $root '.build'
    if ($TestBuild) {
        if ($IncludeStandard -or ($dist -ne $build -and !$dist.StartsWith("$build\", 'OrdinalIgnoreCase')) -or
            [IO.Path]::GetFileName($dist) -ne '.build' -or [IO.Path]::GetDirectoryName($stage) -ne $dist -or
            [IO.Path]::GetFileName($stage) -notmatch '^release-[0-9a-f]{32}$') {
            throw '테스트본은 .build 안의 전용 임시 폴더에서만 게시할 수 있습니다.'
        }
    } elseif (($dist -ne (Join-Path $root 'dist') -and !$dist.StartsWith("$build\", 'OrdinalIgnoreCase')) -or
        !$stage.StartsWith("$build\", 'OrdinalIgnoreCase') -or $dist -eq $stage -or
        $stage.StartsWith("$dist\", 'OrdinalIgnoreCase') -or $dist.StartsWith("$stage\", 'OrdinalIgnoreCase')) {
        throw '프로젝트 배포 경로와 임시 작업 경로를 확인하세요.'
    }
    foreach ($dir in $dist, $stage) {
        $parent = Get-Item -LiteralPath $dir
        while ($parent.FullName -ne $root) {
            if ($parent -isnot [IO.DirectoryInfo] -or $parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw "일반 폴더만 사용할 수 있습니다. $dir"
            }
            $parent = $parent.Parent
        }
    }
    $tag = Get-RelayTermTag $Version
    $target = ConvertTo-RelayTermVersion $Version.ToString()
    if ($TestBuild) {
        $existing = @(Get-RelayTermPreviewArtifacts $dist)
        if ($existing | Where-Object { $_.IsPreview -and $_.Version -ge $target }) {
            throw '같거나 더 높은 버전의 테스트본이 .build에 있습니다.'
        }
        $existing = @($existing | Where-Object Version -LT $target)
        $names = @("preview-$tag")
        $ready = Join-Path $stage "preview-$tag"
        $base = "RelayTerm-Portable-$tag"
        foreach ($part in "$base\RelayTerm.exe", "$base\portable.flag", "$base-win-x64.zip") {
            if (!(Test-Path -LiteralPath (Join-Path $ready $part) -PathType Leaf)) {
                throw "테스트본 구성이 누락되었습니다. $part"
            }
        }
    } else {
        $existing = @(Get-RelayTermArtifacts $dist)
        if ($existing | Where-Object Version -GE $target) { throw '같거나 더 높은 버전이 dist에 있습니다. 새 버전 번호를 확인하세요.' }
        # Always archive older releases of both kinds.
        $packages = @("RelayTerm-Portable-$tag")
        if ($IncludeStandard) { $packages += "RelayTerm-$tag" }
        $names = foreach ($base in $packages) {
            if (!(Test-Path -LiteralPath (Join-Path $stage "$base\RelayTerm.exe") -PathType Leaf) -or
                !(Test-Path -LiteralPath (Join-Path $stage "$base-win-x64.zip") -PathType Leaf)) {
                throw "배포 폴더 또는 ZIP이 준비되지 않았습니다. $base"
            }
            $base
            "$base-win-x64.zip"
        }
    }
    $archive = Join-Path $dist 'old'
    if (Test-Path -LiteralPath $archive) {
        $old = Get-Item -LiteralPath $archive -Force
        if (!$old.PSIsContainer -or $old.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "보관 경로는 일반 폴더여야 합니다. $archive"
        }
        if ($existing | Where-Object { Test-Path -LiteralPath (Join-Path $archive $_.Item.Name) }) {
            $archive = Join-Path $archive ("archive-{0:yyyyMMdd-HHmmss}-{1}" -f (Get-Date), [guid]::NewGuid().ToString('N').Substring(0,8))
        }
    }

    # Plan every move before changing dist. A destination must be a direct child of its intended directory.
    $plan = @(foreach ($name in $names) {
        [pscustomobject]@{ Source = Get-Item -LiteralPath (Join-Path $stage $name); Parent = $stage; Destination = $dist }
    })
    foreach ($entry in $existing) {
        $plan += [pscustomobject]@{ Source = $entry.Item; Parent = $dist; Destination = $archive }
    }
    foreach ($move in $plan) {
        $source = $move.Source.FullName
        $dest = [IO.Path]::GetFullPath((Join-Path $move.Destination $move.Source.Name))
        if ([IO.Path]::GetDirectoryName($source) -ne $move.Parent -or
            [IO.Path]::GetDirectoryName($dest) -ne $move.Destination -or
            !$dest.StartsWith("$dist\", 'OrdinalIgnoreCase') -or (Test-Path -LiteralPath $dest)) {
            throw "배포 대상 경로가 안전하지 않거나 이미 존재합니다. $dest"
        }
        Assert-RelayTermTree $source
    }

    if ($existing.Count) { [void][IO.Directory]::CreateDirectory($archive) }
    $completed = [Collections.Generic.Stack[object]]::new()
    try {
        foreach ($move in $plan) {
            $source = $move.Source.FullName
            $dest = Join-Path $move.Destination $move.Source.Name
            # Same-volume renames, never overwrite or merge existing folders.
            if ($move.Source.PSIsContainer) { [IO.Directory]::Move($source, $dest) }
            else { [IO.File]::Move($source, $dest) }
            $completed.Push($move)
        }
    } catch {
        while ($completed.Count) {
            $move = $completed.Pop()
            $dest = Join-Path $move.Destination $move.Source.Name
            try {
                if ($move.Source.PSIsContainer) { [IO.Directory]::Move($dest, $move.Source.FullName) }
                else { [IO.File]::Move($dest, $move.Source.FullName) }
            } catch { Write-Warning "자동 복구 실패. 원본을 확인하세요. $dest" }
        }
        throw
    }
    Write-Host "RelayTerm $tag 배포 완료. 이전 배포 항목 $($existing.Count)개 보관 경로 $archive"
}
