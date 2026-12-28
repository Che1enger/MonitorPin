# Собирает MonitorPin.exe компилятором, который уже есть в Windows. Ничего устанавливать не нужно.
param([string]$Out = (Join-Path $PSScriptRoot 'MonitorPin.exe'))
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$ico = Join-Path $src 'app.ico'

# Значок рисуем один раз: два монитора, на правом - окно.
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $pngs = @()
    $sizes = 16, 20, 24, 32, 48, 64, 256
    foreach ($s in $sizes) {
        $bmp = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $k = $s / 32.0
        $grey = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 122, 130, 140))
        $blue = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 38, 150, 224))
        $white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
        $g.FillRectangle($grey, [single](1 * $k), [single](9 * $k), [single](15 * $k), [single](11 * $k))
        $g.FillRectangle($grey, [single](6 * $k), [single](21 * $k), [single](5 * $k), [single](2 * $k))
        $g.FillRectangle($blue, [single](18 * $k), [single](4 * $k), [single](13 * $k), [single](21 * $k))
        $g.FillRectangle($blue, [single](22 * $k), [single](26 * $k), [single](5 * $k), [single](2 * $k))
        $g.FillRectangle($white, [single](21 * $k), [single](8 * $k), [single](7 * $k), [single](7 * $k))
        $g.Dispose()
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        $pngs += , $ms.ToArray()
        $bmp.Dispose()
    }
    $fs = [IO.File]::Create($ico)
    $w = New-Object IO.BinaryWriter $fs
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $b = [byte]($sizes[$i] % 256)
        $w.Write($b); $w.Write($b); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $w.Write($p) }
    $w.Close()
}

# Программа с обоями для блокировки собирается первой и кладётся внутрь MonitorPin.exe.
$helper = Join-Path ([IO.Path]::GetTempPath()) "MonitorPin-LockPicture-$PID.exe"
& "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:3 /codepage:65001 /utf8output "/out:$helper" `
    "/win32icon:$ico" "/win32manifest:$src\lock\app.manifest" "/lib:$net,$net\WPF" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:System.Xaml.dll `
    "$src\Shared.cs" "$src\lock\LockPicture.cs"
if ($LASTEXITCODE -ne 0) { throw "Сборка LockPicture.exe не удалась (код $LASTEXITCODE)" }

$opts = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warn:3', '/codepage:65001', '/utf8output',
    "/out:$Out", "/win32icon:$ico", "/win32manifest:$src\app.manifest",
    "/resource:$ico,app.ico", "/resource:$helper,LockPicture.exe", "/resource:$src\ui\Main.xaml,Main.xaml", "/resource:$src\ui\Picker.xaml,Picker.xaml", "/resource:$src\ui\Theme.xaml,Theme.xaml",
    "/lib:$net,$net\WPF",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll', '/r:System.Xml.Linq.dll', '/r:Microsoft.CSharp.dll', '/r:System.Xaml.dll',
    '/r:WindowsBase.dll', '/r:PresentationCore.dll', '/r:PresentationFramework.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
) + (Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName })

& "$net\csc.exe" $opts
$code = $LASTEXITCODE
Remove-Item $helper
if ($code -ne 0) { throw "Сборка не удалась (код $code)" }
"Готово: $Out"
