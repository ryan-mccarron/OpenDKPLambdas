# Deploying OpenDKP (one guild)

`template.yaml` is an AWS SAM stack holding everything the site needs except the database. `deploy.ps1` builds
and deploys it, prepares the database, and uploads the site. Re-run `deploy.ps1` after every change.

| Piece | Service | Expected cost at guild traffic |
|---|---|---|
| Sign-in, `DKP_ADMIN` group | Cognito user pool (Lite tier) | free up to 10,000 monthly users |
| API | one API Gateway **HTTP API**, JWT authorizer on writes, throttled to 25 req/s | ≈ $0 (≈ $1 per million calls) |
| 25 functions | Lambda, .NET 10 on arm64, 512 MB | free tier (1M requests, 400k GB-s per month) |
| Site | private S3 bucket behind CloudFront (HTTPS, security headers) | cents |
| DB connection string | SSM Parameter Store SecureString | free |
| Logs | CloudWatch Logs, one group, 30-day retention | free tier (5 GB) |
| Database | **TiDB Cloud Starter** (MySQL-compatible, outside AWS billing) | free tier |

## 1. One-time setup

### Tools (Windows)

```powershell
winget install Amazon.AWSCLI
winget install Amazon.SAM-CLI
winget install Microsoft.DotNet.SDK.10
winget install OpenJS.NodeJS.LTS
```

### AWS account

1. Create an AWS account, turn on MFA for the root user, and don't use root day to day.
2. Create a deploy identity: IAM Identity Center (`aws configure sso`) or an IAM user with access keys
   (`aws configure`). It needs to create CloudFormation stacks, IAM roles, Lambda, API Gateway, Cognito, S3,
   CloudFront, SSM parameters and CloudWatch log groups. `AdministratorAccess` is the simple option for a personal account.
3. **Set a budget alert** (Billing > Budgets > "Zero spend" or a $5 monthly budget) so any unexpected charge emails you.

Ideally put the stack in the same region as the database. TiDB Cloud Starter runs on AWS only in some regions
(for example `us-east-1`, `us-west-2`, `eu-central-1`, `ap-southeast-1`). If your account must use another region
(an organization policy may allow only one), use the nearest Starter region for the database: a stack in `us-east-2`
with the database in `us-east-1` adds roughly 10-15 ms per query, which a DKP site won't notice.

### Database: TiDB Cloud Starter

1. Sign up at tidbcloud.com and create a **Starter** cluster on AWS in the stack's region, or the nearest one that offers Starter.
2. Open the cluster's SQL editor and create the database and an application user. User names on Starter carry
   the cluster's prefix (shown on the Connect page, e.g. `4xY9abc`):

   ```sql
   CREATE DATABASE opendkp;
   CREATE USER '<prefix>.opendkp'@'%' IDENTIFIED BY '<a long random password>';
   GRANT ALL PRIVILEGES ON opendkp.* TO '<prefix>.opendkp'@'%';
   ```

3. From the Connect page, note the host (`gateway01.<region>.prod.aws.tidbcloud.com`) and port (`4000`).
   The connection string for the Lambdas (Oracle MySQL connector syntax; TLS is required):

   ```
   server=<host>;port=4000;database=opendkp;user=<prefix>.opendkp;password=<password>;SslMode=VerifyFull;ConvertZeroDateTime=true
   ```

   `SslMode=VerifyFull` encrypts and checks TiDB's certificate against the system's trusted roots. If the first
   deploy fails with a certificate error (Oracle's connector can need the CA file named with `SslCa=...`), use
   `SslMode=Required` (still encrypted, without the certificate check) until the CA file is bundled with the Lambdas.

Real MySQL 8.4 (RDS or elsewhere) works with the same template: just use its connection string.

## 2. Deploy

Run these from a clone of OpenDKPLambdas, with [open-dkp-client](https://github.com/ryan-mccarron/open-dkp-client)
cloned next to it (`../open-dkp-client`) so the script can build the site; or pass `-ClientPath`, or use `-SkipSite`.

Keep the connection string in your shell session only; don't save it in a file in the repo.

```powershell
$env:OPENDKP_DB_CONNECTION = 'server=...;port=4000;database=opendkp;user=...;password=...;SslMode=VerifyFull;ConvertZeroDateTime=true'

# first deploy, with sample characters/raids/items to try things out
./infra/deploy.ps1 -Region us-east-1 -GuildName 'My Guild' -GuildClientId my-guild -SampleData

# later deploys (same parameters, without -SampleData)
./infra/deploy.ps1 -Region us-east-1 -GuildName 'My Guild' -GuildClientId my-guild
```

Useful switches: `-AwsProfile <name>`, `-StackName <name>` (a second stack such as `opendkp-dev` gets its own
users, API and site), `-SkipPackage` (reuse `.dist`), `-SkipSite`, `-EnableBatchOps`.

What a run does: creates the schema if the database is empty and makes sure a DKP pool exists (`DbSetup`);
stores the connection string as the SecureString `/opendkp/<stack>/db-connection`; packages every Lambda into
`.dist`; runs `sam deploy` (settings are written to `infra/samconfig.toml`, no secrets); registers the guild
in the `clients` table with the new user pool; builds the client, writes its `config.json` from the stack
outputs and uploads it; and invalidates CloudFront. It prints the site URL at the end.

## 3. Make yourself an admin

1. Open the site URL, **Register**, and enter the code emailed to you.
2. Add your user to `DKP_ADMIN`:

   ```powershell
   ./infra/make-admin.ps1 -Region us-east-1 -Username <your username>
   ```

3. Log out and back in (the admin group is read from your sign-in token). The Admin menu appears.
   Further admins can be added from **Admin > Add/Remove Admin users** on the site.

## Custom domain (later)

1. In ACM **us-east-1** (CloudFront only uses certificates there), request a certificate for e.g.
   `dkp.example.com` and add the DNS validation record at your DNS provider.
2. `./infra/deploy.ps1 ... -CustomDomain dkp.example.com -CertificateArn <arn>`
3. Add a CNAME `dkp.example.com` → the `CloudFrontDomain` stack output.

## Local development against a stack

`deploy.ps1` writes `infra/.out/config.<stack>.json`. Copy it to the client repo's `public/config.json` (don't commit it),
run `npm start` there, and open http://localhost:4200. The stack allows that origin by default
(`-LocalDevOrigin ''` turns it off).

## Security notes

* Writes and admin calls need a Cognito ID token: API Gateway's JWT authorizer checks it first, then the
  Lambda validates it again (signature, issuer, audience, `DKP_ADMIN` group).
* The DB password lives only in SSM (encrypted) and the Lambdas' memory; it is not in the template, the
  stack parameters or the function configuration. The connection to TiDB is TLS with certificate checks.
* The site bucket is private (CloudFront origin access control). TLS is required everywhere.
* The user pool has deletion protection and is retained if the stack is deleted, so users aren't lost by accident.
* API throttling caps request rates so a bug or abuse can't run up costs.

## Updating and removing

* Code or template changes: re-run `deploy.ps1`.
* Rotate the DB password: change it in TiDB, set `$env:OPENDKP_DB_CONNECTION`, re-run `deploy.ps1` (new Lambda
  containers pick up the new value; to force it at once, redeploy with a code change or update any function setting).
* Remove: `sam delete --stack-name opendkp --region <region>`, then delete the retained user pool (turn off its
  deletion protection first) and the SSM parameter `/opendkp/opendkp/db-connection`.

## Verified so far / not yet

The template is checked against the code (handlers, packages, routes, path parameters, authorizers, client calls)
and the backend tests pass. It has **not** yet been deployed: the first `deploy.ps1` run is also the first test
against TiDB and real Cognito, so watch its output and the CloudWatch log group `/opendkp/<stack>`.
