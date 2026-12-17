<#
.SYNOPSIS
    Checks that the version is the same everywhere and not released yet, and returns it.

.DESCRIPTION
    Shared by the Release workflow (.github/workflows/release.yml) and release.ps1. Needs git and the GitHub CLI.

.PARAMETER SkipReleased
    Return nothing, instead of failing, when the version is already released (a merge that did not bump it).
#>
param([switch]$SkipReleased)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'no version found in Directory.Build.props.' }

$places = [ordered]@{
    'src/SsmsHelper.Vsix/source.extension.vsixmanifest' = "Version=`"$version`""
    'src/SsmsHelper.Vsix/SsmsHelperPackage.cs'          = "`"$version`")]"
    'tests/SsmsHelper.Core.Tests/ProductInfoTests.cs'   = "`"$version`""
    'docs/FEATURES.md'                                  = "Version $version,"
}
foreach ($file in $places.Keys) {
    if (-not (Select-String -Path (Join-Path $root $file) -SimpleMatch $places[$file] -Quiet)) {
        throw "$file does not say $version."
    }
}

$tag = "v$version"
Push-Location $root
try {
    $remoteTag = git ls-remote --tags origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw 'could not read the tags on GitHub.' }
    $releases = @(gh release list --limit 1000 --json tagName --jq '.[].tagName')
    if ($LASTEXITCODE -ne 0) { throw 'could not read the releases on GitHub.' }
}
finally { Pop-Location }

if ($remoteTag -or $releases -contains $tag) {
    if ($SkipReleased) { return }
    throw "$tag is already released; bump the version in a pull request first."
}

# SSMS refuses to install a lower version over a higher one.
$latest = $releases | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | ForEach-Object { [version]$_.Substring(1) } |
    Sort-Object -Descending | Select-Object -First 1
if ($latest -and [version]$version -lt $latest) { throw "$version is lower than the latest release, $latest." }

$version
