param(
    [Parameter(Mandatory=$true)][string]$PayloadDirectory,
    [Parameter(Mandatory=$true)][string]$Launcher,
    [Parameter(Mandatory=$true)][string]$Output,
    [Parameter(Mandatory=$true)][string]$Inventory
)

$ErrorActionPreference = 'Stop'
$payloadRoot = (Resolve-Path -LiteralPath $PayloadDirectory).Path.TrimEnd('\', '/')
$releasePath = [IO.Path]::GetFullPath($Output)
if ($releasePath.StartsWith($payloadRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The resulting package must be outside the payload directory.'
}
$releaseDir = [IO.Path]::GetDirectoryName($releasePath)
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
$temporaryPackage = Join-Path $releaseDir ('.release-' + [Guid]::NewGuid().ToString('N') + '.tmp')
$payload = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | Sort-Object FullName)
$utf16 = [Text.Encoding]::Unicode
$records = foreach ($entry in $payload) {
    [PSCustomObject]@{
        Path = $entry.FullName.Substring($payloadRoot.Length + 1).Replace('\','/')
        Bytes = $entry.Length
        SHA256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $entry.FullName).Hash
    }
}
$records | Export-Csv -NoTypeInformation -Encoding utf8 -LiteralPath $Inventory
$packageId = (Get-FileHash -Algorithm SHA256 -LiteralPath $Inventory).Hash

try {
    $stream = [IO.File]::Open($temporaryPackage, [IO.FileMode]::CreateNew)
    try {
        $stub = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Launcher).Path)
        try { $stub.CopyTo($stream) } finally { $stub.Dispose() }
        $payloadStart = $stream.Position
        $writer = [IO.BinaryWriter]::new($stream, [Text.Encoding]::UTF8, $true)
        try {
            $writer.Write([uint32]$payload.Count)
            for ($index = 0; $index -lt $payload.Count; ++$index) {
                $file = $payload[$index]
                $name = $records[$index].Path
                $writer.Write([uint32]$name.Length)
                $writer.Write($utf16.GetBytes($name))
                $writer.Write([uint64]$file.Length)
                $inputStream = [IO.File]::OpenRead($file.FullName)
                try { $inputStream.CopyTo($stream) } finally { $inputStream.Dispose() }
            }
            $writer.Write([uint64]$payloadStart)
            $writer.Write([Text.Encoding]::ASCII.GetBytes($packageId))
            $writer.Write([Text.Encoding]::ASCII.GetBytes('SPRPKG01'))
        } finally { $writer.Dispose() }
    } finally { $stream.Dispose() }
    if ([IO.File]::Exists($releasePath)) {
        $backup = $temporaryPackage + '.backup'
        [IO.File]::Replace($temporaryPackage, $releasePath, $backup)
        [IO.File]::Delete($backup)
    }
    else { [IO.File]::Move($temporaryPackage, $releasePath) }
} finally {
    if ([IO.File]::Exists($temporaryPackage)) { [IO.File]::Delete($temporaryPackage) }
}
