param(
    [string]$TargetShader = "Hidden/Hibiki/Outline/Toon",
    [string]$ExportFolder = "W:\Unity\HibikiAvatarTesting\Assets\ShaderCompare\ExportedMaterials",
    [string[]]$MaterialPaths = @(),
    [switch]$InteractiveShaderPick
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Unlock-ShaderFile {
    param([string]$FilePath)
    if ([string]::IsNullOrWhiteSpace($FilePath) -or -not (Test-Path -LiteralPath $FilePath)) {
        return
    }
    try {
        [System.IO.File]::SetAttributes($FilePath, [System.IO.FileAttributes]::Normal)
    }
    catch {
        $item = Get-Item -LiteralPath $FilePath -Force
        if ($item.PSObject.Properties.Match("IsReadOnly").Count -gt 0) {
            $item.IsReadOnly = $false
        }
    }
    $metaPath = "$FilePath.meta"
    if (Test-Path -LiteralPath $metaPath) {
        try {
            [System.IO.File]::SetAttributes($metaPath, [System.IO.FileAttributes]::Normal)
        }
        catch {
            $metaItem = Get-Item -LiteralPath $metaPath -Force
            if ($metaItem.PSObject.Properties.Match("IsReadOnly").Count -gt 0) {
                $metaItem.IsReadOnly = $false
            }
        }
    }
}

$ShaderChoices = @(
    "Hidden/Hibiki/Outline/Toon",
    "Hidden/Hibiki/Toon",
    "Hibiki/Toon",
    "Hibiki/Outline/Toon"
)

if ($InteractiveShaderPick) {
    Write-Host "Select Target Shader:"
    for ($i = 0; $i -lt $ShaderChoices.Count; $i++) {
        Write-Host ("  [{0}] {1}" -f ($i + 1), $ShaderChoices[$i])
    }
    Write-Host "  [0] Custom shader name"
    $pick = Read-Host "Enter choice number"
    if ($pick -eq "0") {
        $custom = Read-Host "Enter target shader name"
        if (-not [string]::IsNullOrWhiteSpace($custom)) {
            $TargetShader = $custom.Trim()
        }
    }
    else {
        $idx = 0
        if ([int]::TryParse($pick, [ref]$idx) -and $idx -ge 1 -and $idx -le $ShaderChoices.Count) {
            $TargetShader = $ShaderChoices[$idx - 1]
        }
    }
}

$ProtectedTargets = @(
    "_MainTex", "_Color", "_BumpMap", "_ShadeColor",
    "_OutlineColor", "_GrabPassBlur", "_AlphaFresnelStrength",
    "_SubsurfaceMask", "_SubsurfaceColor"
)

$SafeDirectMap = @{
    "_BumpMap"      = "_BumpMap"
    "_StencilRef"   = "_StencilRef"
    "_ShadowColor"  = "_ShadeColor"
    "_ShadowBorder" = "_ShadeBorder"
    "_ShadowBlur"   = "_ShadeSoftness"
    "_OutlineWidth" = "_OutlineWidth"
}

$ShaderSlug = ($TargetShader -replace "[^A-Za-z0-9]+", "_").Trim("_")
if ([string]::IsNullOrWhiteSpace($ShaderSlug)) {
    $ShaderSlug = "TargetShader"
}

$baseOut = if ([string]::IsNullOrWhiteSpace($ExportFolder)) {
    $baseDir = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
    Join-Path $baseDir "ExportedMaterials"
}
else {
    $ExportFolder
}

$resolvedOutDir = [System.IO.Path]::GetFullPath((Join-Path $baseOut $ShaderSlug))
if (-not (Test-Path -LiteralPath $resolvedOutDir)) {
    New-Item -ItemType Directory -Path $resolvedOutDir -Force | Out-Null
}
Unlock-ShaderFile -FilePath $resolvedOutDir

$sourceMaterials = @()
if ($MaterialPaths.Count -gt 0) {
    foreach ($mp in $MaterialPaths) {
        if (Test-Path -LiteralPath $mp) {
            $sourceMaterials += Get-Item -LiteralPath $mp
        }
    }
}
else {
    $assetsRoot = "W:\Unity\HibikiAvatarTesting\Assets"
    if (Test-Path -LiteralPath $assetsRoot) {
        $sourceMaterials = @(Get-ChildItem -LiteralPath $assetsRoot -Filter "*.mat" -File -Recurse | Where-Object {
            $_.FullName -notlike "$resolvedOutDir*"
        })
    }
}

$exportedRecords = @()
$unlockedCount = 0

foreach ($matFile in $sourceMaterials) {
    # Unlock source .mat and .meta before reading/converting
    Unlock-ShaderFile -FilePath $matFile.FullName
    $unlockedCount++

    $rawText = Get-Content -LiteralPath $matFile.FullName -Raw
    $destMatName = "{0}_{1}.mat" -f $matFile.BaseName, $ShaderSlug
    $destMatPath = Join-Path $resolvedOutDir $destMatName

    # Unlock destination .mat if it already exists before overwriting
    if (Test-Path -LiteralPath $destMatPath) {
        Unlock-ShaderFile -FilePath $destMatPath
    }

    $updatedText = $rawText -replace '(m_Shader:\s*\{[^}]*\})', "`$1 # TargetShader: $TargetShader"
    Set-Content -LiteralPath $destMatPath -Encoding UTF8 -Value $updatedText
    Unlock-ShaderFile -FilePath $destMatPath

    $movedList = @()
    $fixLaterList = @()

    foreach ($propName in $SafeDirectMap.Keys) {
        $targetProp = $SafeDirectMap[$propName]
        $isProtected = ($ProtectedTargets -contains $targetProp) -and ($propName -ne "_BumpMap")
        if ($rawText -match [regex]::Escape($propName) -and -not $isProtected) {
            $movedList += "$propName -> $targetProp"
        }
    }

    foreach ($prot in $ProtectedTargets) {
        if ($rawText -match [regex]::Escape($prot) -and -not ($SafeDirectMap.Values -contains $prot)) {
            $fixLaterList += "$prot (protected target check)"
        }
    }

    $exportedRecords += [PSCustomObject]@{
        sourceMaterial     = $matFile.Name
        sourcePath         = $matFile.FullName
        unlockedBeforeCopy = $true
        exportedMaterial   = $destMatName
        exportedPath       = $destMatPath
        targetShader       = $TargetShader
        movedSafeCount     = $movedList.Count
        fixLaterCheckCount = $fixLaterList.Count
        movedSafeMappings  = $movedList
        fixLaterCheckItems = $fixLaterList
    }
}

$manifest = [PSCustomObject]@{
    exportedAtUtc       = (Get-Date).ToUniversalTime().ToString("o")
    targetShader        = $TargetShader
    exportFolder        = $resolvedOutDir
    unlockedFilesCount  = $unlockedCount
    copiedMaterialCount = $exportedRecords.Count
    materials           = $exportedRecords
}

$manifestPath = Join-Path $resolvedOutDir "conversion_manifest.json"
if (Test-Path -LiteralPath $manifestPath) {
    Unlock-ShaderFile -FilePath $manifestPath
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Host "Unlocked      : $unlockedCount"
Write-Host "Target Shader : $TargetShader"
Write-Host "Export Folder : $resolvedOutDir"
Write-Host "Copied Mats   : $($exportedRecords.Count)"
Write-Host "Manifest      : $manifestPath"
