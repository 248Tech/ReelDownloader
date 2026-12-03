<#
.SYNOPSIS
    Facebook Reel Downloader — saves reels as WebM with optional AI upscale & caption.

.DESCRIPTION
    Downloads a Facebook Reel via yt-dlp, converts to WebM with ffmpeg.
    Optional flags:
        -restore / -r   Apply Real-ESRGAN video restoration (frame-by-frame upscale)
        -caption / -c   Generate an AI caption via GPT-4o Vision

.EXAMPLE
    .\ReelDownloader.ps1 "https://www.facebook.com/reel/..."
    .\ReelDownloader.ps1 "https://www.facebook.com/reel/..." -r
    .\ReelDownloader.ps1 "https://www.facebook.com/reel/..." -c
    .\ReelDownloader.ps1 "https://www.facebook.com/reel/..." -r -c
#>

param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Url,

    [Alias("r")]
    [switch]$restore,

    [Alias("c")]
    [switch]$caption,

    # OpenAI API key — falls back to env var OPENAI_API_KEY
    [string]$ApiKey = $env:OPENAI_API_KEY,

    # Real-ESRGAN model: realesr-animevideov3 | realesrgan-x4plus | realesrgan-x4plus-anime
    [string]$EsrganModel = "realesr-animevideov3",

    # Upscale factor (2 or 4)
    [ValidateSet(2, 4)]
    [int]$Scale = 2
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Continue"   # "Stop" causes NativeCommandError on any ffmpeg stderr output

# Run an external tool via .NET Process so PowerShell never sees its stderr as error records.
# Returns exit code. Streams both stdout and stderr to the host in Cyan.
function Invoke-Tool {
    param(
        [string]   $Exe,
        [string[]] $ArgList,
        [switch]   $Silent   # suppress per-line output (still shows on error)
    )
    # Build a properly-quoted argument string.
    # ProcessStartInfo.ArgumentList requires .NET 5+ (not available in Windows PowerShell).
    $escapedArgs = $ArgList | ForEach-Object {
        $a = $_
        # Wrap in double-quotes if the arg contains spaces, tabs, or quotes
        if ($a -match '[\s"\t]') {
            # Escape any backslashes that precede a quote, then escape interior quotes
            $a = $a -replace '(\\+)"', '$1$1"'
            $a = $a -replace '"', '\"'
            # Double trailing backslashes before the closing quote
            $a = $a -replace '(\\+)$', '$1$1'
            "`"$a`""
        } else { $a }
    }
    $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $psi.Arguments = $escapedArgs -join ' '
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError  = $true
    $psi.UseShellExecute        = $false
    $psi.CreateNoWindow         = $true

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi

    $outLines = [System.Collections.Generic.List[string]]::new()
    $proc.add_OutputDataReceived({
        if ($null -ne $Event.SourceEventArgs.Data) {
            $line = $Event.SourceEventArgs.Data
            $outLines.Add($line)
            if (-not $Silent) { Write-Host "        $line" -ForegroundColor DarkCyan }
        }
    })
    $proc.add_ErrorDataReceived({
        if ($null -ne $Event.SourceEventArgs.Data) {
            $line = $Event.SourceEventArgs.Data
            $outLines.Add($line)
            if (-not $Silent) { Write-Host "        $line" -ForegroundColor DarkCyan }
        }
    })

    $proc.Start()         | Out-Null
    $proc.BeginOutputReadLine()
    $proc.BeginErrorReadLine()
    $proc.WaitForExit()

    return $proc.ExitCode
}

# ─── Paths ────────────────────────────────────────────────────────────────────
$ScriptDir  = Split-Path -Parent $MyInvocation.MyCommand.Path
$ToolsDir   = Join-Path $ScriptDir "tools"
$OutputDir  = Join-Path $ScriptDir "downloads"

$YtDlpExe   = Join-Path $ToolsDir "yt-dlp.exe"
$FfmpegExe  = Join-Path $ToolsDir "ffmpeg.exe"
$EsrganExe  = Join-Path $ToolsDir "realesrgan-ncnn-vulkan.exe"

foreach ($d in @($ToolsDir, $OutputDir)) {
    if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d | Out-Null }
}

# ─── Colour helpers ───────────────────────────────────────────────────────────
function Info  ($msg) { Write-Host "[INFO]  $msg"    -ForegroundColor Cyan    }
function Ok    ($msg) { Write-Host "[OK]    $msg"    -ForegroundColor Green   }
function Warn  ($msg) { Write-Host "[WARN]  $msg"    -ForegroundColor Yellow  }
function Err   ($msg) { Write-Host "[ERROR] $msg"    -ForegroundColor Red; exit 1 }
function Head  ($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Magenta  }

# ─── Dependency bootstrapper ──────────────────────────────────────────────────
function Get-YtDlp {
    if (Test-Path $YtDlpExe) { return }
    Info "Downloading yt-dlp..."
    $uri = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe"
    Invoke-WebRequest -Uri $uri -OutFile $YtDlpExe -UseBasicParsing
    Ok "yt-dlp ready."
}

function Get-Ffmpeg {
    if (Test-Path $FfmpegExe) { return }
    Info "Downloading ffmpeg (static build)..."
    $zipPath = Join-Path $ToolsDir "ffmpeg.zip"
    $uri = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
    Invoke-WebRequest -Uri $uri -OutFile $zipPath -UseBasicParsing
    Info "Extracting ffmpeg..."
    Expand-Archive -Path $zipPath -DestinationPath $ToolsDir -Force
    # Find the nested binaries and move them up to $ToolsDir
    foreach ($bin in @("ffmpeg.exe", "ffprobe.exe", "ffplay.exe")) {
        $found = Get-ChildItem -Path $ToolsDir -Recurse -Filter $bin | Select-Object -First 1
        if ($found) { Move-Item -Path $found.FullName -Destination (Join-Path $ToolsDir $bin) -Force }
    }
    if (-not (Test-Path $FfmpegExe)) { Err "Could not locate ffmpeg.exe after extraction." }
    # Clean up zip and nested folders
    Remove-Item $zipPath -Force
    Get-ChildItem $ToolsDir -Directory | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    Ok "ffmpeg ready."
}

function Get-RealEsrgan {
    if (Test-Path $EsrganExe) { return }
    Info "Downloading Real-ESRGAN-ncnn-vulkan..."
    $zipPath  = Join-Path $ToolsDir "realesrgan.zip"
    $uri = "https://github.com/xinntao/Real-ESRGAN/releases/latest/download/realesrgan-ncnn-vulkan-20220424-windows.zip"
    try {
        Invoke-WebRequest -Uri $uri -OutFile $zipPath -UseBasicParsing
    } catch {
        Err "Failed to download Real-ESRGAN. Check your internet connection.`n$_"
    }
    Info "Extracting Real-ESRGAN..."
    Expand-Archive -Path $zipPath -DestinationPath $ToolsDir -Force
    Remove-Item $zipPath -Force
    # The exe may be in a sub-folder
    $found = Get-ChildItem -Path $ToolsDir -Recurse -Filter "realesrgan-ncnn-vulkan.exe" | Select-Object -First 1
    if (-not $found) { Err "Could not locate realesrgan-ncnn-vulkan.exe after extraction." }
    if ($found.DirectoryName -ne $ToolsDir) {
        # Move exe and model folders up
        Move-Item -Path $found.FullName -Destination $EsrganExe -Force
        $modelsDir = Join-Path $found.DirectoryName "models"
        if (Test-Path $modelsDir) {
            Move-Item -Path $modelsDir -Destination (Join-Path $ToolsDir "models") -Force
        }
        # Remove empty sub-folders
        Get-ChildItem $ToolsDir -Directory | Where-Object { $_.Name -ne "models" } |
            Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    }
    Ok "Real-ESRGAN ready."
}

# ─── Step 1 — Bootstrap tools ─────────────────────────────────────────────────
Head "Checking tools"
Get-YtDlp
Get-Ffmpeg
if ($restore) { Get-RealEsrgan }

# ─── Step 2 — Download reel ───────────────────────────────────────────────────
Head "Downloading reel"
Info "URL: $Url"

# Sanitise URL — strip trailing junk after '?'
$CleanUrl = ($Url -split '\?')[0]

# Temp filename template (yt-dlp will fill in the ID)
$TempTemplate = Join-Path $OutputDir "%(id)s.%(ext)s"

$ytArgs = @(
    "--no-playlist",
    "--format", "bestvideo[ext=mp4]+bestaudio[ext=m4a]/best[ext=mp4]/best",
    "--merge-output-format", "mp4",
    "--output", $TempTemplate,
    "--no-warnings",
    $CleanUrl
)

Info "Running yt-dlp..."
$ec = Invoke-Tool -Exe $YtDlpExe -ArgList $ytArgs
if ($ec -ne 0) { Err "yt-dlp failed (exit $ec)." }

# Resolve the downloaded file
$Downloaded = Get-ChildItem $OutputDir -Filter "*.mp4" |
              Sort-Object LastWriteTime -Descending |
              Select-Object -First 1
if (-not $Downloaded) { Err "No MP4 found in $OutputDir after download." }
Info "Downloaded: $($Downloaded.Name)"

$BaseName  = [System.IO.Path]::GetFileNameWithoutExtension($Downloaded.FullName)
$FinalWebm = Join-Path $OutputDir "$BaseName.webm"

# ─── Step 3 — Optional: Real-ESRGAN restoration ───────────────────────────────
if ($restore) {
    Head "Real-ESRGAN Video Restoration (scale ${Scale}x, model: $EsrganModel)"

    $FramesRaw    = Join-Path $OutputDir "${BaseName}_frames_raw"
    $FramesUpscaled = Join-Path $OutputDir "${BaseName}_frames_up"
    foreach ($d in @($FramesRaw, $FramesUpscaled)) {
        if (-not (Test-Path $d)) { New-Item -ItemType Directory -Path $d | Out-Null }
    }

    # 3a — Extract frames at original FPS
    Info "Extracting frames from video..."

    # Use ffprobe (ships with ffmpeg) to get the frame rate fraction
    $FfprobeExe = Join-Path $ToolsDir "ffprobe.exe"
    if (-not (Test-Path $FfprobeExe)) { $FfprobeExe = Join-Path $ToolsDir "ffprobe" }
    [double]$VideoFps = 30.0
    if (Test-Path $FfprobeExe) {
        $FpsRaw = & $FfprobeExe -v 0 -of csv=p=0 -select_streams v:0 -show_entries stream=r_frame_rate -i $Downloaded.FullName 2>&1
        if ($FpsRaw -match "(\d+)/(\d+)") {
            [double]$VideoFps = [double]$Matches[1] / [double]$Matches[2]
        } elseif ($FpsRaw -match "(\d+(?:\.\d+)?)") {
            [double]$VideoFps = [double]$Matches[1]
        }
    } else {
        # Fallback: parse FPS from ffmpeg stderr
        $FfmpegInfo = & $FfmpegExe -i $Downloaded.FullName 2>&1
        if ($FfmpegInfo -match "(\d+(?:\.\d+)?)\s+fps") {
            [double]$VideoFps = [double]$Matches[1]
        }
    }
    $VideoFps = [Math]::Round($VideoFps, 3)
    Info "Detected FPS: $VideoFps"

    $ec = Invoke-Tool -Exe $FfmpegExe -ArgList @(
        "-i", $Downloaded.FullName,
        "-qscale:v", "1", "-qmin", "1", "-qmax", "1", "-vsync", "0",
        (Join-Path $FramesRaw "frame_%08d.png"), "-y"
    ) -Silent
    if ($ec -ne 0) { Err "ffmpeg frame extraction failed (exit $ec)." }
    $FrameCount = (Get-ChildItem $FramesRaw -Filter "*.png").Count
    Info "Extracted $FrameCount frames."

    # 3b — Upscale frames with Real-ESRGAN
    Info "Applying Real-ESRGAN (this may take a while)..."
    $modelsPath = Join-Path $ToolsDir "models"
    $esrArgs = [System.Collections.Generic.List[string]]@(
        "-i", $FramesRaw,
        "-o", $FramesUpscaled,
        "-n", $EsrganModel,
        "-s", "$Scale",
        "-f", "png"
    )
    if (Test-Path $modelsPath) { $esrArgs.AddRange([string[]]@("-m", $modelsPath)) }
    $ec = Invoke-Tool -Exe $EsrganExe -ArgList $esrArgs.ToArray()
    if ($ec -ne 0) { Err "Real-ESRGAN failed (exit $ec)." }
    Ok "Real-ESRGAN complete."

    # 3c — Extract audio from original
    $AudioTrack = Join-Path $OutputDir "${BaseName}_audio.aac"
    Info "Extracting audio..."
    Invoke-Tool -Exe $FfmpegExe -ArgList @("-i", $Downloaded.FullName, "-vn", "-acodec", "copy", $AudioTrack, "-y") -Silent | Out-Null

    # 3d — Reassemble upscaled frames → WebM
    Info "Reassembling upscaled video to WebM..."
    $audioArgs = if (Test-Path $AudioTrack) { @("-i", $AudioTrack, "-c:a", "libopus", "-b:a", "128k") } else { @() }
    $reassembleArgs = @("-framerate", "$VideoFps", "-i", (Join-Path $FramesUpscaled "frame_%08d.png")) `
        + $audioArgs `
        + @("-c:v", "libvpx-vp9", "-crf", "28", "-b:v", "0", "-pix_fmt", "yuv420p", $FinalWebm, "-y")
    $ec = Invoke-Tool -Exe $FfmpegExe -ArgList $reassembleArgs -Silent
    if ($ec -ne 0) { Err "ffmpeg WebM reassembly failed (exit $ec)." }

    # Cleanup temp folders & audio
    Remove-Item $FramesRaw      -Recurse -Force
    Remove-Item $FramesUpscaled -Recurse -Force
    if (Test-Path $AudioTrack) { Remove-Item $AudioTrack -Force }

} else {
    # ─── No restore — just convert MP4 → WebM ─────────────────────────────────
    Head "Converting to WebM"
    Info "Output: $FinalWebm"
    $ec = Invoke-Tool -Exe $FfmpegExe -ArgList @(
        "-i", $Downloaded.FullName,
        "-c:v", "libvpx-vp9", "-crf", "30", "-b:v", "0",
        "-c:a", "libopus", "-b:a", "128k",
        "-pix_fmt", "yuv420p",
        $FinalWebm, "-y"
    ) -Silent
    if ($ec -ne 0) { Err "ffmpeg conversion failed (exit $ec)." }
}

# Remove intermediate MP4 (keep only the WebM)
Remove-Item $Downloaded.FullName -Force
Ok "WebM saved: $FinalWebm"

# ─── Step 4 — Optional: GPT-4o Vision caption ────────────────────────────────
if ($caption) {
    Head "Generating AI Caption"

    if (-not $ApiKey) {
        Warn "No OpenAI API key found. Set the OPENAI_API_KEY environment variable or pass -ApiKey."
    } else {
        # Sample a frame from the middle of the video for vision context
        $ThumbPath = Join-Path $OutputDir "${BaseName}_thumb.jpg"
        Info "Sampling thumbnail frame..."
        Invoke-Tool -Exe $FfmpegExe -ArgList @("-sseof", "-3", "-i", $FinalWebm, "-vframes", "1", "-q:v", "2", $ThumbPath, "-y") -Silent | Out-Null

        if (-not (Test-Path $ThumbPath)) {
            Invoke-Tool -Exe $FfmpegExe -ArgList @("-ss", "1", "-i", $FinalWebm, "-vframes", "1", "-q:v", "2", $ThumbPath, "-y") -Silent | Out-Null
        }

        # Encode thumbnail to base64
        $imgBytes  = [System.IO.File]::ReadAllBytes($ThumbPath)
        $imgB64    = [Convert]::ToBase64String($imgBytes)

        Info "Calling GPT-4o Vision..."
        $body = @{
            model = "gpt-4o"
            max_tokens = 300
            messages = @(
                @{
                    role = "user"
                    content = @(
                        @{
                            type = "text"
                            text = "Write a compelling, engaging social media caption for this Facebook Reel. Keep it concise (1-3 sentences), use relevant emojis, and include 3-5 hashtags. Respond with only the caption text."
                        },
                        @{
                            type      = "image_url"
                            image_url = @{
                                url    = "data:image/jpeg;base64,$imgB64"
                                detail = "low"
                            }
                        }
                    )
                }
            )
        } | ConvertTo-Json -Depth 10

        $headers = @{
            "Authorization" = "Bearer $ApiKey"
            "Content-Type"  = "application/json"
        }

        try {
            $response = Invoke-RestMethod `
                -Uri "https://api.openai.com/v1/chat/completions" `
                -Method Post `
                -Headers $headers `
                -Body $body `
                -ErrorAction Stop

            $GeneratedCaption = $response.choices[0].message.content.Trim()

            # Save caption alongside video
            $CaptionFile = Join-Path $OutputDir "$BaseName.txt"
            Set-Content -Path $CaptionFile -Value $GeneratedCaption -Encoding UTF8

            Write-Host ""
            Write-Host "─────────────────────────────────────────" -ForegroundColor DarkGray
            Write-Host " AI Caption:" -ForegroundColor White
            Write-Host " $GeneratedCaption"    -ForegroundColor White
            Write-Host "─────────────────────────────────────────" -ForegroundColor DarkGray
            Ok "Caption saved: $CaptionFile"
        } catch {
            Warn "GPT API call failed: $_"
        }

        # Clean up thumbnail
        if (Test-Path $ThumbPath) { Remove-Item $ThumbPath -Force }
    }
}

# ─── Done ─────────────────────────────────────────────────────────────────────
Head "Complete"
Ok "Output folder: $OutputDir"
if (Test-Path $FinalWebm) {
    $size = [Math]::Round((Get-Item $FinalWebm).Length / 1MB, 2)
    Ok "File: $(Split-Path -Leaf $FinalWebm)  ($size MB)"
}
