# Baut die EXE und legt sie mit version.txt als neues GitHub-Release ab.
param([string]$Notes = 'Neue Version')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (git status --porcelain) { throw 'Es gibt noch nicht committete Dateien.' }
git fetch --quiet origin
if ((git rev-parse HEAD) -ne (git rev-parse origin/main)) { throw 'Der aktuelle Stand ist noch nicht auf GitHub (git push).' }

New-Item -ItemType Directory -Force release | Out-Null
cmd /c .\bauen.bat release\PC-Aufraeumer.exe
if ($LASTEXITCODE -ne 0) { throw 'Bauen ist fehlgeschlagen.' }

$version = (Get-Item release\PC-Aufraeumer.exe).VersionInfo.FileVersion
$hash = (Get-FileHash release\PC-Aufraeumer.exe -Algorithm SHA256).Hash
Set-Content release\version.txt "$version`n$hash" -Encoding Ascii

$tag = 'v' + ([version]$version).ToString(3)
gh release create $tag release\PC-Aufraeumer.exe release\version.txt --target main --title "PC-Aufraeumer $tag" --notes $Notes
if ($LASTEXITCODE -ne 0) { throw 'Das Release konnte nicht angelegt werden.' }
