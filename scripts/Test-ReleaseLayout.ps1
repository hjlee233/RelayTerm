#requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseLayout.ps1')

$testRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '.build' ("release-layout-" + [guid]::NewGuid().ToString('N'))

function New-TestRelease($Root, $Tag, $Marker, [switch]$Incomplete, [switch]$PortableOnly) {
    foreach ($name in "RelayTerm-$Tag", "RelayTerm-Portable-$Tag") {
        if ($PortableOnly -and $name -eq "RelayTerm-$Tag") { continue }
        $folder = New-Item -ItemType Directory -Path (Join-Path $Root $name)
        Set-Content -LiteralPath (Join-Path $folder.FullName 'RelayTerm.exe') -Value $Marker
        if (!$Incomplete -or $name -notlike '*Portable*') {
            Set-Content -LiteralPath (Join-Path $Root "$name-win-x64.zip") -Value $Marker
        }
    }
}

function Assert-TestRelease($Root, $Tag, $Marker, [switch]$PortableOnly) {
    foreach ($name in "RelayTerm-$Tag", "RelayTerm-Portable-$Tag") {
        if ($PortableOnly -and $name -eq "RelayTerm-$Tag") {
            if ((Test-Path -LiteralPath (Join-Path $Root $name)) -or
                (Test-Path -LiteralPath (Join-Path $Root "$name-win-x64.zip"))) { throw 'Unexpected standard release' }
            continue
        }
        foreach ($item in "$name/RelayTerm.exe", "$name-win-x64.zip") {
            if ((Get-Content -LiteralPath (Join-Path $Root $item)) -cne $Marker) {
                throw "Unexpected release content in $Root/$item"
            }
        }
    }
}

function Get-TestSnapshot($Root) {
    (Get-ChildItem -LiteralPath $Root -Force -Recurse | Sort-Object FullName | ForEach-Object {
        $_.FullName
        if (!$_.PSIsContainer) { Get-Content -LiteralPath $_.FullName -Raw }
    }) -join "`n"
}

foreach ($case in 'portable', 'archive', 'collision', 'extra-standard', 'missing-standard', 'incomplete', 'same', 'higher', 'locked') {
    $fixture = Join-Path $testRoot $case
    $dist = (New-Item -ItemType Directory -Path (Join-Path $fixture 'dist')).FullName
    $stage = (New-Item -ItemType Directory -Path (Join-Path $fixture 'stage')).FullName
    $old = Join-Path $dist 'old'
    $version = if ($case -eq 'portable') { [version]'0.2.0' } else { [version]'7.0.0' }
    $tag = if ($case -eq 'portable') { '0.2' } else { '7' }
    $previous = if ($case -eq 'portable') { '0.1' } else { '6' }
    $both = $case -in 'archive', 'missing-standard'
    New-TestRelease $stage $tag 'new' -Incomplete:($case -eq 'incomplete') -PortableOnly:($case -notin 'archive', 'extra-standard')
    New-TestRelease $dist $previous 'previous'
    $notes = New-Item -ItemType Directory -Path (Join-Path $dist 'RelayTerm-notes')
    Set-Content -LiteralPath (Join-Path $notes.FullName 'readme.txt') -Value 'notes'
    Set-Content -LiteralPath (Join-Path $dist 'unrelated.zip') -Value 'other'
    switch ($case) {
        'portable' {
            foreach ($name in 'Config','Keys') {
                $folder = New-Item -ItemType Directory -Path (Join-Path $dist "RelayTerm-Portable-0.1/$name")
                Set-Content -LiteralPath (Join-Path $folder.FullName 'fixture.txt') -Value 'local only'
            }
        }
        'archive'   {
            New-TestRelease $dist 4 'older'
            New-TestRelease $dist '6.1.3' 'patch'
            Set-Content -LiteralPath (Join-Path $dist 'RelayTerm-Portable-win-x64-OpenSSH-PEM.zip') -Value 'legacy'
        }
        'collision' { New-TestRelease $old 6 'already archived' }
        'same'      { New-TestRelease $dist 7 'existing' }
        'higher'    { New-TestRelease $dist 10 'future' }
        'locked'    { [void][IO.Directory]::CreateDirectory($old) }
    }

    $before = Get-TestSnapshot $dist
    $staged = Get-TestSnapshot $stage
    $failure = $null
    $lock = $null
    if ($case -eq 'locked') {
        $lock = [IO.File]::Open((Join-Path $dist 'RelayTerm-6-win-x64.zip'), 'Open', 'Read', 'None')
    }
    try {
        if ($both) { Complete-RelayTermRelease -Dist $dist -Stage $stage -Version $version -IncludeStandard }
        else { Complete-RelayTermRelease -Dist $dist -Stage $stage -Version $version }
    }
    catch { $failure = $_ }
    finally { if ($lock) { $lock.Dispose() } }
    if ($case -in 'missing-standard', 'incomplete', 'same', 'higher', 'locked') {
        if (!$failure -or $before -cne (Get-TestSnapshot $dist)) { throw "$case should fail without changing dist" }
        if ($staged -cne (Get-TestSnapshot $stage)) { throw "$case should retain all staged files" }
    } else {
        if ($failure) { throw $failure }
        Assert-TestRelease $dist $tag 'new' -PortableOnly:(!$both)
        if (Get-RelayTermArtifacts $dist | Where-Object Version -LT (ConvertTo-RelayTermVersion $tag)) {
            throw 'An earlier release remains in dist'
        }
        if ((Get-Content -LiteralPath (Join-Path $notes.FullName 'readme.txt')) -cne 'notes' -or
            (Get-Content -LiteralPath (Join-Path $dist 'unrelated.zip')) -cne 'other') { throw 'Unrelated files changed' }
        if ($case -eq 'archive') {
            Assert-TestRelease $old 4 'older'
            Assert-TestRelease $old 6 'previous'
            Assert-TestRelease $old '6.1.3' 'patch'
            if ((Get-Content -LiteralPath (Join-Path $old 'RelayTerm-Portable-win-x64-OpenSSH-PEM.zip')) -ne 'legacy') {
                throw 'Legacy ZIP not archived'
            }
        } elseif ($case -eq 'collision') {
            Assert-TestRelease $old 6 'already archived'
            $sets = @(Get-ChildItem -LiteralPath $old -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'RelayTerm-6') })
            if ($sets.Count -ne 1) { throw 'Expected a single new archive directory' }
            Assert-TestRelease $sets[0].FullName 6 'previous'
        } else {
            Assert-TestRelease $old $previous 'previous'
            if ($case -eq 'portable') {
                foreach ($name in 'Config','Keys') {
                    $archived = Join-Path $old "RelayTerm-Portable-0.1/$name/fixture.txt"
                    if ((Get-Content -LiteralPath $archived) -ne 'local only' -or
                        (Test-Path -LiteralPath (Join-Path $dist "RelayTerm-Portable-0.2/$name/fixture.txt"))) {
                        throw 'Previous settings and keys must remain only in the archive.'
                    }
                }
            } elseif (!(Test-Path -LiteralPath (Join-Path $stage 'RelayTerm-7/RelayTerm.exe')) -or
                      !(Test-Path -LiteralPath (Join-Path $stage 'RelayTerm-7-win-x64.zip'))) {
                throw 'Standard artifacts should stay untouched when not requested.'
            }
        }
    }
    Write-Output "PASS $case"
}

foreach ($case in 'first','archive','collision','same','higher','missing-flag','missing-zip','invalid-old','locked') {
    $build = Join-Path $testRoot "preview-$case/.build"
    $stage = Join-Path $build ("release-" + [guid]::NewGuid().ToString('N'))
    $ready = Join-Path $stage 'preview-0.5.10'
    $old = Join-Path $build 'old'
    New-TestRelease $ready '0.5.10' 'new' -PortableOnly -Incomplete:($case -eq 'missing-zip')
    if ($case -ne 'missing-flag') {
        Set-Content -LiteralPath "$ready/RelayTerm-Portable-0.5.10/portable.flag" -Value 'portable'
    }
    $keep = @('preview-notes','packages','smoke-0.5.10-abcdef12','release-layout-abc')
    foreach ($name in $keep) { [void][IO.Directory]::CreateDirectory((Join-Path $build $name)) }
    $related = @('package-0.5.9-abcd1234','smoke-0.5.8-01234567','github-0.5.9-verify.zip','release-notes-0.5.9.md')
    if ($case -ne 'first') {
        New-TestRelease "$build/preview-0.5.9" '0.5.9' 'previous' -PortableOnly
        New-TestRelease "$build/preview-0.5.8" '0.5.8' 'older' -PortableOnly
        foreach ($name in $related[0..1]) { [void][IO.Directory]::CreateDirectory((Join-Path $build $name)) }
        foreach ($name in $related[2..3]) { Set-Content -LiteralPath (Join-Path $build $name) -Value 'previous' }
    }
    switch ($case) {
        'same'        { New-TestRelease "$build/preview-0.5.10.0" '0.5.10' 'same' -PortableOnly }
        'higher'      { New-TestRelease "$build/preview-0.6" '0.6' 'higher' -PortableOnly }
        'collision'   { New-TestRelease "$old/preview-0.5.9" '0.5.9' 'archived' -PortableOnly }
        'invalid-old' { Set-Content -LiteralPath $old -Value 'unrelated file' }
        'locked'      { [void][IO.Directory]::CreateDirectory($old) }
    }
    $before = Get-TestSnapshot $build
    $failure = $null
    $lock = $null
    if ($case -eq 'locked') {
        $lock = [IO.File]::Open("$build/release-notes-0.5.9.md", 'Open', 'Read', 'None')
    }
    try { Complete-RelayTermRelease -Dist $build -Stage $stage -Version '0.5.10' -TestBuild }
    catch { $failure = $_ }
    finally { if ($lock) { $lock.Dispose() } }
    if ($case -in 'first','archive','collision') {
        if ($failure) { throw $failure }
        Assert-TestRelease "$build/preview-0.5.10" '0.5.10' 'new' -PortableOnly
        foreach ($name in $keep) {
            if (!(Test-Path -LiteralPath (Join-Path $build $name))) { throw "Unexpected move of $name" }
        }
        if ($case -eq 'collision') {
            Assert-TestRelease "$old/preview-0.5.9" '0.5.9' 'archived' -PortableOnly
            $sets = @(Get-ChildItem -LiteralPath $old -Directory -Filter 'archive-*')
            if ($sets.Count -ne 1) { throw 'Expected one separate preview archive' }
            $old = $sets[0].FullName
        }
        if ($case -ne 'first') {
            Assert-TestRelease "$old/preview-0.5.9" '0.5.9' 'previous' -PortableOnly
            Assert-TestRelease "$old/preview-0.5.8" '0.5.8' 'older' -PortableOnly
            foreach ($name in $related + @('preview-0.5.8','preview-0.5.9')) {
                if ((Test-Path -LiteralPath "$build/$name") -or !(Test-Path -LiteralPath "$old/$name")) {
                    throw "Failed to archive $name"
                }
            }
        }
    } elseif (!$failure -or $before -cne (Get-TestSnapshot $build)) {
        throw "preview-$case should fail without changing .build"
    }
    Write-Output "PASS preview-$case"
}
