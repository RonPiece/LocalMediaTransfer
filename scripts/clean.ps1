[CmdletBinding(SupportsShouldProcess)]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) +
    [IO.Path]::DirectorySeparatorChar

function Assert-NotReparsePoint($Item) {
    if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing to clean through a reparse point: $($Item.FullName)"
    }
}

function Get-SafeCleanupItem([string]$Path) {
    # Walk from the volume root so we inspect each component before opening
    # any directory below it, including ancestors of the repository itself.
    $componentPath = [IO.Path]::GetPathRoot($Path)
    foreach ($component in $Path.Substring($componentPath.Length).Split(
            [IO.Path]::DirectorySeparatorChar)) {
        $componentPath = Join-Path $componentPath $component
        try {
            $item = Get-Item -LiteralPath $componentPath -Force
        }
        catch [System.Management.Automation.ItemNotFoundException] {
            return $null
        }
        Assert-NotReparsePoint $item
    }
    return $item
}

function Assert-SafeCleanupDirectory($Directory) {
    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $pending.Push($Directory)
    while ($pending.Count -gt 0) {
        foreach ($child in Get-ChildItem -LiteralPath $pending.Pop().FullName -Force) {
            Assert-NotReparsePoint $child
            if ($child.PSIsContainer) { $pending.Push($child) }
        }
    }
}

$targets = @(
    ".vs",
    "src\LocalMediaTransfer.GUI\.vs",
    "src\LocalMediaTransfer.GUI\bin",
    "src\LocalMediaTransfer.GUI\obj",
    "src\Server\out",
    "src\Server\logs",
    "tests\LocalMediaTransfer.BoundaryTests\bin",
    "tests\LocalMediaTransfer.BoundaryTests\obj",
    "tests\LocalMediaTransfer.CoreTests\bin",
    "tests\LocalMediaTransfer.CoreTests\obj",
    "tests\LocalMediaTransfer.GuiSmoke\bin",
    "tests\LocalMediaTransfer.GuiSmoke\obj",
    "tests\LocalMediaTransfer.TestHarness\bin",
    "tests\LocalMediaTransfer.TestHarness\obj",
    "tools\LocalMediaTransfer.Benchmarks\bin",
    "tools\LocalMediaTransfer.Benchmarks\obj",
    "tools\LocalMediaTransfer.InnoSetup\staging"
)

foreach ($relativePath in $targets) {
    $target = [IO.Path]::GetFullPath((Join-Path $repoRoot $relativePath))
    if (-not $target.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean outside the repository: $target"
    }

    $item = Get-SafeCleanupItem $target
    if ($null -ne $item -and $item.PSIsContainer -and
        $PSCmdlet.ShouldProcess($target, "Remove generated directory")) {
        Assert-SafeCleanupDirectory $item
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}

$testDirectory = Get-SafeCleanupItem (Join-Path $repoRoot "tests")
if ($null -ne $testDirectory -and $testDirectory.PSIsContainer) {
    $resultFiles = Get-ChildItem -LiteralPath $testDirectory.FullName -File |
        Where-Object {
            $_.Name -like "test_results_*.log" -or
            $_.Name -like "test_results_*.json" -or
            $_.Name -eq "test_results_out.txt"
        }
    foreach ($file in $resultFiles) {
        Assert-NotReparsePoint $file
        if ($PSCmdlet.ShouldProcess($file.FullName, "Remove generated test result")) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
    }
}

Write-Host "Generated output cleanup complete." -ForegroundColor Green
Write-Host "Uploads, SQLite databases, vcpkg, and LocalAppData were not touched."
