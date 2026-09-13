param(
    [string]$DataDirectory = (Join-Path $PSScriptRoot "..\..\.local-data\sqlite")
)

$assemblyPath = Join-Path $PSScriptRoot "..\DatabaseSetup\bin\Debug\net10.0\DatabaseSetup.dll"
if (-not (Test-Path -LiteralPath $assemblyPath)) {
    throw "DatabaseSetup build output is missing. Run 'dotnet build MMORPG.slnx -c Debug' first."
}

dotnet $assemblyPath --provider Sqlite --initialize-development --data-directory $DataDirectory
