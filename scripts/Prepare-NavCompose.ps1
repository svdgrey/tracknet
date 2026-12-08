param([string] $OutputDirectory, [switch] $PublishOnly, [string] $ReuseImagesFrom, [switch] $BuildImages)
# Compatibility shortcut; installation settings live in deployments/nav.json.
$arguments = @{ Config = "$PSScriptRoot/../deployments/nav.json"; PublishOnly = $PublishOnly }
if ($OutputDirectory) { $arguments.OutputDirectory = $OutputDirectory }
if ($ReuseImagesFrom) { $arguments.ReuseImagesFrom = $ReuseImagesFrom }
if ($BuildImages) { $arguments.BuildImages = $true }
& "$PSScriptRoot/Prepare-Compose.ps1" @arguments
