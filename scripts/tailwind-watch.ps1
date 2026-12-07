$ErrorActionPreference = "Stop"
$Project = Join-Path (Split-Path -Parent $PSScriptRoot) "src\Dono.Web"
Set-Location $Project
& .\tools\tailwindcss.exe -i Styles/app.css -o wwwroot/css/app.css --watch
