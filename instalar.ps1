# Instala Tokens Claude Code para el usuario actual, sin permisos de administrador:
# compila con el csc que trae Windows, copia a %LOCALAPPDATA% y crea los accesos. -Desinstalar lo quita.
param([switch]$Desinstalar)
Add-Type -AssemblyName System.Windows.Forms

$name = 'Tokens Claude Code'
$dest = Join-Path $env:LOCALAPPDATA 'TokensClaudeCodeCsharp'
$exe = Join-Path $dest 'TokensWidget.exe'
$programs = [Environment]::GetFolderPath('Programs')
$links = @{
  app = Join-Path $programs "$name.lnk"
  uninstall = Join-Path $programs "Desinstalar $name.lnk"
  desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) "$name.lnk"
}
$owner = New-Object Windows.Forms.Form -Property @{ TopMost = $true }
function Ask($text) { [Windows.Forms.MessageBox]::Show($owner, $text, $name, 'YesNo', 'Question') -eq 'Yes' }
function Say($text, $icon = 'Information') { [void][Windows.Forms.MessageBox]::Show($owner, $text, $name, 'OK', $icon) }

# Cierra el widget abierto (instalado o desde el repo) para poder reemplazar el exe.
function Stop-Widget { Get-Process TokensWidget -ErrorAction SilentlyContinue | ForEach-Object { $_.Kill(); [void]$_.WaitForExit(5000) } }
function New-Link($path, $target, $arguments = '') {
  $l = (New-Object -ComObject WScript.Shell).CreateShortcut($path)
  $l.TargetPath = $target
  $l.Arguments = $arguments
  $l.WorkingDirectory = $dest
  $l.IconLocation = "$exe,0"
  $l.Description = $name
  $l.Save()
}

if ($Desinstalar) {
  if (-not (Ask "¿Desinstalar $name? Se borran el programa, sus accesos y el inicio con Windows.")) { exit }
  Stop-Widget
  if (Test-Path $exe) { Start-Process $exe '--inicio no' -Wait }
  $links.Values | Remove-Item -Force -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
  $conf = Join-Path $env:APPDATA 'claude-tokens-widget-csharp'
  if ((Test-Path $conf) -and (Ask "¿Borrar también tus permisos y ajustes guardados?`n$conf")) { Remove-Item -Recurse -Force $conf }
  Say "$name se desinstaló."
  exit
}

Stop-Widget
$built = Join-Path $PSScriptRoot 'TokensWidget.exe'
& cmd /c "`"$PSScriptRoot\build.cmd`"" | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $built)) {
  Say 'No se pudo compilar. Este equipo necesita .NET Framework 4.8 (viene con Windows 10 y 11).' 'Error'
  exit 1
}
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $built, (Join-Path $PSScriptRoot 'instalar.ps1') $dest -Force
New-Link $links.app $exe
New-Link $links.uninstall (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$dest\instalar.ps1`" -Desinstalar"
if (Ask '¿Crear un acceso directo en el escritorio?') { New-Link $links.desktop $exe } else { Remove-Item $links.desktop -Force -ErrorAction SilentlyContinue }
# El propio widget registra el inicio y su aprobación en Aplicaciones de inicio de Windows.
$atLogin = if (Ask '¿Abrir el widget automáticamente al iniciar sesión en Windows?') { 'si' } else { 'no' }
Start-Process $exe "--inicio $atLogin" -Wait
Say "Listo. Encuentra «$name» en el menú Inicio (también puedes anclarlo a la barra de tareas).`n`nPara desinstalar: «Desinstalar $name» en el menú Inicio."
Start-Process $exe
