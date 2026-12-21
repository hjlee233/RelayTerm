#requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseLayout.ps1')

$testRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '.build' ("release-layout-" + [guid]::NewGuid().ToString('N'))

function New-TestRelease($Root, $Major, $Marker, [switch]$Incomplete) {
    foreach ($name in "RelayTerm-$Major", "RelayTerm-Portable-$Major") {
        $folder = New-Item -ItemType Directory -Path (Join-Path $Root $name)
        Set-Content -LiteralPath (Join-Path $folder.FullName 'RelayTerm.exe') -Value $Marker
        if (!$Incomplete -or $name -notlike '*Portable*') {
            Set-Content -LiteralPath (Join-Path $Root "$name-win-x64.zip") -Value $Marker
        }
    }
}

function Assert-TestRelease($Root, $Major, $Marker) {
    foreach ($name in "RelayTerm-$Major", "RelayTerm-Portable-$Major") {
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

foreach ($case in 'archive', 'collision', 'incomplete', 'same', 'higher', 'locked') {
    $fixture = Join-Path $testRoot $case
    $dist = (New-Item -ItemType Directory -Path (Join-Path $fixture 'dist')).FullName
    $stage = (New-Item -ItemType Directory -Path (Join-Path $fixture 'stage')).FullName
    $old = Join-Path $dist 'old'
    New-TestRelease $stage 7 'new' -Incomplete:($case -eq 'incomplete')
    New-TestRelease $dist 6 'previous'
    $notes = New-Item -ItemType Directory -Path (Join-Path $dist 'RelayTerm-notes')
    Set-Content -LiteralPath (Join-Path $notes.FullName 'readme.txt') -Value 'notes'
    Set-Content -LiteralPath (Join-Path $dist 'unrelated.zip') -Value 'other'
    switch ($case) {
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
    $failure = $null
    $lock = $null
    if ($case -eq 'locked') {
        $lock = [IO.File]::Open((Join-Path $dist 'RelayTerm-6-win-x64.zip'), 'Open', 'Read', 'None')
    }
    try { Complete-RelayTermRelease -Dist $dist -Stage $stage -Version ([version]'7.0.0') }
    catch { $failure = $_ }
    finally { if ($lock) { $lock.Dispose() } }
    if ($case -in 'incomplete', 'same', 'higher', 'locked') {
        if (!$failure -or $before -cne (Get-TestSnapshot $dist)) { throw "$case should fail without changing dist" }
        if ($case -eq 'locked') { Assert-TestRelease $stage 7 'new' }
    } else {
        if ($failure) { throw $failure }
        Assert-TestRelease $dist 7 'new'
        if (Get-ChildItem -LiteralPath $dist | Where-Object Name -Match '^RelayTerm-(Portable-)?(4|6)(-win-x64\.zip)?$') {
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
        } else {
            Assert-TestRelease $old 6 'already archived'
            $sets = @(Get-ChildItem -LiteralPath $old -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'RelayTerm-6') })
            if ($sets.Count -ne 1) { throw 'Expected a single new archive directory' }
            Assert-TestRelease $sets[0].FullName 6 'previous'
        }
    }
    Write-Output "PASS $case"
}
