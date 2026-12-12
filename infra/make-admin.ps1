<#
.SYNOPSIS
  Adds a registered user to the guild's DKP_ADMIN group (or removes them with -Remove).

.DESCRIPTION
  The user must have registered on the site first. Admin rights are carried in the Cognito ID token,
  so the user has to log out and back in afterwards. Once one admin exists, more can be added from
  the site (Admin > Add/Remove Admin users).

.EXAMPLE
  ./infra/make-admin.ps1 -Username raidleader
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Username,
    [string]$StackName = 'opendkp',
    [string]$Region = 'us-east-1',
    [string]$AwsProfile,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$awsArgs = @('--region', $Region)
if ($AwsProfile) { $awsArgs += @('--profile', $AwsProfile) }

$userPool = & aws cloudformation describe-stacks --stack-name $StackName @awsArgs --output text `
    --query "Stacks[0].Outputs[?OutputKey=='UserPoolId'].OutputValue"
if ($LASTEXITCODE -ne 0 -or -not $userPool) { throw "Could not read the user pool of stack '$StackName' in $Region." }

$action = 'admin-add-user-to-group'
if ($Remove) { $action = 'admin-remove-user-from-group' }
& aws cognito-idp $action --user-pool-id $userPool --username $Username --group-name DKP_ADMIN @awsArgs
if ($LASTEXITCODE -ne 0) { throw "Could not update '$Username' (has the user registered and verified their email?)." }

if ($Remove) {
    Write-Host "$Username is no longer a DKP admin."
}
else {
    Write-Host "$Username is now a DKP admin. Log out of the site and back in to pick up the new rights."
}
