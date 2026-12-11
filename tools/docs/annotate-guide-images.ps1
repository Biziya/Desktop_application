# Draws red highlights on copies of the user guide screenshots.
# Reads docs/guide-images/*.png (left untouched) and writes docs/guide-images-annotated/*.png at the same pixel size.
#   powershell -ExecutionPolicy Bypass -File tools/docs/annotate-guide-images.ps1 <repository root>
param([Parameter(Mandatory = $true)][string]$Root)
Add-Type -AssemblyName System.Drawing

$src = Join-Path $Root 'docs\guide-images'
$dst = Join-Path $Root 'docs\guide-images-annotated'
New-Item -ItemType Directory -Force $dst | Out-Null

$red = [System.Drawing.Color]::FromArgb(255, 0xE0, 0x24, 0x24)

# Shapes: e = ellipse (icons, round controls), p = pill (text buttons), r = rounded rectangle (fields, rows, panels).
# x1,y1,x2,y2 = outline box in image pixels; s = stroke width; n = badge number (0 = none); bx,by = badge centre.
function S($t, $x1, $y1, $x2, $y2, $n = 0, $bx = 0, $by = 0, $s = 4) {
  [pscustomobject]@{ t = $t; x1 = $x1; y1 = $y1; x2 = $x2; y2 = $y2; n = $n; bx = $bx; by = $by; s = $s }
}

$images = [ordered]@{
  'gg-main.png' = @(
    (S p 210 308 357 348 1 192 328),          # Connect
    (S r 300 122 536 158 2 282 140),          # Status line
    (S p 757 368 965 410 3 739 389)           # Start Data Logging
  )
  'core-information.png' = @(
    (S r 261 136 654 258 1 245 148),          # Existing / New + Drillhole
    (S p 1082 380 1256 438 2 1064 409),       # Save & Continue
    (S r 274 650 1258 843 3 252 664 7)        # both SQLite paths + Retry / Change Database (most prominent)
  )
  'device-status-problem.png' = @(
    (S p 1141 14 1292 48 1 1122 31),          # File not found
    (S r 9 41 430 68 2 447 55)               # explanation line
  )
  'new-drillhole.png' = @(
    (S p 342 138 418 174 1 437 156),          # New
    (S r 872 203 986 292 2 1000 300)          # empty Campaign + "Campaign is required."
  )
  'measurement.png' = @(
    (S p 262 260 476 308 1 241 284),          # Start / Stop
    (S r 1012 94 1226 144 2 994 96),          # Live + CPS / CPM
    (S e 1228 99 1264 137 3 1282 150),        # eye icon
    (S r 728 182 1258 210 0),                 # dashed threshold line (part of 3)
    (S e 484 126 676 314 4 690 136)           # countdown
  )
  'measuring.png' = @(
    (S e 292 46 534 284)                      # running countdown
  )
  'monitoring.png' = @(
    (S r 252 166 1046 206 1 262 222),         # detector row
    (S p 1048 169 1152 205 2 1170 187)        # Take sample
  )
  'upload-data.png' = @(
    (S p 953 19 1095 71 1 1024 92),           # Import CSV
    (S r 1222 376 1278 516 2 1250 532),       # Delete column
    (S p 1099 19 1245 71 3 1172 92)           # Upload Data
  )
  'data-viewer.png' = @(
    (S r 262 159 634 213 1 246 186),          # Drillhole
    (S e 1212 155 1272 215 2 1252 234)        # Refresh icon
  )
  'help-drawer.png' = @(
    (S r 892 4 1304 853 1 870 72),            # Help panel
    (S e 1258 11 1296 49 2 1236 30),          # close
    (S r 900 828 1112 852 3 1132 840)         # F1 / Esc hint
  )
}

function RoundedPath($x1, $y1, $x2, $y2, $r) {
  $g = New-Object System.Drawing.Drawing2D.GraphicsPath
  $w = $x2 - $x1; $h = $y2 - $y1; $r = [Math]::Min($r, [Math]::Min($w, $h) / 2); $d = 2 * $r
  $g.AddArc($x1, $y1, $d, $d, 180, 90)
  $g.AddArc($x2 - $d, $y1, $d, $d, 270, 90)
  $g.AddArc($x2 - $d, $y2 - $d, $d, $d, 0, 90)
  $g.AddArc($x1, $y2 - $d, $d, $d, 90, 90)
  $g.CloseFigure()
  return $g
}

foreach ($name in $images.Keys) {
  $orig = [System.Drawing.Image]::FromFile((Join-Path $src $name))
  $bmp = New-Object System.Drawing.Bitmap($orig.Width, $orig.Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $bmp.SetResolution($orig.HorizontalResolution, $orig.VerticalResolution)
  $gr = [System.Drawing.Graphics]::FromImage($bmp)
  $gr.DrawImage($orig, 0, 0, $orig.Width, $orig.Height)
  $orig.Dispose()
  $gr.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $gr.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
  $gr.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

  foreach ($sh in $images[$name]) {
    $pen = New-Object System.Drawing.Pen($red, $sh.s)
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    switch ($sh.t) {
      'e' { $gr.DrawEllipse($pen, [float]$sh.x1, [float]$sh.y1, [float]($sh.x2 - $sh.x1), [float]($sh.y2 - $sh.y1)) }
      'p' { $path = RoundedPath $sh.x1 $sh.y1 $sh.x2 $sh.y2 999; $gr.DrawPath($pen, $path); $path.Dispose() }
      'r' { $path = RoundedPath $sh.x1 $sh.y1 $sh.x2 $sh.y2 12; $gr.DrawPath($pen, $path); $path.Dispose() }
    }
    $pen.Dispose()
  }
  # Badges last, so they sit on top of every outline.
  foreach ($sh in $images[$name]) {
    if ($sh.n -le 0) { continue }
    $d = 28
    $brush = New-Object System.Drawing.SolidBrush($red)
    $gr.FillEllipse($brush, [float]($sh.bx - $d / 2), [float]($sh.by - $d / 2), [float]$d, [float]$d)
    $ring = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 2)
    $gr.DrawEllipse($ring, [float]($sh.bx - $d / 2), [float]($sh.by - $d / 2), [float]$d, [float]$d)
    $font = New-Object System.Drawing.Font('Segoe UI', 13, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = [System.Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
    $rect = New-Object System.Drawing.RectangleF([float]($sh.bx - $d / 2), [float]($sh.by - $d / 2 + 1), [float]$d, [float]$d)
    $gr.DrawString([string]$sh.n, $font, [System.Drawing.Brushes]::White, $rect, $fmt)
    $brush.Dispose(); $ring.Dispose(); $font.Dispose(); $fmt.Dispose()
  }
  $gr.Dispose()
  $out = Join-Path $dst $name
  $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  Write-Output ("{0}  {1}x{2}" -f $name, (New-Object System.Drawing.Bitmap $out).Width, (New-Object System.Drawing.Bitmap $out).Height)
}
