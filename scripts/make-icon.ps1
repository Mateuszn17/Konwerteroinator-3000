<#
.SYNOPSIS
    Tworzy ikonę programu (.ico) z kwadratowego obrazu PNG z przezroczystością.

.DESCRIPTION
    Plik .ico zawiera ten sam obraz w kilku rozmiarach - Windows sam wybiera
    właściwy: 16-24 px w pasku tytułu i na liście plików, 32-48 px na pasku
    zadań i pulpicie, 256 px w dużych widokach Eksploratora.

    Rozmiary poniżej 256 px są zapisywane jako 32-bitowe bitmapy (BGRA z kanałem
    alfa), a 256 px jako PNG - to układ, który obsługuje każdy element Windows
    i WPF. Pomniejszanie odbywa się na pikselach z przemnożoną alfą (PArgb),
    dzięki czemu krawędzie nie dostają jasnej ani ciemnej obwódki.

.PARAMETER Source
    Obraz źródłowy PNG (kwadrat z przezroczystym tłem). Domyślnie Assets\icon.png programu.

.PARAMETER Output
    Plik wynikowy. Domyślnie Assets\Konwerteroinator.ico programu.

.EXAMPLE
    .\scripts\make-icon.ps1
#>
param(
    [string]$Source = (Join-Path $PSScriptRoot "..\src\Konwerteroinator\Assets\icon.png"),
    [string]$Output = (Join-Path $PSScriptRoot "..\src\Konwerteroinator\Assets\Konwerteroinator.ico")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$Sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

function Resize-Image([System.Drawing.Bitmap]$Image, [int]$Size) {
    $premultiplied = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
    $g = [System.Drawing.Graphics]::FromImage($premultiplied)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    # TileFlipXY: filtr na brzegu obrazu nie "zasysa" przezroczystości spoza niego
    $attributes = New-Object System.Drawing.Imaging.ImageAttributes
    $attributes.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $g.DrawImage($Image, (New-Object System.Drawing.Rectangle 0, 0, $Size, $Size),
                 0, 0, $Image.Width, $Image.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
    $g.Dispose()

    # Z powrotem do zwykłej (nieprzemnożonej) alfy, której oczekuje format .ico
    $result = $premultiplied.Clone((New-Object System.Drawing.Rectangle 0, 0, $Size, $Size),
                                   [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $premultiplied.Dispose()
    $result
}

# Obraz w formacie DIB, jak w pliku .bmp bez nagłówka pliku: BITMAPINFOHEADER,
# piksele BGRA od dolnego wiersza, a na końcu 1-bitowa maska przezroczystości
# (używana tylko przez bardzo stare programy - Windows korzysta z kanału alfa)
function ConvertTo-Dib([System.Drawing.Bitmap]$Image) {
    $size = $Image.Width
    $data = $Image.LockBits((New-Object System.Drawing.Rectangle 0, 0, $size, $size),
                            [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
                            [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $pixels = New-Object byte[] ($size * $size * 4)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $Image.UnlockBits($data)

    $maskStride = [int][math]::Ceiling($size / 32) * 4   # wiersz maski wyrównany do 4 bajtów
    $mask = New-Object byte[] ($maskStride * $size)

    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter $stream
    $writer.Write([int]40)                 # biSize
    $writer.Write([int]$size)              # biWidth
    $writer.Write([int]($size * 2))        # biHeight: obraz + maska
    $writer.Write([int16]1)                # biPlanes
    $writer.Write([int16]32)               # biBitCount
    $writer.Write([int]0)                  # biCompression = BI_RGB
    $writer.Write([int]($pixels.Length + $mask.Length))
    $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0)

    for ($y = $size - 1; $y -ge 0; $y--) {
        $writer.Write($pixels, $y * $size * 4, $size * 4)
        $maskRow = ($size - 1 - $y) * $maskStride
        for ($x = 0; $x -lt $size; $x++) {
            if ($pixels[($y * $size + $x) * 4 + 3] -eq 0) {
                $mask[$maskRow + [int][math]::Floor($x / 8)] = $mask[$maskRow + [int][math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8))
            }
        }
    }
    $writer.Write($mask)
    $writer.Flush()
    , $stream.ToArray()
}

$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$image = [System.Drawing.Bitmap]::FromFile($sourcePath)
if ($image.Width -ne $image.Height) { throw "Obraz musi być kwadratowy (jest $($image.Width) x $($image.Height))." }

$entries = foreach ($size in $Sizes) {
    $resized = Resize-Image $image $size
    if ($size -ge 256) {
        $png = New-Object System.IO.MemoryStream
        $resized.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $png.ToArray()
    }
    else {
        $bytes = ConvertTo-Dib $resized
    }
    $resized.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $bytes }
}
$image.Dispose()

# Plik .ico: nagłówek ICONDIR (6 B), katalog obrazów (16 B na rozmiar), dane obrazów
$stream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $stream
$writer.Write([int16]0)                    # zarezerwowane
$writer.Write([int16]1)                    # typ: ikona
$writer.Write([int16]$entries.Count)

$offset = 6 + 16 * $entries.Count
foreach ($entry in $entries) {
    $dimension = if ($entry.Size -ge 256) { 0 } else { $entry.Size }   # 0 oznacza 256
    $writer.Write([byte]$dimension)        # szerokość
    $writer.Write([byte]$dimension)        # wysokość
    $writer.Write([byte]0)                 # liczba kolorów palety (brak)
    $writer.Write([byte]0)                 # zarezerwowane
    $writer.Write([int16]1)                # płaszczyzny
    $writer.Write([int16]32)               # bity na piksel
    $writer.Write([int]$entry.Bytes.Length)
    $writer.Write([int]$offset)
    $offset += $entry.Bytes.Length
}
foreach ($entry in $entries) { $writer.Write($entry.Bytes) }
$writer.Flush()

$outputPath = [System.IO.Path]::GetFullPath($Output)
[System.IO.File]::WriteAllBytes($outputPath, $stream.ToArray())
Write-Host "Zapisano $outputPath ($($Sizes -join ', ') px, $([math]::Round($stream.Length / 1KB)) KB)"
