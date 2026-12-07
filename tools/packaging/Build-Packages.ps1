param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Commit = '',
    [string]$Version = '0.7.0-beta.1'
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location $repoRoot
try {
    $head = (& git rev-parse HEAD).Trim()
    if (-not $Commit) { $Commit = $head }
    if ($Commit -ne $head -or $Commit -notmatch '^[0-9a-f]{40}$') { throw 'Commit must be the exact checked out SHA' }
    if (& git status --porcelain=v1 -uall) { throw 'Commit source changes before packaging' }
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    $payload = Join-Path $output ($Runtime + '/app')
    if (Test-Path -LiteralPath $payload) { throw "Use a fresh output directory: $payload" }
    [IO.Directory]::CreateDirectory($payload) | Out-Null
    $project = Join-Path $repoRoot 'src/Cotabby.App/Cotabby.App.csproj'
    & dotnet restore $project -r $Runtime --configfile (Join-Path $PSScriptRoot 'NuGet.config') --verbosity minimal
    if ($LASTEXITCODE) { throw 'Publish restore failed' }
    & dotnet publish $project -c Release -r $Runtime --self-contained true --no-restore -o $payload `
        "-p:Version=$Version" "-p:InformationalVersion=$Version+$Commit" `
        '-p:IncludeSourceRevisionInInformationalVersion=false' "-p:SourceRevisionId=$Commit" `
        '-p:DebugType=None' '-p:DebugSymbols=false' '-p:ContinuousIntegrationBuild=true' "-p:PathMap=$repoRoot=/_/" --verbosity minimal
    if ($LASTEXITCODE) { throw 'Publish failed' }
    foreach ($name in @('LICENSE','THIRD_PARTY_LICENSES.md','README.md')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $name) -Destination $payload
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src/Cotabby.Core/Resources/Spelling/Licenses') -Destination (Join-Path $payload 'licenses') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src/Cotabby.Core/Resources/Spelling/NOTICE.md') -Destination (Join-Path $payload 'licenses/Spelling-NOTICE.md')
    Copy-Item -LiteralPath (Join-Path $repoRoot 'docs/isolated-profile.md') -Destination $payload
    $arch = $Runtime.Substring(4)
    $program = Join-Path $payload 'Cotabby.exe'
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($program).ProductVersion
    if ($productVersion -notlike "*$Commit*") { throw 'Apphost does not contain candidate SHA' }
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
    $makensis = (Get-Command makensis -ErrorAction SilentlyContinue).Source
    if (-not $makensis) { $makensis = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe' }
    if (-not (Test-Path -LiteralPath $makensis)) { throw 'Install NSIS 3 before packaging' }
    & $makensis /NOCONFIG /V2 "/DVERSION=$Version" "/DARCH=$arch" "/DCOMMIT=$Commit" `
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
