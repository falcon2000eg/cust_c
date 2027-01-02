#Requires -Version 5.1
<#
.SYNOPSIS
    Reproducible release packaging pipeline for Customer Issues Manager (win-x64 self-contained).
.DESCRIPTION
    1. Runs Release xUnit test suite (unless -SkipTests is specified).
    2. Publishes CustomerIssuesManager as a win-x64 self-contained folder (PublishSingleFile=false).
    3. Runs strict fail-fast sanity checks on the publish output.
    4. Packages the Portable ZIP bundle (including root portable.mode marker).
    5. Compiles the Windows Installer (.exe) via Inno Setup 6 ISCC.exe (unless -SkipInstaller is specified).
    6. Copies docs/CustomerIssuesManager-UserGuide-v<Version>.pdf into artifacts/ (when present) and generates artifacts/SHA256SUMS.txt for all produced release assets.
#>
[CmdletBinding()]
param(
    [Parameter()]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = "2.0.0",

    [Parameter()]
    [switch]$SkipTests,

    [Parameter()]
    [switch]$SkipInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Step([string]$Message) {
    Write-Host ""
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " $Message" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
}

function Normalize-VersionParts([string]$RawVersion) {
    if ([string]::IsNullOrWhiteSpace($RawVersion)) {
        return ""
    }

    $clean = ($RawVersion -split '[+\-\s]')[0].Trim()
    $parts = $clean.Split('.')
    if ($parts.Length -eq 3) {
        return "$($parts[0]).$($parts[1]).$($parts[2]).0"
    }
    if ($parts.Length -ge 4) {
        return "$($parts[0]).$($parts[1]).$($parts[2]).$($parts[3])"
    }
    return $clean
}

function Find-InnoSetupCompiler {
    $candidates = New-Object System.Collections.Generic.List[string]

    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        $candidates.Add($cmd.Source)
    }

    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $candidates.Add((Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"))
    }
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles})) {
        $candidates.Add((Join-Path ${env:ProgramFiles} "Inno Setup 6\ISCC.exe"))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidates.Add((Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"))
    }

    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    return $null
}

$repoRoot = (Resolve-Path (Split-Path -Parent $PSScriptRoot)).Path
$solutionPath = Join-Path $repoRoot "CustomerIssuesManager.sln"
$appProjectPath = Join-Path $repoRoot "CustomerIssuesManager\CustomerIssuesManager.csproj"
$installerScriptPath = Join-Path $repoRoot "packaging\installer.iss"
$licenseSourcePath = Join-Path $repoRoot "LICENSE"
$noticeSourcePath = Join-Path $repoRoot "NOTICE"
$artifactsDir = Join-Path $repoRoot "artifacts"
$publishDir = Join-Path $artifactsDir "publish\win-x64"
$portableZipName = "CustomerIssuesManager-v$Version-win-x64-portable.zip"
$portableZipPath = Join-Path $artifactsDir $portableZipName
$installerExeName = "CustomerIssuesManager-v$Version-win-x64-Setup.exe"
$installerExePath = Join-Path $artifactsDir $installerExeName
$userGuidePdfName = "CustomerIssuesManager-UserGuide-v$Version.pdf"
$userGuidePdfSourcePath = Join-Path $repoRoot "docs\$userGuidePdfName"
$userGuidePdfArtifactPath = Join-Path $artifactsDir $userGuidePdfName
$checksumsPath = Join-Path $artifactsDir "SHA256SUMS.txt"

if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
    throw "Solution file not found: $solutionPath"
}
if (-not (Test-Path -LiteralPath $appProjectPath -PathType Leaf)) {
    throw "Application project not found: $appProjectPath"
}

Write-Host "Customer Issues Manager Release Pipeline" -ForegroundColor Green
Write-Host "  Repo Root : $repoRoot"
Write-Host "  Version   : $Version"
Write-Host "  Artifacts : $artifactsDir"

# 1. Run test suite
if (-not $SkipTests) {
    Write-Step "1/6 Running Release test suite (dotnet test)"
    & dotnet test $solutionPath -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE. Release packaging aborted."
    }
} else {
    Write-Step "1/6 Skipping tests (-SkipTests specified)"
}

# 2. Clean artifacts and publish self-contained win-x64 folder
Write-Step "2/6 Cleaning artifacts/ and publishing win-x64 self-contained folder"
if (Test-Path -LiteralPath $artifactsDir) {
    Remove-Item -LiteralPath $artifactsDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

$assemblyVersion = "$Version.0"
& dotnet publish $appProjectPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $publishDir `
    -p:PublishSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:AllowedReferenceRelatedFileExtensions=none `
    -p:Version=$Version `
    -p:AssemblyVersion=$assemblyVersion `
    -p:FileVersion=$assemblyVersion `
    -p:InformationalVersion=$Version `
    -p:IncludeSourceRevisionInInformationalVersion=false

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE. Release packaging aborted."
}

# Copy Apache-2.0 LICENSE and NOTICE into publish output so both Portable ZIP and Installer include them
foreach ($legalDoc in @(
    @{ Name = "LICENSE"; Source = $licenseSourcePath },
    @{ Name = "NOTICE"; Source = $noticeSourcePath }
)) {
    if (-not (Test-Path -LiteralPath $legalDoc.Source -PathType Leaf)) {
        throw "Required legal file not found in repository root: $($legalDoc.Source)"
    }
    Copy-Item -LiteralPath $legalDoc.Source -Destination (Join-Path $publishDir $legalDoc.Name) -Force
}

# Also bundle the official versioned User Guide PDF into publish output (for Portable ZIP & Installer) when present
if (Test-Path -LiteralPath $userGuidePdfSourcePath -PathType Leaf) {
    Copy-Item -LiteralPath $userGuidePdfSourcePath -Destination (Join-Path $publishDir $userGuidePdfName) -Force
}

# 3. Publish Output Sanity Checks
Write-Step "3/6 Running Publish Output Sanity Checks"
$failures = New-Object System.Collections.Generic.List[string]

# 3a. Main executable & FileVersion
$exePath = Join-Path $publishDir "CustomerIssuesManager.exe"
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    $failures.Add("Missing main executable: $exePath")
} else {
    $actualFileVersion = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
    $normalizedActual = Normalize-VersionParts $actualFileVersion
    $normalizedExpected = Normalize-VersionParts $Version
    if ($normalizedActual -ne $normalizedExpected) {
        $failures.Add("Executable FileVersion mismatch: expected '$normalizedExpected' (from $Version), got '$actualFileVersion' (normalized '$normalizedActual').")
    } else {
        Write-Host "  [OK] CustomerIssuesManager.exe exists (FileVersion=$actualFileVersion)" -ForegroundColor Green
    }
}

# 3b. Bundled Apache-2.0 LICENSE & NOTICE files
$publishedLicensePath = Join-Path $publishDir "LICENSE"
if (-not (Test-Path -LiteralPath $publishedLicensePath -PathType Leaf)) {
    $failures.Add("Missing required license file in publish output: LICENSE")
} else {
    $licenseText = Get-Content -LiteralPath $publishedLicensePath -Raw
    if ($licenseText -notmatch "Apache License" -or $licenseText -notmatch "Version 2\.0") {
        $failures.Add("Published LICENSE file does not appear to be Apache License, Version 2.0.")
    } else {
        Write-Host "  [OK] Apache-2.0 LICENSE present in publish output" -ForegroundColor Green
    }
}

$publishedNoticePath = Join-Path $publishDir "NOTICE"
if (-not (Test-Path -LiteralPath $publishedNoticePath -PathType Leaf)) {
    $failures.Add("Missing required attribution notice file in publish output: NOTICE")
} else {
    Write-Host "  [OK] NOTICE present in publish output" -ForegroundColor Green
}

# 3c. Bundled Arabic Cairo TTF fonts
$requiredFontFiles = @(
    "Assets\Fonts\Cairo-Regular.ttf",
    "Assets\Fonts\Cairo-Bold.ttf",
    "Assets\Fonts\OFL.txt"
)
foreach ($relFont in $requiredFontFiles) {
    $fullFont = Join-Path $publishDir $relFont
    if (-not (Test-Path -LiteralPath $fullFont -PathType Leaf)) {
        $failures.Add("Missing bundled font asset: $relFont")
    } else {
        Write-Host "  [OK] Font asset present: $relFont" -ForegroundColor Green
    }
}

# 3c. Native SQLite & QuestPDF runtime binaries
$sqliteNative = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File -Filter "e_sqlite3.dll")
if ($sqliteNative.Count -eq 0) {
    $failures.Add("Missing native SQLite runtime binary (e_sqlite3.dll) in publish output.")
} else {
    $sqliteRel = @($sqliteNative | ForEach-Object { $_.FullName.Substring($publishDir.Length).TrimStart('\') })
    Write-Host "  [OK] Native SQLite binary present: $($sqliteRel -join ', ')" -ForegroundColor Green
}

$requiredQuestPdfNative = @("questpdf_skia.dll", "questpdf_qpdf.dll")
foreach ($nativeName in $requiredQuestPdfNative) {
    $foundNative = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File -Filter $nativeName)
    if ($foundNative.Count -eq 0) {
        $failures.Add("Missing native QuestPDF runtime binary ($nativeName) in publish output.")
    } else {
        $nativeRel = @($foundNative | ForEach-Object { $_.FullName.Substring($publishDir.Length).TrimStart('\') })
        Write-Host "  [OK] Native QuestPDF binary present: $($nativeRel -join ', ')" -ForegroundColor Green
    }
}

# 3d. Zero runtime data / dev artifacts
$forbiddenFilePatterns = @("*.db", "*.db-wal", "*.db-shm", "*.pdb", "settings.json", "portable.mode")
foreach ($pattern in $forbiddenFilePatterns) {
    $found = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File -Filter $pattern)
    if ($found.Count -gt 0) {
        $relPaths = $found | ForEach-Object { $_.FullName.Substring($publishDir.Length).TrimStart('\') }
        $failures.Add("Forbidden file(s) matching '$pattern' found in publish output: $($relPaths -join ', ')")
    }
}

$forbiddenFolders = @("Logs", "Backups", "Attachments")
foreach ($folderName in $forbiddenFolders) {
    $foundDirs = @(Get-ChildItem -LiteralPath $publishDir -Recurse -Directory | Where-Object { $_.Name -ieq $folderName })
    if ($foundDirs.Count -gt 0) {
        $relDirs = $foundDirs | ForEach-Object { $_.FullName.Substring($publishDir.Length).TrimStart('\') }
        $failures.Add("Forbidden runtime folder '$folderName' found in publish output: $($relDirs -join ', ')")
    }
}

if ($failures.Count -gt 0) {
    Write-Host "Publish output sanity checks FAILED:" -ForegroundColor Red
    foreach ($f in $failures) {
        Write-Host "  [FAIL] $f" -ForegroundColor Red
    }
    throw "Publish sanity checks failed ($($failures.Count) issue(s)). Release packaging aborted."
}
Write-Host "  [OK] Zero runtime/dev artifacts (*.db*, *.pdb, settings.json, portable.mode, Logs/, Backups/, Attachments/) found." -ForegroundColor Green

# 4. Build Portable ZIP Bundle (clean publish folder + root portable.mode marker)
Write-Step "4/6 Building Portable ZIP Bundle ($portableZipName)"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (Test-Path -LiteralPath $portableZipPath) {
    Remove-Item -LiteralPath $portableZipPath -Force
}

[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $publishDir,
    $portableZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

$portableModeContent = @"
# Portable Mode Marker — Customer Issues Manager v$Version
# وجود هذا الملف بجانب CustomerIssuesManager.exe يجعل البرنامج يعمل في الوضع المحمول (Portable Mode)،
# حيث تُحفظ قاعدة البيانات والمرفقات والنسخ الاحتياطية والسجلات والإعدادات داخل نفس المجلد.
# لحفظ البيانات في مجلد المستخدم القياسي (%LocalAppData%\CustomerIssuesManager)، احذف هذا الملف قبل التشغيل.
"@

$archive = [System.IO.Compression.ZipFile]::Open($portableZipPath, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    $entry = $archive.CreateEntry("portable.mode", [System.IO.Compression.CompressionLevel]::Optimal)
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $writer = New-Object System.IO.StreamWriter($entry.Open(), $utf8NoBom)
    try {
        $writer.Write($portableModeContent)
    } finally {
        $writer.Dispose()
    }
} finally {
    $archive.Dispose()
}

if (-not (Test-Path -LiteralPath $portableZipPath -PathType Leaf)) {
    throw "Failed to create Portable ZIP bundle: $portableZipPath"
}

# Post-ZIP sanity verification: require portable.mode, LICENSE, NOTICE and ZERO forbidden files
$zipFailures = New-Object System.Collections.Generic.List[string]
$verifyArchive = [System.IO.Compression.ZipFile]::OpenRead($portableZipPath)
try {
    $entryNames = @($verifyArchive.Entries | ForEach-Object { $_.FullName -replace '\\', '/' })
    foreach ($requiredEntry in @("portable.mode", "LICENSE", "NOTICE")) {
        if (-not ($entryNames | Where-Object { $_ -ieq $requiredEntry })) {
            $zipFailures.Add("Portable ZIP missing required root entry: $requiredEntry")
        }
    }
    if (Test-Path -LiteralPath $userGuidePdfSourcePath -PathType Leaf) {
        if (-not ($entryNames | Where-Object { $_ -ieq $userGuidePdfName })) {
            $zipFailures.Add("Portable ZIP missing required User Guide PDF entry: $userGuidePdfName")
        }
    }

    foreach ($entryName in $entryNames) {
        if ($entryName -match '(^|/)(Logs|Backups|Attachments)(/|$)' -or
            $entryName -match '(^|/)settings\.json$' -or
            $entryName -match '\.(db|db-wal|db-shm|pdb)$') {
            $zipFailures.Add("Forbidden entry found inside Portable ZIP: $entryName")
        }
    }
} finally {
    $verifyArchive.Dispose()
}

if ($zipFailures.Count -gt 0) {
    foreach ($zf in $zipFailures) {
        Write-Host "  [FAIL] $zf" -ForegroundColor Red
    }
    throw "Portable ZIP sanity checks failed ($($zipFailures.Count) issue(s)). Release packaging aborted."
}
Write-Host "  [OK] Portable ZIP verified (portable.mode, LICENSE, NOTICE present; zero forbidden files)." -ForegroundColor Green

$zipSizeMB = [Math]::Round((Get-Item -LiteralPath $portableZipPath).Length / 1MB, 2)
Write-Host "  [OK] Created $portableZipPath ($zipSizeMB MB)" -ForegroundColor Green

$producedArtifacts = New-Object System.Collections.Generic.List[string]
$producedArtifacts.Add($portableZipPath)

# 5. Compile Windows Installer via Inno Setup 6 (ISCC.exe)
if (-not $SkipInstaller) {
    Write-Step "5/6 Compiling Windows Installer via Inno Setup 6 ($installerExeName)"
    if (-not (Test-Path -LiteralPath $installerScriptPath -PathType Leaf)) {
        throw "Inno Setup script not found: $installerScriptPath"
    }

    $isccPath = Find-InnoSetupCompiler
    if ([string]::IsNullOrWhiteSpace($isccPath)) {
        throw "Inno Setup 6 compiler (ISCC.exe) was not found in PATH, Program Files, Program Files (x86), or %LOCALAPPDATA%\Programs\Inno Setup 6\. Install Inno Setup 6 or pass -SkipInstaller to build only the Portable ZIP."
    }

    Write-Host "  Using ISCC.exe: $isccPath" -ForegroundColor Gray
    & $isccPath `
        "/DAppVersion=$Version" `
        "/DSourceDir=$publishDir" `
        "/DOutputDirPath=$artifactsDir" `
        $installerScriptPath

    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe failed with exit code $LASTEXITCODE. Installer build aborted."
    }

    if (-not (Test-Path -LiteralPath $installerExePath -PathType Leaf)) {
        throw "Expected installer executable was not produced: $installerExePath"
    }

    $exeSizeMB = [Math]::Round((Get-Item -LiteralPath $installerExePath).Length / 1MB, 2)
    Write-Host "  [OK] Created $installerExePath ($exeSizeMB MB)" -ForegroundColor Green
    $producedArtifacts.Add($installerExePath)
} else {
    Write-Step "5/6 Skipping Windows Installer build (-SkipInstaller specified)"
}

# 6. Copy Official User Guide PDF (if present) & Generate SHA256SUMS.txt
Write-Step "6/6 Copying User Guide PDF (if present) & generating SHA256SUMS.txt"
if (Test-Path -LiteralPath $userGuidePdfSourcePath -PathType Leaf) {
    Copy-Item -LiteralPath $userGuidePdfSourcePath -Destination $userGuidePdfArtifactPath -Force
    $pdfSizeKB = [Math]::Round((Get-Item -LiteralPath $userGuidePdfArtifactPath).Length / 1KB, 1)
    Write-Host "  [OK] Copied $userGuidePdfArtifactPath ($pdfSizeKB KB)" -ForegroundColor Green
    $producedArtifacts.Add($userGuidePdfArtifactPath)
} else {
    Write-Host "  [INFO] No versioned User Guide PDF found at $userGuidePdfSourcePath; skipping PDF asset copy." -ForegroundColor Yellow
}

$checksumLines = New-Object System.Collections.Generic.List[string]
foreach ($artifactPath in $producedArtifacts) {
    $hash = (Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $fileName = [System.IO.Path]::GetFileName($artifactPath)
    $checksumLines.Add("$hash  $fileName")
}

$utf8NoBomWriter = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($checksumsPath, $checksumLines, $utf8NoBomWriter)
Write-Host "  [OK] Wrote $checksumsPath" -ForegroundColor Green
foreach ($line in $checksumLines) {
    Write-Host "       $line"
}

Write-Step "Release packaging v$Version completed successfully!"
