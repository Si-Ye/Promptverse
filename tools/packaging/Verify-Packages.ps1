param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$ModelPath,
    [Parameter(Mandatory)][string]$Commit
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Desktop/package lifecycle smoke is restricted to disposable GitHub runners' }
$releaseVersion = & (Join-Path $PSScriptRoot 'Get-PackageVersion.ps1')
$arch = $Runtime.Substring(4)
if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant() -ne $arch -or
    [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant() -ne $arch) { throw 'Runner or PowerShell is not native' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$scratch = Join-Path $env:RUNNER_TEMP ('promptverse-packages-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
Add-Type -Path (Join-Path $PSScriptRoot 'PackageNative.cs')
$observations = [Collections.Generic.List[object]]::new()
function Check-App([string]$Program, [string]$Name, [ValidateSet('first','model','persist','no-tray')][string]$Mode, [string]$ExistingProfile = '') {
    $WithModel = $Mode -eq 'model'
    $profile = if ($ExistingProfile) { $ExistingProfile } else { Join-Path $scratch $Name }
    [IO.Directory]::CreateDirectory($profile) | Out-Null
    if ($Mode -eq 'persist') {
        $synthetic = Get-Content -LiteralPath (Join-Path $profile 'settings.json') -Raw -Encoding utf8 | ConvertFrom-Json
        $synthetic.InterfaceLanguage = 'English'
        $synthetic.DebounceMs = 64
        $synthetic.Enabled = $false
        $synthetic.ShowFirstRunWelcome = $false
        $synthetic | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    }
    if ($WithModel) {
        [IO.Directory]::CreateDirectory((Join-Path $profile 'models')) | Out-Null
        Copy-Item -LiteralPath $ModelPath -Destination (Join-Path $profile 'models/Qwen3.5-0.8B-Base.i1-Q6_K.gguf')
        '{"ActiveModelId":"tabby-2-nano","Enabled":false,"ShowFirstRunWelcome":false}' |
            Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    }
    $launchArguments = @('--data-dir',('"' + $profile + '"'))
    if ($WithModel -or $Mode -eq 'persist') { $launchArguments += '--settings' }
    $desktop = [IntPtr]::Zero
    $desktopName = ''
    if ($Mode -eq 'no-tray') {
        $desktopName = 'PromptverseCI-' + [guid]::NewGuid().ToString('N')
        $desktop = [PackageNative]::CreateDesktop($desktopName,[IntPtr]::Zero,[IntPtr]::Zero,0,0x01ff,[IntPtr]::Zero)
        if ($desktop -eq [IntPtr]::Zero) { throw 'Could not create disposable no-Explorer desktop' }
        $createdPid = [PackageNative]::StartOnDesktop($Program,($launchArguments -join ' '),$desktopName)
        $process = Get-Process -Id $createdPid
    } else {
        $process = Start-Process -FilePath $Program -ArgumentList $launchArguments -PassThru -WindowStyle Hidden
    }
    try {
        $deadline = [DateTime]::UtcNow.AddMinutes(4)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            if ($process.HasExited) { throw "$Name exited before startup: $($process.ExitCode)" }
            $log = Join-Path $profile 'cotabby.log'
            $window = [PackageNative]::FindWindow($process.Id,$desktop)
            $loaded = -not $WithModel -or ((Test-Path -LiteralPath $log) -and
                ((Get-Content -LiteralPath $log -Encoding utf8 -Raw) -match 'Model tabby-2-nano loaded'))
        } until (($window -ne [IntPtr]::Zero -and $loaded) -or [DateTime]::UtcNow -ge $deadline)
        if (-not $loaded -or $window -eq [IntPtr]::Zero) { throw "$Name did not show its control window or load the cached model" }
        $startupTitle = [PackageNative]::WindowTitle($window)
        $noTray = (Test-Path -LiteralPath $log) -and ((Get-Content -LiteralPath $log -Raw -Encoding utf8) -match 'system tray is unavailable')
        if ($Mode -eq 'first' -and -not $noTray -and $startupTitle -notmatch 'Welcome|欢迎') { throw 'Normal first launch did not show the welcome wizard' }
        if ($Mode -eq 'no-tray' -and (-not $noTray -or $startupTitle -notmatch 'Promptverse')) { throw 'No-tray desktop did not expose the settings fallback' }
        [ushort]$processMachine = 0; [ushort]$nativeMachine = 0
        if (-not [PackageNative]::IsWow64Process2($process.Handle,[ref]$processMachine,[ref]$nativeMachine)) { throw 'IsWow64Process2 failed' }
        $expectedMachine = if ($arch -eq 'arm64') { 0xaa64 } else { 0x8664 }
        if ($processMachine -ne 0 -or $nativeMachine -ne $expectedMachine) { throw "$Name app is running under emulation" }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Program).ProductVersion
        if ($version -cne "$releaseVersion+$Commit") { throw 'Running executable does not match the release version and SHA' }
        if ($Mode -eq 'no-tray') {
            if (-not [PackageNative]::PostMessage($window,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not close the fallback control window' }
        } else {
            $quit = Start-Process -FilePath $Program -ArgumentList @('--data-dir',('"' + $profile + '"'),'--quit') -Wait -PassThru -WindowStyle Hidden
            if ($quit.ExitCode -ne 0) { throw 'Explicit profile quit request failed' }
        }
        if (-not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'Application.Shutdown did not finish normally' }
        $shutdownLog = Get-Content -LiteralPath $log -Raw -Encoding utf8
        if ($shutdownLog -match 'Shutdown step failed|Shutdown timed out|Shutdown failed|Disposing the tray icon failed|Keyboard hook thread (did not exit|failed)|Keyboard hook message loop failed|Stopping the keyboard hook message loop failed' -or
            $shutdownLog -notmatch 'Keyboard hook removed\.') { throw 'Shutdown log did not confirm clean keyboard hook teardown' }
        $settingsFile = Join-Path $profile 'settings.json'
        if (-not (Test-Path -LiteralPath $settingsFile)) { throw 'Shutdown did not persist the isolated settings' }
        $settings = Get-Content -LiteralPath $settingsFile -Raw -Encoding utf8 | ConvertFrom-Json
        if ($Mode -in @('first','no-tray') -and (-not $settings.Enabled -or -not $settings.ShowFirstRunWelcome -or $settings.ActiveModelId -notin @($null,'tabby-2-mini') -or $settings.TypingHistoryEnabled -or $settings.LaunchAtLogin)) { throw 'First-run defaults changed' }
        if ($Mode -eq 'persist' -and ($settings.InterfaceLanguage -ne 'English' -or $settings.DebounceMs -ne 64 -or $settings.Enabled -or $startupTitle -notmatch 'Settings')) { throw 'Synthetic settings were not loaded and persisted across restart' }
        $runtimeHashes = @{}
        foreach ($file in @('coreclr.dll','wpfgfx_cor3.dll','msvcp140.dll','vcruntime140.dll')) { $runtimeHashes[$file] = (Get-FileHash -LiteralPath (Join-Path (Split-Path $Program -Parent) $file)).Hash.ToLowerInvariant() }
        $observations.Add([ordered]@{name=$Name;mode=$Mode;program=$Program;startupTitle=$startupTitle;noTrayFallback=$noTray;modelLoaded=$WithModel;exitCode=$process.ExitCode;osMachine=$nativeMachine;processMachine=$processMachine;version=$version;programSha256=(Get-FileHash -LiteralPath $Program).Hash.ToLowerInvariant();assemblySha256=(Get-FileHash -LiteralPath (Join-Path (Split-Path $Program -Parent) 'Cotabby.dll')).Hash.ToLowerInvariant();runtimeSha256=$runtimeHashes;settingsSaved=$true;processAndHookThreadExited=$true;cleanShutdownLog=$true;closeMethod=$(if($Mode -eq 'no-tray'){'WM_CLOSE on fallback settings'}else{'--quit via Application.Shutdown'});desktop=$desktopName})
    } finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        Get-ChildItem -LiteralPath $profile -Filter '*.log' -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $output ($Name + '-' + $_.Name))
        }
        if ($desktop -ne [IntPtr]::Zero -and -not [PackageNative]::CloseDesktop($desktop)) { throw 'Disposable desktop cleanup failed' }
    }
}
$zip = Join-Path $output "Promptverse-$releaseVersion-$Runtime-portable.zip"
$portable = Join-Path $scratch 'portable'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$portable)
$program = Join-Path $portable 'Cotabby.exe'
& (Join-Path $PSScriptRoot 'Test-PackageDocs.ps1') -Root $portable -Version $releaseVersion
$identity = Get-Content -LiteralPath (Join-Path $portable 'build-info.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($identity.version -cne $releaseVersion -or $identity.commit -cne $Commit -or $identity.runtime -cne $Runtime) {
    throw 'Portable build identity differs from the checked-out release.'
}
$absentProfile = Join-Path $scratch 'not-running-profile'
foreach ($arguments in @(@('--quit'),@('--data-dir',('"' + $absentProfile + '"'),'--quit'))) {
    $request = Start-Process -FilePath $program -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    if ($request.ExitCode -ne 2 -or (Test-Path -LiteralPath $absentProfile)) { throw 'Invalid quit request initialized a profile or reported success' }
}
Check-App $program 'portable-first-run' 'first'
Check-App $program 'portable-persistence' 'persist' (Join-Path $scratch 'portable-first-run')
Check-App $program 'portable-model' 'model'
Check-App $program 'portable-no-tray' 'no-tray'
$install = Join-Path $scratch 'installed'
$installer = Join-Path $output "Promptverse-$releaseVersion-$Runtime-setup.exe"
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($installer).ProductVersion -cne "$releaseVersion+$Commit") {
    throw 'Installer version or commit mismatch'
}
$setup = Start-Process -FilePath $installer -ArgumentList @('/S',('/D=' + $install)) -PassThru -Wait -WindowStyle Hidden
if ($setup.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $install 'Cotabby.exe'))) { throw 'Silent installation failed' }
$payloadFiles = @(Get-ChildItem -LiteralPath $portable -Recurse -File)
foreach ($payloadFile in $payloadFiles) {
    $relative = [IO.Path]::GetRelativePath($portable,$payloadFile.FullName)
    $installedFile = Join-Path $install $relative
    if (-not (Test-Path -LiteralPath $installedFile -PathType Leaf) -or
        (Get-FileHash -LiteralPath $payloadFile.FullName).Hash -ne (Get-FileHash -LiteralPath $installedFile).Hash) {
        throw "Installed payload differs from portable payload: $relative"
    }
}
Check-App (Join-Path $install 'Cotabby.exe') 'installed-first-run' 'first'
Check-App (Join-Path $install 'Cotabby.exe') 'installed-persistence' 'persist' (Join-Path $scratch 'installed-first-run')
Check-App (Join-Path $install 'Cotabby.exe') 'installed-model' 'model'
Check-App (Join-Path $install 'Cotabby.exe') 'installed-no-tray' 'no-tray'
$sentinel = Join-Path $install 'user-created-sentinel.txt'
'synthetic user file retained on uninstall' | Set-Content -LiteralPath $sentinel -Encoding utf8
$uninstall = Start-Process -FilePath (Join-Path $install 'Uninstall.exe') -ArgumentList '/S' -Wait -PassThru -WindowStyle Hidden
$deadline = [DateTime]::UtcNow.AddSeconds(30)
while ((Test-Path -LiteralPath (Join-Path $install 'Uninstall.exe')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
if ($uninstall.ExitCode -ne 0 -or (Test-Path -LiteralPath (Join-Path $install 'Cotabby.exe')) -or (Test-Path -LiteralPath (Join-Path $install 'Uninstall.exe')) -or -not (Test-Path -LiteralPath $sentinel)) { throw 'Uninstall failed or removed user-created data' }
$report = [ordered]@{commit=$Commit;runtime=$Runtime;os=[Runtime.InteropServices.RuntimeInformation]::OSDescription;hostArchitecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();shellArchitecture=[Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString();runnerImage=$env:ImageOS;runnerImageVersion=$env:ImageVersion;checks=$observations;installedPayloadFilesMatched=$payloadFiles.Count;installerExit=$setup.ExitCode;uninstallerExit=$uninstall.ExitCode;userFilePreserved=$true;desktopScope='Disposable CI windows; not local IME or application compatibility acceptance'}
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output "$Runtime-verification.json") -Encoding utf8
