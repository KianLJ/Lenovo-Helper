# Builds Lenovo Helper, installs it to Program Files and starts it at sign-in.
# Program Files matters: the app runs as admin, so ordinary programs must not be able to replace it.
# Remove it again with: .\install.ps1 -Uninstall
param([switch]$Uninstall, [string]$User = "$env:USERDOMAIN\$env:USERNAME")
$ErrorActionPreference = 'Stop'
$name = 'LenovoHelper'
$target = Join-Path $env:ProgramFiles 'Lenovo Helper'
$build = Join-Path $PSScriptRoot 'out'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Lenovo Helper.lnk'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
if (-not $admin) {
    if (-not $Uninstall) {
        dotnet publish (Join-Path $PSScriptRoot 'src\App') -c Release -o $build
        if ($LASTEXITCODE -ne 0) { throw 'The build failed, so nothing was installed.' }
    }
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -User `"$User`""
    if ($Uninstall) { $arguments += ' -Uninstall' }
    $run = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList $arguments
    if ($run.ExitCode -ne 0) { throw 'The admin step failed.' }
    if ($Uninstall) { 'Lenovo Helper was removed.' } else { 'Lenovo Helper is installed and running in the tray.' }
    return
}

Get-Process $name -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process $name -ErrorAction SilentlyContinue | Wait-Process -Timeout 10
# The taskbar program closes itself once Lenovo Helper is gone, and puts the Windows taskbar back. Stopping it by force could leave none.
Get-Process "${name}Taskbar" -ErrorAction SilentlyContinue | Wait-Process -Timeout 15
if (Get-ScheduledTask $name -ErrorAction SilentlyContinue) { Unregister-ScheduledTask $name -Confirm:$false }
foreach ($folder in $target, "$target.new", "$target.old") { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }
if ($Uninstall) {
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
    return
}

if (-not (Test-Path "$build\$name.exe")) { throw 'Run this without admin rights first, so it can build the app.' }
Copy-Item $build $target -Recurse
# Lets Start menu search find the app.
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = "$target\$name.exe"
$link.WorkingDirectory = $target
$link.Save()
Register-ScheduledTask $name -RunLevel Highest -User $User `
    -Action (New-ScheduledTaskAction -Execute "$target\$name.exe") `
    -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $User) `
    -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0) | Out-Null
Start-ScheduledTask $name
