<#
  Makes the Microsoft Store package (MSIX) from a finished "publish" folder. See docs/MICROSOFT-STORE.md.

    ./scripts/build-msix.ps1                 ApnaRecorder-Store-v0.7.3.msix, for Partner Center
    ./scripts/build-msix.ps1 -Test           ApnaRecorder-Store-TEST-v0.7.3.msix, can be installed on a Windows 11 PC without a certificate

  Needs the free Windows SDK (makepri.exe, makeappx.exe). Nothing is signed here: Microsoft signs Store packages.
  Identity: store/identity.json. The environment variables STORE_IDENTITY_NAME, STORE_PUBLISHER,
  STORE_PUBLISHER_NAME and STORE_DISPLAY_NAME (repository variables on GitHub) come first when they are set.
#>
param(
  [string]$Publish = "publish",
  [string]$Out = "installer/Output/store",
  [switch]$Test
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Find-SdkTool([string]$name) {
  $found = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\$name" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
  if (-not $found) { throw "$name is missing. Install the Windows SDK (free)." }
  $found.FullName
}

# ---- Version. The Store does not accept packages that start with 0, and the last number belongs to the Store.
# So the first number is one higher: 0.7.3 -> 1.7.3.0, and later 1.0.0 -> 2.0.0.0. It always keeps growing.
$version = ([xml](Get-Content src/ApnaRecorder/ApnaRecorder.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$version = "$version".Trim()
$parts = [version]$version
if ($parts.Build -lt 0) { throw "The version in ApnaRecorder.csproj needs three numbers, like 0.7.3" }
$packageVersion = "$($parts.Major + 1).$($parts.Minor).$($parts.Build).0"

# ---- Identity
$file = Get-Content store/identity.json -Raw | ConvertFrom-Json
function Pick($variable, $value) { if ($variable) { "$variable".Trim() } else { "$value".Trim() } }
$identity = @{
  IdentityName         = Pick $env:STORE_IDENTITY_NAME $file.IdentityName
  Publisher            = Pick $env:STORE_PUBLISHER $file.Publisher
  PublisherDisplayName = Pick $env:STORE_PUBLISHER_NAME $file.PublisherDisplayName
  DisplayName          = Pick $env:STORE_DISPLAY_NAME $file.DisplayName
  Version              = $packageVersion
}
if ($Test) {
  # Windows 11 installs unsigned packages only with this mark in the publisher. The own name keeps it apart from the Store version.
  $identity.IdentityName = "ApnaRecorder.StoreTest"
  $identity.Publisher += ", OID.2.25.311729368913984317654407730594956997722=1"
  $identity.DisplayName = "ApnaRecorder (Store test)"
}

# ---- Collect the files
foreach ($need in "ApnaRecorder.exe", "ffmpeg/ffmpeg.exe") {
  if (-not (Test-Path (Join-Path $Publish $need))) { throw "$Publish/$need is missing. Publish the app first." }
}
$kind = if ($Test) { "Store-TEST" } else { "Store" }
$stage = Join-Path $Out "files-$kind"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item $stage -ItemType Directory | Out-Null
if (-not (Test-Path store/Assets)) { python -m pip install --quiet pillow; python scripts/make-store-logos.py }
Copy-Item store/Assets $stage -Recurse

$manifest = Get-Content store/AppxManifest.xml -Raw
foreach ($key in $identity.Keys) {
  if (-not $identity[$key]) { throw "The Store identity has no $key" }
  $manifest = $manifest.Replace("{$key}", [System.Security.SecurityElement]::Escape($identity[$key]))
}
$manifestPath = Join-Path (Resolve-Path $stage) "AppxManifest.xml"
[System.IO.File]::WriteAllText($manifestPath, $manifest) # UTF-8 without a mark
$check = [xml](Get-Content $manifestPath -Raw)
if ($check.Package.Identity.OuterXml -match "[{}]" -or $check.Package.Properties.OuterXml -match "[{}]") { throw "A placeholder in store/AppxManifest.xml was not filled in" }

# ---- resources.pri tells Windows which logo to take for which size
$makepri = Find-SdkTool "makepri.exe"
$config = Join-Path (Resolve-Path $Out) "priconfig.xml"
& $makepri createconfig /cf $config /dq en-US /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed" }
$xml = [xml](Get-Content $config -Raw)
$split = $xml.SelectSingleNode("//packaging") # would put the large logos into files of their own, only for bundles
if ($split) { $split.ParentNode.RemoveChild($split) | Out-Null; $xml.Save($config) }
& $makepri new /pr (Resolve-Path $stage) /cf $config /mn $manifestPath /of (Join-Path (Resolve-Path $stage) "resources.pri") /o
if ($LASTEXITCODE -ne 0) { throw "makepri new failed" }

# ---- The program: exactly the files of the normal installer
Copy-Item (Join-Path $Publish "*") $stage -Recurse -Exclude "*.pdb"

# ---- Pack. makeappx also checks the manifest.
$package = Join-Path (Resolve-Path $Out) "ApnaRecorder-$kind-v$version.msix"
& (Find-SdkTool "makeappx.exe") pack /o /h SHA256 /d (Resolve-Path $stage) /p $package
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }
"{0}: {1:N1} MB, package version {2}, name in the Store: {3}" -f (Split-Path $package -Leaf), ((Get-Item $package).Length / 1MB), $packageVersion, $identity.DisplayName
