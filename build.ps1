$ErrorActionPreference = "Stop"

Stop-Process -Name "AulaRgbApp","KahoiiKDesign" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 200

$env:RUSTUP_HOME = "D:\Rust\rustup"
$env:CARGO_HOME = "D:\Rust\cargo"
$mingwBin = Get-ChildItem "D:\Rust\mingw64" -Recurse -Filter "gcc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty DirectoryName
if ($mingwBin) {
    $env:Path = "D:\Rust\cargo\bin;$mingwBin;$env:Path"
} else {
    $env:Path = "D:\Rust\cargo\bin;$env:Path"
}

Write-Host "[1/3] Building Rust backend (aula_rgb.dll)..." -ForegroundColor Cyan
Push-Location "$PSScriptRoot\rust_backend"
cargo build --release
if ($LASTEXITCODE -ne 0) { Pop-Location; exit $LASTEXITCODE }
Pop-Location

Write-Host "[2/3] Building C# WinForms UI (KahoiiKDesign.exe)..." -ForegroundColor Cyan
$msbuild = "C:\Program Files (x86)\Microsoft Visual Studio\2019\Community\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild "$PSScriptRoot\winforms_ui\AulaRgbApp.csproj" /p:Configuration=Release /p:Platform=x64 /v:minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[3/3] Copying aula_rgb.dll to output directory..." -ForegroundColor Cyan
$outDir = "$PSScriptRoot\winforms_ui\bin\Release"
Remove-Item "$outDir\AulaRgbApp.exe","$outDir\AulaRgbApp.pdb" -Force -ErrorAction SilentlyContinue
Copy-Item "$PSScriptRoot\rust_backend\target\release\aula_rgb.dll" "$outDir\aula_rgb.dll" -Force

Write-Host "Build completed! Run: $outDir\KahoiiKDesign.exe" -ForegroundColor Green
