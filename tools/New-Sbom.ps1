<#
.SYNOPSIS
  Writes a CycloneDX 1.5 SBOM (JSON) of PL/Pilot, e.g. for OWASP Dependency-Track.

.DESCRIPTION
  The components are read from what the build really used: the NuGet packages resolved for the managed part
  (src\PlsqlDevAgent.Core\obj\project.assets.json, with their SHA-512 hashes and the licenses of their .nuspec files),
  the two DLLs of PL/Pilot itself (with SHA-256 hashes, if they were built) and the parts of Windows the plug-in runs on
  (.NET Framework 4.8, WebView2 runtime). build.ps1 calls it; it can also run on its own after a build.

.EXAMPLE
  .\tools\New-Sbom.ps1                                   # -> dist\PLPilot-<version>.cdx.json
  .\tools\New-Sbom.ps1 -Out C:\temp\plpilot.cdx.json
#>
param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent),
    # where the built plug-in is (dist\PlugIns): its DLLs get hashes in the SBOM
    [string]$PluginDir = "",
    [string]$Out = ""
)

$ErrorActionPreference = "Stop"
if (-not $PluginDir) { $PluginDir = Join-Path $Root "dist\PlugIns" }
$project = Join-Path $Root "src\PlsqlDevAgent.Core\PlsqlDevAgent.Core.csproj"
$assetsFile = Join-Path $Root "src\PlsqlDevAgent.Core\obj\project.assets.json"
if (-not (Test-Path $assetsFile)) { throw "$assetsFile not found: build the project first (dotnet build or build.ps1)." }

$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $Out) { $Out = Join-Path $Root "dist\PLPilot-$version.cdx.json" }

function Hex([byte[]]$bytes) { ($bytes | ForEach-Object { $_.ToString("x2") }) -join "" }
function Sha256File([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { Hex $sha.ComputeHash([IO.File]::ReadAllBytes($path)) } finally { $sha.Dispose() }
}

# Licenses the .nuspec does not state as an SPDX expression (license file): the SPDX id of that file's text
$knownLicenses = @{ "Microsoft.Web.WebView2" = "BSD-3-Clause" }

$assets = Get-Content $assetsFile -Raw -Encoding UTF8 | ConvertFrom-Json
$packagesFolder = ($assets.packageFolders.PSObject.Properties | Select-Object -First 1).Name
$target = ($assets.targets.PSObject.Properties | Where-Object { $_.Name -like "*net48*" } | Select-Object -First 1).Value

$components = New-Object System.Collections.ArrayList
$dependencies = New-Object System.Collections.ArrayList
$packageRefs = @{}

foreach ($lib in $assets.libraries.PSObject.Properties) {
    if ($lib.Value.type -ne "package") { continue }
    $id, $ver = $lib.Name -split "/", 2
    $purl = "pkg:nuget/$id@$ver"
    $packageRefs[$lib.Name] = $purl
    $component = [ordered]@{
        type = "library"; "bom-ref" = $purl; name = $id; version = $ver; scope = "required"; purl = $purl
    }
    if ($lib.Value.sha512) {
        $component.hashes = @([ordered]@{ alg = "SHA-512"; content = (Hex ([Convert]::FromBase64String($lib.Value.sha512))) })
    }
    $nuspec = Join-Path $packagesFolder (Join-Path $lib.Value.path ($id.ToLowerInvariant() + ".nuspec"))
    $license = $knownLicenses[$id]
    $references = @([ordered]@{ type = "distribution"; url = "https://www.nuget.org/packages/$id/$ver" })
    if (Test-Path $nuspec) {
        $meta = ([xml](Get-Content $nuspec -Raw -Encoding UTF8)).package.metadata
        if (-not $license -and $meta.license -and $meta.license.type -eq "expression") { $license = $meta.license.'#text' }
        if ($meta.authors) { $component.author = [string]$meta.authors }
        if ($meta.description) { $component.description = ([string]$meta.description).Trim() }
        if ($meta.projectUrl) { $references += [ordered]@{ type = "website"; url = [string]$meta.projectUrl } }
    }
    if ($license) {
        if ($license -match '\s(AND|OR|WITH)\s') { $component.licenses = @([ordered]@{ expression = $license }) }
        else { $component.licenses = @([ordered]@{ license = [ordered]@{ id = $license } }) }
    }
    $component.externalReferences = $references
    [void]$components.Add($component)
}

# dependencies between the packages (transitive ones included, as NuGet resolved them)
foreach ($lib in $target.PSObject.Properties) {
    if (-not $packageRefs.ContainsKey($lib.Name)) { continue }
    $on = @()
    if ($lib.Value.dependencies) {
        foreach ($dep in $lib.Value.dependencies.PSObject.Properties) {
            $match = $packageRefs.Keys | Where-Object { $_ -like "$($dep.Name)/*" } | Select-Object -First 1
            if ($match) { $on += $packageRefs[$match] }
        }
    }
    [void]$dependencies.Add([ordered]@{ ref = $packageRefs[$lib.Name]; dependsOn = $on })
}

# the parts of Windows the plug-in needs (not shipped with it)
$netfx = [ordered]@{
    type = "framework"; "bom-ref" = "platform:.net-framework@4.8"; name = ".NET Framework"; version = "4.8"; scope = "required"
    publisher = "Microsoft"; cpe = "cpe:2.3:a:microsoft:.net_framework:4.8:*:*:*:*:*:*:*"
    description = "Runtime of the managed part, hosted in PL/SQL Developer's process; part of Windows 10/11, not shipped with the plug-in."
}
$webview = [ordered]@{
    type = "framework"; "bom-ref" = "platform:webview2-runtime"; name = "Microsoft Edge WebView2 Runtime"; scope = "required"
    publisher = "Microsoft"
    description = "Renders the chat window; the Evergreen runtime of Windows 10/11 (updated by Windows), not shipped with the plug-in."
}
[void]$components.Add($netfx)
[void]$components.Add($webview)

# PL/Pilot's own binaries
$coreRef = "pkg:github/lucahascher/PL-Pilot@$version#PlsqlDevAgent.Core.dll"
$loaderRef = "pkg:github/lucahascher/PL-Pilot@$version#PlsqlDevAgent.dll"
$core = [ordered]@{
    type = "library"; "bom-ref" = $coreRef; name = "PlsqlDevAgent.Core"; version = $version; scope = "required"
    author = "Luca Hascher"; licenses = @([ordered]@{ license = [ordered]@{ id = "MIT" } })
    description = "Managed part of PL/Pilot (.NET Framework 4.8): agent, tools, chat window."
}
$loader = [ordered]@{
    type = "library"; "bom-ref" = $loaderRef; name = "PlsqlDevAgent (native loader)"; version = $version; scope = "required"
    author = "Luca Hascher"; licenses = @([ordered]@{ license = [ordered]@{ id = "MIT" } })
    description = "Native x64 plug-in DLL loaded by PL/SQL Developer; starts the .NET runtime. Statically linked Microsoft C runtime (/MT)."
}
$coreDll = Join-Path $PluginDir "PlsqlDevAgent\PlsqlDevAgent.Core.dll"
$loaderDll = Join-Path $PluginDir "PlsqlDevAgent.dll"
if (Test-Path $coreDll) { $core.hashes = @([ordered]@{ alg = "SHA-256"; content = (Sha256File $coreDll) }) }
if (Test-Path $loaderDll) { $loader.hashes = @([ordered]@{ alg = "SHA-256"; content = (Sha256File $loaderDll) }) }
[void]$components.Insert(0, $loader)
[void]$components.Insert(0, $core)

$mainRef = "pkg:github/lucahascher/PL-Pilot@$version"
$direct = @($assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value.dependencies.PSObject.Properties.Name }) |
    ForEach-Object { $name = $_; $packageRefs.Keys | Where-Object { $_ -like "$name/*" } | ForEach-Object { $packageRefs[$_] } }
[void]$dependencies.Insert(0, [ordered]@{ ref = $mainRef; dependsOn = @($loaderRef, $coreRef) })
[void]$dependencies.Insert(1, [ordered]@{ ref = $loaderRef; dependsOn = @($netfx."bom-ref") })
[void]$dependencies.Insert(2, [ordered]@{ ref = $coreRef; dependsOn = @($direct) + @($netfx."bom-ref", $webview."bom-ref") })
[void]$dependencies.Add([ordered]@{ ref = $netfx."bom-ref"; dependsOn = @() })
[void]$dependencies.Add([ordered]@{ ref = $webview."bom-ref"; dependsOn = @() })

$bom = [ordered]@{
    bomFormat = "CycloneDX"; specVersion = "1.5"; serialNumber = "urn:uuid:" + [guid]::NewGuid().ToString(); version = 1
    metadata = [ordered]@{
        timestamp = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
        tools = [ordered]@{ components = @([ordered]@{ type = "application"; name = "New-Sbom.ps1 (PL/Pilot)"; version = $version }) }
        component = [ordered]@{
            type = "application"; "bom-ref" = $mainRef; name = "PL/Pilot"; version = $version; purl = $mainRef
            description = "AI agent plug-in for Allround Automations PL/SQL Developer (64 bit)."
            author = "Luca Hascher"; licenses = @([ordered]@{ license = [ordered]@{ id = "MIT" } })
            externalReferences = @([ordered]@{ type = "vcs"; url = "https://github.com/lucahascher/PL-Pilot" })
        }
    }
    components = $components
    dependencies = $dependencies
}

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$json = $bom | ConvertTo-Json -Depth 12
[IO.File]::WriteAllText($Out, $json, (New-Object Text.UTF8Encoding($false)))
Write-Host "== SBOM (CycloneDX 1.5): $Out ($($components.Count) components)" -ForegroundColor Green
