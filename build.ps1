param(
    [string]$Dotnet = 'dotnet',
    [string]$Version = ([xml](Get-Content -LiteralPath "$PSScriptRoot/Directory.Build.props" -Raw)).Project.PropertyGroup.Version,
    [string]$UpdateFeed = ''
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a three-part release version.' }
if ($UpdateFeed -and (([uri]$UpdateFeed).Scheme -ne 'https' -or $UpdateFeed.Contains(';'))) { throw 'UpdateFeed must be an HTTPS manifest URL.' }
$scratch = Join-Path $PSScriptRoot ('.build/' + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $scratch 'payload'
$delivery = Join-Path $PSScriptRoot 'builds'
New-Item -ItemType Directory -Force -Path $scratch, $delivery | Out-Null
& $Dotnet publish "$PSScriptRoot/src/Relay/Relay.csproj" -c Release -r win-x64 --self-contained true "-p:Version=$Version" "-p:ReleaseFeed=$UpdateFeed" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $payload --nologo
if ($LASTEXITCODE) { throw 'Relay publish failed.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$portableName = "Relay-$Version-win-x64-portable.zip"
$setupName = "Relay-$Version-win-x64-setup.msi"
$archive = Join-Path $scratch $portableName
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $archive, [IO.Compression.CompressionLevel]::Fastest, $false)
Copy-Item -LiteralPath "$PSScriptRoot/packaging/installed.marker" -Destination $payload
$directories = @{ '.' = 'INSTALLFOLDER'; 'configs' = 'ConfigDir'; 'configs\lists' = 'ListsDir'; 'engine' = 'EngineDir'; 'licenses' = 'LicenseDir' }
$files = foreach ($file in Get-ChildItem -File -Recurse -LiteralPath $payload) {
    $relative = $file.FullName.Substring($payload.Length + 1)
    $parent = Split-Path $relative -Parent
    if (!$parent) { $parent = '.' }
    $directoryId = $directories[$parent]
    if (!$directoryId) { throw "Unexpected publish directory $parent" }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("RelayDesktop/$relative")) } finally { $sha.Dispose() }
    $componentGuid = [Guid]::new([byte[]]$digest[0..15]).ToString()
    $id = 'F' + $componentGuid.Replace('-', '')
    $preserve = if ($parent -eq 'configs') { ' Permanent="yes" NeverOverwrite="yes"' } else { '' }
    $pathXml = [Security.SecurityElement]::Escape($file.FullName)
    ('<Component Id="C{0}" Guid="{1}" Directory="{2}"{3}><File Id="{0}" Source="{4}"/><RegistryValue Root="HKCU" Key="Software\RelayDesktop\Installer" Name="{0}" Type="integer" Value="1" KeyPath="yes"/></Component>' -f $id,$componentGuid,$directoryId,$preserve,$pathXml)
}
$include = Join-Path $scratch 'Files.wxi'
Set-Content -LiteralPath $include -Encoding utf8 -Value (@('<Include xmlns="http://wixtoolset.org/schemas/v4/wxs">') + $files + '</Include>')
$msiOut = Join-Path $scratch 'msi'
# WiX cannot infer dependencies on every binary referenced by our generated include.
# A fresh intermediate directory prevents a cached cabinet from a previous build of the same version.
$wixObj = Join-Path $scratch 'wixobj/'
& $Dotnet build "$PSScriptRoot/packaging/Relay.Setup.wixproj" -c Release "-p:Version=$Version" "-p:Payload=$payload" "-p:Generated=$include" "-p:BaseIntermediateOutputPath=$wixObj" "-p:OutputPath=$msiOut" --nologo
if ($LASTEXITCODE) { throw 'Windows Installer build failed.' }
$msi = @(Get-ChildItem -LiteralPath $msiOut -Recurse -Filter '*.msi')
if ($msi.Count -ne 1) { throw 'Expected a single installer.' }
$manifest = [ordered]@{
    version = $Version
    portable = @{ file = $portableName; sha256 = (Get-FileHash -LiteralPath $archive).Hash }
    setup = @{ file = $setupName; sha256 = (Get-FileHash -LiteralPath $msi[0].FullName).Hash }
}
Copy-Item -LiteralPath $archive -Destination (Join-Path $delivery $portableName) -Force
Copy-Item -LiteralPath $msi[0].FullName -Destination (Join-Path $delivery $setupName) -Force
$manifestPath = Join-Path $delivery 'release.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 3), [Text.UTF8Encoding]::new($false))
$created = Get-Item -LiteralPath $scratch
$buildRoot = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '.build')).FullName
if ($created.Parent.FullName -eq $buildRoot -and $created.Name -match '^[a-f0-9]{32}$' -and
    -not ($created.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $created.FullName -Recurse -Force -ErrorAction Continue
}
Write-Output "Release $Version -> $delivery"
