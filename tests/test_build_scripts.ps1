$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = Split-Path $PSScriptRoot -Parent
$testBase = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) "LocalMediaTransfer.Tests"))
$testRoot = Join-Path $testBase ([Guid]::NewGuid().ToString("N"))
$fixtureRepo = Join-Path $testRoot "repo"
$fixtureScripts = Join-Path $fixtureRepo "scripts"
$outside = Join-Path $testRoot "outside"
$link = Join-Path $fixtureRepo "src"
$isWindowsHost = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT

function Assert-Refused([scriptblock]$Action, [string]$ExpectedMessage) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -like "*$ExpectedMessage*") { return }
        throw
    }
    throw "Expected refusal: $ExpectedMessage"
}

function Invoke-TestGit {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "Git could not prepare the bootstrap fixture." }
}

try {
    New-Item -ItemType Directory -Path $fixtureScripts, $outside -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot "scripts/clean.ps1"),
        (Join-Path $repoRoot "scripts/bootstrap-dependencies.ps1") -Destination $fixtureScripts
    $clean = Join-Path $fixtureScripts "clean.ps1"
    $generated = Join-Path $fixtureRepo ".vs"
    $generatedChild = New-Item -ItemType Directory -Path (Join-Path $generated "cache") -Force
    [IO.File]::WriteAllText((Join-Path $generatedChild.FullName "output.txt"), "generated")
    & $clean -WhatIf
    if (-not (Test-Path -LiteralPath $generated -PathType Container)) {
        throw "Cleanup ignored WhatIf."
    }
    & $clean
    if (Test-Path -LiteralPath $generated) { throw "Generated output survived cleanup." }

    $outsideOutput = Join-Path $outside "LocalMediaTransfer.GUI/bin"
    New-Item -ItemType Directory -Path $outsideOutput -Force | Out-Null
    $sentinel = Join-Path $outsideOutput "sentinel.txt"
    [IO.File]::WriteAllText($sentinel, "outside the fixture repository")
    $linkType = if ($isWindowsHost) { "Junction" } else { "SymbolicLink" }
    New-Item -ItemType $linkType -Path $link -Target $outside | Out-Null
    Assert-Refused { & $clean } "Refusing to clean through a reparse point"
    if (-not (Test-Path -LiteralPath $sentinel -PathType Leaf)) {
        throw "Cleanup touched the sentinel outside the fixture repository."
    }
    Write-Host "PASS cleanup rejects a $linkType ancestor and preserves outside files"

    $vcpkg = Join-Path $testRoot "vcpkg"
    New-Item -ItemType Directory -Path (Join-Path $vcpkg "scripts") -Force | Out-Null
    Invoke-TestGit -C $vcpkg init --quiet
    foreach ($path in @(".vcpkg-root", "bootstrap-vcpkg.bat", "scripts/bootstrap.ps1",
        "scripts/vcpkg-tool-metadata.txt", "scripts/tls12-download.exe",
        "scripts/tls12-download-arm64.exe")) {
        [IO.File]::WriteAllText((Join-Path $vcpkg $path), "fixture $path")
    }
    Invoke-TestGit -C $vcpkg add --all
    Invoke-TestGit -C $vcpkg -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet -m "Pinned bootstrap fixture"
    $baseline = Invoke-TestGit -C $vcpkg rev-parse HEAD
    [IO.File]::WriteAllText((Join-Path $fixtureRepo "vcpkg.json"),
        (@{ "builtin-baseline" = $baseline } | ConvertTo-Json))
    $bootstrap = Join-Path $fixtureScripts "bootstrap-dependencies.ps1"
    Assert-Refused { & $bootstrap -VcpkgRoot $vcpkg -RequireFreshCheckout } "destination already exists"
    Invoke-TestGit -C $vcpkg update-index --assume-unchanged scripts/bootstrap.ps1
    [IO.File]::WriteAllText((Join-Path $vcpkg "scripts/bootstrap.ps1"), "changed fixture")
    Assert-Refused { & $bootstrap -VcpkgRoot $vcpkg } "vcpkg bootstrap input differs from the pinned baseline: scripts/bootstrap.ps1"
    Write-Host "PASS bootstrap rejects a changed input at the pinned commit"
}
finally {
    if (Test-Path -LiteralPath $link) {
        # Unlink the fixture before recursively deleting the temporary root.
        if ($isWindowsHost) { [IO.Directory]::Delete($link) }
        else { [IO.File]::Delete($link) }
    }
    $resolved = [IO.Path]::GetFullPath($testRoot)
    if (-not $resolved.StartsWith($testBase + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase)) {
        throw "Unsafe test cleanup path."
    }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
