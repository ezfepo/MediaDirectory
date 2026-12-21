$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '../../..')

dotnet build (Join-Path $repo 'MediaDirectory.slnx') --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit 1 }
$exe = Get-ChildItem (Join-Path $repo 'MediaDirectory/bin/Debug/net*-windows*/MediaDirectory.exe') |
    Sort-Object LastWriteTime | Select-Object -Last 1

$dir = Join-Path ([IO.Path]::GetTempPath()) "pd-smoke-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $dir | Out-Null
$previousLockDir = $env:MEDIADIRECTORY_LOCK_DIR
try {
    Set-Content (Join-Path $dir 'IMG-20230115-WA0001.jpg') 'photo'
    Set-Content (Join-Path $dir 'VID-20220505-WA0002.mp4') 'video'
    Set-Content (Join-Path $dir 'Screenshot_1.png') 'screen'
    Set-Content (Join-Path $dir 'copy-a.jpg') 'same bytes'
    Set-Content (Join-Path $dir 'copy-b.jpg') 'same bytes'
    Set-Content (Join-Path $dir 'notes.txt') 'not media'

    # Its own lock folder: a Media Directory window busy with an operation must not make the smoke test wait or fail.
    # Put back afterwards, so a window started later from the same shell shares the usual lock again.
    $env:MEDIADIRECTORY_LOCK_DIR = "$dir-lock"
    $run = Start-Process $exe.FullName -ArgumentList '--dir', "`"$dir`"", '--no-classifier' -Wait -PassThru
    if ($run.ExitCode -ne 0) { throw "The app exited with code $($run.ExitCode)" }

    $failed = 0
    function Assert-That([string]$name, [bool]$ok) {
        if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:failed++ }
    }

    Assert-That 'WhatsApp photo sorted by name date' (Test-Path (Join-Path $dir '2023-01-15/IMG-20230115-WA0001.jpg'))
    Assert-That 'WhatsApp video sorted by name date' (Test-Path (Join-Path $dir '2022-05-05/VID-20220505-WA0002.mp4'))
    Assert-That 'Screenshot sent to _review' (Test-Path (Join-Path $dir '_review/Screenshot_1.png'))
    Assert-That 'One copy sent to _duplicates' (@(Get-ChildItem (Join-Path $dir '_duplicates') -Filter 'copy-*.jpg' -ErrorAction Ignore).Count -eq 1)
    Assert-That 'Unsupported file left in place' (Test-Path (Join-Path $dir 'notes.txt'))
    Assert-That 'Log written' (Test-Path (Join-Path $dir '_mediadirectory-log.csv'))

    if ($failed) { Get-ChildItem $dir -Recurse -File | ForEach-Object FullName; exit 1 }
}
finally {
    $env:MEDIADIRECTORY_LOCK_DIR = $previousLockDir
    Remove-Item $dir -Recurse -Force
    Remove-Item "$dir-lock" -Recurse -Force -ErrorAction Ignore
}
