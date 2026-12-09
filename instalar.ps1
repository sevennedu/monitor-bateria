# Compila o Monitor de Bateria com o compilador C# que já vem no Windows e instala para o usuário atual.
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$destino = "$env:LOCALAPPDATA\Programs\MonitorBateria"
$exe = "$destino\MonitorBateria.exe"
$build = "$src\bin"
New-Item -ItemType Directory -Force $build, $destino | Out-Null

# Ícone do programa: bateria branca num quadrado verde arredondado, desenhada em cada tamanho que o Windows usa.
Add-Type -AssemblyName System.Drawing
function Arredondado($x, $y, $w, $h, $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}
function Desenhar([int]$s) {
    $b = New-Object System.Drawing.Bitmap $s, $s; $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.ScaleTransform($s / 64, $s / 64)
    $fundo = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 64, 64), ([System.Drawing.Color]::FromArgb(52, 211, 153)), ([System.Drawing.Color]::FromArgb(4, 120, 87))
    $g.FillPath($fundo, (Arredondado 1 1 62 62 15))
    $branco = [System.Drawing.Brushes]::White
    $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 4.5), (Arredondado 10 20 39 24 6))   # corpo
    $g.FillPath($branco, (Arredondado 50.5 27 5 10 2))                                                                # polo
    $g.FillPath($branco, (Arredondado 15.5 25.5 19 13 2.5))                                                           # carga
    $g.Dispose(); $b
}
# ICO com DIB de 32 bits nos tamanhos pequenos (lidos por qualquer API) e PNG no de 256.
$tamanhos = 16, 20, 24, 32, 40, 48, 64, 256
$dados = foreach ($s in $tamanhos) {
    $b = Desenhar $s; $ms = New-Object IO.MemoryStream
    if ($s -eq 256) { $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png) }
    else {
        $w = New-Object IO.BinaryWriter $ms; $mascara = [int][Math]::Ceiling($s / 32) * 4 * $s
        foreach ($v in 40, $s, (2 * $s)) { $w.Write([int]$v) }; $w.Write([int16]1); $w.Write([int16]32)
        foreach ($v in 0, ($s * $s * 4 + $mascara), 0, 0, 0, 0) { $w.Write([int]$v) }
        $bd = $b.LockBits((New-Object System.Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', 'Format32bppArgb')
        $px = New-Object byte[] ($s * $s * 4); [Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $px, 0, $px.Length); $b.UnlockBits($bd)
        for ($y = $s - 1; $y -ge 0; $y--) { $w.Write($px, $y * $s * 4, $s * 4) }   # DIB guarda de baixo para cima
        $w.Write((New-Object byte[] $mascara))
    }
    , $ms.ToArray()
}
$fs = [IO.File]::Create("$build\icone.ico"); $w = New-Object IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$tamanhos.Count); $pos = 6 + 16 * $tamanhos.Count
for ($i = 0; $i -lt $tamanhos.Count; $i++) {
    $lado = [byte]($tamanhos[$i] % 256)
    $w.Write($lado); $w.Write($lado); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$dados[$i].Length); $w.Write([int]$pos); $pos += $dados[$i].Length
}
foreach ($d in $dados) { $w.Write($d) }; $w.Close()

& "$fw\csc.exe" /nologo /target:winexe /optimize+ /out:"$build\MonitorBateria.exe" /win32icon:"$build\icone.ico" /resource:"$build\icone.ico",icone.ico `
    /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" /r:"$fw\System.Xaml.dll" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:"$fw\System.Runtime.dll" `
    /r:"$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd" /r:"$env:WINDIR\System32\WinMetadata\Windows.Media.winmd" /r:"$env:WINDIR\System32\WinMetadata\Windows.Storage.winmd" `
    "$src\App.cs" "$src\Devices.cs" "$src\Hid.cs" "$src\Config.cs" "$src\Barra.cs" "$src\Bluetooth.cs" "$src\Spotify.cs" "$src\Volume.cs" "$src\SpotifyConta.cs" "$src\Extras.cs"
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar" }

$p = Start-Process "$build\MonitorBateria.exe" -ArgumentList '--teste' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Autoteste falhou" }

Get-Process MonitorBateria -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Copy-Item "$build\MonitorBateria.exe" $exe -Force
# Atalhos apontam para o .ico (não para o .exe) para o Windows não reaproveitar um ícone antigo do cache.
Copy-Item "$build\icone.ico" "$destino\icone.ico" -Force

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Monitor de Bateria.lnk", "$([Environment]::GetFolderPath('Desktop'))\Monitor de Bateria.lnk") {
    $atalho = $shell.CreateShortcut($lnk)
    $atalho.TargetPath = $exe; $atalho.IconLocation = "$destino\icone.ico,0"; $atalho.Description = 'Bateria do mouse e do fone sem fio'; $atalho.Save()
}
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MonitorBateria -Value "`"$exe`" --bandeja"
# Windows 11 só abre na inicialização o que estiver aprovado aqui (o botão em Configurações > Aplicativos > Inicialização).
New-Item -Force 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' | Out-Null
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name MonitorBateria -Type Binary -Value ([byte[]](2,0,0,0,0,0,0,0,0,0,0,0))

Start-Process $exe
"Instalado em $destino"
