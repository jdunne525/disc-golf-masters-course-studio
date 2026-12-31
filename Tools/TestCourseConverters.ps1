[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
# Get-FileHash is missing from some Windows PowerShell installs (this machine's among them); the shim
# is one definition for every tool here, and it defines itself only when the cmdlet is absent.
$hashShim = @((Join-Path $PSScriptRoot 'FileHashShim.ps1'), (Join-Path $PSScriptRoot 'Tools\FileHashShim.ps1')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if ($hashShim) { . $hashShim }
$script:passed = 0
$converterDirectory = $PSScriptRoot
$sampleDirectory = Join-Path $converterDirectory 'Samples'
$layoutConverter = Join-Path $converterDirectory 'ConvertCourseLayoutJson.ps1'
$bonelabConverter = Join-Path $converterDirectory 'ConvertBonelabPallet.ps1'
$glidelineConverter = Join-Path $converterDirectory 'ConvertGlideLineCourse.ps1'
$unityConverter = Join-Path $converterDirectory 'ConvertUnitySceneBundle.ps1'
$validator = Join-Path $converterDirectory 'ValidateCoursePackage.ps1'
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $converterDirectory))
$tempRoot = Join-Path $projectRoot ('.converter-test-' + [Guid]::NewGuid().ToString('N'))
$tempRootFull = [IO.Path]::GetFullPath($tempRoot)
$projectPrefix = $projectRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $tempRootFull.StartsWith($projectPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Converter fixtures must be created inside the project directory.'
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Converter check failed: $Message" }
}

function Write-JsonFile([string]$Path, [object]$Value) {
    $json = ConvertTo-Json -InputObject $Value -Depth 24
    [IO.File]::WriteAllText($Path, $json, [Text.UTF8Encoding]::new($false))
}

function Write-UnityBundle([string]$Path, [string]$UnityVersion = '2022.3.1f1') {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    [IO.File]::WriteAllBytes($Path, [Text.Encoding]::ASCII.GetBytes("UnityFS 6.0 $UnityVersion`0synthetic-fixture"))
}

function Validate-ConvertedCourse([string]$PluginDirectory, [string]$CourseId) {
    $coursePath = Join-Path $PluginDirectory (Join-Path 'Data' ($CourseId + '.json'))
    Assert-True (Test-Path -LiteralPath $coursePath -PathType Leaf) "course JSON was not created for '$CourseId'"
    Assert-True (Test-Path -LiteralPath (Join-Path $PluginDirectory (Join-Path 'Maps' ($CourseId + '-card.png'))) -PathType Leaf) "course card was not created for '$CourseId'"
    & $validator -CoursePath $coursePath -PluginDirectory $PluginDirectory
    return (Get-Content -LiteralPath $coursePath -Raw | ConvertFrom-Json)
}

function New-SyntheticBonelabPallet([string]$PalletRoot) {
    $packageName = 'Synthetic.Author.DemoMarsh'
    $packageRoot = Join-Path $PalletRoot $packageName
    New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null
    $catalog = [ordered]@{
        m_InternalIds = @(
            'Assets/_MarrowAssets/Levels/Demo Marsh.unity',
            'Assets/_MarrowAssets/Levels/Demo Marsh Night.unity',
            "PALLET_BARCODE:${packageName}:\demo_marsh_levels_scenes_level/demomarsh.bundle",
            "PALLET_BARCODE:${packageName}:\demo_marsh_levels_scenes_level/demomarshnight.bundle",
            "PALLET_BARCODE:${packageName}:\${packageName}_monoscripts.bundle",
            "PALLET_BARCODE:${packageName}:\${packageName}_unitybuiltinshaders.bundle"
        )
    }
    Write-JsonFile (Join-Path $packageRoot 'catalog_Synthetic.Author.DemoMarsh.json') $catalog
    Write-JsonFile (Join-Path $packageRoot ($packageName + '.pallet.json')) ([ordered]@{ name = 'Synthetic nested PC fixture' })
    Write-UnityBundle (Join-Path $packageRoot 'demo_marsh_levels_scenes_level/demomarsh.bundle') '2021.3.16f1'
    Write-UnityBundle (Join-Path $packageRoot 'demo_marsh_levels_scenes_level/demomarshnight.bundle') '2021.3.16f1'
    Write-UnityBundle (Join-Path $packageRoot ($packageName + '_monoscripts.bundle')) '2021.3.16f1'
    Write-UnityBundle (Join-Path $packageRoot ($packageName + '_unitybuiltinshaders.bundle')) '2021.3.16f1'
}

function New-SyntheticGlideLineCatalog([string]$Path) {
    # The GlideLine adapter reads the Course Editor catalog for base hole distances and tee/pin
    # variants; the fixture holds two Maple Hill layouts and two Minoka Springs layouts, so both the
    # within-course and the across-course closest per-hole choice are checked.
    $catalog = [ordered]@{
        version = 1
        courses = @([ordered]@{
            id = 'MapleHill'
            name = 'Maple Hill Fixture'
            layouts = @(
                [ordered]@{
                    id = 'Maple_Short'
                    name = 'Short'
                    holes = @(
                        [ordered]@{ number = 1; lengthMeters = 60; teeVariant = 'Gold'; pinVariant = 'B' },
                        [ordered]@{ number = 2; lengthMeters = 110; teeVariant = 'Gold'; pinVariant = 'B' },
                        [ordered]@{ number = 3; lengthMeters = 140; teeVariant = 'Gold'; pinVariant = 'B' }
                    )
                },
                [ordered]@{
                    id = 'Maple_Long'
                    name = 'Long'
                    holes = @(
                        [ordered]@{ number = 1; lengthMeters = 90; teeVariant = 'Blue'; pinVariant = 'A' },
                        [ordered]@{ number = 2; lengthMeters = 180; teeVariant = 'Blue'; pinVariant = 'A' },
                        [ordered]@{ number = 3; lengthMeters = 240; teeVariant = 'Blue'; pinVariant = 'A' }
                    )
                },
                [ordered]@{
                    # A two-hole layout: a hole plan that trims the round needs a base layout of the
                    # same hole count, so this is the one the plan-driven port is checked against.
                    id = 'Maple_Pair'
                    name = 'Pair'
                    holes = @(
                        [ordered]@{ number = 1; lengthMeters = 150; teeVariant = 'Blue'; pinVariant = 'A' },
                        [ordered]@{ number = 2; lengthMeters = 66; teeVariant = 'Gold'; pinVariant = 'B' }
                    )
                }
            )
        }, [ordered]@{
            id = 'MinokaSprings'
            name = 'Minoka Springs Fixture'
            layouts = @(
                [ordered]@{
                    id = 'Sc_Far'
                    name = 'Far'
                    holes = @(
                        [ordered]@{ number = 1; lengthMeters = 120; teeVariant = 'Black'; pinVariant = 'A' },
                        [ordered]@{ number = 2; lengthMeters = 220; teeVariant = 'Black'; pinVariant = 'A' },
                        [ordered]@{ number = 3; lengthMeters = 300; teeVariant = 'Black'; pinVariant = 'A' }
                    )
                },
                [ordered]@{
                    id = 'Sc_Closest'
                    name = 'Closest'
                    holes = @(
                        [ordered]@{ number = 1; lengthMeters = 61; teeVariant = 'Blue'; pinVariant = 'A' },
                        [ordered]@{ number = 2; lengthMeters = 127; teeVariant = 'Blue'; pinVariant = 'A' },
                        [ordered]@{ number = 3; lengthMeters = 152; teeVariant = 'Blue'; pinVariant = 'A' }
                    )
                }
            )
        })
    }
    [IO.File]::WriteAllText(
        $Path,
        ('window.DGM_BUILTIN_COURSES = ' + (ConvertTo-Json -InputObject $catalog -Depth 12) + ';'),
        [Text.UTF8Encoding]::new($false)
    )
}

New-Item -ItemType Directory -Force -Path $tempRootFull | Out-Null
try {
    $offsetsPlugin = Join-Path $tempRootFull 'offsets-plugin'
    & $layoutConverter -LayoutPath (Join-Path $sampleDirectory 'course-layout-offsets.example.json') -PluginDirectory $offsetsPlugin
    $offsetsCourse = Validate-ConvertedCourse $offsetsPlugin 'ported-forest-nine'
    Assert-True ($offsetsCourse.holes.Count -eq 2) 'offset-layout hole count changed'
    Assert-True ($offsetsCourse.holes[0].obZones.Count -eq 1) 'offset-layout OB polygon was not preserved'
    Assert-True ($offsetsCourse.holes[0].basketYawDegrees -eq 15) 'offset-layout basket yaw was not preserved'
    Assert-True ($offsetsCourse.holes[0].teeEnabled -eq $false -and $offsetsCourse.holes[0].cardEnabled -eq $false) 'omitted tee/card options must default off'
    Assert-True ($offsetsCourse.holes[1].teeEnabled -eq $true -and $offsetsCourse.holes[1].cardEnabled -eq $false) 'tee-only visibility was not preserved'
    $script:passed++

    $unityPlugin = Join-Path $tempRootFull 'unity-layout-plugin'
    $unityBundle = Join-Path $unityPlugin 'Maps/bonelab-hoodcorner/scene.bundle'
    $unityDependency = Join-Path $unityPlugin 'Maps/bonelab-hoodcorner/dependencies/MonoScripts.bundle'
    Write-UnityBundle $unityBundle
    Write-UnityBundle $unityDependency
    & $layoutConverter -LayoutPath (Join-Path $sampleDirectory 'course-layout-unityworld.example.json') -PluginDirectory $unityPlugin
    $unityCourse = Validate-ConvertedCourse $unityPlugin 'bonelab-hoodcorner'
    Assert-True ($unityCourse.holes.Count -eq 2) 'Unity-world layout hole count changed'
    Assert-True ($unityCourse.holes[0].teeEnabled -eq $false -and $unityCourse.holes[0].cardEnabled -eq $true) 'card-only visibility was not preserved'
    Assert-True ($unityCourse.holes[1].teeEnabled -eq $false -and $unityCourse.holes[1].cardEnabled -eq $false) 'imported tee/card defaults must be off'
    Assert-True ($unityCourse.mapLighting.realtimeMapShadows -eq $true) 'realtimeMapShadows was dropped'
    Assert-True ($unityCourse.mapLighting.hideImportedParticles -eq $false) 'hideImportedParticles was dropped'
    Assert-True ($unityCourse.mapLighting.generateTreeCanopyColliders -eq $false) 'generateTreeCanopyColliders was dropped'
    Assert-True ($unityCourse.mapLighting.experimentalFoliageInteractions -eq $true) 'experimentalFoliageInteractions was dropped'
    Assert-True ($unityCourse.mapLighting.useGameFoliageShader -eq $false) 'useGameFoliageShader was dropped'
    Assert-True ($unityCourse.mapLighting.preferBaseCourseSun -eq $false) 'preferBaseCourseSun was dropped'
      Assert-True ($unityCourse.mapLighting.localLightIntensityMultiplier -eq 1) 'localLightIntensityMultiplier was dropped'
      Assert-True ($unityCourse.mapLighting.suppressedEmissionTextures.Count -eq 1 -and $unityCourse.mapLighting.suppressedEmissionTextures[0] -eq 'ExampleBrightEmission') 'suppressedEmissionTextures was dropped'
      Assert-True ($unityCourse.mapLighting.hiddenLightFixtureTextures.Count -eq 1 -and $unityCourse.mapLighting.hiddenLightFixtureTextures[0] -eq 'ExampleFixtureEmission') 'hiddenLightFixtureTextures was dropped'
      Assert-True ($unityCourse.mapLighting.suppressedLightRoots.Count -eq 1 -and $unityCourse.mapLighting.suppressedLightRoots[0] -eq 'ExampleRoot/ExampleBuilding') 'suppressedLightRoots was dropped'
    Assert-True ($unityCourse.mapLighting.ambientIntensity -eq 1.2) 'ambientIntensity was dropped'
    Assert-True ($unityCourse.mapLighting.keyLightIntensity -eq 2.5) 'keyLightIntensity was dropped'
    $script:passed++

    $sourceDirectory = Join-Path $tempRootFull 'generic-source'
    $genericBundle = Join-Path $sourceDirectory 'scene.bundle'
    $genericDependency = Join-Path $sourceDirectory 'shared.bundle'
    Write-UnityBundle $genericBundle
    Write-UnityBundle $genericDependency
    $genericPlugin = Join-Path $tempRootFull 'generic-plugin'
    & $unityConverter -SceneBundlePath $genericBundle -ScenePath 'Assets/Levels/Demo.unity' -Id 'generic-scene' -CourseName 'Generic Scene Fixture' -DependencyBundlePaths @($genericDependency) -PluginDirectory $genericPlugin
    $genericCourse = Validate-ConvertedCourse $genericPlugin 'generic-scene'
    Assert-True ($genericCourse.mapScene.scenePath -eq 'Assets/Levels/Demo.unity') 'generic Unity scene path changed'
    Assert-True ($genericCourse.mapScene.dependencyBundlePaths.Count -eq 1) 'generic Unity dependency was not recorded'
    $script:passed++

    $invalidDependency = Join-Path $sourceDirectory 'invalid-dependency.bundle'
    [IO.File]::WriteAllText($invalidDependency, 'not a UnityFS dependency bundle', [Text.Encoding]::ASCII)
    $invalidDependencyPlugin = Join-Path $tempRootFull 'invalid-dependency-plugin'
    $invalidDependencyFailed = $false
    try {
        & $unityConverter -SceneBundlePath $genericBundle -ScenePath 'Assets/Levels/InvalidDependency.unity' -Id 'invalid-dependency' -CourseName 'Invalid Dependency Fixture' -DependencyBundlePaths @($invalidDependency) -PluginDirectory $invalidDependencyPlugin
    }
    catch { $invalidDependencyFailed = $true }
    Assert-True $invalidDependencyFailed 'generic Unity converter accepted a dependency without a UnityFS header'
    $invalidDependencyMaps = Join-Path $invalidDependencyPlugin 'Maps'
    $invalidDependencyData = Join-Path $invalidDependencyPlugin 'Data'
    $invalidDependencyStages = if (Test-Path -LiteralPath $invalidDependencyMaps) { @(Get-ChildItem -LiteralPath $invalidDependencyMaps -Force | Where-Object { $_.Name -like '.invalid-dependency.*.tmp' }) } else { @() }
    Assert-True ($invalidDependencyStages.Count -eq 0) 'invalid dependency left a partial map staging directory'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $invalidDependencyMaps 'invalid-dependency'))) 'invalid dependency installed a partial map folder'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $invalidDependencyData 'invalid-dependency.json'))) 'invalid dependency left a course JSON file'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path (Join-Path $invalidDependencyPlugin 'Maps') 'invalid-dependency-card.png'))) 'invalid dependency left a course card'
    $script:passed++

    $interruptedPlugin = Join-Path $tempRootFull 'interrupted-copy-plugin'
    $interruptedScene = Join-Path $tempRootFull 'interrupted-scene.bundle'
    $lockedDependency = Join-Path $tempRootFull 'locked-dependency.bundle'
    Write-UnityBundle $interruptedScene
    Write-UnityBundle $lockedDependency
    $dependencyLock = [IO.File]::Open($lockedDependency, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $copyFailed = $false
    try {
        try {
            & $unityConverter -SceneBundlePath $interruptedScene -ScenePath 'Assets/Levels/Interrupted.unity' -Id 'interrupted-copy' -CourseName 'Interrupted Copy Fixture' -DependencyBundlePaths @($lockedDependency) -PluginDirectory $interruptedPlugin *>&1 | Out-Null
        }
        catch { $copyFailed = $true }
    }
    finally { $dependencyLock.Dispose() }
    Assert-True $copyFailed 'locked dependency fixture unexpectedly completed its package copy'
    $interruptedMaps = Join-Path $interruptedPlugin 'Maps'
    $interruptedData = Join-Path $interruptedPlugin 'Data'
    $stageLeftovers = if (Test-Path -LiteralPath $interruptedMaps) { @(Get-ChildItem -LiteralPath $interruptedMaps -Force | Where-Object { $_.Name -like '.interrupted-copy.*.tmp' }) } else { @() }
    Assert-True ($stageLeftovers.Count -eq 0) 'failed scene/dependency copy left a partial map staging directory'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $interruptedMaps 'interrupted-copy'))) 'failed scene/dependency copy installed a partial map folder'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $interruptedData 'interrupted-copy.json'))) 'failed scene/dependency copy left a course JSON file'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path (Join-Path $interruptedPlugin 'Maps') 'interrupted-copy-card.png'))) 'failed scene/dependency copy left a course card'
    $script:passed++

    $palletRoot = Join-Path $tempRootFull 'bonelab-pallet'
    New-SyntheticBonelabPallet $palletRoot
    $bonelabFolderPlugin = Join-Path $tempRootFull 'bonelab-folder-plugin'
    & $bonelabConverter -ArchivePath $palletRoot -SceneName 'Demo Marsh' -Id 'bonelab-folder' -CourseName 'BONELAB Folder Fixture' -PluginDirectory $bonelabFolderPlugin
    $folderCourse = Validate-ConvertedCourse $bonelabFolderPlugin 'bonelab-folder'
    Assert-True ($folderCourse.mapScene.dependencyBundlePaths.Count -eq 2) 'BONELAB folder adapter did not include both common dependencies'
    Assert-True ($folderCourse.mapScene.scenePath -eq 'Assets/_MarrowAssets/Levels/Demo Marsh.unity') 'BONELAB folder adapter did not resolve the nested Marrow scene path'
    $folderBundlePath = Join-Path $bonelabFolderPlugin ($folderCourse.mapScene.bundlePath.Replace('/', '\'))
    $folderBundleHeader = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($folderBundlePath))
    Assert-True ($folderBundleHeader.StartsWith('UnityFS 6.0 2021.3.16f1', [StringComparison]::Ordinal)) 'BONELAB folder adapter did not preserve the source Unity version header'

    $palletZip = Join-Path $tempRootFull 'bonelab-pallet.zip'
    Compress-Archive -Path (Join-Path $palletRoot '*') -DestinationPath $palletZip -CompressionLevel Fastest
    $bonelabZipPlugin = Join-Path $tempRootFull 'bonelab-zip-plugin'
    & $bonelabConverter -ArchivePath $palletZip -SceneName 'Demo Marsh Night' -Id 'bonelab-zip' -CourseName 'BONELAB ZIP Fixture' -PluginDirectory $bonelabZipPlugin
    $zipCourse = Validate-ConvertedCourse $bonelabZipPlugin 'bonelab-zip'
    Assert-True ($zipCourse.mapScene.dependencyBundlePaths.Count -eq 2) 'BONELAB ZIP adapter did not include both common dependencies'
    Assert-True ($zipCourse.mapScene.scenePath -eq 'Assets/_MarrowAssets/Levels/Demo Marsh Night.unity') 'BONELAB ZIP adapter did not resolve the selected scene variant'
    $zipBundlePath = Join-Path $bonelabZipPlugin ($zipCourse.mapScene.bundlePath.Replace('/', '\'))
    $zipBundleHeader = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($zipBundlePath))
    Assert-True ($zipBundleHeader.StartsWith('UnityFS 6.0 2021.3.16f1', [StringComparison]::Ordinal)) 'BONELAB ZIP adapter did not preserve the source Unity version header'
    $script:passed++

    # The Course Studio Manager hands its dependency list through a command line, where a comma-joined
    # list arrives as one string rather than an array. Both bundles must still be carried, once each.
    $commaPlugin = Join-Path $tempRootFull 'bonelab-comma-plugin'
    $commaList = 'Synthetic.Author.DemoMarsh_monoscripts.bundle,Synthetic.Author.DemoMarsh_unitybuiltinshaders.bundle'
    & $bonelabConverter -ArchivePath $palletZip -SceneName 'Demo Marsh' -Id 'bonelab-comma-list' -CourseName 'BONELAB Comma Dependency Fixture' -DependencyBundlePaths $commaList -PluginDirectory $commaPlugin
    $commaCourse = Validate-ConvertedCourse $commaPlugin 'bonelab-comma-list'
    Assert-True ($commaCourse.mapScene.dependencyBundlePaths.Count -eq 2) 'a comma-joined dependency list did not carry both dependency bundles'
    foreach ($dependencyPath in $commaCourse.mapScene.dependencyBundlePaths) {
        Assert-True (Test-Path -LiteralPath (Join-Path $commaPlugin ($dependencyPath.Replace('/', '\'))) -PathType Leaf) "comma-joined dependency '$dependencyPath' was not copied"
    }
    $script:passed++

    $glidelineSample = Join-Path $sampleDirectory 'glideline-course.example.dgcourse.json'
    $glidelineCatalog = Join-Path $tempRootFull 'glideline-catalog.js'
    New-SyntheticGlideLineCatalog $glidelineCatalog
    $glidelineLayout = Join-Path $tempRootFull 'glideline.layout.json'
    & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineLayout -CatalogPath $glidelineCatalog -BaseCourse MapleHill -CourseId 'glideline-hollow' | Out-Null
    $glidelinePorted = Get-Content -LiteralPath $glidelineLayout -Raw | ConvertFrom-Json
    Assert-True ($glidelinePorted.coordinateSpace -eq 'courseOffsets') 'GlideLine adapter did not emit a courseOffsets layout'
    Assert-True ($glidelinePorted.baseCourse -eq 'MapleHill' -and $glidelinePorted.baseLayout -eq 'Maple_Short') 'GlideLine adapter did not select the base layout whose per-hole distances sit closest'
    Assert-True ((@($glidelinePorted.holes | ForEach-Object { $_.lengthMeters }) -join ',') -eq '61,127,152') 'GlideLine foot distances were not converted to metres'
    Assert-True ((@($glidelinePorted.holes | ForEach-Object { $_.par }) -join ',') -eq '3,4,4') 'GlideLine elevation and foliage par factors were not applied'
    Assert-True ($glidelinePorted.holes[0].teeVariant -eq 'Gold' -and $glidelinePorted.holes[0].pinVariant -eq 'B') 'base tee and pin variants were not taken from the catalog'
    Assert-True ($glidelinePorted.holes[0].basketAnchor -eq 'tee') 'GlideLine adapter did not anchor its basket offsets to the base tee'
    Assert-True ((@($glidelinePorted.holes | ForEach-Object { @($_.obZones).Count }) -join ',') -eq '1,1,0') 'GlideLine out-of-bounds areas were not filtered to the ob kind and the named hole'
    $glidelineBeyond = @($glidelinePorted.holes[1].obZones)[0]
    $glidelineRights = @($glidelineBeyond.points | ForEach-Object { $_.right })
    $glidelineForwards = @($glidelineBeyond.points | ForEach-Object { $_.forward })
    $glidelineRightSpan = ($glidelineRights | Measure-Object -Maximum).Maximum - ($glidelineRights | Measure-Object -Minimum).Minimum
    $glidelineForwardSpan = ($glidelineForwards | Measure-Object -Maximum).Maximum - ($glidelineForwards | Measure-Object -Minimum).Minimum
    Assert-True (($glidelineRightSpan + $glidelineForwardSpan) -ge 60) 'beyond-the-line out-of-bounds polygon did not extend away from the hole'

    $glidelineAutoLayout = Join-Path $tempRootFull 'glideline-auto.layout.json'
    & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineAutoLayout -CatalogPath $glidelineCatalog -CourseId 'glideline-auto' | Out-Null
    $glidelineAuto = Get-Content -LiteralPath $glidelineAutoLayout -Raw | ConvertFrom-Json
    Assert-True ($glidelineAuto.baseCourse -eq 'MinokaSprings' -and $glidelineAuto.baseLayout -eq 'Sc_Closest') 'GlideLine adapter did not choose the closest base layout across catalog courses'
    Assert-True ($glidelineAuto.holes[0].teeVariant -eq 'Blue' -and $glidelineAuto.holes[0].pinVariant -eq 'A') 'the chosen base course variants were not applied'
    # The basket lands on the ported hole's own tee-to-basket vector, so the base layout that was
    # chosen for the ground does not move it: both conversions give the same basket offset.
    Assert-True ([Math]::Abs($glidelineAuto.holes[0].basketOffset.forward - $glidelinePorted.holes[0].basketOffset.forward) -lt 0.001 -and [Math]::Abs($glidelineAuto.holes[0].basketOffset.right - $glidelinePorted.holes[0].basketOffset.right) -lt 0.001) 'a tee-anchored basket offset changed with the chosen base layout'
    $glidelineUnknownBaseFailed = $false
    try {
        & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath (Join-Path $tempRootFull 'glideline-unknown-base.layout.json') -CatalogPath $glidelineCatalog -BaseCourse CanonPark -CourseId 'glideline-unknown-base' *>&1 | Out-Null
    }
    catch { $glidelineUnknownBaseFailed = $true }
    Assert-True $glidelineUnknownBaseFailed 'GlideLine adapter accepted a base course the catalog does not list'

    $glidelineGoldLayout = Join-Path $tempRootFull 'glideline-gold.layout.json'
    & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineGoldLayout -CatalogPath $glidelineCatalog -CourseId 'glideline-hollow-gold' -TeeLevel gold -Pin B -ObZones $false | Out-Null
    $glidelineGold = Get-Content -LiteralPath $glidelineGoldLayout -Raw | ConvertFrom-Json
    Assert-True ((@($glidelineGold.holes | ForEach-Object { $_.par }) -join ',') -eq '3,3,4') 'tee colour override did not change the par thresholds'
    Assert-True ((@($glidelineGold.holes | ForEach-Object { $_.lengthMeters }) -join ',') -eq '68,131,159') 'pin override did not move the baskets'
    Assert-True ((@($glidelineGold.holes | ForEach-Object { @($_.obZones).Count }) | Measure-Object -Sum).Sum -eq 0) 'ObZones switch was ignored'

    # A hole plan (Tools/CourseLayouts.cjs layout file, schemaVersion 2) is the course: game hole 1
    # plays Studio hole 3, game hole 2 plays Studio hole 1 on the gold tee with pin B and a par of 5,
    # and the plan's hole count trims the round to two holes rather than the document's three.
    $glidelinePlanPath = Join-Path $tempRootFull 'glideline-pair.plan.json'
    Write-JsonFile $glidelinePlanPath ([ordered]@{
        schemaVersion = 2
        courseId = 'glideline-pair'
        defaultLayout = 'layout-blue'
        layouts = @([ordered]@{
            id = 'layout-blue'
            name = 'Blue pair'
            tee = 'blue'
            pin = 'A'
            holeCount = 2
            holes = [ordered]@{
                '1' = [ordered]@{ source = 3 }
                '2' = [ordered]@{ source = 1; tee = 'gold'; pin = 'B'; par = 5 }
            }
        })
    })
    $glidelinePlanLayout = Join-Path $tempRootFull 'glideline-pair.layout.json'
    & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelinePlanLayout -CatalogPath $glidelineCatalog -LayoutFile $glidelinePlanPath -CourseId 'glideline-pair' | Out-Null
    $glidelinePair = Get-Content -LiteralPath $glidelinePlanLayout -Raw | ConvertFrom-Json
    Assert-True (@($glidelinePair.holes).Count -eq 2) 'the hole plan did not trim the port to its own hole count'
    Assert-True ($glidelinePair.baseCourse -eq 'MapleHill' -and $glidelinePair.baseLayout -eq 'Maple_Pair') 'the trimmed port did not take the base layout of the same hole count'
    Assert-True ((@($glidelinePair.holes | ForEach-Object { $_.lengthMeters }) -join ',') -eq '152,68') 'the hole plan did not play the Studio holes it names'
    Assert-True ((@($glidelinePair.holes | ForEach-Object { $_.par }) -join ',') -eq '4,5') 'the hole plan did not carry its par override'
    Assert-True ((@($glidelinePair.holes | ForEach-Object { $_.teeVariant }) -join ',') -eq 'Blue,Yellow') 'the hole plan did not name the game tee pad each hole plays'
    Assert-True ((@($glidelinePair.holes | ForEach-Object { $_.pinVariant }) -join ',') -eq 'Default,Blue') 'the hole plan did not name the basket pin'

    # A plan that names a tee the document does not carry is refused, not rounded to a nearby colour.
    $glidelineImpossiblePlanPath = Join-Path $tempRootFull 'glideline-impossible.plan.json'
    Write-JsonFile $glidelineImpossiblePlanPath ([ordered]@{
        schemaVersion = 2
        defaultLayout = 'layout-blue'
        layouts = @([ordered]@{
            id = 'layout-blue'
            name = 'Blue'
            tee = 'blue'
            pin = 'A'
            holeCount = 1
            holes = [ordered]@{ '1' = [ordered]@{ source = 1; tee = 'white'; pin = 'A' } }
        })
    })
    $glidelineImpossibleLayoutPath = Join-Path $tempRootFull 'glideline-impossible.layout.json'
    $glidelineImpossibleFailed = $false
    try {
        & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineImpossibleLayoutPath -CatalogPath $glidelineCatalog -LayoutFile $glidelineImpossiblePlanPath -CourseId 'glideline-impossible' *>&1 | Out-Null
    }
    catch { $glidelineImpossibleFailed = $true }
    Assert-True $glidelineImpossibleFailed 'the hole plan accepted a tee the document does not carry'
    Assert-True (-not (Test-Path -LiteralPath $glidelineImpossibleLayoutPath)) 'a refused hole plan wrote a layout file'

    $glidelineLayoutHash = (Get-FileHash -LiteralPath $glidelineLayout -Algorithm SHA256).Hash
    $glidelineOverwriteRefused = $false
    try {
        & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineLayout -CatalogPath $glidelineCatalog -BaseCourse MapleHill -CourseId 'glideline-hollow' *>&1 | Out-Null
    }
    catch { $glidelineOverwriteRefused = $true }
    Assert-True $glidelineOverwriteRefused 'GlideLine adapter replaced an existing layout without -Overwrite'
    Assert-True ((Get-FileHash -LiteralPath $glidelineLayout -Algorithm SHA256).Hash -eq $glidelineLayoutHash) 'refused GlideLine overwrite changed the existing layout'
    & $glidelineConverter -ProjectPath $glidelineSample -LayoutPath $glidelineLayout -CatalogPath $glidelineCatalog -BaseCourse MapleHill -CourseId 'glideline-hollow' -Overwrite | Out-Null
    Assert-True ((Get-FileHash -LiteralPath $glidelineLayout -Algorithm SHA256).Hash -eq $glidelineLayoutHash) 'GlideLine conversion was not reproducible'

    $glidelineDocument = Get-Content -LiteralPath $glidelineSample -Raw | ConvertFrom-Json
    $glidelineDocument.version = 2
    $glidelineVersionPath = Join-Path $tempRootFull 'glideline-version-2.json'
    $glidelineVersionLayoutPath = Join-Path $tempRootFull 'glideline-version-2.layout.json'
    Write-JsonFile $glidelineVersionPath $glidelineDocument
    $glidelineVersionRefused = $false
    try {
        & $glidelineConverter -ProjectPath $glidelineVersionPath -LayoutPath $glidelineVersionLayoutPath -CatalogPath $glidelineCatalog -CourseId 'glideline-version-2' *>&1 | Out-Null
    }
    catch { $glidelineVersionRefused = $true }
    Assert-True $glidelineVersionRefused 'GlideLine adapter accepted a document version it does not read'
    Assert-True (-not (Test-Path -LiteralPath $glidelineVersionLayoutPath)) 'rejected GlideLine document wrote a layout file'

    $glidelineDocument = Get-Content -LiteralPath $glidelineSample -Raw | ConvertFrom-Json
    $glidelineDocument.items = @($glidelineDocument.items | Where-Object { -not ($_.type -eq 'basket' -and $_.holeId -eq 'hole-3') })
    $glidelineMissingBasketPath = Join-Path $tempRootFull 'glideline-missing-basket.json'
    $glidelineMissingBasketLayoutPath = Join-Path $tempRootFull 'glideline-missing-basket.layout.json'
    Write-JsonFile $glidelineMissingBasketPath $glidelineDocument
    $glidelineMissingBasketRefused = $false
    try {
        & $glidelineConverter -ProjectPath $glidelineMissingBasketPath -LayoutPath $glidelineMissingBasketLayoutPath -CatalogPath $glidelineCatalog -CourseId 'glideline-missing-basket' *>&1 | Out-Null
    }
    catch { $glidelineMissingBasketRefused = $true }
    Assert-True $glidelineMissingBasketRefused 'GlideLine adapter accepted a hole with no basket'
    Assert-True (-not (Test-Path -LiteralPath $glidelineMissingBasketLayoutPath)) 'GlideLine hole without basket wrote a layout file'

    $glidelinePlugin = Join-Path $tempRootFull 'glideline-plugin'
    & $layoutConverter -LayoutPath $glidelineLayout -PluginDirectory $glidelinePlugin
    $glidelineCourse = Validate-ConvertedCourse $glidelinePlugin 'glideline-hollow'
    Assert-True ($glidelineCourse.baseCourse -eq 'MapleHill' -and $glidelineCourse.baseLayout -eq 'Maple_Short') 'GlideLine base course and layout were not carried into the course JSON'
    Assert-True (@($glidelineCourse.holes).Count -eq 3) 'GlideLine course JSON hole count changed'
    Assert-True ($glidelineCourse.holes[0].basketAnchor -eq 'tee') 'the tee basket anchor was not carried into the course JSON'
    Assert-True (@($glidelineCourse.holes[0].obZones).Count -eq 1) 'GlideLine out-of-bounds polygon was not carried into the course JSON'
    Assert-True (@($glidelineCourse.holes[2].obZones).Count -eq 0) 'excluded GlideLine areas reached the course JSON as out-of-bounds'
    $script:passed++

    $rollbackPlugin = Join-Path $tempRootFull 'rollback-plugin'
    $rollbackData = Join-Path $rollbackPlugin 'Data'
    New-Item -ItemType Directory -Force -Path $rollbackData, (Join-Path $rollbackPlugin 'Maps') | Out-Null
    $rollbackCoursePath = Join-Path $rollbackData 'bonelab-hoodcorner.json'
    $rollbackCardPath = Join-Path (Join-Path $rollbackPlugin 'Maps') 'bonelab-hoodcorner-card.png'
    $originalCourse = [ordered]@{
        schemaVersion = 2
        id = 'bonelab-hoodcorner'
        name = 'Existing course must survive'
        baseCourse = 'CanonPark'
        courseCardImage = 'bonelab-hoodcorner-card.png'
        holes = @([ordered]@{ par = 3; lengthMeters = 60 })
    }
    Write-JsonFile $rollbackCoursePath $originalCourse
    [IO.File]::WriteAllBytes($rollbackCardPath, [byte[]]@(9, 8, 7, 6, 5))
    $originalCourseHash = (Get-FileHash -LiteralPath $rollbackCoursePath -Algorithm SHA256).Hash
    $originalCardHash = (Get-FileHash -LiteralPath $rollbackCardPath -Algorithm SHA256).Hash

    $brokenLayout = Get-Content -LiteralPath (Join-Path $sampleDirectory 'course-layout-unityworld.example.json') -Raw | ConvertFrom-Json
    $brokenLayout.mapScene.bundlePath = 'Maps/missing-scene/scene.bundle'
    $brokenLayout.mapScene.dependencyBundlePaths = @()
    $brokenLayoutPath = Join-Path $tempRootFull 'layout-with-missing-bundle.json'
    Write-JsonFile $brokenLayoutPath $brokenLayout
    $overwriteFailed = $false
    try {
        & $layoutConverter -LayoutPath $brokenLayoutPath -PluginDirectory $rollbackPlugin -Overwrite *>&1 | Out-Null
    }
    catch { $overwriteFailed = $true }
    Assert-True $overwriteFailed 'invalid overwrite fixture unexpectedly succeeded'
    Assert-True ((Get-FileHash -LiteralPath $rollbackCoursePath -Algorithm SHA256).Hash -eq $originalCourseHash) 'failed overwrite did not restore the original course JSON'
    Assert-True ((Get-FileHash -LiteralPath $rollbackCardPath -Algorithm SHA256).Hash -eq $originalCardHash) 'failed overwrite did not restore the original card'
    $leftovers = @(Get-ChildItem -LiteralPath $rollbackData -File | Where-Object { $_.Name -match '\.(tmp|backup)$' })
    Assert-True ($leftovers.Count -eq 0) 'failed overwrite left temporary or backup files behind'
    $script:passed++

    Write-Host "Course converter smoke checks passed: $script:passed scenarios (offset layout, Unity-world settings, generic Unity scene, invalid dependency rejection, interrupted-copy cleanup, nested Marrow catalog folder and ZIP with scene variants, GlideLine document with base-layout choice, par factors, out-of-bounds filtering, tee and pin overrides, overwrite refusal, rejected version and missing basket, course JSON, overwrite rollback)."
}
finally {
    $currentRoot = [IO.Path]::GetFullPath($tempRootFull)
    if ($currentRoot.StartsWith($projectPrefix, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $currentRoot)) {
        Remove-Item -LiteralPath $currentRoot -Recurse -Force
    }
}
