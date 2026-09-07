param(
    [string]$DataDirectory = (Join-Path $PSScriptRoot "..\..\.local-data\sqlite")
)

$projectPath = Join-Path $PSScriptRoot "..\DatabaseSetup\DatabaseSetup.csproj"
dotnet run --project $projectPath -- --provider Sqlite --initialize-development --data-directory $DataDirectory
