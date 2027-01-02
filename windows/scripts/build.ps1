param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$FrameworkDependent,
    [switch]$SkipTests,
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
Push-Location $Root
try {
    if (-not $SkipTests) {
        Write-Host "Running Benson.Tests..." -ForegroundColor Cyan
        dotnet test src/Benson.Tests/Benson.Tests.csproj -c $Configuration --nologo
    }

    $OutDir = Join-Path $Root "dist/Benson-$Runtime"
    if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }

    if ([string]::IsNullOrWhiteSpace($Version) -and $env:GITHUB_REF_NAME -match '^v(\d+\.\d+(?:\.\d+)?)$') {
        $Version = $Matches[1]
    }
    $VersionArgs = @()
    if (-not [string]::IsNullOrWhiteSpace($Version)) {
        $VersionArgs += "-p:Version=$($Version.TrimStart('v', 'V'))"
    }

    # TinyASR understands the languages picked in Settings (Benson.Core/Audio/TinySpeech.cs). It is the only part that needs
    # Rust: without it Benson is built without that setting, but never released that way.
    $TinyAsr = Join-Path (Split-Path -Parent $Root) "third_party/tinyasr"
    $TinyAsrOut = Join-Path $TinyAsr "target/benson/$Runtime"
    if (Test-Path $TinyAsrOut) { Remove-Item -Recurse -Force $TinyAsrOut }
    if (Get-Command cargo -ErrorAction SilentlyContinue) {
        $RustTarget = if ($Runtime -eq "win-arm64") { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" }
        # Nothing of this computer in it, and no Visual C++ files that the user may not have.
        $env:RUSTFLAGS = "--remap-path-prefix=$(Split-Path -Parent $Root)=benson --remap-path-prefix=$HOME=home -C target-feature=+crt-static -C strip=symbols"
        Push-Location $TinyAsr
        try {
            if (Get-Command rustup -ErrorAction SilentlyContinue) { rustup target add $RustTarget; if ($LASTEXITCODE -ne 0) { throw "rustup could not add $RustTarget" } }
            cargo rustc --release --locked --features c-api --lib --crate-type cdylib --target $RustTarget
            if ($LASTEXITCODE -ne 0) { throw "TinyASR could not be built for $RustTarget" }
        }
        finally {
            Pop-Location
            Remove-Item Env:RUSTFLAGS
        }
        New-Item -ItemType Directory -Force $TinyAsrOut | Out-Null
        Copy-Item (Join-Path $TinyAsr "target/$RustTarget/release/tinyasr.dll") $TinyAsrOut
    }
    elseif ($env:GITHUB_REF_NAME -match '^v\d') { throw "A release needs Rust for third_party/tinyasr." }
    else { Write-Warning "No Rust here, so the setting `"Language you speak`" is left out." }

    $SelfContained = if ($FrameworkDependent) { "false" } else { "true" }
    Write-Host "Publishing Benson ($Configuration, $Runtime, SelfContained=$SelfContained)..." -ForegroundColor Cyan
    dotnet publish src/Benson.Windows/Benson.Windows.csproj `
        -c $Configuration `
        -r $Runtime `
        --self-contained $SelfContained `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        @VersionArgs `
        -o $OutDir `
        --nologo

    Write-Host "Built: $OutDir\Benson.exe" -ForegroundColor Green
    Get-Item (Join-Path $OutDir "Benson.exe") | Select-Object Name, @{N="MB";E={[math]::Round($_.Length/1MB,2)}}
}
finally {
    Pop-Location
}
