# Makes the installer's license page (License.rtf) and wizard pictures (banner.bmp, dialog.bmp).
# Run once after changing the license text or icon:  powershell -ExecutionPolicy Bypass -File make_assets.ps1
Add-Type -AssemblyName System.Drawing
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here

# ---- License.rtf: the notices, then the full GPL text
function ConvertTo-RtfText([string]$text) {
    $sb = New-Object System.Text.StringBuilder
    foreach ($ch in $text.ToCharArray()) {
        $code = [int]$ch
        if ($ch -eq '\' -or $ch -eq '{' -or $ch -eq '}') { [void]$sb.Append('\' + $ch) }
        elseif ($ch -eq "`n") { [void]$sb.Append("\par`r`n") }
        elseif ($ch -eq "`r") { }
        elseif ($ch -eq "`t") { [void]$sb.Append('\tab ') }
        elseif ($code -gt 127) { [void]$sb.Append("\u$code?") }
        else { [void]$sb.Append($ch) }
    }
    $sb.ToString()
}
$notice = [System.IO.File]::ReadAllText((Join-Path $root 'THIRD-PARTY-NOTICES.txt'))
$gpl = [System.IO.File]::ReadAllText((Join-Path $root 'COPYING'))
$rtf = "{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}{\f1 Consolas;}}\fs17`r`n" +
       "\f0\b mp3_tuner is free software (GNU GPL v2 or later).\b0  You may use it for any purpose. " +
       "Please read the notices below; the full license follows.\par\par`r`n" +
       "\f1\fs15 " + (ConvertTo-RtfText $notice) + "\par\par " + (ConvertTo-RtfText $gpl) + "}"
[System.IO.File]::WriteAllText((Join-Path $here 'License.rtf'), $rtf, [System.Text.Encoding]::ASCII)

# ---- pictures
# Take the largest (PNG) picture out of the .ico directly (old System.Drawing can't decode it from an Icon).
$ico = [System.IO.File]::ReadAllBytes((Join-Path $root 'assets\app.ico'))
$count = [BitConverter]::ToUInt16($ico, 4)
$best = 0; $bestSize = 0
for ($i = 0; $i -lt $count; $i++) {
    $e = 6 + 16 * $i
    $dim = if ($ico[$e] -eq 0) { 256 } else { $ico[$e] }
    if ($dim -gt $bestSize) { $bestSize = $dim; $best = $e }
}
$len = [BitConverter]::ToUInt32($ico, $best + 8); $off = [BitConverter]::ToUInt32($ico, $best + 12)
$iconBmp = [System.Drawing.Image]::FromStream((New-Object System.IO.MemoryStream (, $ico[$off..($off + $len - 1)])))
$dark1 = [System.Drawing.Color]::FromArgb(36, 38, 44)
$dark2 = [System.Drawing.Color]::FromArgb(22, 23, 28)
$orange = [System.Drawing.Color]::FromArgb(204, 85, 0)

function Save-Bmp($bmp, $name) {
    $bmp.Save((Join-Path $here $name), [System.Drawing.Imaging.ImageFormat]::Bmp)
    $bmp.Dispose()
}

# Banner (493x58): the dialog title is drawn in black on the left, so keep that part light.
$b = New-Object System.Drawing.Bitmap 493, 58
$g = [System.Drawing.Graphics]::FromImage($b)
$g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'
$g.Clear([System.Drawing.Color]::White)
$grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 330, 0), (New-Object System.Drawing.Point 493, 0), ([System.Drawing.Color]::White), $dark1
$g.FillRectangle($grad, 330, 0, 163, 58)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $orange), 0, 55, 493, 3)
$g.DrawImage($iconBmp, 437, 5, 46, 46)
$g.Dispose(); Save-Bmp $b 'banner.bmp'

# Dialog (493x312): picture panel on the left (164 px); the welcome text sits on the right, in black.
$d = New-Object System.Drawing.Bitmap 493, 312
$g = [System.Drawing.Graphics]::FromImage($d)
$g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.TextRenderingHint = 'AntiAliasGridFit'
$g.Clear([System.Drawing.Color]::White)
$grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 0, 312), $dark1, $dark2
$g.FillRectangle($grad, 0, 0, 164, 312)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $orange), 161, 0, 3, 312)
$g.DrawImage($iconBmp, 26, 40, 112, 112)
$font = New-Object System.Drawing.Font 'Segoe UI Semibold', 15
$small = New-Object System.Drawing.Font 'Segoe UI', 8.5
$fmt = New-Object System.Drawing.StringFormat
$fmt.Alignment = 'Center'
$g.DrawString('mp3_tuner', $font, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(240, 128, 40))), (New-Object System.Drawing.RectangleF 0, 165, 161, 30), $fmt)
$g.DrawString("Exact pitch shifting`nfor singers", $small, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(190, 192, 200))), (New-Object System.Drawing.RectangleF 0, 200, 161, 40), $fmt)
$g.Dispose(); Save-Bmp $d 'dialog.bmp'

$iconBmp.Dispose()
"License.rtf, banner.bmp, dialog.bmp written to $here"
