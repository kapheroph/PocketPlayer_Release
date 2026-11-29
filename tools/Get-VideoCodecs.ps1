<#
.SYNOPSIS
    Summarises video codecs in a folder using ffprobe on PATH.
.DESCRIPTION
    Groups video streams by extension, codec, profile and pixel format.
    Use -Recurse for subfolders and -CsvPath for file-by-file details.
.EXAMPLE
    .\tools\Get-VideoCodecs.ps1 -Path 'C:\Videos' -Recurse -CsvPath .\video-codecs.csv
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,
    [switch]$Recurse,
    [string]$CsvPath
)

$ffprobe = (Get-Command ffprobe -CommandType Application -ErrorAction Stop |
    Select-Object -First 1).Source
$folder = Get-Item -LiteralPath $Path -ErrorAction Stop
if ($folder -isnot [System.IO.DirectoryInfo]) {
    throw "Expected a folder: $Path"
}

$fields = 'format=format_name:stream=index,codec_name,profile,pix_fmt,width,height'
$results = @(Get-ChildItem -LiteralPath $folder.FullName -File -Recurse:$Recurse -ErrorAction Stop |
    ForEach-Object {
        $file = $_
        $json = & $ffprobe -v error -select_streams V -show_entries $fields -of json -i $file.FullName 2>$null
        $probe = $null
        if ($LASTEXITCODE -eq 0 -and $json) {
            $probe = ($json -join [Environment]::NewLine) | ConvertFrom-Json -ErrorAction SilentlyContinue
        }
        $streams = @($probe.streams | Where-Object { $null -ne $_ })
        $status = 'Video'
        if ($streams.Count -eq 0) {
            $status = if ($null -eq $probe) { 'Probe failed' } else { 'No video stream' }
            $streams = @($null)
        }
        foreach ($stream in $streams) {
            [pscustomobject]@{
                File        = $file.FullName
                Extension   = $file.Extension.ToLowerInvariant()
                Container   = $probe.format.format_name
                StreamIndex = $stream.index
                Codec       = $stream.codec_name
                Profile     = $stream.profile
                PixelFormat = $stream.pix_fmt
                Width       = $stream.width
                Height      = $stream.height
                Status      = $status
            }
        }
    })

$results | Where-Object Status -eq 'Video' |
    Group-Object Extension, Codec, Profile, PixelFormat |
    Sort-Object Count -Descending |
    Select-Object Count, Name |
    Format-Table -AutoSize

$files = @($results | Group-Object File)
$videoCount = @($files | Where-Object { $_.Group[0].Status -eq 'Video' }).Count
$failedCount = @($files | Where-Object { $_.Group[0].Status -eq 'Probe failed' }).Count
Write-Host "Files checked: $($files.Count) | With video: $videoCount | No video: $($files.Count - $videoCount - $failedCount) | Probe failed: $failedCount"
Write-Host 'Summary counts are video streams.'

if ($CsvPath -and $results.Count -gt 0) {
    $results | Export-Csv -LiteralPath $CsvPath -NoTypeInformation -Encoding UTF8
    Write-Host "File-by-file report: $CsvPath"
}
