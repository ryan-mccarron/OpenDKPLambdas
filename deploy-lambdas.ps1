<#
.SYNOPSIS
  Builds and deploys the OpenDKP Lambdas with Amazon.Lambda.Tools (dotnet10 runtime).

.DESCRIPTION
  Each function project carries an aws-lambda-tools-defaults.json with its handler and the function
  name the API Gateway exports expect. Existing functions are updated in place; creating a function
  for the first time needs -Role.

  With -SetConnectionString the database connection string is read from the OPENDKP_DB_CONNECTION
  environment variable of this shell (so it never appears on the command line) and written to each
  function's configuration with the AWS CLI. That replaces the function's other environment variables.

.EXAMPLE
  ./deploy-lambdas.ps1 -Region us-east-2
  ./deploy-lambdas.ps1 -Only GetSummary,GetAllRaids -AwsProfile opendkp
  $env:OPENDKP_DB_CONNECTION = 'server=...;database=opendkp;user=...;password=...;ConvertZeroDateTime=true'
  ./deploy-lambdas.ps1 -SetConnectionString
#>
param(
  [string]$Region,
  [string]$AwsProfile,
  # IAM role ARN; only needed when a function does not exist yet.
  [string]$Role,
  # Project folder names to deploy (default: all).
  [string[]]$Only,
  [switch]$SetConnectionString
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet tool restore | Out-Null

$projects = Get-ChildItem -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'aws-lambda-tools-defaults.json') }
if ($Only) { $projects = $projects | Where-Object { $Only -contains $_.Name } }

$common = @()
if ($Region) { $common += @('--region', $Region) }
if ($AwsProfile) { $common += @('--profile', $AwsProfile) }

if ($SetConnectionString) {
  if (-not $env:OPENDKP_DB_CONNECTION) { throw 'Set $env:OPENDKP_DB_CONNECTION first.' }
  if (-not (Get-Command aws -ErrorAction SilentlyContinue)) { throw 'The AWS CLI is needed for -SetConnectionString.' }
  $envFile = Join-Path ([IO.Path]::GetTempPath()) "opendkp-env-$PID.json"
  @{ Variables = @{ OPENDKP_DB_CONNECTION = $env:OPENDKP_DB_CONNECTION } } | ConvertTo-Json -Compress |
    Set-Content -Path $envFile -Encoding ascii
}

try {
  foreach ($project in $projects) {
    $defaults = Get-Content (Join-Path $project.FullName 'aws-lambda-tools-defaults.json') -Raw | ConvertFrom-Json
    Write-Host "== $($project.Name) -> $($defaults.'function-name')" -ForegroundColor Cyan
    $deployArgs = @('lambda', 'deploy-function', '--project-location', $project.FullName) + $common
    if ($Role) { $deployArgs += @('--function-role', $Role) }
    dotnet @deployArgs
    if ($LASTEXITCODE -ne 0) { throw "Deploying $($project.Name) failed" }

    if ($SetConnectionString) {
      $scope = @()
      if ($Region) { $scope += @('--region', $Region) }
      if ($AwsProfile) { $scope += @('--profile', $AwsProfile) }
      # The code update must finish before the configuration can change.
      aws lambda wait function-updated --function-name $defaults.'function-name' @scope
      $awsArgs = @('lambda', 'update-function-configuration', '--function-name', $defaults.'function-name',
        '--environment', "file://$envFile", '--output', 'text', '--query', 'LastUpdateStatus') + $scope
      aws @awsArgs
      if ($LASTEXITCODE -ne 0) { throw "Setting the connection string on $($defaults.'function-name') failed" }
    }
  }
}
finally {
  if ($envFile -and (Test-Path $envFile)) { Remove-Item $envFile }
}
