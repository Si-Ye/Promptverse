param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Commit = '',
    [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$projectVersion = & (Join-Path $PSScriptRoot 'Get-PackageVersion.ps1')
if ($Version -and $Version -cne $projectVersion) { throw 'The requested version must match Cotabby.App.csproj' }
$Version = $projectVersion
$numericVersion = ($Version -split '-')[0] + '.0'
Push-Location $repoRoot
try {
    $head = (& git rev-parse HEAD).Trim()
    if (-not $Commit) { $Commit = $head }
    if ($Commit -ne $head -or $Commit -notmatch '^[0-9a-f]{40}$') { throw 'Commit must be the exact checked out SHA' }
    $changes = & git status --porcelain=v1 -uall
    if ($LASTEXITCODE -or $changes) { throw 'Commit source changes before packaging' }
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    $payload = Join-Path $output ($Runtime + '/app')
    if (Test-Path -LiteralPath $payload) { throw "Use a fresh output directory: $payload" }
    [IO.Directory]::CreateDirectory($payload) | Out-Null
    $project = Join-Path $repoRoot 'src/Cotabby.App/Cotabby.App.csproj'
    & dotnet restore $project -r $Runtime "-p:CotabbyTargetRuntime=$Runtime" --configfile (Join-Path $PSScriptRoot 'NuGet.config') --verbosity minimal
    if ($LASTEXITCODE) { throw 'Publish restore failed' }
    & dotnet publish $project -c Release -r $Runtime --self-contained true --no-restore -o $payload `
        "-p:Version=$Version" "-p:InformationalVersion=$Version+$Commit" "-p:CotabbyTargetRuntime=$Runtime" `
        '-p:IncludeSourceRevisionInInformationalVersion=false' "-p:SourceRevisionId=$Commit" `
        '-p:DebugType=None' '-p:DebugSymbols=false' '-p:ContinuousIntegrationBuild=true' "-p:PathMap=$repoRoot=/_/" --verbosity minimal
    if ($LASTEXITCODE) { throw 'Publish failed' }
    # Backend packages use Content items and can copy other platforms through project references.
    # This directory was created above for this build; keep only the requested runtime payload.
    foreach ($otherRuntime in @(Get-ChildItem -LiteralPath (Join-Path $payload 'runtimes') -Directory | Where-Object Name -NE $Runtime)) {
        $resolved = [IO.Path]::GetFullPath($otherRuntime.FullName)
        if (-not $resolved.StartsWith($payload + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Runtime cleanup escaped payload' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    foreach ($name in @('LICENSE','THIRD_PARTY_LICENSES.md','README.md')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $name) -Destination $payload
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src/Cotabby.Core/Resources/Spelling/Licenses') -Destination (Join-Path $payload 'licenses') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src/Cotabby.Core/Resources/Spelling/NOTICE.md') -Destination (Join-Path $payload 'licenses/Spelling-NOTICE.md')
    Copy-Item -Path (Join-Path $repoRoot 'licenses/*') -Destination (Join-Path $payload 'licenses') -Recurse
    [IO.Directory]::CreateDirectory((Join-Path $payload 'docs')) | Out-Null
    foreach ($doc in @('README.md','getting-started.md','privacy.md','troubleshooting.md','isolated-profile.md',
            'build-and-test.md',"release-notes-$Version.md","validation-$Version.md")) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "docs/$doc") -Destination (Join-Path $payload 'docs')
    }
    $pictures = Join-Path $payload 'docs/images'
    [void][IO.Directory]::CreateDirectory($pictures)
    Get-ChildItem -LiteralPath (Join-Path $repoRoot 'docs/images') -File |
        Where-Object Extension -In '.svg','.png' |
        Copy-Item -Destination $pictures
    & (Join-Path $PSScriptRoot 'Test-PackageDocs.ps1') -Root $payload -Version $Version
    $arch = $Runtime.Substring(4)
    # The GGML DLLs import these MSVC libraries. App-local redistributables keep portable
    # packages usable without depending on a developer machine's system-wide VC installation.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio VC redist files are required for packaging' }
    $vsRoot = (& $vswhere -latest -products '*' -property installationPath).Trim()
    $redistRoot = Join-Path $vsRoot 'VC/Redist/MSVC'
    $crt = @(Get-ChildItem -LiteralPath $redistRoot -Directory | Where-Object Name -Match '^14\.' | Sort-Object Name -Descending | ForEach-Object {
        $architectureRoot = Join-Path $_.FullName $arch
        if (Test-Path -LiteralPath $architectureRoot) { Get-ChildItem -LiteralPath $architectureRoot -Directory | Where-Object Name -Match '^Microsoft\.VC[0-9]+\.CRT$' }
    }) | Select-Object -First 1
    if (-not $crt) { throw "Install the Visual C++ $arch redistributable component in Visual Studio" }
    Copy-Item -Path (Join-Path $crt.FullName '*.dll') -Destination $payload
    foreach ($required in @('msvcp140.dll','vcruntime140.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $required))) { throw "Missing portable runtime: $required" }
    }
    $assets = Get-Content -LiteralPath (Join-Path $repoRoot 'src/Cotabby.App/obj/project.assets.json') -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    $packageRoot = @($assets.packageFolders.Keys)[0]
    $frameworks = (Get-Content -LiteralPath (Join-Path $payload 'Cotabby.runtimeconfig.json') -Raw -Encoding utf8 | ConvertFrom-Json).runtimeOptions.includedFrameworks
    foreach ($runtimePackage in @("microsoft.netcore.app.runtime.$Runtime","microsoft.windowsdesktop.app.runtime.$Runtime")) {
        $framework = if ($runtimePackage.StartsWith('microsoft.netcore.')) { 'Microsoft.NETCore.App' } else { 'Microsoft.WindowsDesktop.App' }
        $runtimeVersion = @($frameworks | Where-Object name -eq $framework)[0].version
        $package = Get-Item -LiteralPath (Join-Path $packageRoot "$runtimePackage/$runtimeVersion")
        foreach ($notice in @('LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')) {
            $source = Join-Path $package.FullName $notice
            if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $payload "licenses/$runtimePackage-$($package.Name)-$notice") }
        }
    }
    $program = Join-Path $payload 'Cotabby.exe'
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($program).ProductVersion
    if ($productVersion -cne "$Version+$Commit") { throw 'Apphost version or commit mismatch' }
    $nativeRoot = Join-Path $payload "runtimes/$Runtime/native"
    if ($arch -eq 'x64') { $nativeRoot = Join-Path $nativeRoot 'noavx' }
    if (-not (Test-Path -LiteralPath (Join-Path $nativeRoot 'llama.dll'))) { throw 'Native CPU backend is missing' }
    if ($arch -eq 'arm64' -and (Test-Path -LiteralPath (Join-Path $payload 'runtimes/win-x64'))) { throw 'ARM64 payload contains x64 backend' }
    $identity = [ordered]@{
        version = $Version; commit = $Commit; runtime = $Runtime; productVersion = $productVersion
        programSha256 = (Get-FileHash -LiteralPath $program -Algorithm SHA256).Hash.ToLowerInvariant()
        assemblySha256 = (Get-FileHash -LiteralPath (Join-Path $payload 'Cotabby.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $identity | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $payload 'build-info.json') -Encoding utf8
    $makensis = (Get-Command makensis -ErrorAction SilentlyContinue).Source
    if (-not $makensis) { $makensis = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe' }
    if (-not (Test-Path -LiteralPath $makensis)) { throw 'Install NSIS 3 before packaging' }
    Copy-Item -LiteralPath (Join-Path (Split-Path $makensis -Parent) 'COPYING') -Destination (Join-Path $payload 'licenses/NSIS-COPYING.txt')
    $include = Join-Path $output "$Runtime/uninstall-files.nsh"
    $deletes = @(Get-ChildItem -LiteralPath $payload -Recurse -File | ForEach-Object {
        'Delete "$INSTDIR\' + [IO.Path]::GetRelativePath($payload,$_.FullName).Replace('/','\') + '"'
    })
    $deletes += @(Get-ChildItem -LiteralPath $payload -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
        'RMDir "$INSTDIR\' + [IO.Path]::GetRelativePath($payload,$_.FullName).Replace('/','\') + '"'
    })
    [IO.File]::WriteAllLines($include,$deletes,[Text.UTF8Encoding]::new($false))
    $base = "Promptverse-$Version-$Runtime"
    $installer = Join-Path $output ($base + '-setup.exe')
    $zip = Join-Path $output ($base + '-portable.zip')
    & $makensis /NOCONFIG /V2 "/DVERSION=$Version" "/DNUMERIC_VERSION=$numericVersion" "/DARCH=$arch" "/DCOMMIT=$Commit" `
        "/DPAYLOAD=$payload" "/DINSTALLER=$installer" "/DUNINSTALL_INCLUDE=$include" (Join-Path $PSScriptRoot 'installer.nsi')
    if ($LASTEXITCODE) { throw 'NSIS compilation failed' }
    [IO.Compression.ZipFile]::CreateFromDirectory($payload,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
    $files = @($installer,$zip) | ForEach-Object {
        [ordered]@{file=[IO.Path]::GetFileName($_);bytes=(Get-Item -LiteralPath $_).Length;sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()}
    }
    [ordered]@{commit=$Commit;runtime=$Runtime;assets=$files;payload=$identity} | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $output "$Runtime-manifest.json") -Encoding utf8
    $files | ForEach-Object { $_.sha256 + '  ' + $_.file } | Set-Content -LiteralPath (Join-Path $output "$Runtime-SHA256SUMS.txt") -Encoding utf8
} finally { Pop-Location }
