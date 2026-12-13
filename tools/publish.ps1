<#
.SYNOPSIS
    Builds a release of ZWallpaper (installer + portable zip in dist\releases) and, with
    -GitHub, publishes it on the repository's GitHub Releases page.

.DESCRIPTION
    0. dotnet test: the engine tests must pass.
    1. dotnet publish: Release build, .NET runtime included (users don't need to install .NET),
       precompiled for a faster start. Output: dist\publish (what gets installed).
    2. vpk pack (Velopack): wraps that folder into
         ZWallpaper-win-Setup.exe     one-click installer: no admin prompt, installs to
                                      %LocalAppData%\ZWallpaper, Start menu + desktop shortcuts,
                                      uninstall from Windows Settings > Apps
         ZWallpaper-win-Portable.zip  unzip and run, nothing installed
         *.nupkg + releases.win.json  the update feed, for auto-updates
    3. With -GitHub: creates the GitHub release "v<version>" and uploads all of the above.
       Versions with a suffix (0.1.0-alpha.1, 0.2.0-beta.1) are marked as pre-releases.
       Needs: the GitHub CLI logged in (gh auth login), a clean working tree, pushed to GitHub.

.PARAMETER Version
    Version to build, e.g. 0.2.0. Defaults to <Version> in src\ZWallpaper.App\ZWallpaper.App.csproj.

.PARAMETER GitHub
    Publish the release on GitHub (the repository of the 'origin' remote).

.PARAMETER SignParams
    Code signing: arguments for signtool.exe, e.g.
    '/fd sha256 /tr http://timestamp.digicert.com /td sha256 /f cert.pfx /p <password>'.
    Unsigned builds work, but Windows SmartScreen warns people who download them.

.EXAMPLE
    .\tools\publish.ps1                # build only, to try it locally
.EXAMPLE
    .\tools\publish.ps1 -GitHub        # build and publish on GitHub
#>
param(
    [string]$Version,
    [switch]$GitHub,
    [string]$SignParams
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$appProject = Join-Path $root 'src\ZWallpaper.App\ZWallpaper.App.csproj'
$publishDir = Join-Path $root 'dist\publish'
$releaseDir = Join-Path $root 'dist\releases'
$icon = Join-Path $root 'src\ZWallpaper.App\Assets\zwallpaper.ico'

# dotnet: from PATH, or the default install location (a terminal opened before the SDK was
# installed has an outdated PATH).
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw '.NET SDK not found. Install it with: winget install Microsoft.DotNet.SDK.10' }

if (-not $Version) {
    $Version = ([xml](Get-Content $appProject)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Version '$Version' isn't like 1.2.3 or 1.2.3-alpha.1" }
$isPrerelease = $Version.Contains('-')
$notes = Join-Path $root "docs\release-notes\$Version.md"

if (-not (Test-Path (Join-Path $root 'lib\libmpv\libmpv-2.dll'))) {
    throw 'lib\libmpv\libmpv-2.dll is missing. See lib\libmpv\README.md'
}

Push-Location $root
try {
    if ($GitHub) {
        # The release must match code that's on GitHub, so people can get the source (GPL).
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI not found: winget install GitHub.cli, then gh auth login' }
        if (git status --porcelain) { throw 'Commit your changes first: the release must match the code on GitHub.' }
        git fetch --quiet origin
        $head = git rev-parse HEAD
        if (-not (git branch -r --contains $head)) { throw 'Push your commits to GitHub first (git push).' }
        $repoUrl = (git remote get-url origin) -replace '\.git$', '' -replace '^git@github\.com:', 'https://github.com/'
        if (git ls-remote --tags origin "v$Version") { throw "v$Version is already released. Bump <Version> in ZWallpaper.App.csproj." }
        if (-not (Test-Path $notes)) { throw "Write the release notes first: docs\release-notes\$Version.md" }
        # Token via environment, not the command line (other processes can read command lines).
        $env:VPK_TOKEN = (gh auth token)
        if (-not $env:VPK_TOKEN) { throw 'Not logged in to GitHub: gh auth login' }
    }

    Write-Host '==> Running tests' -ForegroundColor Cyan
    & $dotnet test (Join-Path $root 'tests\ZWallpaper.Tests') -c Release -nologo --verbosity quiet
    if ($LASTEXITCODE) { throw 'Tests failed' }

    Write-Host "==> Building ZWallpaper $Version (Release, self-contained)" -ForegroundColor Cyan
    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
    & $dotnet publish $appProject -p:PublishProfile=win-x64 -p:Version=$Version -nologo
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }

    foreach ($file in 'ZWallpaper.exe', 'libmpv-2.dll', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md') {
        if (-not (Test-Path (Join-Path $publishDir $file))) { throw "$file is missing from $publishDir" }
    }

    & $dotnet tool restore | Out-Null
    if ($LASTEXITCODE) { throw 'dotnet tool restore failed' }

    # Start clean: GitHub is the record of past releases, not this folder.
    if (Test-Path $releaseDir) { Remove-Item $releaseDir -Recurse -Force }

    if ($GitHub) {
        # Fetch the previous release so Velopack can make a small "delta" update package.
        Write-Host '==> Downloading the previous release from GitHub (for delta updates)' -ForegroundColor Cyan
        & $dotnet vpk download github --repoUrl $repoUrl --pre -o $releaseDir
        if ($LASTEXITCODE) { Write-Host '    (none yet: fine for a first release)' }
    }

    Write-Host '==> Packaging installer (Velopack)' -ForegroundColor Cyan
    $vpkArgs = @(
        'vpk', 'pack',
        '--packId', 'ZWallpaper',
        '--packVersion', $Version,
        '--packTitle', 'ZWallpaper',
        '--packAuthors', 'MyLovelyZ',
        '--runtime', 'win-x64',
        '--packDir', $publishDir,
        '--mainExe', 'ZWallpaper.exe',
        '--icon', $icon,
        '--outputDir', $releaseDir
    )
    if (Test-Path $notes) { $vpkArgs += @('--releaseNotes', $notes) }
    if ($SignParams) { $vpkArgs += @('--signParams', $SignParams) }
    & $dotnet @vpkArgs
    if ($LASTEXITCODE) { throw 'vpk pack failed' }

    if ($GitHub) {
        Write-Host "==> Publishing v$Version on $repoUrl" -ForegroundColor Cyan
        $uploadArgs = @(
            'vpk', 'upload', 'github',
            '-o', $releaseDir,
            '--repoUrl', $repoUrl,
            '--publish',
            '--releaseName', "ZWallpaper $Version",
            '--tag', "v$Version",
            '--targetCommitish', $head
        )
        if ($isPrerelease) { $uploadArgs += '--pre' }
        & $dotnet @uploadArgs
        if ($LASTEXITCODE) { throw 'vpk upload failed' }
    }
}
finally {
    Remove-Item Env:VPK_TOKEN -ErrorAction SilentlyContinue
    Pop-Location
}

Write-Host ''
Write-Host "Done. ZWallpaper $Version is in $releaseDir" -ForegroundColor Green
Get-ChildItem $releaseDir -File | Where-Object { $_.Name -like "*$Version*" -or $_.Name -like '*Setup*' -or $_.Name -like '*Portable*' } |
    ForEach-Object { '  {0,-45} {1,7:N1} MB' -f $_.Name, ($_.Length / 1MB) }
if ($GitHub) { Write-Host "Download page: $repoUrl/releases/tag/v$Version" -ForegroundColor Green }
