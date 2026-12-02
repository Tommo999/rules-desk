#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][string]$Output,
    [string]$Vpk = 'vpk',
    [string]$PackageCache,
    [switch]$SmokeTest
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$destination = New-Item -ItemType Directory -Path $Output
$work = New-Item -ItemType Directory -Path (Join-Path $destination 'build')
$payload = New-Item -ItemType Directory -Path (Join-Path $work 'RulesDesk')
$assetDir = New-Item -ItemType Directory -Path (Join-Path $destination 'assets')

Push-Location $root
try {
    if (!$PackageCache) {
        $PackageCache = Join-Path $work 'packages'
    }
    $PackageCache = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PackageCache)
    $publishArgs = @(
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--source', 'https://api.nuget.org/v3/index.json',
        "-p:RestorePackagesPath=$PackageCache", "-p:Version=$Version",
        '-p:DebugType=None', '-p:DebugSymbols=false', '-m:1', '--disable-build-servers'
    )
    $smokeValue = $SmokeTest.IsPresent.ToString().ToLowerInvariant()
    dotnet publish RulesDesk.csproj @publishArgs -p:RulesDeskReleaseSmoke=$smokeValue -o $payload.FullName
    dotnet publish importer/RulesDesk.Importer.csproj @publishArgs -o (Join-Path $payload 'Importer')

    Copy-Item LICENSE (Join-Path $payload 'LICENSE.txt')
    Copy-Item licenses (Join-Path $payload 'Licenses') -Recurse
    Copy-Item README.md $payload
    Copy-Item docs (Join-Path $payload 'docs') -Recurse

    # Retain the runtime and dependency notices from the packages resolved by this publish.
    $projectAssets = Get-Content obj/project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $packages = @($projectAssets.libraries.Keys)
    foreach ($framework in $projectAssets.project.frameworks.Values) {
        foreach ($dependency in $framework.downloadDependencies) {
            $versionRange = $dependency.version.Trim('[', ']').Split(',').Trim()
            if ($versionRange.Count -ne 2 -or $versionRange[0] -ne $versionRange[1]) {
                throw "Expected a pinned runtime version for $($dependency.name)."
            }
            $packages += "$($dependency.name)/$($versionRange[0])"
        }
    }
    foreach ($package in ($packages | Sort-Object -Unique)) {
        if ($package -notmatch '^(Microsoft\.(NETCore|WindowsDesktop|AspNetCore)\.App\.Runtime\.win-x64|System\.Numerics\.Tensors)/') {
            continue
        }
        $cachePath = Join-Path $PackageCache $package.ToLowerInvariant()
        $notices = Get-ChildItem -LiteralPath $cachePath -File | Where-Object Name -Match '^(LICENSE|THIRD.PARTY.NOTICE)'
        if (!$notices) { throw "Missing notices for $package" }
        $folder = New-Item -ItemType Directory -Path (Join-Path $payload "Licenses/$($package.Split('/')[0])")
        $notices | Copy-Item -Destination $folder
    }

    $portable = Join-Path $assetDir "RulesDesk-$Version-win-x64-portable.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $portable, 'Fastest', $true)

    # The default installer directory must be separate from %LOCALAPPDATA%\RulesDesk.
    $packageId = if ($SmokeTest) { 'RulesDeskReleaseSmoke' } else { 'RulesDeskDesktop' }
    $pack = New-Item -ItemType Directory -Path (Join-Path $work 'velopack')
    & $Vpk pack --packId $packageId --packVersion $Version --runtime win-x64 --channel win-x64 --delta None `
        --packDir $payload.FullName --mainExe RulesDesk.exe --packTitle 'Rules Desk' --packAuthors 'Rules Desk contributors' `
        --releaseNotes release/windows-notes.md --outputDir $pack.FullName
    $setup = @(Get-ChildItem $pack -Filter '*Setup.exe')
    $full = @(Get-ChildItem $pack -Filter '*-full.nupkg')
    $feed = Join-Path $pack 'releases.win-x64.json'
    if ($setup.Count -ne 1 -or $full.Count -ne 1 -or !(Test-Path -LiteralPath $feed)) {
        throw "Velopack did not produce exactly one installer, full package, and feed."
    }
    Copy-Item $setup[0].FullName (Join-Path $assetDir "RulesDesk-$Version-win-x64-Setup.exe")
    Copy-Item $full[0].FullName,$feed $assetDir

    $entry = (Get-Content $feed -Raw | ConvertFrom-Json).Assets
    if (@($entry).Count -ne 1 -or $entry.FileName -ne $full[0].Name -or $entry.Version -ne $Version) {
        throw "The Velopack feed does not reference the full package for $Version."
    }
    $actual = (Get-FileHash $full[0].FullName -Algorithm SHA256).Hash
    if ($actual -ne $entry.SHA256) { throw 'The Velopack feed does not match the package hash.' }

    Get-ChildItem $assetDir -File | Sort-Object Name | ForEach-Object {
        "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
    } | Set-Content (Join-Path $assetDir 'SHA256SUMS.txt') -Encoding ascii
}
finally {
    Pop-Location
}
