param()

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

$files = @(
    Get-Item -LiteralPath (Join-Path $repositoryRoot "README.md")
    Get-ChildItem -LiteralPath (Join-Path $repositoryRoot "docs") -Filter "*.md" -File -Recurse
    Get-ChildItem -LiteralPath $repositoryRoot -Filter "README.md" -File -Depth 1
    Get-Item -LiteralPath (Join-Path $repositoryRoot "GatewayServer\ARCHITECTURE.md")
) | Sort-Object FullName -Unique

$failures = [System.Collections.Generic.List[string]]::new()
foreach ($file in $files) {
    $lineNumber = 0
    foreach ($line in Get-Content -LiteralPath $file.FullName) {
        $lineNumber++
        foreach ($match in [regex]::Matches($line, '\[[^\]]*\]\((?<target>[^)]+)\)')) {
            $target = $match.Groups['target'].Value.Trim()
            if ($target.StartsWith('<') -and $target.Contains('>')) {
                $target = $target.Substring(1, $target.IndexOf('>') - 1)
            }
            else {
                $target = ($target -split '\s+["'']', 2)[0]
            }
            if ([string]::IsNullOrWhiteSpace($target) -or $target.StartsWith('#') -or $target -match '^(https?|mailto|app|file):' -or $target.StartsWith('/')) { continue }

            $relativePath = [Uri]::UnescapeDataString(($target -split '#', 2)[0])
            if ([string]::IsNullOrWhiteSpace($relativePath)) { continue }
            $candidate = [IO.Path]::GetFullPath((Join-Path $file.DirectoryName $relativePath))
            if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
                $shown = $file.FullName.Substring($repositoryRoot.Length + 1)
                $failures.Add("${shown}:${lineNumber} -> $target")
            }
        }
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { [Console]::Error.WriteLine("Broken document link: $_") }
    throw "$($failures.Count) broken document link(s) found."
}

Write-Host "Document links passed ($($files.Count) files)."
