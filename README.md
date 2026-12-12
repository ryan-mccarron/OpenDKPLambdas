# OpenDKP - AWS Lambdas (maintained fork)

The backend of [OpenDKP](https://opendkp.com/), a Dragon Kill Points tracker for EverQuest guilds, brought up to
current long-term-support platforms. This fork also fixes security and data bugs, and adds a one-command AWS deployment
for a single guild.

* Website for this backend: [ryan-mccarron/open-dkp-client](https://github.com/ryan-mccarron/open-dkp-client) (Angular 22 rewrite)
* Upstream: [Moncleared/OpenDKPLambdas](https://github.com/Moncleared/OpenDKPLambdas) (last updated 2019). This fork keeps its full history.

## What changed from upstream

### Platform upgrades

| Area | Upstream (2019) | This fork |
|---|---|---|
| Runtime | .NET Core 2.1 (`netcoreapp2.1`, out of support since August 2021) | .NET 10 (LTS), Lambda runtime `dotnet10` on arm64 |
| Data access | EF Core 2.0 with the Pomelo MySQL provider 2.0 | EF Core 10 with Oracle's `MySql.EntityFrameworkCore` 10 |
| Database | MySQL, `latin1` tables | MySQL 8.4 (LTS), `utf8mb4` / `utf8mb4_0900_ai_ci`; also runs on TiDB Cloud Starter |
| Lambda libraries | `Amazon.Lambda.Core` 1.0, Newtonsoft serializer | `Amazon.Lambda.Core` 3.4, System.Text.Json serializer |
| AWS SDK | v3 | v4 |
| Sign-in checks | Cognito token decoded but not verified | Full JWT validation with `Microsoft.IdentityModel` 8 |
| API | 8 API Gateway REST APIs, identity pool, IAM roles set up by hand | One HTTP API with a Cognito JWT authorizer, defined in a SAM template |
| Packages | Versions set in each project | Central `Directory.Packages.props` |
| Tests | None | 54 xUnit v3 tests on an in-memory SQLite database |

### Security fixes

* **Sign-in tokens are verified.** Each request's Cognito ID token is checked for its signature (against the user pool's
  published keys), issuer, audience (the guild's app client), expiry and token type. Upstream read the token without
  checking its signature. Admin writes were still protected by the identity pool's IAM role check, but anything that
  relied on the token alone, such as who made a user request, could be faked.
* **Guilds stay isolated without the IAM role check.** A verified token is tied to its guild's user pool and app
  client, so one guild's admin token is rejected by another guild's endpoints (covered by a test).
* **Audit fields can't be spoofed.** "Updated by" and "updated at" on raids and admin settings come from the verified
  token and the server clock, not from the request body.
* **User requests are private.** Only the requester or an admin can read a request.
* **No secrets in source.** The database connection string used to be edited into the code before publishing. It now
  comes from an environment variable or an SSM Parameter Store SecureString.

### Bug fixes

* Character names are unique per guild. Upstream made them unique across all guilds.
* Characters saved as inactive stay inactive.
* Characters with no raids no longer show `NaN` attendance.
* Cached summaries expire when they should.
* Saving admin settings no longer fails on a self-referencing object.
* Queries that newer EF Core versions can't evaluate on the client side are rewritten.
* Request headers are read regardless of the casing the browser uses.

### Deployment and tools

* **[`infra/`](infra/)**: an AWS SAM stack for one guild. It covers the Cognito user pool and `DKP_ADMIN` group, one
  HTTP API with CORS and throttling, the 25 functions, the website on S3 + CloudFront, and the connection string in SSM.
  `deploy.ps1` prepares the database, deploys everything and uploads the site in one run. `make-admin.ps1` grants admin
  rights. At one guild's traffic it fits in the AWS free tiers with TiDB Cloud Starter's free plan; see
  [`infra/README.md`](infra/README.md).
* **[`DbSetup/`](DbSetup/)**: a console tool that installs the schema, registers a guild, creates a DKP pool and can
  load sample data.
* **[`deploy-lambdas.ps1`](deploy-lambdas.ps1)** and per-function `aws-lambda-tools-defaults.json` files, for those who
  keep the original setup with one function deployed at a time.

### Upgrading an existing OpenDKP database

* Back up the database, then run [`database-schema/upgrade-to-mysql84.sql`](database-schema/upgrade-to-mysql84.sql).
  It converts tables to `utf8mb4`, adds `characters.main_change`, and makes character names unique per guild. It can be
  re-run safely, and it starts with checks for data that would clash after the conversion.
* Admins need only membership of the `DKP_ADMIN` user pool group. The IAM role check from the identity pool is gone.
* Use this fork's [client](https://github.com/ryan-mccarron/open-dkp-client); the original client was not tested
  against these changes.

### Not included

The auction and bidding features of the hosted opendkp.com service were never released as open source, so neither
upstream nor this fork has them.

## Deploying

The recommended way is the SAM stack in [`infra/`](infra/): one command creates the Cognito user pool, one HTTP API,
all the functions and the site, and prepares the database. The original manual setup (API Gateway imports, an
identity pool, IAM roles, one guild per row in `clients`) is described under [Original project notes](#original-project-notes).

## Build, test and configuration

Targets .NET 10 (Lambda runtime `dotnet10`), EF Core 10 with Oracle's `MySql.EntityFrameworkCore` provider, and MySQL 8.4.
Package versions are managed centrally in `Directory.Packages.props`.

``` bash
# from the repo root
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

## Deploying functions one by one (original setup)

Each function project has an `aws-lambda-tools-defaults.json`. It holds the handler, the `dotnet10` runtime, the memory and timeout,
and the function name that the API Gateway exports point at (e.g. the `AdminSettings` project deploys as `AdminSettingsLambda`).

``` powershell
# from the repo root (installs Amazon.Lambda.Tools from .config/dotnet-tools.json and deploys every function)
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

## Contributing

Issues and pull requests are welcome on this fork. The changes are offered back under the same MIT license.

## Credits

OpenDKP was created by **Moncleared (aka Moncs)**, <https://github.com/Moncleared>, and released under the MIT
license ([LICENSE](LICENSE)). This fork is maintained by [ryan-mccarron](https://github.com/ryan-mccarron).

## Original project notes

The rest of this page is the original README by Moncleared. It describes the 2019 setup; the sections above take
precedence where they differ.

OpenDKP was developed over the course of several months as a passion project of mine. My primary goal was exposure to Amazon Web Services, as many components as I could. It started off as a simple AngularJS ap hosted in an [S3](https://aws.amazon.com/s3/) bucket, then grew to becoming a full fledged application with middle tier and backend provided by [API Gateway](https://aws.amazon.com/api-gateway/) and [Lambdas](https://aws.amazon.com/lambda/). 

I've always been a huge fan of .NET and this was also a great opportunity to work with [.NET Core](https://docs.microsoft.com/en-us/dotnet/core/) within the AWS environment.

### Disclaimer

Please do not leverage the source code you find in this repository as a standard or best practice. This was primarily a learning experience for integration into AWS and the overall design is piece meal over a long period of time. Given the opportunity to rebuild, as many engineers would say, I'd do things totally different!

Much refactoring is needed and any contributions are much appreciated

### AWS Components (original manual setup)

The following AWS components are required to be setup within your AWS account in order for these Lambdas to function appropriately

* [API Gateway](https://aws.amazon.com/api-gateway/) - You'll need to setup APIs pointing to each lambda
* [RDS](https://aws.amazon.com/rds/) - I used a MySQL Micro RDS instance, the dbContext is within this source code for the structure of the DB
* [IAM](https://aws.amazon.com/iam/) - You'll need the appropriate Identity & Access Management roles setup
* [Cognito](https://aws.amazon.com/cognito/) - Cognito handles our Users & Authorization
    * Both UserPool & Federated Identity Providers will have to be setup
    * DKP_ADMIN usergroup needs to be created as part of the UserPool for Administrators
    * DKP_ADMIN must have a valid IAM role assigned to it for lambda execution

### AWS API Gateway Installation

* Visit the ReadMe file in ./apigateway-exports directory

### AWS RDS Instance Setup/Config

* Visit the README.ME file in ./database-schema directory

### Usage

Each Project represents one or more lambdas that should be published

### Community

Get updates on CoreUI's development and chat with the project maintainers and community members.

- Join us on [Discord](https://discord.gg/WguFyYJ).
- Check us out at [OpenDKP](http://opendkp.com/).

### Support OpenDKP Development

If you would like to show your support, you can with  [PayPal](https://www.paypal.com/cgi-bin/webscr?cmd=_s-xclick&hosted_button_id=2R3B5A3LJ5LBC&source=url), however, it is absolutely not required.
