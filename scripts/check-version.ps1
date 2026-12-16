<#
.SYNOPSIS
    Checks that the version is the same everywhere and not released yet, and returns it.

.DESCRIPTION
    Shared by the Release workflow (.github/workflows/release.yml) and release.ps1. Needs git and the GitHub CLI.
#>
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
$remoteTag = git -C $root ls-remote --tags origin "refs/tags/$tag"
if ($LASTEXITCODE -ne 0) { throw 'could not read the tags on GitHub.' }
if ($remoteTag) { throw "$tag already exists; bump the version in a pull request first." }

Push-Location $root
try { $releases = gh release list --limit 1000 --json tagName --jq '.[].tagName' }
finally { Pop-Location }
if ($LASTEXITCODE -ne 0) { throw 'could not read the releases on GitHub.' }
if ($releases -contains $tag) { throw "release $tag already exists; bump the version in a pull request first." }

$version
