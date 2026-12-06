#Requires -Version 7
<#
.SYNOPSIS
Releases MidiBard. Channels are in release.json; the work is done by DalamudPlugins/scripts/Release-Plugin.ps1.

.EXAMPLE
./release.ps1
Tags the next version and pushes the tag; GitHub Actions builds, creates the release and updates pluginmaster.json.

.EXAMPLE
./release.ps1 -Channel Alpha -Changelog "Fix the ensemble start"
The changelog becomes the tag message, the release notes and the plugin installer changelog.

.EXAMPLE
./release.ps1 -Local
Fallback when GitHub Actions is unavailable: builds here and publishes the release and pluginmaster.json from this machine
(needs GITHUB_TOKEN or a logged-in gh).

.EXAMPLE
./release.ps1 -Local -DryRun
Builds and shows what would be published, without tagging or pushing anything.
#>
param(
    [ValidateSet('Beta', 'Alpha')]
    [string]$Channel = 'Beta',
    [string]$Version = '',
    [string]$Changelog = '',
    [switch]$Local,
    [switch]$DryRun,
    [string]$PluginsRepo = (Join-Path $PSScriptRoot '..' 'DalamudPlugins')
)

$ErrorActionPreference = 'Stop'

$script = Join-Path $PluginsRepo 'scripts' 'Release-Plugin.ps1'
if (-not (Test-Path $script)) {
    throw "DalamudPlugins checkout not found at $PluginsRepo (pass -PluginsRepo)."
}
& $script -RepoRoot $PSScriptRoot -Channel $Channel -Version $Version -Changelog $Changelog -Local:$Local -DryRun:$DryRun
