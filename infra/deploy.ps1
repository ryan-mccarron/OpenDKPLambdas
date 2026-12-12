<#
.SYNOPSIS
  Builds and deploys OpenDKP for one guild: database setup, Lambdas + API + Cognito (SAM), and the site.

.DESCRIPTION
  Re-runnable. Each run:
    1. prepares the database (schema if missing, a DKP pool) with api/DbSetup
    2. stores the connection string as an SSM SecureString (never on a command line or in the stack)
    3. packages the 25 Lambdas into api/.dist (arm64, .NET 10)
    4. deploys infra/template.yaml with SAM
    5. registers the guild in the clients table (and loads sample data with -SampleData)
    6. builds the Angular client, writes its config.json from the stack outputs, uploads it and
       refreshes CloudFront

  Needs: AWS CLI v2, AWS SAM CLI, .NET 10 SDK, Node 24, and $env:OPENDKP_DB_CONNECTION set to the
  database connection string. See infra/README.md.

  Run it from a clone of OpenDKPLambdas. The site is built from the open-dkp-client repo: a clone next to
  this one (../open-dkp-client), or the client/ folder when both live in one workspace, or -ClientPath.

.EXAMPLE
  $env:OPENDKP_DB_CONNECTION = 'server=...;port=4000;user=...;password=...;database=opendkp;SslMode=VerifyFull'
  ./infra/deploy.ps1 -GuildName 'My Guild' -SampleData
#>
[CmdletBinding()]
param(
    [string]$StackName = 'opendkp',
    [string]$Region = 'us-east-1',
    [string]$AwsProfile,
    [ValidatePattern('^[^"\\]+$')]
    [string]$GuildName = 'My Guild',
    [ValidatePattern('^[A-Za-z0-9-]{1,45}$')]
    [string]$GuildClientId = 'my-guild',
    [ValidatePattern('^[a-z0-9-]{1,45}$')]
    [string]$GuildSubdomain = 'myguild',
    [string]$CustomDomain = '',
    [string]$CertificateArn = '',
    [string]$LocalDevOrigin = 'http://localhost:4200',
    [switch]$EnableBatchOps,
    # Load sample characters/raids/items into the guild (only when it has no characters yet)
    [switch]$SampleData,
    # Reuse the Lambda packages already in api/.dist
    [switch]$SkipPackage,
    # Deploy the backend only
    [switch]$SkipSite,
    # Folder of the open-dkp-client checkout (found automatically when it sits next to this repo)
    [string]$ClientPath
)

$ErrorActionPreference = 'Stop'
# This script lives in <OpenDKPLambdas>/infra
$api = Split-Path $PSScriptRoot -Parent
$client = $null
if (-not $SkipSite) {
    $candidates = if ($ClientPath) { @($ClientPath) } else {
        @((Join-Path $api '../open-dkp-client'), (Join-Path $api '../client'))
    }
    $client = $candidates | Where-Object { Test-Path (Join-Path $_ 'angular.json') } | Select-Object -First 1
    if (-not $client) {
        throw "Could not find the open-dkp-client checkout (looked in: $($candidates -join ', ')). Clone it next to this repo, pass -ClientPath, or use -SkipSite."
    }
    $client = (Resolve-Path $client).Path
}
$dist = Join-Path $api '.dist'
$parameterName = "/opendkp/$StackName/db-connection"

$awsArgs = @('--region', $Region)
if ($AwsProfile) { $awsArgs += @('--profile', $AwsProfile) }

function Write-Step([string]$Text) { Write-Host "`n==> $Text" -ForegroundColor Cyan }

function Invoke-Checked {
    param([string]$File, [string[]]$Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments[0]) failed (exit $LASTEXITCODE)" }
}

function Invoke-DbSetup([string[]]$Arguments) {
    Invoke-Checked dotnet (@('run', '--project', (Join-Path $api 'DbSetup'), '-c', 'Release', '--') + $Arguments)
}

# ------------------------------------------------------------------ checks
Write-Step 'Checking prerequisites'
foreach ($tool in 'aws', 'sam', 'dotnet', 'npm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' was not found on PATH. See infra/README.md for the tools to install."
    }
}
if ([string]::IsNullOrWhiteSpace($env:OPENDKP_DB_CONNECTION)) {
    throw 'Set $env:OPENDKP_DB_CONNECTION to the database connection string first (see infra/README.md).'
}
if ($CustomDomain -and -not $CertificateArn) {
    throw '-CustomDomain needs -CertificateArn (an ACM certificate in us-east-1 for that name).'
}
$identity = & aws sts get-caller-identity @awsArgs --output json | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'AWS credentials are not configured (run: aws configure sso, or aws configure).' }
Write-Host "AWS account $($identity.Account), region $Region, stack $StackName"

# ------------------------------------------------------------------ database
Write-Step 'Preparing the database (schema, pools)'
Invoke-DbSetup @('schema')
Invoke-DbSetup @('pools')

Write-Step "Storing the connection string in SSM ($parameterName)"
$request = New-TemporaryFile
try {
    $json = @{ Name = $parameterName; Type = 'SecureString'; Overwrite = $true; Tier = 'Standard'
               Description = 'OpenDKP database connection string'; Value = $env:OPENDKP_DB_CONNECTION } | ConvertTo-Json
    [System.IO.File]::WriteAllText($request.FullName, $json)   # UTF-8 without BOM
    Invoke-Checked aws (@('ssm', 'put-parameter', '--cli-input-json', "file://$($request.FullName)", '--output', 'text') + $awsArgs) | Out-Null
}
finally {
    Remove-Item $request.FullName -Force
}

# ------------------------------------------------------------------ lambdas
if (-not $SkipPackage) {
    Write-Step 'Packaging the Lambdas (arm64)'
    New-Item -ItemType Directory -Force $dist | Out-Null
    Push-Location $api
    try {
        Invoke-Checked dotnet @('tool', 'restore')
        $projects = Get-ChildItem $api -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'aws-lambda-tools-defaults.json') }
        foreach ($project in $projects) {
            Write-Host "  $($project.Name)"
            Invoke-Checked dotnet @('lambda', 'package', '--project-location', $project.FullName, '--configuration', 'Release',
                '--function-architecture', 'arm64', '--output-package', (Join-Path $dist "$($project.Name).zip")) | Out-Null
        }
    }
    finally {
        Pop-Location
    }
}

# ------------------------------------------------------------------ stack
Write-Step 'Deploying the stack with SAM'
function Format-Override([string]$Key, [string]$Value) { return "$Key=\`"$Value\`"" }
$overrides = @(
    (Format-Override 'DbConnectionParameter' $parameterName),
    (Format-Override 'GuildName' $GuildName),
    (Format-Override 'GuildClientId' $GuildClientId),
    (Format-Override 'GuildSubdomain' $GuildSubdomain),
    (Format-Override 'CustomDomain' $CustomDomain),
    (Format-Override 'CertificateArn' $CertificateArn),
    (Format-Override 'LocalDevOrigin' $LocalDevOrigin),
    (Format-Override 'EnableBatchOps' $(if ($EnableBatchOps) { 'true' } else { 'false' }))
) -join ' '
# Settings go in samconfig.toml (no secrets in it) so values with spaces survive, and so
# `sam deploy --config-file infra/samconfig.toml` can be re-run by hand.
$samConfig = Join-Path $PSScriptRoot 'samconfig.toml'
$profileLine = ''
if ($AwsProfile) { $profileLine = "profile = `"$AwsProfile`"" }
@"
version = 0.1
[default.deploy.parameters]
stack_name = "$StackName"
region = "$Region"
$profileLine
capabilities = "CAPABILITY_IAM"
resolve_s3 = true
confirm_changeset = false
fail_on_empty_changeset = false
parameter_overrides = "$overrides"
"@ | ForEach-Object { [System.IO.File]::WriteAllText($samConfig, $_) }

Invoke-Checked sam @('deploy', '--template-file', (Join-Path $PSScriptRoot 'template.yaml'), '--config-file', $samConfig)

$outputs = @{}
$described = & aws cloudformation describe-stacks --stack-name $StackName @awsArgs --output json | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Could not read the stack outputs.' }
foreach ($output in $described.Stacks[0].Outputs) { $outputs[$output.OutputKey] = $output.OutputValue }

# ------------------------------------------------------------------ guild
Write-Step 'Registering the guild'
Invoke-DbSetup @('guild', '--client-id', $GuildClientId, '--name', $GuildName, '--subdomain', $GuildSubdomain,
    '--user-pool', $outputs['UserPoolId'], '--web-client-id', $outputs['UserPoolClientId'], '--website', $outputs['SiteUrl'])
if ($SampleData) {
    Write-Step 'Loading sample data'
    & dotnet run --project (Join-Path $api 'DbSetup') -c Release -- sample --client-id $GuildClientId
    # Exit 3: the guild already has characters, so DbSetup left them alone (expected on a re-run)
    if ($LASTEXITCODE -eq 3) { Write-Host 'Sample data skipped: the guild already has characters.' -ForegroundColor Yellow }
    elseif ($LASTEXITCODE -ne 0) { throw "dotnet run sample failed (exit $LASTEXITCODE)" }
}

# ------------------------------------------------------------------ site
$config = [ordered]@{
    region         = $Region
    apis           = [ordered]@{}
    client         = [ordered]@{
        ClientId    = $GuildClientId
        Name        = $GuildName
        Subdomain   = $GuildSubdomain
        Identity    = ''
        UserPool    = $outputs['UserPoolId']
        WebClientId = $outputs['UserPoolClientId']
        Website     = $outputs['SiteUrl']
        Forums      = ''
    }
    localSubdomain = $null
}
foreach ($name in 'characters', 'pools', 'items', 'adjustments', 'raids', 'dkp', 'admin', 'audit') {
    $config.apis[$name] = $outputs['ApiUrl']
}
$configJson = $config | ConvertTo-Json -Depth 5
# Also kept outside the build, for `ng serve` against this stack (copy to client/public/config.json)
$outDir = Join-Path $PSScriptRoot '.out'
New-Item -ItemType Directory -Force $outDir | Out-Null
[System.IO.File]::WriteAllText((Join-Path $outDir "config.$StackName.json"), $configJson)

if (-not $SkipSite) {
    Write-Step 'Building the site'
    Push-Location $client
    try {
        if (-not (Test-Path (Join-Path $client 'node_modules'))) { Invoke-Checked npm @('ci') }
        Invoke-Checked npx @('ng', 'build', '--configuration', 'production')
    }
    finally {
        Pop-Location
    }
    $browser = Join-Path $client 'dist/opendkp-client/browser'
    [System.IO.File]::WriteAllText((Join-Path $browser 'config.json'), $configJson)

    Write-Step 'Uploading the site'
    $bucket = "s3://$($outputs['SiteBucketName'])"
    Invoke-Checked aws (@('s3', 'sync', $browser, $bucket, '--delete', '--only-show-errors',
        '--exclude', 'index.html', '--exclude', 'config.json') + $awsArgs)
    foreach ($file in 'config.json', 'index.html') {
        Invoke-Checked aws (@('s3', 'cp', (Join-Path $browser $file), "$bucket/$file", '--only-show-errors',
            '--cache-control', 'no-cache') + $awsArgs)
    }
    Invoke-Checked aws (@('cloudfront', 'create-invalidation', '--distribution-id', $outputs['DistributionId'],
        '--paths', '/*', '--output', 'text', '--query', 'Invalidation.Id') + $awsArgs) | Out-Null
}

Write-Step 'Done'
Write-Host "Site:      $($outputs['SiteUrl'])"
Write-Host "API:       $($outputs['ApiUrl'])"
Write-Host "User pool: $($outputs['UserPoolId'])"
Write-Host ''
Write-Host 'Next: open the site, Register and verify your account, then make yourself an admin:'
Write-Host "  ./infra/make-admin.ps1 -StackName $StackName -Region $Region -Username <your username>"
