[CmdletBinding()]
param(
    [string]$SvgPath,
    [string]$OutputPath,
    [int[]]$Sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($SvgPath)) {
    $SvgPath = Join-Path $PSScriptRoot '..\src\OracleTracer.Desktop\Resources\AppIcon.svg'
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $PSScriptRoot '..\src\OracleTracer.Desktop\Resources\AppIcon.ico'
}

$resolvedSvgPath = (Resolve-Path -LiteralPath $SvgPath).ProviderPath
$outputFullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)

if ($null -eq $Sizes -or $Sizes.Count -eq 0) {
    throw 'At least one icon size must be specified.'
}

$seenSizes = New-Object 'System.Collections.Generic.HashSet[int]'
foreach ($size in $Sizes) {
    if ($size -lt 1 -or $size -gt 256) {
        throw "Icon frame size must be between 1 and 256 pixels; got $size."
    }
    if (-not $seenSizes.Add($size)) {
        throw "Duplicate icon frame size: $size."
    }
}

Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function ConvertTo-InvariantDouble {
    param(
        [string]$Value,
        [string]$Name = 'value'
    )
    $parsed = 0.0
    if (-not [double]::TryParse(
            $Value,
            [System.Globalization.NumberStyles]::Float,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [ref]$parsed)) {
        throw "Invalid numeric value '$Value' for $Name."
    }
    if ([double]::IsNaN($parsed) -or [double]::IsInfinity($parsed)) {
        throw "Non-finite numeric value '$Value' for $Name."
    }
    return $parsed
}

function Get-SvgAttribute {
    param(
        [System.Xml.XmlElement]$Element,
        [string]$Name,
        [string]$Default = ''
    )
    if ($Element.HasAttribute($Name)) {
        return $Element.GetAttribute($Name).Trim()
    }
    return $Default
}

function ConvertTo-FrozenBrush {
    param([string]$ColorText)
    if ([string]::IsNullOrWhiteSpace($ColorText) -or $ColorText.Trim().Equals('none', [System.StringComparison]::OrdinalIgnoreCase)) {
        return $null
    }
    $color = [System.Windows.Media.ColorConverter]::ConvertFromString($ColorText.Trim())
    $brush = New-Object System.Windows.Media.SolidColorBrush([System.Windows.Media.Color]$color)
    $brush.Freeze()
    return $brush
}

function Get-PenLineCap {
    param([string]$Value)
    switch ($Value.ToLowerInvariant()) {
        'round'  { return [System.Windows.Media.PenLineCap]::Round }
        'square' { return [System.Windows.Media.PenLineCap]::Square }
        'butt'   { return [System.Windows.Media.PenLineCap]::Flat }
        ''       { return [System.Windows.Media.PenLineCap]::Flat }
        default  { throw "Unsupported stroke-linecap '$Value'." }
    }
}

function Get-PenLineJoin {
    param([string]$Value)
    switch ($Value.ToLowerInvariant()) {
        'round' { return [System.Windows.Media.PenLineJoin]::Round }
        'bevel' { return [System.Windows.Media.PenLineJoin]::Bevel }
        'miter' { return [System.Windows.Media.PenLineJoin]::Miter }
        ''      { return [System.Windows.Media.PenLineJoin]::Miter }
        default { throw "Unsupported stroke-linejoin '$Value'." }
    }
}

function New-SvgPen {
    param(
        [System.Xml.XmlElement]$Element,
        [string]$DefaultStroke,
        [string]$DefaultStrokeWidth,
        [string]$DefaultLineCap,
        [string]$DefaultLineJoin
    )
    $strokeBrush = ConvertTo-FrozenBrush (Get-SvgAttribute $Element 'stroke' $DefaultStroke)
    if ($null -eq $strokeBrush) {
        return $null
    }
    $widthText = Get-SvgAttribute $Element 'stroke-width' $DefaultStrokeWidth
    $strokeWidth = if ([string]::IsNullOrWhiteSpace($widthText)) { 1.0 } else { ConvertTo-InvariantDouble $widthText 'stroke-width' }
    if ($strokeWidth -le 0.0) {
        return $null
    }
    $pen = New-Object System.Windows.Media.Pen($strokeBrush, $strokeWidth)
    $cap = Get-PenLineCap (Get-SvgAttribute $Element 'stroke-linecap' $DefaultLineCap)
    $pen.StartLineCap = $cap
    $pen.EndLineCap = $cap
    $pen.LineJoin = Get-PenLineJoin (Get-SvgAttribute $Element 'stroke-linejoin' $DefaultLineJoin)
    $pen.Freeze()
    return $pen
}

function Render-IconPngBytes {
    param(
        [int]$Size,
        [System.Xml.XmlElement]$Svg,
        [double]$VbX,
        [double]$VbY,
        [double]$VbW,
        [double]$VbH
    )
    $defaultFill = Get-SvgAttribute $Svg 'fill' '#000000'
    $defaultStroke = Get-SvgAttribute $Svg 'stroke' 'none'
    $defaultStrokeWidth = Get-SvgAttribute $Svg 'stroke-width' '1'
    $defaultLineCap = Get-SvgAttribute $Svg 'stroke-linecap' 'butt'
    $defaultLineJoin = Get-SvgAttribute $Svg 'stroke-linejoin' 'miter'

    $scale = [Math]::Min($Size / $VbW, $Size / $VbH)
    $offsetX = ($Size - ($VbW * $scale)) / 2.0 - ($VbX * $scale)
    $offsetY = ($Size - ($VbH * $scale)) / 2.0 - ($VbY * $scale)

    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    try {
        $dc.PushTransform((New-Object System.Windows.Media.TranslateTransform($offsetX, $offsetY)))
        $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform($scale, $scale)))

        foreach ($node in $Svg.ChildNodes) {
            if ($node.NodeType -ne [System.Xml.XmlNodeType]::Element) {
                continue
            }
            $el = [System.Xml.XmlElement]$node
            $tag = $el.LocalName
            if ($tag -eq 'title' -or $tag -eq 'desc' -or $tag -eq 'metadata') {
                continue
            }

            $fillBrush = ConvertTo-FrozenBrush (Get-SvgAttribute $el 'fill' $defaultFill)
            $pen = New-SvgPen $el $defaultStroke $defaultStrokeWidth $defaultLineCap $defaultLineJoin

            switch ($tag) {
                'rect' {
                    $x = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'x' '0') 'rect x'
                    $y = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'y' '0') 'rect y'
                    $w = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'width') 'rect width'
                    $h = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'height') 'rect height'
                    $rxText = Get-SvgAttribute $el 'rx'
                    $ryText = Get-SvgAttribute $el 'ry'
                    $rx = if (-not [string]::IsNullOrWhiteSpace($rxText)) { ConvertTo-InvariantDouble $rxText 'rect rx' } elseif (-not [string]::IsNullOrWhiteSpace($ryText)) { ConvertTo-InvariantDouble $ryText 'rect ry' } else { 0.0 }
                    $ry = if (-not [string]::IsNullOrWhiteSpace($ryText)) { ConvertTo-InvariantDouble $ryText 'rect ry' } elseif (-not [string]::IsNullOrWhiteSpace($rxText)) { ConvertTo-InvariantDouble $rxText 'rect rx' } else { 0.0 }
                    $rx = [Math]::Max(0.0, [Math]::Min($rx, $w / 2.0))
                    $ry = [Math]::Max(0.0, [Math]::Min($ry, $h / 2.0))
                    $dc.DrawRoundedRectangle($fillBrush, $pen, (New-Object System.Windows.Rect($x, $y, $w, $h)), $rx, $ry)
                }
                'path' {
                    $d = Get-SvgAttribute $el 'd'
                    if ([string]::IsNullOrWhiteSpace($d)) {
                        throw 'SVG path element is missing a d attribute.'
                    }
                    $geometry = [System.Windows.Media.Geometry]::Parse($d)
                    $geometry.Freeze()
                    $dc.DrawGeometry($fillBrush, $pen, $geometry)
                }
                'circle' {
                    $cx = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'cx' '0') 'circle cx'
                    $cy = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'cy' '0') 'circle cy'
                    $r = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'r') 'circle r'
                    $dc.DrawEllipse($fillBrush, $pen, (New-Object System.Windows.Point($cx, $cy)), $r, $r)
                }
                'ellipse' {
                    $cx = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'cx' '0') 'ellipse cx'
                    $cy = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'cy' '0') 'ellipse cy'
                    $rx = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'rx') 'ellipse rx'
                    $ry = ConvertTo-InvariantDouble (Get-SvgAttribute $el 'ry') 'ellipse ry'
                    $dc.DrawEllipse($fillBrush, $pen, (New-Object System.Windows.Point($cx, $cy)), $rx, $ry)
                }
                default {
                    throw "Unsupported SVG element '<$tag>'."
                }
            }
        }

        $dc.Pop()
        $dc.Pop()
    } finally {
        $dc.Close()
    }

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap(
        $Size,
        $Size,
        96.0,
        96.0,
        [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)

    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $pngStream = New-Object System.IO.MemoryStream
    try {
        $encoder.Save($pngStream)
        return ,$pngStream.ToArray()
    } finally {
        $pngStream.Dispose()
    }
}

function Import-SvgDocument {
    param([string]$Path)

    $xmlSettings = New-Object System.Xml.XmlReaderSettings
    $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $xmlSettings.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create($Path, $xmlSettings)
    try {
        $doc = New-Object System.Xml.XmlDocument
        $doc.XmlResolver = $null
        $doc.Load($reader)
    } finally {
        $reader.Dispose()
    }

    $svg = $doc.DocumentElement
    if ($null -eq $svg -or $svg.LocalName -ne 'svg') {
        throw "Root element of '$Path' must be <svg>."
    }

    $viewBoxText = Get-SvgAttribute $svg 'viewBox'
    if ([string]::IsNullOrWhiteSpace($viewBoxText)) {
        throw "SVG root element of '$Path' must define a viewBox attribute."
    }

    $vbParts = [System.Text.RegularExpressions.Regex]::Split($viewBoxText, '[\s,]+')
    if ($vbParts.Length -ne 4) {
        throw "Invalid SVG viewBox '$viewBoxText' in '$Path'; expected 4 numbers."
    }

    $vbX = ConvertTo-InvariantDouble $vbParts[0] 'viewBox min-x'
    $vbY = ConvertTo-InvariantDouble $vbParts[1] 'viewBox min-y'
    $vbW = ConvertTo-InvariantDouble $vbParts[2] 'viewBox width'
    $vbH = ConvertTo-InvariantDouble $vbParts[3] 'viewBox height'
    if ($vbW -le 0.0 -or $vbH -le 0.0) {
        throw "SVG viewBox width and height must be positive in '$Path'; got '$viewBoxText'."
    }

    return [pscustomobject]@{
        Path = $Path
        Svg  = $svg
        VbX  = $vbX
        VbY  = $vbY
        VbW  = $vbW
        VbH  = $vbH
    }
}

$primarySvg = Import-SvgDocument -Path $resolvedSvgPath
$smallSvg = $null
$hasSmallSizes = $false
foreach ($size in $Sizes) {
    if ($size -ge 16 -and $size -le 64) {
        $hasSmallSizes = $true
        break
    }
}

if ($hasSmallSizes) {
    $svgDir = [System.IO.Path]::GetDirectoryName($resolvedSvgPath)
    $svgBaseName = [System.IO.Path]::GetFileNameWithoutExtension($resolvedSvgPath)
    $svgExt = [System.IO.Path]::GetExtension($resolvedSvgPath)
    if (-not $svgBaseName.EndsWith('.Small', [System.StringComparison]::OrdinalIgnoreCase)) {
        $smallFileName = "$svgBaseName.Small$svgExt"
        $candidateSmallSvgPath = if ([string]::IsNullOrEmpty($svgDir)) {
            $smallFileName
        } else {
            [System.IO.Path]::Combine($svgDir, $smallFileName)
        }
        if (Test-Path -LiteralPath $candidateSmallSvgPath -PathType Leaf) {
            $resolvedSmallSvgPath = (Resolve-Path -LiteralPath $candidateSmallSvgPath).ProviderPath
            $smallSvg = Import-SvgDocument -Path $resolvedSmallSvgPath
        }
    }
}

$frames = New-Object 'System.Collections.Generic.List[object]'
foreach ($size in $Sizes) {
    $frameSvg = if ($null -ne $smallSvg -and $size -ge 16 -and $size -le 64) { $smallSvg } else { $primarySvg }
    [byte[]]$pngBytes = Render-IconPngBytes -Size $size -Svg $frameSvg.Svg -VbX $frameSvg.VbX -VbY $frameSvg.VbY -VbW $frameSvg.VbW -VbH $frameSvg.VbH
    $frames.Add([pscustomobject]@{
        Size  = [int]$size
        Bytes = $pngBytes
    })
}

$outputDir = [System.IO.Path]::GetDirectoryName($outputFullPath)
if (-not [string]::IsNullOrEmpty($outputDir)) {
    [void][System.IO.Directory]::CreateDirectory($outputDir)
}

$icoStream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($icoStream)
try {
    # ICONDIR header (6 bytes)
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)

    # ICONDIRENTRY table (16 bytes per frame)
    [uint32]$offset = 6 + (16 * $frames.Count)
    foreach ($frame in $frames) {
        [byte]$dim = if ($frame.Size -eq 256) { 0 } else { $frame.Size }
        [uint32]$length = $frame.Bytes.Length
        $writer.Write($dim)
        $writer.Write($dim)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write($length)
        $writer.Write($offset)
        $offset = [uint32]($offset + $length)
    }

    foreach ($frame in $frames) {
        $writer.Write([byte[]]$frame.Bytes)
    }

    $writer.Flush()
    [System.IO.File]::WriteAllBytes($outputFullPath, $icoStream.ToArray())
} finally {
    $writer.Dispose()
    $icoStream.Dispose()
}

Write-Host "Generated $outputFullPath ($($frames.Count) PNG frames: $($Sizes -join ', ') px)."
