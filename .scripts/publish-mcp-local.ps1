$VersionPrefix = "1.0.0"
$LocalSourceDir = $env:NUGET_LOCAL_SOURCE
$RepoDir = Split-Path -Parent $PSScriptRoot

if (-Not $LocalSourceDir) {
    throw 'NUGET_LOCAL_SOURCE is not set. Set it to your local NuGet feed directory first, for example: $env:NUGET_LOCAL_SOURCE = "$HOME/.nuget/local-packages"'
}

# An MCP client launches the installed tool rather than the package in the feed, so packing alone
# leaves it running the previous payload. Point this elsewhere when the client launches from
# somewhere other than the default tool directory.
$ToolPath = if ($env:CONTROLR_MCP_TOOL_PATH) { $env:CONTROLR_MCP_TOOL_PATH } else { Join-Path $HOME ".local/bin" }

if (-Not (Test-Path -Path $RepoDir)) {
    throw "Repository directory not found: $RepoDir"
}

$ProjectDir = Join-Path $RepoDir "ControlR.Mcp"
# PackageId follows AssemblyName, which customize.ps1 rebrands for whitelabel builds.
$PackageId = dotnet msbuild $ProjectDir -getProperty:PackageId -nologo
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($PackageId)) {
    throw "Could not evaluate PackageId from $ProjectDir."
}
$VersionPattern = "^" + [regex]::Escape($PackageId) + '\.(\d+\.\d+\.\d+)$'

$highest = $null
if (Test-Path -Path $LocalSourceDir) {
    foreach ($package in Get-ChildItem -Path $LocalSourceDir -Filter "$PackageId.*.nupkg" -File) {
        if ($package.BaseName -notmatch $VersionPattern) {
            # Skipping a file the scan cannot read would reset the version to 1.0.0 and pack a
            # package older than the feed already holds, so an unreadable name stops the run.
            throw "Unrecognized package file name '$($package.Name)' in $LocalSourceDir. Expected $PackageId.<major>.<minor>.<patch>.nupkg."
        }

        $candidate = [Version]$Matches[1]
        if ($null -eq $highest -or $candidate -gt $highest) {
            $highest = $candidate
        }
    }
}

if ($null -ne $highest) {
    $VersionPrefix = "{0}.{1}.{2}" -f $highest.Major, $highest.Minor, ($highest.Build + 1)
    Write-Host "Found $PackageId $highest in $LocalSourceDir, publishing $($VersionPrefix)"
}

dotnet pack -c Release -p:VersionPrefix=$VersionPrefix -o $LocalSourceDir $ProjectDir
$PackExitCode = $LASTEXITCODE

$ToolExitCode = $PackExitCode
if ($PackExitCode -eq 0) {
    # --source replaces the configured sources for this operation, so the pinned version can only
    # resolve from the local feed. --add-source would leave remote sources in the set.
    dotnet tool update --tool-path $ToolPath --version $VersionPrefix --source $LocalSourceDir $PackageId
    $ToolExitCode = $LASTEXITCODE

    if ($ToolExitCode -ne 0) {
        # A machine that never had the tool installed has nothing to update.
        dotnet tool install --tool-path $ToolPath --version $VersionPrefix --source $LocalSourceDir $PackageId
        $ToolExitCode = $LASTEXITCODE
    }
}

$Artifact = Get-Item -Path (Join-Path $LocalSourceDir "$PackageId.$VersionPrefix.nupkg") -ErrorAction SilentlyContinue
$PreviousVersion = if ($null -eq $highest) { "first release" } else { "was $highest" }
$Published = if ($null -eq $Artifact) { "not produced" } else { $Artifact.FullName }

Write-Host ""
Write-Host "Publish summary"
Write-Host "---------------"
Write-Host "Package    : $PackageId"
Write-Host "Version    : $VersionPrefix ($PreviousVersion)"
Write-Host "Source     : $LocalSourceDir"
Write-Host "Artifact   : $Published"
Write-Host "Tool path  : $ToolPath"
Write-Host "Pack exit  : $PackExitCode"
Write-Host "Update exit: $ToolExitCode"
Write-Host ""
Write-Host "A client already running the tool keeps the previous payload until it relaunches."

if ($PackExitCode -ne 0) {
    throw "dotnet pack failed with exit code $PackExitCode."
}

if ($ToolExitCode -ne 0) {
    throw "dotnet tool update failed with exit code $ToolExitCode."
} 