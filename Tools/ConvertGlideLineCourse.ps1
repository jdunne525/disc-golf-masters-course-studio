[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ProjectPath,
    [Parameter(Mandatory = $true)][string]$LayoutPath,
    [string]$CatalogPath = '',
    [string]$BaseCourse = '',
    [string]$BaseLayout = '',
    [string]$TeeLevel = '',
    [string]$Pin = '',
    # The hole plan (Tools/CourseLayouts.cjs layout file): which Studio hole each game hole plays, with
    # its tee, pin, par and game tee pad, and how many holes the course plays. -PlanLayout picks which
    # layout of the plan to port; without it the plan's default layout is used. The name is
    # -PlanLayout, not -Layout: that name collides with the output layout object built here.
    [string]$LayoutFile = '',
    [string]$PlanLayout = '',
    [string]$CourseId = '',
    [string]$CourseName = '',
    [string[]]$BaseLengths = @(),
    [bool]$ObZones = $true,
    [ValidateSet('courseOffsets', 'unityWorld')][string]$CoordinateSpace = 'courseOffsets',
    [string]$ScenePath = '',
    [string]$BundlePath = '',
    [switch]$Overwrite
)

$ErrorActionPreference = 'Stop'

# GlideLine Studio course document -> DGM course-layout interchange JSON.
#
# Input is one GlideLine Studio course document (the JSON the app saves for a course; files are often
# named <course>.dgcourse.json). It holds the course plan in feet, a coarse terrain height grid, and
# items for tees, baskets, trees, areas, lines, structures and amenities. GlideLine stores distances in
# feet and only shows them in metres when `units` says so, so `units` is never read as a scale here.
#
# Output is Tools/Schemas/course-layout-interchange.schema.json with coordinateSpace 'courseOffsets'.
# ConvertCourseLayoutJson.ps1 turns that into the DGM course JSON and card.
#
# What is ported: hole order, the played layout's tee colour and pin, the tee-to-basket line with its
# doglegs, the tee's aim, the hole's length, its par (GlideLine's own PDGA rule, so climb, doglegs and
# foliage carry the par), and out-of-bounds areas and lines as per-hole OB polygons clipped to the
# hole's own corridor.
# With -LayoutFile (Tools/CourseLayouts.cjs layout file, schemaVersion 2) the hole plan is the course:
# each game hole names the Studio hole it comes from, the tee and pin it plays, the par it carries and
# the game tee pad it stands on, and the plan's hole count says how many holes the course plays. A
# version 1 file names no Studio hole, so the document's own hole order stays the course.
# What is left out: the terrain shape and elevation as ground, trees, structures, amenities, paths and
# roads, mandos, drop zones, and out-of-play areas that are not OB. DGM plays the base course's ground,
# so each hole is laid out in its own tee's frame; holes are not placed relative to one another.
#
# Base course and layout: -BaseCourse and -BaseLayout stand as given. Otherwise every catalog layout
# with the same hole count is scored on how far each of its holes sits from the ported hole's distance,
# and the smallest total wins, because a hole laid onto a base hole of a very different length would
# drag its basket a long way across the base course's ground.

$allowedBases = @('CanonPark', 'MinokaSprings', 'BaldurDgc', 'MapleHill', 'ChampionsLanding', 'WinthropGold', 'NokiaDiscGolfPark', 'Terminalen')
$teeOrder = @('gold', 'blue', 'white', 'red', 'green', 'purple')
$pinOrder = @('a', 'b', 'c', 'd', 'e')
# GlideLine's par table in feet per tee colour: where par 4, par 5 and par 6 begin.
$parThresholds = @{
    gold   = @(250, 625, 1000)
    blue   = @(200, 525, 800)
    white  = @(160, 450, 675)
    red    = @(140, 375, 550)
    green  = @(100, 325, 475)
    purple = @(80, 275, 400)
}
# GlideLine's usual line widths in feet, so an OB line becomes a strip of the width it is drawn at.
$lineWidths = @{ ob = 0; path = 5; walk = 0; road = 22; fence = 0; stream = 6; power = 0; hedge = 4; wall = 2 }
$curvedLineKinds = @($lineWidths.Keys)
$straightAreaKinds = @('parking', 'building', 'field')
$metersPerFoot = 0.3048
$heavyFoliageFactor = 1.12
# An OB area counts for a hole when it touches the hole's fairway (GlideLine's fairway outline is the
# throw line widened by half the fairway plus this extra), and an OB way when it comes this near.
$areaReachFeet = 20
$lineReachFeet = 40
# GlideLine reads the side a hole lies on up to 300 ft away, and "and beyond" runs out that far.
$sideReachFeet = 300
$beyondDepthFeet = 250
# The hole's own corridor an OB polygon is cut to, so a zone shared by several holes keeps only the
# part that belongs to this hole's stretch of ground.
$corridorSideFeet = 150
$corridorAheadFeet = 100
$corridorBehindFeet = 80
$minimumZoneSquareMeters = 15

function Assert-Number([object]$Value, [string]$Name, [double]$Minimum, [double]$Maximum, [switch]$Integer) {
    if ($null -eq $Value -or $Value -is [bool]) { throw "$Name must be a finite number." }
    $parsed = 0.0
    $text = [Convert]::ToString($Value, [Globalization.CultureInfo]::InvariantCulture)
    if (-not [double]::TryParse($text, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsed) -or
        [double]::IsNaN($parsed) -or [double]::IsInfinity($parsed) -or $parsed -lt $Minimum -or $parsed -gt $Maximum) {
        throw "$Name must be between $Minimum and $Maximum."
    }
    if ($Integer -and $parsed -ne [math]::Truncate($parsed)) { throw "$Name must be an integer." }
    if ($Integer) { return [int]$parsed }
    return $parsed
}

function Assert-Text([object]$Value, [string]$Name, [int]$MinimumLength, [int]$MaximumLength) {
    if ($Value -isnot [string]) { throw "$Name must be text." }
    $text = $Value.Trim()
    if ($text.Length -lt $MinimumLength -or $text.Length -gt $MaximumLength) {
        throw "$Name must contain $MinimumLength-$MaximumLength characters."
    }
    return $text
}

function Get-PlanPoint([object]$Point, [string]$Name) {
    if ($null -eq $Point) { throw "$Name is required." }
    return [pscustomobject]@{
        x = Assert-Number $Point.x "$Name.x" -100000 100000
        y = Assert-Number $Point.y "$Name.y" -100000 100000
    }
}

function Get-PlanPoints([object]$Points, [string]$Name) {
    if ($null -eq $Points) { return @() }
    $index = 0
    $list = [System.Collections.Generic.List[object]]::new()
    foreach ($point in @($Points)) {
        if ($null -eq $point) { throw "$Name[$index] is null." }
        $list.Add((Get-PlanPoint $point "$Name[$index]"))
        $index++
    }
    return @($list)
}

function Get-Length([double]$X, [double]$Y) {
    # [Math]::Hypot is absent from Windows PowerShell's .NET Framework, so the Pythagorean sum is
    # written out; it is the same value for the plan's magnitudes.
    return [Math]::Sqrt($X * $X + $Y * $Y)
}

function Get-Maximum([double]$A, [double]$B) {
    # PowerShell's [Math]::Max/Min pick the Int32 overload when a plain whole number is written next
    # to a fraction, which rounds the fraction; these take doubles, so the value is kept.
    if ($A -ge $B) { return $A }
    return $B
}

function Get-Minimum([double]$A, [double]$B) {
    if ($A -le $B) { return $A }
    return $B
}

function Clamp-Value([double]$Value, [double]$Low, [double]$High) {
    if ($Value -lt $Low) { return $Low }
    if ($Value -gt $High) { return $High }
    return $Value
}

function Get-Distance([pscustomobject]$A, [pscustomobject]$B) { return Get-Length ($B.x - $A.x) ($B.y - $A.y) }

function Get-PathLength([object]$Points) {
    $total = 0.0
    for ($i = 1; $i -lt $Points.Count; $i++) { $total += Get-Distance $Points[$i - 1] $Points[$i] }
    return $total
}

function Smooth-Path([object]$Points, [int]$PerSegment) {
    if ($Points.Count -lt 3) {
        return @($Points | ForEach-Object { [pscustomobject]@{ x = $_.x; y = $_.y } })
    }
    $out = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $Points.Count - 1; $i++) {
        $p0 = if ($i -ge 1) { $Points[$i - 1] } else { $Points[$i] }
        $p1 = $Points[$i]
        $p2 = $Points[$i + 1]
        $p3 = if ($i + 2 -lt $Points.Count) { $Points[$i + 2] } else { $Points[$i + 1] }
        for ($k = 0; $k -lt $PerSegment; $k++) {
            $t = $k / $PerSegment
            $t2 = $t * $t
            $t3 = $t2 * $t
            $out.Add([pscustomobject]@{
                x = 0.5 * ((2 * $p1.x) + (-$p0.x + $p2.x) * $t + (2 * $p0.x - 5 * $p1.x + 4 * $p2.x - $p3.x) * $t2 + (-$p0.x + 3 * $p1.x - 3 * $p2.x + $p3.x) * $t3)
                y = 0.5 * ((2 * $p1.y) + (-$p0.y + $p2.y) * $t + (2 * $p0.y - 5 * $p1.y + 4 * $p2.y - $p3.y) * $t2 + (-$p0.y + 3 * $p1.y - 3 * $p2.y + $p3.y) * $t3)
            })
        }
    }
    $last = $Points[$Points.Count - 1]
    $out.Add([pscustomobject]@{ x = $last.x; y = $last.y })
    return @($out)
}

function Smooth-Closed([object]$Points, [int]$PerSegment) {
    $count = $Points.Count
    if ($count -lt 3) {
        return @($Points | ForEach-Object { [pscustomobject]@{ x = $_.x; y = $_.y } })
    }
    $out = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $count; $i++) {
        $p0 = $Points[($i - 1 + $count) % $count]
        $p1 = $Points[$i]
        $p2 = $Points[($i + 1) % $count]
        $p3 = $Points[($i + 2) % $count]
        for ($k = 0; $k -lt $PerSegment; $k++) {
            $t = $k / $PerSegment
            $t2 = $t * $t
            $t3 = $t2 * $t
            $out.Add([pscustomobject]@{
                x = 0.5 * ((2 * $p1.x) + (-$p0.x + $p2.x) * $t + (2 * $p0.x - 5 * $p1.x + 4 * $p2.x - $p3.x) * $t2 + (-$p0.x + 3 * $p1.x - 3 * $p2.x + $p3.x) * $t3)
                y = 0.5 * ((2 * $p1.y) + (-$p0.y + $p2.y) * $t + (2 * $p0.y - 5 * $p1.y + 4 * $p2.y - $p3.y) * $t2 + (-$p0.y + 3 * $p1.y - 3 * $p2.y + $p3.y) * $t3)
            })
        }
    }
    return @($out)
}

function Get-DistanceToSegment([pscustomobject]$Point, [pscustomobject]$A, [pscustomobject]$B) {
    $dx = $B.x - $A.x
    $dy = $B.y - $A.y
    $lengthSquared = $dx * $dx + $dy * $dy
    $t = 0.0
    if ($lengthSquared -gt 0) { $t = (($Point.x - $A.x) * $dx + ($Point.y - $A.y) * $dy) / $lengthSquared }
    $t = Clamp-Value $t 0 1
    return Get-Length ($Point.x - ($A.x + $t * $dx)) ($Point.y - ($A.y + $t * $dy))
}

function Get-DistanceToPath([pscustomobject]$Point, [object]$Points) {
    $best = [double]::PositiveInfinity
    for ($i = 1; $i -lt $Points.Count; $i++) {
        $distance = Get-DistanceToSegment $Point $Points[$i - 1] $Points[$i]
        if ($distance -lt $best) { $best = $distance }
    }
    return $best
}

function Get-Bounds([object]$Points) {
    $minX = [double]::PositiveInfinity
    $maxX = [double]::NegativeInfinity
    $minY = [double]::PositiveInfinity
    $maxY = [double]::NegativeInfinity
    foreach ($point in $Points) {
        if ($point.x -lt $minX) { $minX = $point.x }
        if ($point.x -gt $maxX) { $maxX = $point.x }
        if ($point.y -lt $minY) { $minY = $point.y }
        if ($point.y -gt $maxY) { $maxY = $point.y }
    }
    return [pscustomobject]@{ minX = $minX; maxX = $maxX; minY = $minY; maxY = $maxY }
}

function Get-PolygonArea([object]$Points) {
    # Points are hole-frame metres: right and forward.
    $sum = 0.0
    for ($i = 0; $i -lt $Points.Count; $i++) {
        $p = $Points[$i]
        $q = $Points[($i + 1) % $Points.Count]
        $sum += $p.right * $q.forward - $q.right * $p.forward
    }
    return [Math]::Abs($sum) / 2
}

function Clip-ToRectangle([object]$Points, [double]$MinRight, [double]$MaxRight, [double]$MinForward, [double]$MaxForward) {
    # Sutherland-Hodgman against the corridor's four edges; points are hole-frame feet.
    $edges = @(
        @{ Limit = $MinRight; Inside = { param($p, $limit) $p.right -ge $limit }; Factor = { param($a, $b, $limit) ($limit - $a.right) / ($b.right - $a.right) } },
        @{ Limit = $MaxRight; Inside = { param($p, $limit) $p.right -le $limit }; Factor = { param($a, $b, $limit) ($a.right - $limit) / ($a.right - $b.right) } },
        @{ Limit = $MinForward; Inside = { param($p, $limit) $p.forward -ge $limit }; Factor = { param($a, $b, $limit) ($limit - $a.forward) / ($b.forward - $a.forward) } },
        @{ Limit = $MaxForward; Inside = { param($p, $limit) $p.forward -le $limit }; Factor = { param($a, $b, $limit) ($a.forward - $limit) / ($a.forward - $b.forward) } }
    )
    $current = @($Points)
    foreach ($edge in $edges) {
        if ($current.Count -eq 0) { return @() }
        $next = [System.Collections.Generic.List[object]]::new()
        $count = $current.Count
        for ($i = 0; $i -lt $count; $i++) {
            $point = $current[$i]
            $previous = $current[($i + $count - 1) % $count]
            $inside = & $edge.Inside $point $edge.Limit
            $previousInside = & $edge.Inside $previous $edge.Limit
            if ($inside) {
                if (-not $previousInside) {
                    $factor = & $edge.Factor $previous $point $edge.Limit
                    $next.Add([pscustomobject]@{
                        right = $previous.right + ($point.right - $previous.right) * $factor
                        forward = $previous.forward + ($point.forward - $previous.forward) * $factor
                    })
                }
                $next.Add([pscustomobject]@{ right = $point.right; forward = $point.forward })
            }
            elseif ($previousInside) {
                $factor = & $edge.Factor $previous $point $edge.Limit
                $next.Add([pscustomobject]@{
                    right = $previous.right + ($point.right - $previous.right) * $factor
                    forward = $previous.forward + ($point.forward - $previous.forward) * $factor
                })
            }
        }
        $current = @($next)
    }
    return $current
}

function New-StripPolygon([object]$Points, [double]$HalfWidth) {
    if ($Points.Count -lt 2) { return @() }
    $oneSide = [System.Collections.Generic.List[object]]::new()
    $otherSide = [System.Collections.Generic.List[object]]::new()
    foreach ($edge in Get-LineEdges $Points $HalfWidth) {
        $oneSide.Add([pscustomobject]@{ x = $edge.left.x; y = $edge.left.y })
        $otherSide.Add([pscustomobject]@{ x = $edge.right.x; y = $edge.right.y })
    }
    $otherSide.Reverse()
    return @(@($oneSide) + @($otherSide))
}

function Get-LineEdges([object]$Points, [double]$HalfWidth) {
    # The two edges of a way drawn with a width. GlideLine's plan has y downwards, so side 1 (right of
    # the way it runs) is the plan's (-dy, dx) side, the same sign GlideLine's own side test uses.
    $edges = [System.Collections.Generic.List[object]]::new()
    if ($Points.Count -lt 2) { return @($edges) }
    for ($i = 0; $i -lt $Points.Count; $i++) {
        $previous = $Points[[Math]::Max(0, $i - 1)]
        $next = $Points[[Math]::Min($Points.Count - 1, $i + 1)]
        $dx = $next.x - $previous.x
        $dy = $next.y - $previous.y
        $length = Get-Length $dx $dy
        if ($length -le 0) { $length = 1 }
        $nx = -$dy / $length * $HalfWidth
        $ny = $dx / $length * $HalfWidth
        $edges.Add([pscustomobject]@{
            right = [pscustomobject]@{ x = $Points[$i].x + $nx; y = $Points[$i].y + $ny }
            left = [pscustomobject]@{ x = $Points[$i].x - $nx; y = $Points[$i].y - $ny }
            center = [pscustomobject]@{ x = $Points[$i].x; y = $Points[$i].y }
        })
    }
    return @($edges)
}

function New-BeyondPolygon([object]$Points, [double]$HalfWidth, [int]$HoleSide, [double]$Depth) {
    # "OB and beyond": out of bounds starts at the line's edge on the holes' side and runs away from
    # them, so the polygon goes from that edge across the way to $Depth feet on the far side.
    $edges = Get-LineEdges $Points $HalfWidth
    if ($edges.Count -lt 2) { return @() }
    $near = [System.Collections.Generic.List[object]]::new()
    $far = [System.Collections.Generic.List[object]]::new()
    foreach ($edge in $edges) {
        $holeEdge = if ($HoleSide -ge 0) { $edge.right } else { $edge.left }
        $outEdge = if ($HoleSide -ge 0) { $edge.left } else { $edge.right }
        $near.Add([pscustomobject]@{ x = $holeEdge.x; y = $holeEdge.y })
        $far.Add([pscustomobject]@{
            x = $outEdge.x + ($outEdge.x - $holeEdge.x) / [Math]::Max(1e-6, (2 * $HalfWidth)) * $Depth
            y = $outEdge.y + ($outEdge.y - $holeEdge.y) / [Math]::Max(1e-6, (2 * $HalfWidth)) * $Depth
        })
    }
    $far.Reverse()
    return @(@($near) + @($far))
}

function Get-PointAlong([object]$Points, [double]$Distance) {
    $wanted = Get-Maximum 0 $Distance
    $walked = 0.0
    for ($i = 1; $i -lt $Points.Count; $i++) {
        $segment = Get-Distance $Points[$i - 1] $Points[$i]
        if ($walked + $segment -ge $wanted) {
            $t = if ($segment -gt 0) { ($wanted - $walked) / $segment } else { 0 }
            return [pscustomobject]@{
                x = $Points[$i - 1].x + ($Points[$i].x - $Points[$i - 1].x) * $t
                y = $Points[$i - 1].y + ($Points[$i].y - $Points[$i - 1].y) * $t
            }
        }
        $walked += $segment
    }
    $last = $Points[$Points.Count - 1]
    return [pscustomobject]@{ x = $last.x; y = $last.y }
}

function Get-SubPath([object]$Points, [double]$FromFraction, [double]$ToFraction) {
    $total = Get-PathLength $Points
    if ($total -le 0 -or $Points.Count -lt 2) { return @() }
    $from = (Clamp-Value $FromFraction 0 1) * $total
    $to = (Clamp-Value $ToFraction 0 1) * $total
    if ($to -le $from) { return @() }
    $out = [System.Collections.Generic.List[object]]::new()
    $out.Add((Get-PointAlong $Points $from))
    $walked = 0.0
    for ($i = 1; $i -lt $Points.Count; $i++) {
        $walked += Get-Distance $Points[$i - 1] $Points[$i]
        if ($walked -gt $from -and $walked -lt $to) { $out.Add([pscustomobject]@{ x = $Points[$i].x; y = $Points[$i].y }) }
    }
    $out.Add((Get-PointAlong $Points $to))
    return @($out)
}

function Get-NearestOnSegment([pscustomobject]$Point, [pscustomobject]$A, [pscustomobject]$B) {
    $dx = $B.x - $A.x
    $dy = $B.y - $A.y
    $lengthSquared = $dx * $dx + $dy * $dy
    $t = 0.0
    if ($lengthSquared -gt 0) { $t = (($Point.x - $A.x) * $dx + ($Point.y - $A.y) * $dy) / $lengthSquared }
    $t = Clamp-Value $t 0 1
    $nearest = [pscustomobject]@{ x = $A.x + $t * $dx; y = $A.y + $t * $dy }
    $cross = $dx * ($Point.y - $A.y) - $dy * ($Point.x - $A.x)
    return [pscustomobject]@{
        distance = Get-Length ($Point.x - $nearest.x) ($Point.y - $nearest.y)
        side = if ($cross -ge 0) { 1 } else { -1 }
    }
}

function Get-HoleSideOfPiece([object]$Piece, [object]$HoleLine, [double]$Reach) {
    # Which side of a way the hole sits on (1 right of the way it is drawn, -1 left, 0 neither near),
    # weighted the way GlideLine weighs it: a hole running along it outweighs one that only passes.
    $right = 0.0
    $left = 0.0
    $lineLength = Get-PathLength $HoleLine
    $steps = [Math]::Floor($lineLength / 20)
    for ($k = 0; $k -le $steps; $k++) {
        $sample = Get-PointAlong $HoleLine (Get-Minimum ($k * 20) $lineLength)
        $best = [double]::PositiveInfinity
        $bestSide = 1
        for ($i = 1; $i -lt $Piece.Count; $i++) {
            $nearest = Get-NearestOnSegment $sample $Piece[$i - 1] $Piece[$i]
            if ($nearest.distance -lt $best) { $best = $nearest.distance; $bestSide = $nearest.side }
        }
        if ($best -le $Reach) {
            $weight = [Math]::Pow(1 - ($best / $Reach), 2)
            if ($bestSide -ge 0) { $right += $weight } else { $left += $weight }
        }
    }
    if ($right + $left -le 0) { return 0 }
    if ($right -ge $left) { return 1 }
    return -1
}

function Test-PointInPolygon([pscustomobject]$Point, [object]$Polygon) {
    if ($Polygon.Count -lt 3) { return $false }
    $inside = $false
    $j = $Polygon.Count - 1
    for ($i = 0; $i -lt $Polygon.Count; $i++) {
        $a = $Polygon[$i]
        $b = $Polygon[$j]
        if (($a.y -gt $Point.y) -ne ($b.y -gt $Point.y)) {
            $crossing = $a.x + (($b.x - $a.x) * ($Point.y - $a.y)) / ($b.y - $a.y)
            if ($Point.x -lt $crossing) { $inside = -not $inside }
        }
        $j = $i
    }
    return $inside
}

function Get-ObPieces([object]$Drawn, [object]$LineItem) {
    # Only the stretches marked OB are out of bounds; with none marked, all of the line is.
    $ranges = [System.Collections.Generic.List[object]]::new()
    if ($null -ne $LineItem.obStretches) {
        foreach ($stretch in @($LineItem.obStretches)) {
            $pair = @($stretch)
            if ($pair.Count -lt 2) { continue }
            $from = Assert-Number $pair[0] 'line.obStretches from' 0 1
            $to = Assert-Number $pair[1] 'line.obStretches to' 0 1
            $low = Get-Minimum $from $to
            $high = Get-Maximum $from $to
            if ($high - $low -lt 0.002) { continue }
            $ranges.Add(@($low, $high))
        }
    }
    if ($ranges.Count -eq 0) { $ranges.Add(@(0, 1)) }
    $pieces = [System.Collections.Generic.List[object]]::new()
    foreach ($range in $ranges) {
        $piece = Get-SubPath $Drawn $range[0] $range[1]
        if (@($piece).Count -ge 2 -and (Get-PathLength $piece) -gt 0.5) { $pieces.Add(@($piece)) }
    }
    # The comma keeps the list of pieces whole: without it PowerShell hands out the pieces one by one,
    # and a caller asking for pieces would get single points.
    return ,$pieces
}

function Test-PieceNearHole([object]$Piece, [object]$HoleLine, [double]$Reach) {
    $length = Get-PathLength $Piece
    $samples = [Math]::Ceiling($length / 10)
    for ($k = 0; $k -le $samples; $k++) {
        $sample = Get-PointAlong $Piece (Get-Minimum ($k * 10) $length)
        if ((Get-DistanceToPath $sample $HoleLine) -lt $Reach) { return $true }
    }
    return $false
}

function Test-AreaNearHole([object]$Outline, [object]$SmoothedLine, [object]$HoleLine, [double]$Reach) {
    # GlideLine counts an area for a hole when it touches the hole's fairway: either a point of the
    # area reaches the fairway, or the hole's own line runs inside the area.
    $bounds = Get-Bounds $SmoothedLine
    foreach ($point in $Outline) {
        if ($point.x - ($bounds.maxX + $Reach) -gt 0) { continue }
        if (($bounds.minX - $Reach) - $point.x -gt 0) { continue }
        if ($point.y - ($bounds.maxY + $Reach) -gt 0) { continue }
        if (($bounds.minY - $Reach) - $point.y -gt 0) { continue }
        if ((Get-DistanceToPath $point $SmoothedLine) -lt $Reach) { return $true }
    }
    $lineLength = Get-PathLength $HoleLine
    $steps = [Math]::Floor($lineLength / 20)
    for ($k = 0; $k -le $steps; $k++) {
        if (Test-PointInPolygon (Get-PointAlong $HoleLine (Get-Minimum ($k * 20) $lineLength)) $Outline) { return $true }
    }
    return $false
}

function Select-Every([object]$Points, [int]$Maximum) {
    if ($Points.Count -le $Maximum) { return @($Points) }
    $out = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $Maximum; $i++) { $out.Add($Points[[int][Math]::Floor($i * $Points.Count / $Maximum)]) }
    return @($out)
}

function Convert-ToHoleFrame([pscustomobject]$Point, [pscustomobject]$Tee, [double]$Cosine, [double]$Sine) {
    # GlideLine's plan has x east and y south, and a turn that reads clockwise on the plan bends right
    # for a player walking the line, so the plan's clockwise side becomes the hole frame's right.
    $dx = $Point.x - $Tee.x
    $dy = $Point.y - $Tee.y
    return [pscustomobject]@{
        right = -$sine * $dx + $cosine * $dy
        forward = $cosine * $dx + $sine * $dy
    }
}

function Convert-FramePointsToMeters([object]$Points) {
    return @($Points | ForEach-Object {
        [pscustomobject]@{
            right = [Math]::Round($_.right * $metersPerFoot, 2)
            forward = [Math]::Round($_.forward * $metersPerFoot, 2)
        }
    })
}

function Get-TerrainHeightFt([pscustomobject]$Point, [hashtable]$Heights, [double]$Grid) {
    if ($Heights.Count -eq 0) { return 0.0 }
    $x0 = [Math]::Floor($Point.x / $Grid) * $Grid
    $y0 = [Math]::Floor($Point.y / $Grid) * $Grid
    $a = $Heights["$x0,$y0"]
    $b = $Heights["$($x0 + $Grid),$y0"]
    $c = $Heights["$x0,$($y0 + $Grid)"]
    $d = $Heights["$($x0 + $Grid),$($y0 + $Grid)"]
    if ($null -eq $a -or $null -eq $b -or $null -eq $c -or $null -eq $d) {
        if ($null -ne $a) { return $a }
        return 0.0
    }
    $u = ($Point.x - $x0) / $Grid
    $v = ($Point.y - $y0) / $Grid
    return $a * (1 - $u) * (1 - $v) + $b * $u * (1 - $v) + $c * (1 - $u) * $v + $d * $u * $v
}

function Test-IsOb([object]$Item) {
    return ($item.kind -eq 'ob') -or ($item.ob -eq $true) -or (($item.kind -eq 'water' -or $item.kind -eq 'stream') -and $item.ob -ne $false)
}

function Test-BelongsToHole([object]$Item, [string]$HoleId) {
    if ([string]::IsNullOrWhiteSpace([string]$item.holeId)) { return $true }
    return ([string]$item.holeId -eq $HoleId) -or (@($item.alsoHoles) -contains $HoleId)
}

function Test-ObWayForHole([object]$Item, [string]$HoleId, [object]$HoleIds) {
    # A way marked OB for particular holes is out of bounds only for those; otherwise for every hole
    # it belongs to (GlideLine's obFor).
    $picked = @(foreach ($id in @($item.obHoles)) { if ($HoleIds -contains [string]$id) { [string]$id } })
    if ($picked.Count -gt 0) { return ($picked -contains $HoleId) }
    return Test-BelongsToHole $Item $HoleId
}

function Read-BaseCatalog([string]$Path) {
    $raw = Get-Content -LiteralPath $Path -Raw
    $start = $raw.IndexOf('{')
    $end = $raw.LastIndexOf('}')
    if ($start -lt 0 -or $end -le $start) { throw "Catalog '$Path' does not contain a course catalog object." }
    try { return ($raw.Substring($start, $end - $start + 1) | ConvertFrom-Json) }
    catch { throw "Could not parse course catalog '$Path': $($_.Exception.Message)" }
}

function Get-SortedBy([object]$Value, [scriptblock]$Selector) {
    return @($Value | Sort-Object -Property $Selector)
}

try {
    $inputPath = (Resolve-Path -LiteralPath $ProjectPath).Path
    $document = Get-Content -LiteralPath $inputPath -Raw | ConvertFrom-Json
}
catch {
    throw "Could not parse GlideLine course document '$inputPath': $($_.Exception.Message)"
}

if ($null -eq $document) { throw 'The GlideLine course document was empty.' }
$documentVersion = Assert-Number $document.version 'version' 1 99 -Integer
if ($documentVersion -ne 1) { throw "GlideLine course document version must be 1; found $documentVersion." }

$courseTitle = if ([string]::IsNullOrWhiteSpace($CourseName)) { [string]$document.name } else { $CourseName }
$courseTitle = Assert-Text $courseTitle 'name' 1 64

if ($null -eq $document.canvas) { throw 'The GlideLine course document has no canvas.' }
$canvasWidth = Assert-Number $document.canvas.width 'canvas.width' 1 100000
$canvasHeight = Assert-Number $document.canvas.height 'canvas.height' 1 100000
$gridSize = 20
if ($null -ne $document.gridSize) { $gridSize = Assert-Number $document.gridSize 'gridSize' 1 1000 }

$holes = @($document.holes)
if ($holes.Count -lt 1 -or $holes.Count -gt 18) { throw 'The GlideLine course must have 1-18 holes.' }
$items = @($document.items)
if ($items.Count -lt 1) { throw 'The GlideLine course document has no items.' }

$heights = @{}
if ($null -ne $document.terrainHeights) {
    foreach ($property in $document.terrainHeights.PSObject.Properties) {
        $value = 0.0
        if ([double]::TryParse([Convert]::ToString($property.Value, [Globalization.CultureInfo]::InvariantCulture),
                [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$value)) {
            $heights[$property.Name] = $value
        }
    }
}
$hasTerrain = $heights.Count -gt 0

# unityWorld ports place holes in an imported Unity scene's world: GlideLine x (east, ft) becomes Unity
# x (metres), GlideLine y (south, ft) becomes Unity z (metres), and terrain height becomes y. The
# terrain grid is required because the imported scene has real ground to stand on.
$worldExtent = $null
if ($CoordinateSpace -eq 'unityWorld') {
    if (-not $hasTerrain) { throw 'unityWorld ports need the document terrain height grid; the imported scene has real ground, so every tee and basket needs a sampled height.' }
    if ([string]::IsNullOrWhiteSpace($ScenePath)) { throw 'unityWorld ports need -ScenePath: the .unity asset path inside the scene bundle.' }
    if ([string]::IsNullOrWhiteSpace($BundlePath)) { throw 'unityWorld ports need -BundlePath: the bundle path for the scene, relative to the plugin directory.' }
    $sceneAssetPath = $ScenePath.Trim().Replace('\', '/')
    if (-not $sceneAssetPath.EndsWith('.unity', [StringComparison]::OrdinalIgnoreCase) -or
        $sceneAssetPath.StartsWith('/') -or $sceneAssetPath.Split('/') -contains '..') {
        throw "-ScenePath '$ScenePath' must be a relative .unity asset path inside the scene bundle."
    }
    $bundleAssetPath = $BundlePath.Trim().Replace('\', '/')
    if ([string]::IsNullOrWhiteSpace($bundleAssetPath) -or $bundleAssetPath.StartsWith('/') -or $bundleAssetPath.Split('/') -contains '..') {
        throw "-BundlePath '$BundlePath' must be a relative path under the plugin directory."
    }
    $extentMinX = [double]::MaxValue; $extentMaxX = [double]::MinValue
    $extentMinY = [double]::MaxValue; $extentMaxY = [double]::MinValue
    $extentMinH = [double]::MaxValue; $extentMaxH = [double]::MinValue
    foreach ($key in $heights.Keys) {
        $parts = $key.Split(',')
        $x = [double]::Parse($parts[0], [Globalization.CultureInfo]::InvariantCulture)
        $y = [double]::Parse($parts[1], [Globalization.CultureInfo]::InvariantCulture)
        $h = $heights[$key]
        if ($x -lt $extentMinX) { $extentMinX = $x }
        if ($x -gt $extentMaxX) { $extentMaxX = $x }
        if ($y -lt $extentMinY) { $extentMinY = $y }
        if ($y -gt $extentMaxY) { $extentMaxY = $y }
        if ($h -lt $extentMinH) { $extentMinH = $h }
        if ($h -gt $extentMaxH) { $extentMaxH = $h }
    }
    $worldExtent = @{ minX = $extentMinX; maxX = $extentMaxX; minY = $extentMinY; maxY = $extentMaxY; minH = $extentMinH; maxH = $extentMaxH }
}

$layouts = @($document.layouts)
$activeLayout = @($layouts | Where-Object { $_.id -eq $document.activeLayout })[0]
if ($null -eq $activeLayout) { $activeLayout = @($layouts)[0] }
$layoutTee = $layoutPin = ''
if ([string]::IsNullOrWhiteSpace($TeeLevel)) {
    $layoutTee = if ($null -ne $activeLayout -and -not [string]::IsNullOrWhiteSpace([string]$activeLayout.tee)) { [string]$activeLayout.tee } else { 'blue' }
}
else { $layoutTee = $TeeLevel }
if ([string]::IsNullOrWhiteSpace($Pin)) {
    $layoutPin = if ($null -ne $activeLayout -and -not [string]::IsNullOrWhiteSpace([string]$activeLayout.pin)) { [string]$activeLayout.pin } else { 'A' }
}
else { $layoutPin = $Pin }
$layoutTee = $layoutTee.ToLowerInvariant()
$layoutPin = $layoutPin.ToLowerInvariant()
if ($layoutTee -notin $teeOrder) { throw "Tee colour '$layoutTee' is not one of: $($teeOrder -join ', ')." }
if ($layoutPin -notin $pinOrder) { throw "Pin position '$layoutPin' is not one of: a, b, c, d." }
# The hole plan, when one is given. Version 2 names the Studio hole behind each game hole, so the
# course the port writes is the plan's hole list - which may be fewer holes than the document carries,
# and may name any Studio hole for each. A version 1 file names no Studio hole, and the document's own
# hole order stays the course, exactly as every port before.
$planEntry = $null
$planSchema = 1
if (-not [string]::IsNullOrWhiteSpace($LayoutFile)) {
    if (-not (Test-Path -LiteralPath $LayoutFile -PathType Leaf)) { throw "No hole plan file at -LayoutFile '$LayoutFile'." }
    $plan = $null
    try { $plan = Get-Content -LiteralPath $LayoutFile -Raw | ConvertFrom-Json } catch { throw "Could not parse the hole plan '$LayoutFile': $($_.Exception.Message)" }
    $planSchema = [int]$plan.schemaVersion
    $planLayouts = @($plan.layouts)
    if ($planLayouts.Count -eq 0) { throw "The hole plan '$LayoutFile' names no layout." }
    if (-not [string]::IsNullOrWhiteSpace($PlanLayout)) {
        $planEntry = @($planLayouts | Where-Object { $_.id -eq $PlanLayout -or $_.name -eq $PlanLayout })[0]
        if ($null -eq $planEntry) { throw "The hole plan has no layout '$PlanLayout'; it names $(@($planLayouts | ForEach-Object { $_.id }) -join ', ')" }
    }
    else {
        $planEntry = @($planLayouts | Where-Object { $_.id -eq $plan.defaultLayout })[0]
        if ($null -eq $planEntry) { $planEntry = $planLayouts[0] }
    }
    # A chosen tee or pin on the command line still wins over the plan.
    if ([string]::IsNullOrWhiteSpace($TeeLevel) -and -not [string]::IsNullOrWhiteSpace([string]$planEntry.tee)) { $layoutTee = ([string]$planEntry.tee).ToLowerInvariant() }
    if ([string]::IsNullOrWhiteSpace($Pin) -and -not [string]::IsNullOrWhiteSpace([string]$planEntry.pin)) { $layoutPin = ([string]$planEntry.pin).ToLowerInvariant() }
    if ($layoutTee -notin $teeOrder) { throw "The hole plan's tee colour '$layoutTee' is not one of: $($teeOrder -join ', ')." }
    if ($layoutPin -notin $pinOrder) { throw "The hole plan's pin position '$layoutPin' is not one of: $($pinOrder -join ', ')." }
}

# The game tee pad a plan names. A Studio level with no game pad (green, purple) is left to the
# course's own variant rather than rounded to a nearby colour.
function Get-PlanTeeVariant([string]$Pad, [string]$TeeWord) {
    $word = if (-not [string]::IsNullOrWhiteSpace($Pad)) { $Pad.ToLowerInvariant() } else { $TeeWord.ToLowerInvariant() }
    if ($word -eq 'default' -or $word -eq 'white') { return 'Default' }
    if ($word -eq 'blue') { return 'Blue' }
    if ($word -eq 'red') { return 'Red' }
    if ($word -eq 'yellow' -or $word -eq 'gold') { return 'Yellow' }
    if ($word -eq 'black') { return 'Black' }
    return ''
}
function Get-PlanPinVariant([string]$PinWord) {
    $word = [string]$PinWord
    if (-not [string]::IsNullOrWhiteSpace($word)) { $word = $word.ToLowerInvariant() }
    switch -Exact ($word) {
        'a' { return 'Default' }
        'b' { return 'Blue' }
        'c' { return 'Red' }
        'd' { return 'Yellow' }
        'e' { return 'Black' }
        default { return '' }
    }
}

$layoutName = if ($null -ne $activeLayout -and -not [string]::IsNullOrWhiteSpace([string]$activeLayout.name)) { [string]$activeLayout.name } else { $layoutTee }
# The layout the plan ports is the one the plan names, when it carries a name of its own.
if ($null -ne $planEntry -and -not [string]::IsNullOrWhiteSpace([string]$planEntry.name)) { $layoutName = [string]$planEntry.name }

# Hole numbers in the order they are played: a hole's own number, or the first free one, as GlideLine
# numbers a course with no numbers typed in.
$takenNumbers = @{}
foreach ($hole in $holes) {
    if ($null -ne $hole.number) { $takenNumbers[(Assert-Number $hole.number 'hole.number' 1 99 -Integer)] = $true }
}
$holeNumbers = [System.Collections.Generic.List[object]]::new()
$nextFree = 1
foreach ($hole in $holes) {
    if ($null -ne $hole.number) {
        $holeNumbers.Add((Assert-Number $hole.number 'hole.number' 1 99 -Integer))
    }
    else {
        while ($takenNumbers.ContainsKey($nextFree)) { $nextFree++ }
        $takenNumbers[$nextFree] = $true
        $holeNumbers.Add($nextFree)
    }
}
$playOrder = @(0..($holes.Count - 1) | Sort-Object { $holeNumbers[$_] })
$orderedHoles = @($playOrder | ForEach-Object { $holes[$_] })
$orderedNumbers = @($playOrder | ForEach-Object { $holeNumbers[$_] })

# The holes the port writes, in the order the game plays them. With a version 2 plan these are the
# plan's rows: each game hole names the Studio hole it comes from, the tee and pin it plays, and the
# par it carries. Without a plan it is the document's hole order, as every port before.
$holesByNumber = @{}
for ($position = 0; $position -lt $orderedHoles.Count; $position++) { $holesByNumber[[int]$orderedNumbers[$position]] = $orderedHoles[$position] }
$planDriven = ($null -ne $planEntry) -and ($planSchema -ge 2) -and ([int]$planEntry.holeCount -gt 0)
$played = [System.Collections.Generic.List[object]]::new()
if ($planDriven) {
    for ($pos = 1; $pos -le [int]$planEntry.holeCount; $pos++) {
        $property = $planEntry.holes.PSObject.Properties["$pos"]
        $sel = if ($null -ne $property) { $property.Value } else { $null }
        $source = if ($null -ne $sel -and $null -ne $sel.source) { [int]$sel.source } else { $pos }
        $docHole = $holesByNumber[[int]$source]
        if ($null -eq $docHole) { throw "game hole $pos names Studio hole $source, which the document does not carry" }
        $teeWord = if ($null -ne $sel -and -not [string]::IsNullOrWhiteSpace([string]$sel.tee)) { ([string]$sel.tee).ToLowerInvariant() } else { $layoutTee }
        $pinWord = if ($null -ne $sel -and -not [string]::IsNullOrWhiteSpace([string]$sel.pin)) { ([string]$sel.pin).ToLowerInvariant() } else { $layoutPin }
        if ($teeWord -notin $teeOrder) { throw "game hole $pos names tee '$teeWord', which is not one of: $($teeOrder -join ', ')" }
        if ($pinWord -notin $pinOrder) { throw "game hole $pos names pin '$pinWord', which is not one of: $($pinOrder -join ', ')" }
        $selPar = if ($null -ne $sel -and $null -ne $sel.par) { [int]$sel.par } else { $null }
        $selPad = ''
        if ($null -ne $sel -and -not [string]::IsNullOrWhiteSpace([string]$sel.pad)) { $selPad = ([string]$sel.pad).ToLowerInvariant() }
        # A row that names a tee or a pin means that exact one: the document not carrying it is a
        # mistake in the plan, not something to round to the nearest colour. A row that names nothing
        # keeps the older fallback of the layout's own selection.
        $teeNamed = ($null -ne $sel) -and -not [string]::IsNullOrWhiteSpace([string]$sel.tee)
        $pinNamed = ($null -ne $sel) -and -not [string]::IsNullOrWhiteSpace([string]$sel.pin)
        $played.Add([pscustomobject]@{
            Pos = $pos
            Hole = $docHole
            StudioNumber = $source
            Tee = $teeWord
            Pin = $pinWord
            Par = $selPar
            Pad = $selPad
            TeeNamed = $teeNamed
            PinNamed = $pinNamed
            Named = ($teeNamed -or $pinNamed)
        })
    }
    if ($played.Count -gt 18) { throw "the hole plan plays $($played.Count) holes; a course holds at most 18" }
    $planRemapped = @($played | Where-Object { $_.Pos -ne $_.StudioNumber }).Count
}
else {
    for ($position = 0; $position -lt $orderedHoles.Count; $position++) {
        $played.Add([pscustomobject]@{
            Pos = $position + 1
            Hole = $orderedHoles[$position]
            StudioNumber = $orderedNumbers[$position]
            Tee = $layoutTee
            Pin = $layoutPin
            Par = $null
            Pad = ''
            TeeNamed = $false
            PinNamed = $false
            Named = $false
        })
    }
}

function Get-HoleTee([string]$HoleId, [string]$TeeWord, [bool]$Exact = $false) {
    if ([string]::IsNullOrWhiteSpace($TeeWord)) { $TeeWord = $layoutTee }
    $tees = @($items | Where-Object { $_.type -eq 'tee' -and [string]$_.holeId -eq $HoleId })
    if ($tees.Count -eq 0) { return $null }
    if ($Exact) { return @(Get-SortedBy $tees { ([string]$_.level).ToLower() -eq $TeeWord })[0] }
    $wanted = $teeOrder.IndexOf($TeeWord)
    return @(Get-SortedBy $tees {
        $level = ([string]$_.level).ToLower()
        $index = $teeOrder.IndexOf($level)
        if ($index -lt 0) { 99 } else { [Math]::Abs($index - $wanted) }
    })[0]
}

function Get-HoleBasket([string]$HoleId, [string]$PinWord, [bool]$Exact = $false) {
    if ([string]::IsNullOrWhiteSpace($PinWord)) { $PinWord = $layoutPin }
    $baskets = @($items | Where-Object { $_.type -eq 'basket' -and ([string]$_.holeId -eq $HoleId -or @($_.alsoHoles) -contains $HoleId) })
    if ($baskets.Count -eq 0) { return $null }
    $wanted = @($baskets | Where-Object { ([string]$_.position).ToLower() -eq $PinWord })
    if ($Exact) { return @($wanted)[0] }
    if ($wanted.Count -gt 0) { return @($wanted)[0] }
    return @(Get-SortedBy $baskets {
        $position = ([string]$_.position).ToLower()
        $index = $pinOrder.IndexOf($position)
        if ($index -lt 0) { 99 } else { $index }
    })[0]
}

function Get-TurnsAhead([object]$Hole, [pscustomobject]$Tee, [pscustomobject]$Basket) {
    $turns = Get-PlanPoints $Hole.doglegs 'hole.doglegs'
    while ($turns.Count -gt 0) {
        $following = if ($turns.Count -gt 1) { $turns[1] } else { $Basket }
        if ((Get-Distance $Tee $following) -ge (Get-Distance $turns[0] $following)) { break }
        $turns = @($turns | Select-Object -Skip 1)
    }
    return $turns
}

function Get-TeeAimDegrees([object]$Hole, [object]$TeeItem, [pscustomobject]$Tee, [pscustomobject]$Basket) {
    if ($TeeItem.aimFixed -eq $true) { return Assert-Number $TeeItem.rotation 'tee.rotation' -360000 360000 }
    $targets = $null
    if ($null -ne $TeeItem.doglegs) { $targets = Get-PlanPoints $TeeItem.doglegs 'tee.doglegs' }
    elseif ($null -ne $Basket) { $targets = Get-TurnsAhead $Hole $Tee $Basket }
    else { $targets = Get-PlanPoints $Hole.doglegs 'hole.doglegs' }
    if (@($targets).Count -gt 0) {
        $target = @($targets)[0]
        return [Math]::Atan2($target.y - $Tee.y, $target.x - $Tee.x) * 180 / [Math]::PI
    }
    if ($null -ne $Basket) { return [Math]::Atan2($Basket.y - $Tee.y, $Basket.x - $Tee.x) * 180 / [Math]::PI }
    return Assert-Number $TeeItem.rotation 'tee.rotation' -360000 360000
}

function Get-AreaOutline([object]$Area) {
    $outline = Get-PlanPoints $Area.points 'area.points'
    if ($outline.Count -lt 3) { return @() }
    if ($Area.straight -eq $true -or ($straightAreaKinds -contains [string]$Area.kind)) { return @($outline) }
    return Smooth-Closed $outline $(if ($outline.Count -gt 40) { 2 } else { 6 })
}

function Get-LinePath([object]$LineItem) {
    $path = Get-PlanPoints $LineItem.points 'line.points'
    if ($path.Count -lt 2) { return @() }
    if ($LineItem.straight -eq $true -or -not ($curvedLineKinds -contains [string]$LineItem.kind)) { return @($path) }
    $per = if ($path.Count -gt 60) { 3 } else { 8 }
    $loops = ($LineItem.closed -eq $true) -and ($path.Count -ge 4) -and ((Get-Distance $path[0] $path[$path.Count - 1]) -lt 0.01)
    if ($loops) { return Smooth-Closed @($path[0..($path.Count - 2)]) $per }
    return Smooth-Path $path $per
}

$treePoints = @(foreach ($item in @($items | Where-Object { $_.type -eq 'tree' })) { Get-PlanPoint $item 'tree' })
$holeIds = @($played | ForEach-Object { [string]$_.Hole.id })
$elevationFactor = 3
if ($null -ne $document.rules -and $null -ne $document.rules.elevationFactor) {
    $elevationFactor = Assert-Number $document.rules.elevationFactor 'rules.elevationFactor' 0 20
}

$portableHoles = [System.Collections.Generic.List[object]]::new()
foreach ($entry in $played) {
    $hole = $entry.Hole
    $number = $entry.Pos
    $studioNote = if ($number -ne $entry.StudioNumber) { " (Studio hole $($entry.StudioNumber))" } else { '' }
    if ($null -eq $hole -or [string]::IsNullOrWhiteSpace([string]$hole.id)) { throw "game hole $number has no Studio hole behind it; every GlideLine hole needs an id." }
    $holeId = [string]$hole.id

    $teeItem = Get-HoleTee $holeId $entry.Tee $entry.TeeNamed
    $basketItem = Get-HoleBasket $holeId $entry.Pin $entry.PinNamed
    if ($null -eq $teeItem) {
        if ($entry.Named) { throw "game hole $number$studioNote asks for tee '$($entry.Tee)', which the document does not carry for hole '$holeId'. Change the hole plan or add the tee in GlideLine Studio." }
        throw "Hole $number$studioNote ('$holeId') has no tee to play: no tee of colour '$($entry.Tee)' or any other colour. Add one in GlideLine Studio."
    }
    if ($null -eq $basketItem) {
        if ($entry.Named) { throw "game hole $number$studioNote asks for pin '$($entry.Pin)', which the document does not carry for hole '$holeId'. Change the hole plan or add the basket in GlideLine Studio." }
        throw "Hole $number$studioNote ('$holeId') has no basket. Add one in GlideLine Studio."
    }
    $tee = Get-PlanPoint $teeItem "tee '$($teeItem.id)'"
    $basket = Get-PlanPoint $basketItem "basket '$($basketItem.id)'"

    $doglegs = $null
    if ($null -ne $teeItem.doglegs) { $doglegs = Get-PlanPoints $teeItem.doglegs 'tee.doglegs' }
    elseif ($null -ne $hole.doglegs) { $doglegs = Get-TurnsAhead $hole $tee $basket }
    else { $doglegs = @() }

    $line = @(@(@($tee) + @($doglegs)) + @($basket))
    $lengthFeet = Get-PathLength $line
    if ($lengthFeet -le 0) { throw "Hole $number$studioNote ('$holeId') has its tee and basket at the same place." }
    $smoothed = Smooth-Path $line 10

    $aimDegrees = Get-TeeAimDegrees $hole $teeItem $tee $basket
    $radians = $aimDegrees * [Math]::PI / 180
    $cosine = [Math]::Cos($radians)
    $sine = [Math]::Sin($radians)
    $basketFrame = Convert-ToHoleFrame $basket $tee $cosine $sine

    $halfFairwayFeet = (Assert-Number $hole.fairwayWidth 'hole.fairwayWidth' 1 400) / 2
    $lineBounds = Get-Bounds $smoothed
    $treesInFairway = 0
    foreach ($treePoint in $treePoints) {
        if ($treePoint.x - ($lineBounds.maxX + $halfFairwayFeet) -gt 0) { continue }
        if (($lineBounds.minX - $halfFairwayFeet) - $treePoint.x -gt 0) { continue }
        if ($treePoint.y - ($lineBounds.maxY + $halfFairwayFeet) -gt 0) { continue }
        if (($lineBounds.minY - $halfFairwayFeet) - $treePoint.y -gt 0) { continue }
        if ((Get-DistanceToPath $treePoint $smoothed) -lt $halfFairwayFeet) { $treesInFairway++ }
    }
    $foliage = 'light'
    if ($null -ne $hole.foliage) { $foliage = ([string]$hole.foliage).ToLower() }
    elseif ($treesInFairway -ge (Get-Maximum 3 ($lengthFeet / 60))) { $foliage = 'heavy' }
    if ($foliage -notin @('light', 'heavy')) { throw "Hole $number$studioNote ('$holeId') has foliage '$foliage'; GlideLine uses 'light' or 'heavy'." }

    $turnTotal = 0.0
    for ($k = 1; $k -lt $line.Count - 1; $k++) {
        $a = $line[$k - 1]
        $b = $line[$k]
        $c = $line[$k + 1]
        $turn = ([Math]::Atan2($c.y - $b.y, $c.x - $b.x) - [Math]::Atan2($b.y - $a.y, $b.x - $a.x)) * 180 / [Math]::PI
        while ($turn -gt 180) { $turn -= 360 }
        while ($turn -lt -180) { $turn += 360 }
        $turnTotal += Get-Maximum 0 ([Math]::Abs($turn) - 15)
    }
    $shapeExtra = Get-Minimum 0.15 ($turnTotal / 600)

    $basketElevationFeet = Get-TerrainHeightFt $basket $heights $gridSize
    if ($null -ne $basketItem.raised) { $basketElevationFeet += Assert-Number $basketItem.raised 'basket.raised' -1000 1000 }
    $elevationChangeFeet = $basketElevationFeet - (Get-TerrainHeightFt $tee $heights $gridSize)
    $effectiveFeet = ($lengthFeet + $elevationFactor * $elevationChangeFeet) * (1 + $shapeExtra)
    if ($foliage -eq 'heavy') { $effectiveFeet *= $heavyFoliageFactor }
    if ($effectiveFeet -lt 0) { $effectiveFeet = 0 }

    $par = $null
    if ($null -ne $entry.Par) { $par = Assert-Number $entry.Par 'hole plan par' 1 8 -Integer }
    elseif ($null -ne $teeItem.par) { $par = Assert-Number $teeItem.par 'tee.par' 1 8 -Integer }
    elseif ($null -ne $hole.par) { $par = Assert-Number $hole.par 'hole.par' 1 8 -Integer }
    else {
        $limits = $parThresholds[$entry.Tee]
        if ($effectiveFeet -lt $limits[1]) { $par = 3 }
        elseif ($effectiveFeet -lt $limits[2]) { $par = 4 }
        elseif ($effectiveFeet -lt $limits[2] + ($limits[2] - $limits[1])) { $par = 5 }
        else { $par = 6 }
    }

    $zones = [System.Collections.Generic.List[object]]::new()
    if ($ObZones) {
        # The corridor is in feet, the same units as the hole-frame points the clip works on; points
        # are turned into metres after the clip.
        $clipRight = $halfFairwayFeet + $corridorSideFeet
        $clipAhead = $lengthFeet + $corridorAheadFeet
        $clipBehind = -$corridorBehindFeet
        $fairwayReachFeet = $halfFairwayFeet + $areaReachFeet
        $wayReachFeet = $halfFairwayFeet + $lineReachFeet

        foreach ($area in @($items | Where-Object { $_.type -eq 'area' -and (Test-IsOb $_) })) {
            if (-not (Test-BelongsToHole $area $holeId)) { continue }
            $outline = Get-AreaOutline $area
            if ($outline.Count -lt 3) { continue }
            if (-not (Test-AreaNearHole $outline $smoothed $line $fairwayReachFeet)) { continue }
            $local = @(foreach ($point in $outline) { Convert-ToHoleFrame $point $tee $cosine $sine })
            $clipped = Clip-ToRectangle $local (-$clipRight) $clipRight $clipBehind $clipAhead
            if ($clipped.Count -lt 3) { continue }
            $clipped = Convert-FramePointsToMeters $clipped
            if ((Get-PolygonArea $clipped) -lt $minimumZoneSquareMeters) { continue }
            $zoneName = 'OB'
            if ($area.kind -eq 'water' -or $area.kind -eq 'stream') { $zoneName = 'Water' }
            elseif (-not [string]::IsNullOrWhiteSpace([string]$area.label)) { $zoneName = [string]$area.label }
            elseif (-not [string]::IsNullOrWhiteSpace([string]$area.kind)) { $zoneName = [string]$area.kind }
            if ($zoneName.Length -gt 64) { $zoneName = $zoneName.Substring(0, 64) }
            $zones.Add([ordered]@{ name = $zoneName; points = @(Select-Every $clipped 64) })
        }

        foreach ($lineItem in @($items | Where-Object { $_.type -eq 'line' -and (Test-IsOb $_) })) {
            if (-not (Test-ObWayForHole $lineItem $holeId $holeIds)) { continue }
            $drawn = Get-LinePath $lineItem
            if ($drawn.Count -lt 2) { continue }
            $widthFeet = 12
            if ($null -ne $lineItem.width) { $widthFeet = Assert-Number $lineItem.width 'line.width' 0 200 }
            elseif ($lineWidths.ContainsKey([string]$lineItem.kind)) { $widthFeet = $lineWidths[[string]$lineItem.kind] }
            $halfWidthFeet = Get-Maximum 3 ($widthFeet / 2)
            # An OB line, or a way marked "and beyond", is out of bounds past its edge on the far side;
            # a plain OB way is out of bounds only over its own width.
            $beyond = ($lineItem.obBeyond -eq $true) -or ([string]$lineItem.kind -eq 'ob')
            $pieces = Get-ObPieces $drawn $lineItem
            foreach ($piece in $pieces) {
                if (-not (Test-PieceNearHole $piece $line $wayReachFeet)) { continue }
                if ($beyond) {
                    $holesSide = Get-HoleSideOfPiece $piece $line $sideReachFeet
                    if ($null -ne $lineItem.obToward) { $holesSide = -1 * (Assert-Number $lineItem.obToward 'line.obToward' -1 1 -Integer) }
                    if ($holesSide -eq 0) { $polygon = New-StripPolygon $piece $wayReachFeet }
                    else { $polygon = New-BeyondPolygon $piece $halfWidthFeet $holesSide $beyondDepthFeet }
                }
                else { $polygon = New-StripPolygon $piece $halfWidthFeet }
                if (@($polygon).Count -lt 3) { continue }
                $local = @(foreach ($point in $polygon) { Convert-ToHoleFrame $point $tee $cosine $sine })
                $clipped = Clip-ToRectangle $local (-$clipRight) $clipRight $clipBehind $clipAhead
                if ($clipped.Count -lt 3) { continue }
                $clipped = Convert-FramePointsToMeters $clipped
                if ((Get-PolygonArea $clipped) -lt $minimumZoneSquareMeters) { continue }
                $wayName = 'OB'
                if (-not [string]::IsNullOrWhiteSpace([string]$lineItem.label)) { $wayName = [string]$lineItem.label }
                elseif ([string]$lineItem.kind -eq 'ob') { $wayName = if ($beyond) { 'OB line and beyond' } else { 'OB line' } }
                elseif (-not [string]::IsNullOrWhiteSpace([string]$lineItem.kind)) { $wayName = "$($lineItem.kind) OB" }
                if ($wayName.Length -gt 64) { $wayName = $wayName.Substring(0, 64) }
                if ($wayName.Length -gt 64) { $wayName = $wayName.Substring(0, 64) }
                $zones.Add([ordered]@{ name = $wayName; points = @(Select-Every $clipped 64) })
            }
        }
    }

    $teeWorld = $null
    $basketWorld = $null
    if ($CoordinateSpace -eq 'unityWorld') {
        $teeWorld = [ordered]@{
            x = [Math]::Round($tee.x * $metersPerFoot, 2)
            y = [Math]::Round((Get-TerrainHeightFt $tee $heights $gridSize) * $metersPerFoot, 2)
            z = [Math]::Round($tee.y * $metersPerFoot, 2)
        }
        $basketWorld = [ordered]@{
            x = [Math]::Round($basket.x * $metersPerFoot, 2)
            y = [Math]::Round((Get-TerrainHeightFt $basket $heights $gridSize) * $metersPerFoot, 2)
            z = [Math]::Round($basket.y * $metersPerFoot, 2)
        }
    }

    $portableHoles.Add([pscustomobject]@{
        Number = $number
        StudioNumber = $entry.StudioNumber
        Id = $holeId
        # The pad and pin the hole plan names, when it names them; empty means the base course's own.
        TeeVariant = if ($planDriven) { Get-PlanTeeVariant $entry.Pad $entry.Tee } else { '' }
        PinVariant = if ($planDriven) { Get-PlanPinVariant $entry.Pin } else { '' }
        LengthMeters = [int][Math]::Max(1, [Math]::Round($lengthFeet * $metersPerFoot, 0))
        Par = [int]$par
        AimDegrees = $aimDegrees
        BasketRightFeet = $basketFrame.right
        BasketForwardFeet = $basketFrame.forward
        Zones = @($zones)
        Foliage = $foliage
        ElevationChangeFeet = $elevationChangeFeet
        TeeWorld = $teeWorld
        BasketWorld = $basketWorld
    })
}

$totalMeters = 0
foreach ($hole in $portableHoles) { $totalMeters += $hole.LengthMeters }
$totalPar = 0
foreach ($hole in $portableHoles) { $totalPar += $hole.Par }

# The ported holes carry basketAnchor 'tee': the basket offset is read from the base hole's tee, so
# the GlideLine tee-to-basket vector goes onto the base course unchanged. The base layout's hole
# distances are needed for that choice of base layout (and for -BaseLengths, which stands in for a
# catalog), not for the basket's position: a built-in hole's nominal distance is not the straight line
# from its tee to its basket, so taking it off would shorten the ported hole.
if ($CoordinateSpace -eq 'unityWorld') {
    # Holes are placed in the imported scene's world, so no base layout distances are needed; the base
    # course still supplies the tee and basket objects, sky and player assets.
    if ([string]::IsNullOrWhiteSpace($BaseCourse)) { throw 'unityWorld ports need -BaseCourse: the imported scene supplies ground and trees, but tees, baskets and player assets come from a built-in course.' }
    if ($BaseCourse -notin $allowedBases) { throw "baseCourse '$BaseCourse' is not a known DGM built-in course ID." }
    if (-not [string]::IsNullOrWhiteSpace($BaseLayout)) { throw 'unityWorld ports do not use -BaseLayout; holes are placed in the imported scene world.' }
    $baseHoleLengths = @()
    $baseLengthSource = "-BaseCourse $BaseCourse"
}
elseif ($BaseLengths.Count -gt 0) {
    $baseHoleLengths = @(foreach ($value in $BaseLengths) { Assert-Number $value 'BaseLengths entry' 1 2000 })
    $baseTeeVariants = @($baseHoleLengths | ForEach-Object { 'Default' })
    $basePinVariants = @($baseHoleLengths | ForEach-Object { 'Default' })
    $baseLengthSource = '-BaseLengths'
    if ($null -eq $BaseLayout -or [string]::IsNullOrWhiteSpace($BaseLayout)) { $BaseLayout = '' }
}
else {
    if ([string]::IsNullOrWhiteSpace($CatalogPath)) {
        $guessed = Join-Path $PSScriptRoot '..\CourseEditor\catalog.js'
        if (Test-Path -LiteralPath $guessed -PathType Leaf) { $CatalogPath = (Resolve-Path -LiteralPath $guessed).Path }
    }
    if ([string]::IsNullOrWhiteSpace($CatalogPath) -or -not (Test-Path -LiteralPath $CatalogPath -PathType Leaf)) {
        throw "A base-course catalog is needed for the base hole distances. Pass -CatalogPath with the game's CourseEditor\catalog.js (the loader writes it while the game runs with Course Studio installed), or pass -BaseLengths with one length per hole."
    }
    if ($null -eq $allowedBases) { throw 'The allowed base course list is missing.' }
    $explicitBaseCourse = -not [string]::IsNullOrWhiteSpace($BaseCourse)
    if ($explicitBaseCourse -and $BaseCourse -notin $allowedBases) { throw "baseCourse '$BaseCourse' is not a known DGM built-in course ID." }
    $catalog = Read-BaseCatalog $CatalogPath
    $catalogCourses = @(Get-SortedBy @($catalog.courses) { [string]$_.id } | Where-Object { ([string]$_.id) -in $allowedBases })
    if ($explicitBaseCourse) { $catalogCourses = @($catalogCourses | Where-Object { [string]$_.id -eq $BaseCourse }) }
    if ($catalogCourses.Count -eq 0) {
        throw "The catalog has no allowed base course$(if ($explicitBaseCourse) { " '$BaseCourse'" } else { '' }). It lists: $(@($catalog.courses | ForEach-Object { $_.id }) -join ', ')."
    }
    # Every candidate layout is scored on how far each of its holes sits from the ported hole's own
    # distance, because a basket offset is measured against the base hole it replaces: the smaller the
    # per-hole difference, the less each tee and basket has to travel across the base course's ground.
    $candidateScores = [System.Collections.Generic.List[object]]::new()
    foreach ($catalogCourse in $catalogCourses) {
        foreach ($catalogLayout in @($catalogCourse.layouts)) {
            $layoutHoles = @($catalogLayout.holes)
            if ($layoutHoles.Count -ne $portableHoles.Count) { continue }
            if (-not [string]::IsNullOrWhiteSpace($BaseLayout) -and [string]$catalogLayout.id -ne $BaseLayout) { continue }
            $orderedLayoutHoles = @(Get-SortedBy $layoutHoles { Assert-Number $_.number 'catalog hole number' 1 99 -Integer })
            $fit = 0.0
            $layoutTotal = 0.0
            for ($position = 0; $position -lt $portableHoles.Count; $position++) {
                $baseLength = Assert-Number $orderedLayoutHoles[$position].lengthMeters 'catalog hole length' 1 2000
                $layoutTotal += $baseLength
                $fit += [Math]::Abs($baseLength - $portableHoles[$position].LengthMeters)
            }
            # The total difference only breaks a tie between layouts whose per-hole fit is level.
            $candidateScores.Add([pscustomobject]@{
                Course = [string]$catalogCourse.id
                Layout = $catalogLayout
                Fit = $fit
                Score = $fit + ([Math]::Abs($layoutTotal - $totalMeters) * 0.001)
            })
        }
    }
    if ($candidateScores.Count -eq 0) {
        $scope = if ($explicitBaseCourse) { "'$BaseCourse'" } else { 'the catalog' }
        $wanted = if ([string]::IsNullOrWhiteSpace($BaseLayout)) { "no layout with $($portableHoles.Count) holes in $scope" } else { "no '$BaseLayout' layout with $($portableHoles.Count) holes in $scope" }
        throw "The catalog has $wanted. Pass -BaseCourse or -BaseLayout."
    }
    $chosenBase = @(Get-SortedBy $candidateScores { $_.Score })[0]
    $BaseCourse = $chosenBase.Course
    $chosen = $chosenBase.Layout
    $orderedBaseHoles = @(Get-SortedBy @($chosen.holes) { Assert-Number $_.number 'catalog hole number' 1 99 -Integer })
    $baseHoleLengths = @(foreach ($baseHole in $orderedBaseHoles) { Assert-Number $baseHole.lengthMeters 'catalog hole length' 1 2000 })
    $baseTeeVariants = @(foreach ($baseHole in $orderedBaseHoles) { if ([string]::IsNullOrWhiteSpace([string]$baseHole.teeVariant)) { 'Default' } else { [string]$baseHole.teeVariant } })
    $basePinVariants = @(foreach ($baseHole in $orderedBaseHoles) { if ([string]::IsNullOrWhiteSpace([string]$baseHole.pinVariant)) { 'Default' } else { [string]$baseHole.pinVariant } })
    $baseLengthSource = "$BaseCourse/$($chosen.id), $([Math]::Round($chosenBase.Fit, 0)) m of hole-distance difference over $($portableHoles.Count) holes"
    $BaseLayout = [string]$chosen.id
}
if ($CoordinateSpace -ne 'unityWorld' -and $baseHoleLengths.Count -ne $portableHoles.Count) {
    throw "The base layout gives $($baseHoleLengths.Count) hole distances but the GlideLine course has $($portableHoles.Count) holes."
}

$convertedHoles = [System.Collections.Generic.List[object]]::new()
$report = [System.Collections.Generic.List[string]]::new()
for ($position = 0; $position -lt $portableHoles.Count; $position++) {
    $hole = $portableHoles[$position]
    $number = $hole.Number
    # The basket is read from the base tee (basketAnchor 'tee'), so the ported hole's own tee-to-
    # basket vector goes into the offset unchanged. The base hole's nominal distance is not that
    # vector, so it is not taken off here; it is used only to choose which base layout the holes
    # are laid onto.
    $basketForward = $hole.BasketForwardFeet * $metersPerFoot
    $basketRight = $hole.BasketRightFeet * $metersPerFoot
    if ($CoordinateSpace -eq 'courseOffsets' -and ([Math]::Abs($basketForward) -gt 2000 -or [Math]::Abs($basketRight) -gt 2000)) {
        throw "Hole $number ('$($hole.Id)') needs its basket $([Math]::Round($basketForward, 1)) m forward and $([Math]::Round($basketRight, 1)) m right of the base tee, past the 2000 m limit. Choose a base layout whose holes are nearer this hole's distance."
    }
    $zones = @($hole.Zones)
    if ($zones.Count -gt 12) { $zones = @($zones[0..11]) }
    foreach ($zone in $zones) {
        if ($zone.points.Count -lt 3 -or $zone.points.Count -gt 64) {
            throw "Hole $number ('$($hole.Id)') produced an OB zone with $($zone.points.Count) points; DGM takes 3-64."
        }
        foreach ($point in $zone.points) {
            if ([Math]::Abs($point.right) -gt 1000 -or [Math]::Abs($point.forward) -gt 1000) {
                throw "Hole $number ('$($hole.Id)') has an OB point outside the -1000 to 1000 m corridor."
            }
        }
    }

    # The pad and pin the hole plan names win over the base course's own; when the plan names
    # nothing, the hole keeps the variant the base layout gives it.
    $pinVariant = if ([string]::IsNullOrWhiteSpace($hole.PinVariant)) { $basePinVariants[$position] } else { $hole.PinVariant }
    $teeVariant = if ([string]::IsNullOrWhiteSpace($hole.TeeVariant)) { $baseTeeVariants[$position] } else { $hole.TeeVariant }

    if ($CoordinateSpace -eq 'unityWorld') {
        $unityPinVariant = if ([string]::IsNullOrWhiteSpace($hole.PinVariant)) { 'Default' } else { $hole.PinVariant }
        $unityTeeVariant = if ([string]::IsNullOrWhiteSpace($hole.TeeVariant)) { 'Default' } else { $hole.TeeVariant }
        $convertedHoles.Add([ordered]@{
            par = $hole.Par
            lengthMeters = $hole.LengthMeters
            shotLimit = 0
            pinVariant = $unityPinVariant
            teeVariant = $unityTeeVariant
            teeYawDegrees = 0
            basketYawDegrees = 0
            teeEnabled = $false
            cardEnabled = $false
            basketEnabled = $true
            teePosition = $hole.TeeWorld
            basketPosition = $hole.BasketWorld
            obZones = @($zones)
        })
        $remapNote = if ($number -ne $hole.StudioNumber) { " from Studio hole $($hole.StudioNumber)" } else { '' }
        $report.Add(('hole {0}: {1} m, par {2}, tee aim {3:F0} deg, tee ({4:F1}, {5:F1}, {6:F1}) m, basket ({7:F1}, {8:F1}, {9:F1}) m, OB zones {10}, foliage {11}, elevation change {12:F1} ft{13}' -f
            $number, $hole.LengthMeters, $hole.Par, $hole.AimDegrees,
            $hole.TeeWorld.x, $hole.TeeWorld.y, $hole.TeeWorld.z,
            $hole.BasketWorld.x, $hole.BasketWorld.y, $hole.BasketWorld.z,
            $zones.Count, $hole.Foliage, $hole.ElevationChangeFeet, $remapNote))
    }
    else {
        $convertedHoles.Add([ordered]@{
            par = $hole.Par
            lengthMeters = $hole.LengthMeters
            shotLimit = 0
            pinVariant = $pinVariant
            teeVariant = $teeVariant
            teeYawDegrees = 0
            basketYawDegrees = 0
            teeEnabled = $false
            cardEnabled = $false
            basketEnabled = $true
            teeOffset = [ordered]@{ right = 0.0; up = 0.0; forward = 0.0 }
            basketAnchor = 'tee'
            basketOffset = [ordered]@{
                right = [Math]::Round($basketRight, 2)
                up = 0.0
                forward = [Math]::Round($basketForward, 2)
            }
            obZones = @($zones)
        })
        $remapNote = if ($number -ne $hole.StudioNumber) { " from Studio hole $($hole.StudioNumber)" } else { '' }
        $report.Add(('hole {0}: {1} m, par {2}, tee aim {3:F0} deg, basket {4:F1} m right / {5:F1} m forward from the base tee, base hole {6} m, OB zones {7}, foliage {8}, elevation change {9:F1} ft{10}' -f
            $number, $hole.LengthMeters, $hole.Par, $hole.AimDegrees, $basketRight, ($hole.BasketForwardFeet * $metersPerFoot), $baseHoleLengths[$position], $zones.Count, $hole.Foliage, $hole.ElevationChangeFeet, $remapNote))
    }
}

$derivedId = ($courseTitle.ToLowerInvariant() -replace '[^a-z0-9]+', '-').Trim('-')
if ([string]::IsNullOrWhiteSpace($derivedId)) { $derivedId = 'glideline-course' }
if ($derivedId.Length -gt 48) { $derivedId = $derivedId.Substring(0, 48).TrimEnd('-') }
if (-not [string]::IsNullOrWhiteSpace($CourseId)) { $derivedId = $CourseId }
if ($derivedId -notmatch '^[A-Za-z0-9_-]+$') { throw "Course id '$derivedId' may contain only ASCII letters, digits, underscores, and hyphens." }

$description = "GlideLine '$layoutName' layout: $($convertedHoles.Count) holes, $totalMeters m, par $totalPar."
if (-not $hasTerrain) { $description += ' No terrain grid, so par ignores climb.' }
if ($description.Length -gt 160) { $description = $description.Substring(0, 160).TrimEnd() }

$layout = [ordered]@{
    schemaVersion = 1
    sourceGame = 'GlideLine Studio course document v1'
    id = $derivedId
    name = $courseTitle
    baseCourse = $BaseCourse
    coordinateSpace = $CoordinateSpace
    holes = @($convertedHoles)
}
if ($CoordinateSpace -eq 'courseOffsets') {
    $layout.baseLayout = $BaseLayout
}
else {
    $layout.mapScene = [ordered]@{
        scenePath = $sceneAssetPath
        bundlePath = $bundleAssetPath
    }
    $layout.mapWorldBounds = [ordered]@{
        minX = [Math]::Round($worldExtent.minX * $metersPerFoot, 2)
        maxX = [Math]::Round($worldExtent.maxX * $metersPerFoot, 2)
        minZ = [Math]::Round($worldExtent.minY * $metersPerFoot, 2)
        maxZ = [Math]::Round($worldExtent.maxY * $metersPerFoot, 2)
        groundY = [Math]::Round($worldExtent.minH * $metersPerFoot, 2)
    }
}

$outputPath = [IO.Path]::GetFullPath($LayoutPath)
$alreadyExists = Test-Path -LiteralPath $outputPath -PathType Leaf
if ((Test-Path -LiteralPath $outputPath) -and -not $alreadyExists) {
    throw "The layout output path '$outputPath' exists but is not a file."
}
if ($alreadyExists -and -not $Overwrite) {
    throw "Layout file '$outputPath' already exists. Pass -Overwrite to replace it."
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outputPath) | Out-Null
$suffix = '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
$temporary = $outputPath + $suffix
$backup = $outputPath + $suffix + '.backup'
$installed = $false
try {
    if ($Overwrite -and $alreadyExists) { Copy-Item -LiteralPath $outputPath -Destination $backup }
    [IO.File]::WriteAllText($temporary, ($layout | ConvertTo-Json -Depth 24), [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temporary -Destination $outputPath -Force
    $installed = $true
}
catch {
    if ($installed -and (Test-Path -LiteralPath $backup -PathType Leaf)) { Copy-Item -LiteralPath $backup -Destination $outputPath -Force }
    elseif ($installed -and (Test-Path -LiteralPath $outputPath)) { Remove-Item -LiteralPath $outputPath -Force }
    throw
}
finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force }
}

foreach ($line in $report) { Write-Host $line }
$leftOut = @($items | Where-Object { -not (Test-IsOb $_) } | Group-Object { $_.type } | ForEach-Object { "$($_.Name) $($_.Count)" })
if ($CoordinateSpace -eq 'unityWorld') {
    Write-Host "Left out of the DGM layout: $($leftOut -join '; '). The imported scene supplies ground and trees; tee and basket models still come from $BaseCourse."
} else {
    Write-Host "Left out of the DGM layout: $($leftOut -join '; '). DGM plays the base course's own ground, trees and structures."
}
Write-Host "Base course and hole framing from $baseLengthSource."
if ($planDriven) {
    $planRemapNote = if ($planRemapped -gt 0) { ", $planRemapped of them from a different Studio hole" } else { '' }
    Write-Host "Hole plan $([IO.Path]::GetFileName($LayoutFile)) layout $($planEntry.id): $($played.Count) hole(s)$planRemapNote."
}
Write-Host "Converted '$courseTitle' to interchange layout: $outputPath"
Write-Host "Next: .\Tools\ConvertCourseLayoutJson.ps1 -LayoutPath '$outputPath' -PluginDirectory '<CustomCourseLoader folder>'"
