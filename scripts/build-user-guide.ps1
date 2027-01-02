<#
.SYNOPSIS
    Builds the Arabic RTL Word (.docx) and print-ready PDF (.pdf) User Guide
    for CustomerIssuesManager from docs/user-guide.md (default: v1.3.0).

.DESCRIPTION
    Reproducible pipeline compatible with both Windows PowerShell 5.1 and PowerShell 7+:
      1. Converts docs/user-guide.md to DOCX using Pandoc.
      2. Applies Arabic RTL paragraphs, RTL tables, callouts, headers/footers, and
         dynamic page numbers using scripts/postprocess_docx_rtl.py (Python + lxml).
      3. Exports the finalized DOCX to PDF using Microsoft Word COM Automation with
         guaranteed process/COM cleanup in a try/finally block.
      4. Verifies the generated PDF page count falls within the target range.
#>

[CmdletBinding()]
param(
    [string]$Version = "1.3.0",
    [string]$SourceMarkdown = "",
    [string]$OutputDocx = "",
    [string]$OutputPdf = "",
    [double]$BodyFontPt = 10.5,
    [int]$MinPages = 12,
    [int]$MaxPages = 22,
    [switch]$SkipPdf
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $OutputEncoding = [System.Text.Encoding]::UTF8
} catch {
    # Non-interactive host fallback
}

$NormalizedVersion = $Version.Trim().TrimStart("v", "V")
if ([string]::IsNullOrWhiteSpace($NormalizedVersion)) {
    throw "Version parameter cannot be empty."
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

if ([string]::IsNullOrWhiteSpace($SourceMarkdown)) {
    $SourceMarkdown = Join-Path $RepoRoot "docs\user-guide.md"
}
if ([string]::IsNullOrWhiteSpace($OutputDocx)) {
    $OutputDocx = Join-Path $RepoRoot "docs\CustomerIssuesManager-UserGuide-v$NormalizedVersion.docx"
}
if ([string]::IsNullOrWhiteSpace($OutputPdf)) {
    $OutputPdf = Join-Path $RepoRoot "docs\CustomerIssuesManager-UserGuide-v$NormalizedVersion.pdf"
}

$PostProcessScript = Join-Path $PSScriptRoot "postprocess_docx_rtl.py"

if (-not (Test-Path -LiteralPath $SourceMarkdown)) {
    throw "Source Markdown file not found: $SourceMarkdown"
}
if (-not (Test-Path -LiteralPath $PostProcessScript)) {
    throw "Post-processing script not found: $PostProcessScript"
}

# Resolve Pandoc
$pandocCmd = Get-Command "pandoc" -ErrorAction SilentlyContinue
if ($null -ne $pandocCmd) {
    $PandocExe = $pandocCmd.Source
} elseif (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA "Pandoc\pandoc.exe")) {
    $PandocExe = Join-Path $env:LOCALAPPDATA "Pandoc\pandoc.exe"
} else {
    throw "Pandoc was not found in PATH or %LOCALAPPDATA%\Pandoc\pandoc.exe."
}

# Resolve Python launcher
$pyCmd = Get-Command "py" -ErrorAction SilentlyContinue
if ($null -ne $pyCmd) {
    $PythonExe = $pyCmd.Source
} else {
    $pythonCmd = Get-Command "python" -ErrorAction SilentlyContinue
    if ($null -ne $pythonCmd) {
        $PythonExe = $pythonCmd.Source
    } else {
        throw "Python ('py' or 'python') was not found in PATH."
    }
}

$resolvedDocx = [System.IO.Path]::GetFullPath($OutputDocx)
$outDir = Split-Path -Parent $resolvedDocx
if (-not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$resolvedPdf = [System.IO.Path]::GetFullPath($OutputPdf)
if (-not $SkipPdf) {
    $pdfDir = Split-Path -Parent $resolvedPdf
    if (-not (Test-Path -LiteralPath $pdfDir)) {
        New-Item -ItemType Directory -Path $pdfDir -Force | Out-Null
    }
}

Write-Host "[1/3] Converting Markdown to DOCX via Pandoc..." -ForegroundColor Cyan
& $PandocExe $SourceMarkdown --from=gfm --to=docx --output=$resolvedDocx
if ($LASTEXITCODE -ne 0) {
    if (Test-Path -LiteralPath $resolvedDocx) {
        Remove-Item -LiteralPath $resolvedDocx -Force -ErrorAction SilentlyContinue
    }
    throw "Pandoc failed with exit code $LASTEXITCODE."
}

Write-Host "[2/3] Applying Arabic RTL styling, tables, callouts, and headers/footers (v$NormalizedVersion)..." -ForegroundColor Cyan
$bodyPtInvariant = $BodyFontPt.ToString([System.Globalization.CultureInfo]::InvariantCulture)
& $PythonExe $PostProcessScript $resolvedDocx --body-pt $bodyPtInvariant --version $NormalizedVersion
if ($LASTEXITCODE -ne 0) {
    if (Test-Path -LiteralPath $resolvedDocx) {
        Remove-Item -LiteralPath $resolvedDocx -Force -ErrorAction SilentlyContinue
    }
    throw "RTL post-processor failed with exit code $LASTEXITCODE."
}

Write-Host "      Generated DOCX: $resolvedDocx" -ForegroundColor Green

if ($SkipPdf) {
    Write-Host "[3/3] PDF generation skipped (-SkipPdf)." -ForegroundColor Yellow
    return
}

Write-Host "[3/3] Exporting PDF via Microsoft Word COM Automation..." -ForegroundColor Cyan

$word = $null
$doc = $null
$pageCount = 0
$existingWordIds = @(Get-Process -Name "WINWORD" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)

try {
    $word = New-Object -ComObject Word.Application
    $word.Visible = $false
    $word.DisplayAlerts = 0  # wdAlertsNone

    $readOnly = $true
    $confirmConversions = $false
    $addToRecentFiles = $false
    $doc = $word.Documents.Open(
        $resolvedDocx,
        $confirmConversions,
        $readOnly,
        $addToRecentFiles
    )

    # Refresh all fields (body + headers + footers) before pagination and PDF export
    $null = $doc.Fields.Update()
    $sections = $doc.Sections
    for ($s = 1; $s -le $sections.Count; $s++) {
        $section = $sections.Item($s)
        $headers = $section.Headers
        for ($h = 1; $h -le $headers.Count; $h++) {
            $header = $headers.Item($h)
            if ($header.Exists) {
                $null = $header.Range.Fields.Update()
            }
            [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($header)
        }
        [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($headers)

        $footers = $section.Footers
        for ($f = 1; $f -le $footers.Count; $f++) {
            $footer = $footers.Item($f)
            if ($footer.Exists) {
                $null = $footer.Range.Fields.Update()
            }
            [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($footer)
        }
        [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($footers)
        [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($section)
    }
    [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($sections)

    $doc.Repaginate()
    $pageCount = [int]$doc.ComputeStatistics(2)  # wdStatisticPages = 2

    # ExportAsFixedFormat constants:
    #   OutputFormat = 17 (wdExportFormatPDF)
    #   OptimizeFor  = 0  (wdExportOptimizeForPrint)
    #   Range        = 0  (wdExportAllDocument)
    #   Item         = 0  (wdExportDocumentContent)
    #   CreateBookmarks = 1 (wdExportCreateHeadingBookmarks)
    $doc.ExportAsFixedFormat(
        $resolvedPdf,
        17,
        $false,
        0,
        0,
        1,
        1,
        0,
        $true,
        $true,
        1,
        $true,
        $true,
        $false
    )
}
finally {
    if ($null -ne $doc) {
        try {
            $saveChanges = 0  # wdDoNotSaveChanges
            try {
                $doc.Close([ref]$saveChanges)
            } catch {
                $doc.Close($false)
            }
        } catch {
            # Ignore close errors during cleanup
        }
        try {
            [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($doc)
        } catch {
        }
        $doc = $null
    }

    if ($null -ne $word) {
        try {
            $saveChangesQuit = 0  # wdDoNotSaveChanges
            try {
                $word.Quit([ref]$saveChangesQuit)
            } catch {
                try {
                    $word.Quit($false)
                } catch {
                    $word.Quit()
                }
            }
        } catch {
            # Ignore quit errors during cleanup
        }
        try {
            [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($word)
        } catch {
        }
        $word = $null
    }

    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()

    # Wait briefly for any newly spawned WINWORD process to finish exiting cleanly
    for ($attempt = 0; $attempt -lt 16; $attempt++) {
        $newWordProcs = @(Get-Process -Name "WINWORD" -ErrorAction SilentlyContinue | Where-Object { $existingWordIds -notcontains $_.Id })
        if ($newWordProcs.Count -eq 0) {
            break
        }
        Start-Sleep -Milliseconds 250
    }

    # Belt-and-suspenders: never leave an orphaned WINWORD process that this script spawned
    $lingering = @(Get-Process -Name "WINWORD" -ErrorAction SilentlyContinue | Where-Object { $existingWordIds -notcontains $_.Id })
    foreach ($proc in $lingering) {
        try {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        } catch {
        }
    }
}

if (-not (Test-Path -LiteralPath $resolvedPdf)) {
    throw "Expected PDF output was not created: $resolvedPdf"
}

Write-Host "      Generated PDF : $resolvedPdf ($pageCount pages)" -ForegroundColor Green

if ($pageCount -lt $MinPages -or $pageCount -gt $MaxPages) {
    if (Test-Path -LiteralPath $resolvedPdf) {
        Remove-Item -LiteralPath $resolvedPdf -Force -ErrorAction SilentlyContinue
    }
    throw "Generated PDF page count ($pageCount) is outside the target window ($MinPages-$MaxPages pages). Adjust -BodyFontPt or spacing."
}

Write-Host "SUCCESS: User Guide build complete ($pageCount pages, within $MinPages-$MaxPages target)." -ForegroundColor Green
