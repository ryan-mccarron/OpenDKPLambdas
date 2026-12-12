# OpenDKP - AWS Lambdas

OpenDKP was developed over the course of several months as a passion project of mine. My primary goal was exposure to Amazon Web Services, as many components as I could. It started off as a simple AngularJS ap hosted in an [S3](https://aws.amazon.com/s3/) bucket, then grew to becoming a full fledged application with middle tier and backend provided by [API Gateway](https://aws.amazon.com/api-gateway/) and [Lambdas](https://aws.amazon.com/lambda/). 

I've always been a huge fan of .NET and this was also a great opportunity to work with [.NET Core](https://docs.microsoft.com/en-us/dotnet/core/) within the AWS environment.

## Disclaimer
Please do not leverage the source code you find in this repository as a standard or best practice. This was primarily a learning experience for integration into AWS and the overall design is piece meal over a long period of time. Given the opportunity to rebuild, as many engineers would say, I'd do things totally different!

Much refactoring is needed and any contributions are much appreciated

## Deploying (this fork)

The recommended way is the SAM stack in [`../infra`](../infra): one command creates the Cognito user pool, one HTTP API,
all the functions and the site, and prepares the database. The manual steps below (API Gateway imports, an identity
pool, IAM roles) describe the original multi-guild setup and are kept for reference.

## AWS Components (original manual setup)
The following AWS components are required to be setup within your AWS account in order for these Lambdas to function appropriately

* [API Gateway](https://aws.amazon.com/api-gateway/) - You'll need to setup APIs pointing to each lambda
* [RDS](https://aws.amazon.com/rds/) - I used a MySQL Micro RDS instance, the dbContext is within this source code for the structure of the DB
* [IAM](https://aws.amazon.com/iam/) - You'll need the appropriate Identity & Access Management roles setup
* [Cognito](https://aws.amazon.com/cognito/) - Cognito handles our Users & Authorization
    * Both UserPool & Federated Identity Providers will have to be setup
    * DKP_ADMIN usergroup needs to be created as part of the UserPool for Administrators
    * DKP_ADMIN must have a valid IAM role assigned to it for lambda execution


## AWS API Gateway Installation
* Visit the ReadMe file in ./apigateway-exports directory

## AWS RDS Instance Setup/Config
* Visit the README.ME file in ./database-schema directory

## Build, test and configuration (this fork)

Targets .NET 10 (Lambda runtime `dotnet10`), EF Core 10 with Oracle's `MySql.EntityFrameworkCore` provider, and MySQL 8.4.
Package versions are managed centrally in `Directory.Packages.props`.

``` bash
# from api/
dotnet build OpenDKPLambdas.sln
dotnet test --project OpenDKPShared.Test/OpenDKPShared.Test.csproj
```

The tests run the shared helpers and the main handlers against an in-memory SQLite database that emulates
MySQL's case-insensitive collation. They do not exercise MySQL itself, so check against a real MySQL 8.4 database before deploying.

Every Lambda reads its database connection from the `OPENDKP_DB_CONNECTION` environment variable (previously a placeholder string
edited into the source before publishing), or, when that is not set, from the SSM Parameter Store SecureString named by
`OPENDKP_DB_CONNECTION_PARAMETER` (what the SAM stack uses, so the secret is not in the function configuration). E.g.

```
server=<rds-endpoint>;port=3306;database=opendkp;user=<user>;password=<password>;ConvertZeroDateTime=true
```

Requests are authenticated by validating the Cognito **ID token** sent in the `cognitoinfo` header. The token is checked against
the `UserPool` and `WebClientId` of the guild row in `clients` named by the `clientid` header. Admin actions require membership
of the `DKP_ADMIN` group. (The original also required the caller's IAM role from the identity pool to match the guild's
`AssumedRole`; the validated token already binds the caller to the guild's user pool and app client, so that check was removed.)

The functions that refresh caches invoke `GetSummary`/`GetAllItems` by name, prefixed with `OPENDKP_FUNCTION_PREFIX` when set
(the SAM stack names functions `<stack>-<Name>`).

## AWS Lambda Installation/Publishing

Each function project has an `aws-lambda-tools-defaults.json`. It holds the handler, the `dotnet10` runtime, the memory and timeout,
and the function name that the API Gateway exports point at (e.g. the `AdminSettings` project deploys as `AdminSettingsLambda`).

``` powershell
# from api/ (installs Amazon.Lambda.Tools from .config/dotnet-tools.json and deploys every function)
./deploy-lambdas.ps1 -Region us-east-2
./deploy-lambdas.ps1 -Only GetSummary,GetAllRaids                          # just some
./deploy-lambdas.ps1 -Role arn:aws:iam::<account>:role/<lambda-role>       # first deployment (creates the functions)

# set the database connection on every function (needs the AWS CLI; read from this shell, not the command line)
$env:OPENDKP_DB_CONNECTION = 'server=...;database=opendkp;user=...;password=...;ConvertZeroDateTime=true'
./deploy-lambdas.ps1 -SetConnectionString
```

Or deploy one function by hand: `cd GetSummary; dotnet lambda deploy-function`.
The functions that reach RDS must run in a VPC/subnet that can reach the database (configure this once on the function).
`BatchOps` is not behind API Gateway. It runs on a schedule (an EventBridge rule).

## Usage
Each Project represents one or more lambdas that should be published

## Documentation
Documentation will be developed and provided over time.

## Contributing

If you are interested in contributing back to this project, feel free to create pull requests. They will be reviwed and merged accordingly.

## Creators

**Moncleared (aka Moncs)**

* <https://github.com/Moncleared>

## Community

Get updates on CoreUI's development and chat with the project maintainers and community members.

- Join us on [Discord](https://discord.gg/WguFyYJ).
- Check us out at [OpenDKP](http://opendkp.com/).

## Support OpenDKP Development

If you would like to show your support, you can with  [PayPal](https://www.paypal.com/cgi-bin/webscr?cmd=_s-xclick&hosted_button_id=2R3B5A3LJ5LBC&source=url), however, it is absolutely not required.
