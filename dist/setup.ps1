# Installiert oder entfernt Y70 Panel. Aufruf ueber Installieren.cmd / Deinstallieren.cmd
param([switch]$Remove, [string]$User = "$env:USERDOMAIN\$env:USERNAME", [string]$StartMenu = [Environment]::GetFolderPath('Programs'))
$ErrorActionPreference = 'Stop'
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    $a = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -User `"$User`" -StartMenu `"$StartMenu`""
    if ($Remove) { $a += ' -Remove' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $a
    return
}
try {
    $name = 'Y70Panel'; $target = Join-Path $env:ProgramFiles $name; $link = Join-Path $StartMenu 'Y70 Panel.lnk'
    # Neue Dateien zuerst vollstaendig danebenlegen: scheitert das, bleibt die alte Version unberuehrt
    # Programme-Ordner: nur Administratoren duerfen die mit Adminrechten gestartete Datei aendern
    $new = "$target.neu"; $old = "$target.alt"
    if (-not $Remove) {
        if (Test-Path $new) { Remove-Item $new -Recurse -Force }
        Copy-Item (Join-Path $PSScriptRoot 'app') $new -Recurse
        foreach ($f in "$name.exe", "$name.dll", 'PresentMon.exe') { if (-not (Test-Path (Join-Path $new $f))) { throw "$f fehlt im Ordner 'app'. Es wurde nichts geaendert." } }
    }
    Get-Process $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
    if ($Remove) {
        if (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        if (Test-Path $link) { Remove-Item $link -Force }
        Write-Host 'Y70 Panel wurde entfernt.'; Start-Sleep 3; return
    }
    if (Test-Path $target) { Rename-Item $target $old }
    try { Rename-Item $new $target }
    catch { if (Test-Path $old) { Rename-Item $old $target; Start-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue }; throw }
    if (Test-Path $old) { Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue }

    $task = @{
        TaskName  = $name
        Action    = New-ScheduledTaskAction -Execute (Join-Path $target "$name.exe") -WorkingDirectory $target
        Trigger   = New-ScheduledTaskTrigger -AtLogOn -User $User
        Principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
        Settings  = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -Priority 6
    }
    Register-ScheduledTask @task -Force | Out-Null
    $l = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    $l.TargetPath = "$env:SystemRoot\System32\schtasks.exe"; $l.Arguments = "/Run /TN $name"; $l.WindowStyle = 7
    $l.IconLocation = Join-Path $target "$name.exe"; $l.Save()
    Start-ScheduledTask -TaskName $name
    Write-Host 'Y70 Panel ist installiert und startet ab jetzt bei der Anmeldung.'
    Start-Sleep 3
} catch { Write-Host "Fehler: $_" -ForegroundColor Red; Read-Host 'Enter zum Schliessen' }
