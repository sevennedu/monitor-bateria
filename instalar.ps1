# Compila o Monitor de Bateria com o compilador C# que já vem no Windows e instala para o usuário atual.
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$destino = "$env:LOCALAPPDATA\Programs\MonitorBateria"
$exe = "$destino\MonitorBateria.exe"
$build = "$src\bin"
New-Item -ItemType Directory -Force $build, $destino | Out-Null

# Ícone do programa (bateria verde) gerado na hora.
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 64, 64
$g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(52, 211, 153))), 8, 18, 44, 28)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(52, 211, 153))), 52, 26, 5, 12)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(20, 22, 28))), 12, 22, 14, 20)
$ico = [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
$fs = [IO.File]::Create("$build\icone.ico"); $ico.Save($fs); $fs.Close()

& "$fw\csc.exe" /nologo /target:winexe /optimize+ /out:"$build\MonitorBateria.exe" /win32icon:"$build\icone.ico" `
    /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" /r:"$fw\System.Xaml.dll" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll `
    "$src\App.cs" "$src\Devices.cs" "$src\Hid.cs" "$src\Config.cs" "$src\Barra.cs" "$src\Bluetooth.cs"
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar" }

$p = Start-Process "$build\MonitorBateria.exe" -ArgumentList '--teste' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Autoteste falhou" }

Get-Process MonitorBateria -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Copy-Item "$build\MonitorBateria.exe" $exe -Force

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Monitor de Bateria.lnk", "$([Environment]::GetFolderPath('Desktop'))\Monitor de Bateria.lnk") {
    $atalho = $shell.CreateShortcut($lnk)
    $atalho.TargetPath = $exe; $atalho.IconLocation = "$exe,0"; $atalho.Description = 'Bateria do mouse e do fone sem fio'; $atalho.Save()
}
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MonitorBateria -Value "`"$exe`" --bandeja"
# Windows 11 só abre na inicialização o que estiver aprovado aqui (o botão em Configurações > Aplicativos > Inicialização).
New-Item -Force 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' | Out-Null
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name MonitorBateria -Type Binary -Value ([byte[]](2,0,0,0,0,0,0,0,0,0,0,0))

Start-Process $exe
"Instalado em $destino"
