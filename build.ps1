<#
.SYNOPSIS
  Builds PL/Pilot (technical name PlsqlDevAgent) into .\dist and creates .\dist\PLPilot.zip, its SHA-256
  checksum .\dist\PLPilot.zip.sha256 and the SBOM .\dist\PLPilot.cdx.json (publish all three with a release).

  Requirements (build machine only): .NET SDK 6+ and Visual Studio / Build Tools with the C++ workload.
  With -ShimFrom the C++ step is skipped and only the .NET SDK is needed: the small native loader
  (PlsqlDevAgent.dll) is taken from an earlier build or release - its C++ source rarely changes (a loader
  older than 0.12.0 shows the compass instead of the logo on the Chat button; everything else is the same).
  The work PC only needs Windows 10/11 (.NET Framework 4.8 and WebView2 are part of Windows).

.EXAMPLE
  .\build.ps1                                                   # full build (needs the C++ tools)
  .\build.ps1 -ShimFrom .\PLPilot.zip                           # reuse the loader of a release zip
  .\build.ps1 -ShimFrom "$env:LOCALAPPDATA\PlsqlDevAgent\PlugIns"  # reuse the installed loader
#>
param(
    [string]$Configuration = "Release",
    # Also copy the result into a local PL/SQL Developer PlugIns folder (for testing on this PC).
    [string]$DeployTo = "",
    # Reuse a prebuilt native loader instead of compiling it: PlsqlDevAgent.dll itself, a folder that contains it
    # (e.g. an installed PlugIns folder) or a PLPilot.zip release. Then the C++ build tools are not needed.
    [string]$ShimFrom = ""
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
$pluginDir = Join-Path $dist "PlugIns"
$managedOut = Join-Path $pluginDir "PlsqlDevAgent"
$obj = Join-Path $root "obj\shim"

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force $managedOut, $obj | Out-Null

# ---------------------------------------------------------------- 0. syntax check of the chat page script
# One syntax error (e.g. an unescaped ' in a translation) breaks the whole chat window; checked if node or bun exists.
$checker = Get-Command node, bun -ErrorAction SilentlyContinue | Select-Object -First 1
if ($checker) {
    Write-Host "== Checking the chat page script ($($checker.Name))" -ForegroundColor Cyan
    $html = [IO.File]::ReadAllText((Join-Path $root "src\PlsqlDevAgent.Core\UI\Web\index.html"), [Text.Encoding]::UTF8)
    $js = ([regex]::Matches($html, '(?s)<script[^>]*>(.*?)</script>') | ForEach-Object { $_.Groups[1].Value }) -join "`n"
    $jsFile = Join-Path $obj "page-check.js"
    [IO.File]::WriteAllText($jsFile, $js, (New-Object Text.UTF8Encoding($false)))
    $ErrorActionPreference = "Continue"
    if ($checker.Name -like "node*") { & $checker.Source --check $jsFile 2>&1 | Write-Host }
    else { & $checker.Source build $jsFile --outfile (Join-Path $obj "page-check.out.js") 2>&1 | Out-Null }
    $ok = $LASTEXITCODE -eq 0
    $ErrorActionPreference = "Stop"
    if (-not $ok) { throw "JavaScript syntax error in src\PlsqlDevAgent.Core\UI\Web\index.html (check with: $($checker.Name) $jsFile)" }
} else {
    Write-Host "== (node/bun not found: chat page script not syntax-checked)" -ForegroundColor DarkGray
}

# ---------------------------------------------------------------- 1. managed part (.NET Framework 4.8)
Write-Host "== Building managed part" -ForegroundColor Cyan
$proj = Join-Path $root "src\PlsqlDevAgent.Core\PlsqlDevAgent.Core.csproj"
dotnet build $proj -c $Configuration -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

$bin = Join-Path $root "src\PlsqlDevAgent.Core\bin\$Configuration\net48"
foreach ($f in "PlsqlDevAgent.Core.dll", "PlsqlDevAgent.Core.pdb", "Newtonsoft.Json.dll",
               "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll") {
    Copy-Item (Join-Path $bin $f) $managedOut
}
Copy-Item (Join-Path $bin "runtimes\win-x64\native\WebView2Loader.dll") $managedOut
# the logo for the Chat button in PL/SQL Developer's toolbar / ribbon (the loader uses it when it is there)
Copy-Item (Join-Path $root "src\Shim\plpilot-toolbar.svg") $managedOut

# Company rules shipped with the plug-in: every *.md file in this folder is added to the system prompt.
$rulesDir = Join-Path $managedOut "rules"
New-Item -ItemType Directory -Force $rulesDir | Out-Null
@"
Company rules for PL/Pilot
==================================

Every *.md file in this folder is added to the agent's system prompt as mandatory rules
(coding and naming conventions, forbidden patterns, deployment rules ...).

Put your team's rules here before you distribute the plug-in, or point each user to a shared
file / folder with PL/Pilot Settings -> Company Rules (e.g. a network share).
Settings -> Company Rules -> Edit... creates a file from a template you can adapt.
"@ | Set-Content (Join-Path $rulesDir "README.txt") -Encoding UTF8

# Skills shipped with the plug-in: every sub folder with a SKILL.md is a skill the agent can load.
$skillsDir = Join-Path $managedOut "skills"
New-Item -ItemType Directory -Force $skillsDir | Out-Null
@"
Skills for PL/Pilot
===================

A skill is a folder with a SKILL.md: a header with name and description, then the instructions
for one kind of task (e.g. a release script, a review checklist, the way your team writes tests).
Further files the instructions refer to (examples, references, templates) may sit next to it:

  skills\release-script\SKILL.md
  skills\release-script\example_install.sql

  ---
  name: release-script
  description: Writes the installation script for a release. Use it when the user asks for a release script.
  ---
  # Release script
  1. ...

The agent sees the names and descriptions of all skills and loads one when a request matches it;
users can also start a skill with /name. Every sub folder of this folder is loaded. Skills can also
come from a shared folder or an internal web server (PL/Pilot Settings -> Skills: a folder, or the address of
a zip file, of a skills.json index or of a single SKILL.md), the personal folder %APPDATA%\PlsqlDevAgent\skills
and .plsqlagent\skills in the project folder. Settings -> Skills -> New Skill... creates one from a template.
"@ | Set-Content (Join-Path $skillsDir "README.txt") -Encoding UTF8

# Example of a team MCP configuration: renamed to mcp.json (next to the plug-in or on a share) it is loaded.
# Single-quoted here-string: ${env:...} must stay as written.
@'
{
  "mcpServers": {
    "tickets": {
      "url": "http://tickets.example.local:8000/mcp",
      "headers": { "Authorization": "Bearer ${env:TICKETS_TOKEN}" },
      "timeout": 300,
      "tools": { "ask": "read", "delete_ticket": "off" }
    }
  }
}
'@ | Set-Content (Join-Path $managedOut "mcp.example.json") -Encoding UTF8

# ---------------------------------------------------------------- 2. native shim (x64, static CRT)
$out = Join-Path $pluginDir "PlsqlDevAgent.dll"
if ($ShimFrom) {
    Write-Host "== Reusing the native shim from $ShimFrom" -ForegroundColor Cyan
    $source = (Resolve-Path $ShimFrom -ErrorAction Stop).Path
    if ((Get-Item $source).PSIsContainer) {
        $found = @("PlsqlDevAgent.dll", "PlugIns\PlsqlDevAgent.dll") | ForEach-Object { Join-Path $source $_ } |
            Where-Object { Test-Path $_ } | Select-Object -First 1
        if (-not $found) { throw "No PlsqlDevAgent.dll in $source (expected directly in it or in PlugIns\)." }
        Copy-Item $found $out
    } elseif ($source -like "*.zip") {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($source)
        try {
            $entry = $archive.Entries | Where-Object { ($_.FullName -replace '\\', '/') -match '(^|/)PlugIns/PlsqlDevAgent\.dll$' } | Select-Object -First 1
            if (-not $entry) { throw "No PlugIns/PlsqlDevAgent.dll in $source." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $out, $true)
        } finally { $archive.Dispose() }
    } else {
        Copy-Item $source $out
    }
    # it must be the 64-bit native loader (exports IdentifyPlugIn), not e.g. the managed PlsqlDevAgent.Core.dll
    $bytes = [IO.File]::ReadAllBytes($out)
    $pe = if ($bytes.Length -gt 0x40) { [BitConverter]::ToInt32($bytes, 0x3C) } else { 0 }
    $isLoader = $bytes.Length -gt 512 -and $bytes[0] -eq 0x4D -and $bytes[1] -eq 0x5A -and $pe -gt 0 -and $pe + 6 -lt $bytes.Length -and
                [BitConverter]::ToUInt16($bytes, $pe + 4) -eq 0x8664 -and [Text.Encoding]::ASCII.GetString($bytes).Contains("IdentifyPlugIn")
    if (-not $isLoader) {
        Remove-Item $out -ErrorAction SilentlyContinue
        throw "$ShimFrom does not contain the 64-bit PL/Pilot loader (PlsqlDevAgent.dll exporting IdentifyPlugIn)."
    }
    Write-Host "   loader file version $((Get-Item $out).VersionInfo.FileVersion) - its C++ code is unchanged since 0.1; the plug-in's version is that of PlsqlDevAgent.Core.dll" -ForegroundColor DarkGray
} else {
Write-Host "== Building native shim" -ForegroundColor Cyan
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found - install Visual Studio or the Build Tools with the C++ workload, or reuse a prebuilt loader with -ShimFrom <PLPilot.zip | folder | PlsqlDevAgent.dll>." }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "No Visual Studio installation with the C++ x64 tools found. Install them, or reuse a prebuilt loader with -ShimFrom <PLPilot.zip | folder | PlsqlDevAgent.dll>." }
$vcvars = Join-Path $vs "VC\Auxiliary\Build\vcvars64.bat"

$src = Join-Path $root "src\Shim\PlsqlDevAgentShim.cpp"
$rc = Join-Path $root "src\Shim\PlsqlDevAgentShim.rc"
$res = Join-Path $obj "PlsqlDevAgentShim.res"
# Linker flags as recommended by the PL/SQL Developer plug-in documentation.
$cl = "rc /nologo /fo `"$res`" `"$rc`" && cl /nologo /O2 /MT /LD /EHsc /W3 /DUNICODE /D_UNICODE `"$src`" `"$res`" /Fo`"$obj\\`" /Fe`"$out`" " +
      "/link /DYNAMICBASE:NO /NXCOMPAT:NO /FIXED:NO /MACHINE:X64"
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
$ErrorActionPreference = "Continue"
cmd /c "`"$vcvars`" >nul 2>&1 && $cl 2>&1"
$ErrorActionPreference = "Stop"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $out)) { throw "Native shim build failed" }
Remove-Item (Join-Path $pluginDir "PlsqlDevAgent.exp"), (Join-Path $pluginDir "PlsqlDevAgent.lib") -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- 3. package
# install.ps1 contains German text: Windows PowerShell 5.1 needs a UTF-8 BOM to read it correctly
$installText = [IO.File]::ReadAllText((Join-Path $root "install.ps1"), [Text.Encoding]::UTF8)
[IO.File]::WriteAllText((Join-Path $dist "install.ps1"), $installText, (New-Object Text.UTF8Encoding($true)))
Copy-Item (Join-Path $root "README.md"), (Join-Path $root "LICENSE"), (Join-Path $root "THIRD-PARTY-NOTICES.md") $dist
# SBOM (CycloneDX) of exactly this build, e.g. for Dependency-Track: next to the zip and inside it
$sbom = Join-Path $dist "PLPilot.cdx.json"
& (Join-Path $root "tools\New-Sbom.ps1") -Root $root -PluginDir $pluginDir -Out $sbom
$zip = Join-Path $dist "PLPilot.zip"
Compress-Archive -Path (Join-Path $dist "PlugIns"), (Join-Path $dist "install.ps1"), (Join-Path $dist "README.md"), (Join-Path $dist "LICENSE"), (Join-Path $dist "THIRD-PARTY-NOTICES.md"), $sbom -DestinationPath $zip
# SHA-256 checksum for the download page / release, in the format of sha256sum ("<hash>  PLPilot.zip"), so users can
# check that the zip they got is this one: (Get-FileHash .\PLPilot.zip).Hash -eq (Get-Content .\PLPilot.zip.sha256).Split()[0]
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  PLPilot.zip`n", (New-Object Text.UTF8Encoding($false)))
Write-Host "== Done: $zip" -ForegroundColor Green
Write-Host "   SHA-256: $hash (also in $zip.sha256 - publish it next to the zip)"

if ($DeployTo) {
    Write-Host "== Deploying to $DeployTo" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force (Join-Path $DeployTo "PlsqlDevAgent") | Out-Null
    Copy-Item $out $DeployTo -Force
    Copy-Item (Join-Path $managedOut "*") (Join-Path $DeployTo "PlsqlDevAgent") -Force -Recurse
}
