param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$ModelPath,
    [Parameter(Mandatory)][string]$Commit
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Desktop/package lifecycle smoke is restricted to disposable GitHub runners' }
$arch = $Runtime.Substring(4)
if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant() -ne $arch -or
    [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant() -ne $arch) { throw 'Runner or PowerShell is not native' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$scratch = Join-Path $env:RUNNER_TEMP ('promptverse-packages-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PackageNative {
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool IsWow64Process2(IntPtr h, out ushort process, out ushort native);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool PostThreadMessage(uint tid, uint message, UIntPtr w, IntPtr l);
}
'@
$observations = [Collections.Generic.List[object]]::new()
function Check-App([string]$Program, [string]$Name, [bool]$WithModel) {
    $profile = Join-Path $scratch $Name
    [IO.Directory]::CreateDirectory($profile) | Out-Null
    if ($WithModel) {
        [IO.Directory]::CreateDirectory((Join-Path $profile 'models')) | Out-Null
        Copy-Item -LiteralPath $ModelPath -Destination (Join-Path $profile 'models/Qwen3.5-0.8B-Base.i1-Q6_K.gguf')
        '{"ActiveModelId":"tabby-2-nano","Enabled":false,"ShowFirstRunWelcome":false}' |
            Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    }
    $launchArguments = @('--data-dir',('"' + $profile + '"'))
    if ($WithModel) { $launchArguments += '--settings' }
    $process = Start-Process -FilePath $Program -ArgumentList $launchArguments -PassThru -WindowStyle Hidden
    try {
        $deadline = [DateTime]::UtcNow.AddMinutes(4)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            if ($process.HasExited) { throw "$Name exited before startup: $($process.ExitCode)" }
            $log = Join-Path $profile 'cotabby.log'
            $loaded = -not $WithModel -or ((Test-Path -LiteralPath $log) -and
                ((Get-Content -LiteralPath $log -Encoding utf8 -Raw) -match 'Model tabby-2-nano loaded'))
        } until (($process.MainWindowHandle -ne [IntPtr]::Zero -and $loaded) -or [DateTime]::UtcNow -ge $deadline)
        if (-not $loaded -or $process.MainWindowHandle -eq [IntPtr]::Zero) { throw "$Name did not show settings and load its cached model" }
        if (-not $WithModel -and $process.MainWindowTitle -notmatch 'Welcome|欢迎') { throw 'Normal first launch did not show the welcome wizard' }
        $startupTitle = $process.MainWindowTitle
        [ushort]$processMachine = 0; [ushort]$nativeMachine = 0
        if (-not [PackageNative]::IsWow64Process2($process.Handle,[ref]$processMachine,[ref]$nativeMachine)) { throw 'IsWow64Process2 failed' }
        $expectedMachine = if ($arch -eq 'arm64') { 0xaa64 } else { 0x8664 }
        if ($processMachine -ne 0 -or $nativeMachine -ne $expectedMachine) { throw "$Name app is running under emulation" }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Program).ProductVersion
        if ($version -notlike "*$Commit*") { throw 'Running executable does not match candidate SHA' }
        [uint32]$windowPid = 0
        $thread = [PackageNative]::GetWindowThreadProcessId($process.MainWindowHandle,[ref]$windowPid)
        if ($windowPid -ne $process.Id -or -not [PackageNative]::PostThreadMessage($thread,0x12,[UIntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not request dispatcher shutdown' }
        if (-not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'Normal dispatcher shutdown failed' }
        $settingsFile = Join-Path $profile 'settings.json'
        if (-not (Test-Path -LiteralPath $settingsFile)) { throw 'Shutdown did not persist the isolated settings' }
        $settings = Get-Content -LiteralPath $settingsFile -Raw -Encoding utf8 | ConvertFrom-Json
        if (-not $WithModel -and (-not $settings.Enabled -or -not $settings.ShowFirstRunWelcome -or $settings.ActiveModelId -notin @($null,'tabby-2-mini') -or $settings.TypingHistoryEnabled -or $settings.LaunchAtLogin)) { throw 'First-run defaults changed' }
        $observations.Add([ordered]@{name=$Name;program=$Program;startupTitle=$startupTitle;settingsShortcut=$WithModel;modelLoaded=$WithModel;exitCode=$process.ExitCode;osMachine=$nativeMachine;processMachine=$processMachine;version=$version;programSha256=(Get-FileHash -LiteralPath $Program).Hash.ToLowerInvariant();assemblySha256=(Get-FileHash -LiteralPath (Join-Path (Split-Path $Program -Parent) 'Cotabby.dll')).Hash.ToLowerInvariant();settingsSaved=$true})
    } finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        Get-ChildItem -LiteralPath $profile -Filter '*.log' -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $output ($Name + '-' + $_.Name))
        }
    }
}
$zip = Join-Path $output "Promptverse-0.7.0-beta.1-$Runtime-portable.zip"
$portable = Join-Path $scratch 'portable'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$portable)
$program = Join-Path $portable 'Cotabby.exe'
Check-App $program 'portable-first-run' $false
Check-App $program 'portable-model' $true
$install = Join-Path $scratch 'installed'
$installer = Join-Path $output "Promptverse-0.7.0-beta.1-$Runtime-setup.exe"
$setup = Start-Process -FilePath $installer -ArgumentList @('/S',('/D=' + $install)) -PassThru -Wait -WindowStyle Hidden
if ($setup.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $install 'Cotabby.exe'))) { throw 'Silent installation failed' }
if ((Get-FileHash -LiteralPath $program).Hash -ne (Get-FileHash -LiteralPath (Join-Path $install 'Cotabby.exe')).Hash) { throw 'Installer and portable executable differ' }
Check-App (Join-Path $install 'Cotabby.exe') 'installed-first-run' $false
Check-App (Join-Path $install 'Cotabby.exe') 'installed-model' $true
$sentinel = Join-Path $install 'user-created-sentinel.txt'
'synthetic user file retained on uninstall' | Set-Content -LiteralPath $sentinel -Encoding utf8
$uninstall = Start-Process -FilePath (Join-Path $install 'Uninstall.exe') -ArgumentList '/S' -Wait -PassThru -WindowStyle Hidden
$deadline = [DateTime]::UtcNow.AddSeconds(30)
while ((Test-Path -LiteralPath (Join-Path $install 'Uninstall.exe')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
if ($uninstall.ExitCode -ne 0 -or (Test-Path -LiteralPath (Join-Path $install 'Cotabby.exe')) -or (Test-Path -LiteralPath (Join-Path $install 'Uninstall.exe')) -or -not (Test-Path -LiteralPath $sentinel)) { throw 'Uninstall failed or removed user-created data' }
$report = [ordered]@{commit=$Commit;runtime=$Runtime;os=[Runtime.InteropServices.RuntimeInformation]::OSDescription;hostArchitecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();shellArchitecture=[Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString();runnerImage=$env:ImageOS;runnerImageVersion=$env:ImageVersion;checks=$observations;installerExit=$setup.ExitCode;uninstallerExit=$uninstall.ExitCode;userFilePreserved=$true;desktopScope='Disposable CI windows; not local IME or application compatibility acceptance'}
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output "$Runtime-verification.json") -Encoding utf8
