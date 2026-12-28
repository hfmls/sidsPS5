# Compila o sidsPS5, corre os testes e deixa o .exe em dist\.
# Uso:  powershell -ExecutionPolicy Bypass -File build.ps1 [-NoTests]
param([switch]$NoTests)
$ErrorActionPreference = 'Stop'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $comando = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $comando) { throw 'Falta o SDK do .NET: https://dotnet.microsoft.com/download' }
    $dotnet = $comando.Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$projeto = if ($NoTests) { 'src\sidsPS5.csproj' } else { 'tests\sidsPS5.Tests.csproj' }
& $dotnet build (Join-Path $PSScriptRoot $projeto) -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw 'A compilação falhou.' }

$saida = Join-Path $env:LOCALAPPDATA 'sidsPS5-build'
if (-not $NoTests) {
    & "$saida\sidsPS5.Tests\bin\Release\net48\sidsPS5.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Há testes a falhar: o .exe não foi atualizado.' }
}

# dist\userdata tem a configuração, o histórico e os downloads: nunca se mexe nela.
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item "$saida\sidsPS5\bin\Release\net48\sidsPS5.exe" $dist -Force
Write-Host "Pronto: $dist\sidsPS5.exe"
