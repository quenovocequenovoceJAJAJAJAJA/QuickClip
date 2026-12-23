# Downloads FFmpeg into third_party/ffmpeg and refuses it if it isn't exactly the expected file.
param(
    [string]$Url = 'https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip',
    [string]$Sha256 = 'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$target = Join-Path $PSScriptRoot '../third_party/ffmpeg'
$temp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())
New-Item -ItemType Directory -Force $target, $temp | Out-Null
try {
    $zip = Join-Path $temp 'ffmpeg.zip'
    Invoke-WebRequest $Url -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $Sha256) { throw 'The FFmpeg download does not match the expected file.' }
    Expand-Archive $zip $temp
    $root = Get-ChildItem $temp -Directory | Select-Object -First 1
    Copy-Item (Join-Path $root.FullName 'bin/ffmpeg.exe'), (Join-Path $root.FullName 'LICENSE'), (Join-Path $root.FullName 'README.txt') $target -Force
}
finally { Remove-Item $temp -Recurse -Force }
Write-Host 'FFmpeg is ready.'
