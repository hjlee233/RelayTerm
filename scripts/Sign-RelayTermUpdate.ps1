#requires -Version 7.2
# Run after testing the final dist ZIP. Only the public signature goes into the release notes.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseLayout.ps1')
$root = Split-Path $PSScriptRoot -Parent
$version = [version]([xml](Get-Content (Join-Path $root 'RelayTerm/RelayTerm.csproj') -Raw)).Project.PropertyGroup.Version
$tag = Get-RelayTermTag $version
$name = "RelayTerm-Portable-$tag-win-x64.zip"
$file = Get-Item -LiteralPath (Join-Path $root "dist/$name")
$stream = $file.OpenRead()
try {
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
    $stream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        $prefix = "RelayTerm-Portable-$tag/"
        $exe = Get-Item -LiteralPath (Join-Path $root "dist/$prefix/RelayTerm.exe")
        if ([version]$exe.VersionInfo.FileVersion -ne (ConvertTo-RelayTermVersion $version.ToString()) -or
            !$zip.GetEntry($prefix + 'portable.flag') -or !$zip.GetEntry($prefix + 'RelayTerm.exe')) {
            throw '포터블 배포 버전과 구성을 확인하세요.'
        }
        foreach ($entry in $zip.Entries) {
            if (!$entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal) -or
                $entry.FullName -match '[:\\]|\.\.' -or $entry.FullName -match '/(Config|Keys)/.+') { throw '잘못된 ZIP 경로' }
            if (!$entry.Name) { continue }
            $source = Join-Path $root ('dist/' + $entry.FullName)
            $inputStream = $entry.Open()
            try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($inputStream)) }
            finally { $inputStream.Dispose() }
            if ($digest -ne (Get-FileHash -LiteralPath $source).Hash) { throw "검증된 배포 파일과 다릅니다. $source" }
        }
    } finally { $zip.Dispose() }
    $key = [Security.Cryptography.CngKey]::Open('RelayTerm.Portable.UpdateSigning.v1')
    try {
        $signer = [Security.Cryptography.ECDsaCng]::new($key)
        try {
            $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
            if (!(Get-Content -Raw -LiteralPath (Join-Path $root 'RelayTerm/SignedPackage.cs')).Contains('"' + $public + '"')) {
                throw '앱에 등록된 공개 키와 서명 키가 다릅니다.'
            }
            $message = [Text.Encoding]::UTF8.GetBytes(($name, $stream.Length, $hash -join [char]10))
            $signature = $signer.SignData($message, [Security.Cryptography.HashAlgorithmName]::SHA256)
            if (!$signer.VerifyData($message, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) {
                throw '서명 검증 실패'
            }
            "<!-- RelayTerm-Signature-v1: $([Convert]::ToBase64String($signature)) -->"
        } finally { $signer.Dispose() }
    } finally { $key.Dispose() }
} finally { $stream.Dispose() }
