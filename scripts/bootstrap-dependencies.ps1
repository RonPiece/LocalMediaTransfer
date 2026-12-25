[CmdletBinding()]
param(
    [string]$VcpkgRoot,
    [switch]$PreferVisualStudioTools,
    [switch]$RequireFreshCheckout,
    [switch]$Force,
    [ValidateRange(60, 7200)]
    [int]$RestoreTimeoutSeconds = 900
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($VcpkgRoot)) {
    $VcpkgRoot = Join-Path $repoRoot "vcpkg"
}
$manifest = Get-Content -Raw (Join-Path $repoRoot "vcpkg.json") |
    ConvertFrom-Json
$baseline = [string]$manifest.'builtin-baseline'

$checkoutExists = Test-Path -LiteralPath $VcpkgRoot
if ($RequireFreshCheckout -and $checkoutExists) {
    throw "A fresh vcpkg checkout is required. The destination already exists: $VcpkgRoot"
}
if (-not $checkoutExists) {
    Write-Host "Cloning vcpkg into $VcpkgRoot..."
    git clone https://github.com/microsoft/vcpkg.git $VcpkgRoot
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to clone vcpkg."
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $VcpkgRoot ".git"))) {
    throw "VcpkgRoot is not a vcpkg Git checkout: $VcpkgRoot"
}

Write-Host "Selecting pinned vcpkg baseline $baseline..."
$safeRoot = $VcpkgRoot.Replace('\', '/')
$currentBaseline = git -c "safe.directory=$safeRoot" -C $VcpkgRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) {
    throw "Unable to inspect the vcpkg checkout."
}

if ($currentBaseline.Trim() -ne $baseline) {
    git -c "safe.directory=$safeRoot" -C $VcpkgRoot fetch --depth 1 origin $baseline
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to fetch the pinned vcpkg baseline."
    }

    git -c "safe.directory=$safeRoot" -C $VcpkgRoot checkout --detach $baseline
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to check out the pinned vcpkg baseline."
    }
}

$vcpkgExe = Join-Path $VcpkgRoot "vcpkg.exe"
$bootstrapVcpkg = Join-Path $VcpkgRoot "bootstrap-vcpkg.bat"

# Check the exact working bytes against the pinned tree. The pinned vcpkg
# checkout disables text conversion for these inputs. Hashing without filters
# also detects changes hidden by the index's stat cache or assume-unchanged bits.
foreach ($directory in @($VcpkgRoot, (Join-Path $VcpkgRoot "scripts"))) {
    $item = Get-Item -LiteralPath $directory -Force
    if (-not $item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Invalid vcpkg bootstrap directory: $directory"
    }
}
foreach ($path in @(
    ".vcpkg-root",
    "bootstrap-vcpkg.bat",
    "scripts/bootstrap.ps1",
    "scripts/vcpkg-tool-metadata.txt",
    "scripts/tls12-download.exe",
    "scripts/tls12-download-arm64.exe"
)) {
    $item = Get-Item -LiteralPath (Join-Path $VcpkgRoot $path) -Force
    if ($item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Invalid vcpkg bootstrap input: $path"
    }
    $expected = git -c "safe.directory=$safeRoot" -C $VcpkgRoot rev-parse "${baseline}:$path"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to find vcpkg bootstrap input in the pinned baseline: $path"
    }
    $actual = git -c "safe.directory=$safeRoot" -C $VcpkgRoot hash-object --no-filters -- $path
    if ($LASTEXITCODE -ne 0 -or $actual -ne $expected) {
        throw "vcpkg bootstrap input differs from the pinned baseline: $path. Use a clean checkout."
    }
}

# The vcpkg executable and registry checkout evolve together. A Visual Studio-
# bundled vcpkg.exe can be older than the selected checkout and may be unable to
# parse that checkout's tool metadata. Always let the selected checkout install
# its matching executable instead of copying Visual Studio's global tool.
Write-Host "Bootstrapping the vcpkg tool for the selected baseline..."
& $bootstrapVcpkg -disableMetrics
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $vcpkgExe)) {
    throw "vcpkg bootstrap failed."
}

$env:VCPKG_ROOT = $VcpkgRoot
$binaryCache = if ($env:VCPKG_DEFAULT_BINARY_CACHE) {
    $env:VCPKG_DEFAULT_BINARY_CACHE
}
else {
    Join-Path $env:LOCALAPPDATA "vcpkg\archives"
}
New-Item -ItemType Directory -Path $binaryCache -Force | Out-Null

function Get-VisualStudioInstallationPath {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path -LiteralPath $vswhere)) {
        return $null
    }

    $visualStudioPath = & $vswhere -latest -products * `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
        -property installationPath
    if ([string]::IsNullOrWhiteSpace($visualStudioPath)) {
        $visualStudioPath = & $vswhere -latest -prerelease -products * `
            -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
            -property installationPath
    }
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($visualStudioPath)) {
        return $null
    }

    return $visualStudioPath
}

function Get-CommandDirectory {
    param(
        [Parameter(Mandatory = $true)]
        [string]$CommandName
    )

    $command = Get-Command $CommandName -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $command -or [string]::IsNullOrWhiteSpace($command.Source)) {
        return $null
    }

    return Split-Path -Parent $command.Source
}

function Get-VcpkgToolPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Pattern
    )

    $toolsRoot = Join-Path $VcpkgRoot "downloads\tools"
    if (-not (Test-Path -LiteralPath $toolsRoot)) {
        return $null
    }

    $tool = Get-ChildItem -LiteralPath $toolsRoot -Directory -Filter $Pattern |
        Sort-Object -Property Name -Descending |
        Select-Object -First 1
    if ($null -eq $tool) {
        return $null
    }

    return $tool.FullName
}

function Get-VcpkgRequiredToolDirectory {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ToolName
    )

    # Ask the selected vcpkg checkout to resolve the version it requires. Do
    # this before forcing system binaries: a runner may have an older tool on
    # PATH (for example CMake 3.x when the pinned baseline requires CMake 4.x).
    Write-Host "Resolving the vcpkg-required $ToolName tool..."
    $oldForceSystemBinaries = $env:VCPKG_FORCE_SYSTEM_BINARIES
    try {
        Remove-Item Env:\VCPKG_FORCE_SYSTEM_BINARIES -ErrorAction SilentlyContinue
        # Keep vcpkg's default stdout status stream. Windows PowerShell 5.1
        # converts redirected native stderr into terminating ErrorRecords when
        # ErrorActionPreference is Stop.
        $fetchOutput = @(& $vcpkgExe fetch $ToolName)
        $fetchExitCode = $LASTEXITCODE
        foreach ($line in $fetchOutput) {
            Write-Host $line
        }
        if ($fetchExitCode -ne 0) {
            throw "Unable to resolve vcpkg's required $ToolName tool."
        }
    }
    finally {
        if ($null -eq $oldForceSystemBinaries) {
            Remove-Item Env:\VCPKG_FORCE_SYSTEM_BINARIES -ErrorAction SilentlyContinue
        }
        else {
            $env:VCPKG_FORCE_SYSTEM_BINARIES = $oldForceSystemBinaries
        }
    }

    $toolExecutable = $fetchOutput | ForEach-Object {
        $candidate = [string]$_
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and
            (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            (Resolve-Path -LiteralPath $candidate).Path
        }
    } | Select-Object -Last 1
    if ([string]::IsNullOrWhiteSpace($toolExecutable)) {
        throw "vcpkg resolved $ToolName but did not report its executable path."
    }

    return (Split-Path -Parent $toolExecutable)
}

function Test-Rc1107Failure {
    $buildtrees = Join-Path $VcpkgRoot "buildtrees"
    if (-not (Test-Path -LiteralPath $buildtrees)) {
        return $false
    }

    $logs = Get-ChildItem -LiteralPath $buildtrees -Recurse -File -Filter "*-out.log" -ErrorAction SilentlyContinue |
        Sort-Object -Property LastWriteTimeUtc -Descending |
        Select-Object -First 12
    foreach ($log in $logs) {
        if (Select-String -LiteralPath $log.FullName -Pattern "fatal error RC1107" -Quiet) {
            return $true
        }
    }

    return $false
}

function Test-VcpkgToolRestoreFailure {
    $buildtrees = Join-Path $VcpkgRoot "buildtrees"
    if (-not (Test-Path -LiteralPath $buildtrees)) {
        return $false
    }

    $patterns = @(
        "unable to detect the active compiler",
        "A suitable version of ninja was not found",
        "ninja.exe",
        "Error code: no such file or directory"
    )

    $logs = Get-ChildItem -LiteralPath $buildtrees -Recurse -File -Include "*.log" -ErrorAction SilentlyContinue |
        Sort-Object -Property LastWriteTimeUtc -Descending |
        Select-Object -First 20
    foreach ($log in $logs) {
        foreach ($pattern in $patterns) {
            if (Select-String -LiteralPath $log.FullName -Pattern $pattern -SimpleMatch -Quiet) {
                return $true
            }
        }
    }

    return $false
}

function Test-ManifestCurrent {
    $statusFile = Join-Path $repoRoot "vcpkg_installed\vcpkg\status"
    if (-not (Test-Path -LiteralPath $statusFile)) {
        return $false
    }

    $triplet = "x64-windows-static-md"
    $required = @($manifest.dependencies | ForEach-Object {
        if ($_ -is [string]) { $_ } else { $_.name }
    })
    if ($required.Count -eq 0) {
        return $false
    }

    # Parse the dpkg-style status file into package entries
    $statusText = [IO.File]::ReadAllText($statusFile)
    $entries = $statusText -split '(?m)^\s*$' | Where-Object { $_.Trim() -ne '' }

    $installed = @{}
    foreach ($entry in $entries) {
        $pkg = $null; $arch = $null; $st = $null
        foreach ($line in ($entry -split '\r?\n')) {
            if ($line -match '^Package:\s*(.+)$') { $pkg = $Matches[1].Trim() }
            if ($line -match '^Architecture:\s*(.+)$') { $arch = $Matches[1].Trim() }
            if ($line -match '^Status:\s*(.+)$') { $st = $Matches[1].Trim() }
        }
        if ($null -ne $pkg -and $arch -eq $triplet -and $st -eq 'install ok installed') {
            $installed[$pkg] = $true
        }
    }

    foreach ($dep in $required) {
        if (-not $installed.ContainsKey($dep)) {
            Write-Verbose "Manifest dependency not installed: $dep"
            return $false
        }
    }

    return $true
}

function Invoke-VcpkgInstall {
    param(
        [switch]$PreferVisualStudioTools,
        [int]$TimeoutSeconds = 300
    )

    $oldPath = $env:PATH
    $oldForceSystemBinaries = $env:VCPKG_FORCE_SYSTEM_BINARIES
    $oldKeepEnvVars = $env:VCPKG_KEEP_ENV_VARS
    try {
        if ($PreferVisualStudioTools) {
            $toolPaths = @()
            # The pinned CMake may be newer than both the hosted runner and
            # Visual Studio. Resolve it first so it wins PATH lookup. Resolve
            # 7-Zip explicitly as well because clean runners do not guarantee
            # that 7z.exe is available on PATH.
            $toolPaths += Get-VcpkgRequiredToolDirectory -ToolName "cmake"
            $toolPaths += Get-VcpkgRequiredToolDirectory -ToolName "7zip"

            $visualStudioPath = Get-VisualStudioInstallationPath
            if ($visualStudioPath) {
                $cmakeRoot = Join-Path $visualStudioPath "Common7\IDE\CommonExtensions\Microsoft\CMake"
                foreach ($relativePath in @("CMake\bin\cmake.exe", "Ninja\ninja.exe")) {
                    $toolExe = Join-Path $cmakeRoot $relativePath
                    if (Test-Path -LiteralPath $toolExe -PathType Leaf) {
                        $toolPaths += Split-Path -Parent $toolExe
                    }
                }
            }

            foreach ($commandName in @("ninja.exe", "cmake.exe", "git.exe")) {
                $commandPath = Get-CommandDirectory -CommandName $commandName
                if (-not [string]::IsNullOrWhiteSpace($commandPath)) {
                    $toolPaths += $commandPath
                }
            }

            foreach ($pattern in @(
                "ninja-*-windows",
                "powershell-core-*-windows"
            )) {
                $toolPath = Get-VcpkgToolPath -Pattern $pattern
                if (-not [string]::IsNullOrWhiteSpace($toolPath)) {
                    $toolPaths += $toolPath
                }
            }

            $toolPaths = @($toolPaths | Where-Object {
                -not [string]::IsNullOrWhiteSpace($_)
            } | Select-Object -Unique)

            if ($toolPaths.Count -gt 0) {
                $env:PATH = ($toolPaths -join [IO.Path]::PathSeparator) +
                    [IO.Path]::PathSeparator +
                    $env:PATH
            }

            $env:VCPKG_FORCE_SYSTEM_BINARIES = "1"
            $keepEnvVars = @($oldKeepEnvVars -split ';' | Where-Object {
                -not [string]::IsNullOrWhiteSpace($_)
            })
            if ($keepEnvVars -notcontains "PATH") {
                $keepEnvVars += "PATH"
            }
            $env:VCPKG_KEEP_ENV_VARS = $keepEnvVars -join ';'
            Write-Host "Using Visual Studio/system tools for MSVC resource compiler compatibility..."
        }

        $vcpkgArgs = @(
            "install",
            "--triplet", "x64-windows-static-md",
            "--x-manifest-root=$repoRoot"
        )
        Write-Host "Running: vcpkg $($vcpkgArgs -join ' ')"
        $stdoutLog = [IO.Path]::GetTempFileName()
        $stderrLog = [IO.Path]::GetTempFileName()
        try {
            $proc = Start-Process -FilePath $vcpkgExe `
                -ArgumentList $vcpkgArgs `
                -RedirectStandardOutput $stdoutLog `
                -RedirectStandardError $stderrLog `
                -NoNewWindow -PassThru
            $exited = $proc.WaitForExit($TimeoutSeconds * 1000)
            if (-not $exited) {
                Write-Warning "vcpkg install did not finish within $TimeoutSeconds seconds -- killing."
                try { $proc.Kill() } catch { }
                $null = $proc.WaitForExit(5000)
            }

            # Complete the process wait before reading ExitCode. On Windows
            # PowerShell/.NET Framework, the timed overload can report that the
            # process exited before the Process object has refreshed all exit
            # information. Microsoft recommends following a successful timed
            # wait with the parameterless overload.
            if ($exited) {
                $proc.WaitForExit()
            }
            $proc.Refresh()

            $stdout = if (Test-Path -LiteralPath $stdoutLog) {
                Get-Content -Raw -LiteralPath $stdoutLog
            }
            else { "" }
            $stderr = if (Test-Path -LiteralPath $stderrLog) {
                Get-Content -Raw -LiteralPath $stderrLog
            }
            else { "" }
            if (-not [string]::IsNullOrWhiteSpace($stdout)) {
                Write-Host $stdout.TrimEnd()
            }
            if (-not [string]::IsNullOrWhiteSpace($stderr)) {
                Write-Host $stderr.TrimEnd()
            }

            if (-not $exited) {
                return 1
            }

            $exitCode = [int]$proc.ExitCode
            $combinedOutput = $stdout + [Environment]::NewLine + $stderr
            if ($exitCode -eq 0 -and
                $combinedOutput -match '(?im)^\s*(?:error|fatal error):') {
                Write-Warning "vcpkg reported an error despite returning exit code 0."
                return 1
            }

            Write-Host "vcpkg exited with code $exitCode."
            return $exitCode
        }
        finally {
            Remove-Item -LiteralPath $stdoutLog -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $stderrLog -Force -ErrorAction SilentlyContinue
        }
    }
    finally {
        $env:PATH = $oldPath
        if ($null -eq $oldForceSystemBinaries) {
            Remove-Item Env:\VCPKG_FORCE_SYSTEM_BINARIES -ErrorAction SilentlyContinue
        }
        else {
            $env:VCPKG_FORCE_SYSTEM_BINARIES = $oldForceSystemBinaries
        }
        if ($null -eq $oldKeepEnvVars) {
            Remove-Item Env:\VCPKG_KEEP_ENV_VARS -ErrorAction SilentlyContinue
        }
        else {
            $env:VCPKG_KEEP_ENV_VARS = $oldKeepEnvVars
        }
    }
}

# Always let vcpkg resolve the manifest and registry pins. Package presence alone
# cannot establish matching versions, features, ABI or compiler identity.
# vcpkg install is itself incremental; retain -Force for caller compatibility.

$restoreExitCode = Invoke-VcpkgInstall `
    -PreferVisualStudioTools:$PreferVisualStudioTools `
    -TimeoutSeconds $RestoreTimeoutSeconds
if ($restoreExitCode -ne 0 -and -not $PreferVisualStudioTools -and
    ((Test-Rc1107Failure) -or (Test-VcpkgToolRestoreFailure))) {
    Write-Warning "vcpkg restore failed during compiler/tool detection; retrying with Visual Studio/system tools."
    $restoreExitCode = Invoke-VcpkgInstall `
        -PreferVisualStudioTools `
        -TimeoutSeconds $RestoreTimeoutSeconds
}

if ($restoreExitCode -ne 0) {
    throw "vcpkg dependency restore failed."
}

if (-not (Test-ManifestCurrent)) {
    throw "vcpkg did not install every dependency from vcpkg.json."
}

Write-Host "Dependencies restored from vcpkg.json." -ForegroundColor Green
