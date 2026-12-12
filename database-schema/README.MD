## OpenDKP Database Structure
Target: **MySQL 8.4 LTS** (Amazon RDS for MySQL 8.4). The scripts also run on 8.0.

| File | Use it for |
| --- | --- |
| `opendkp-db-structure.sql` | A new, empty database. It drops and recreates every table. |
| `upgrade-to-mysql84.sql` | An existing OpenDKP database that was created from the original 2019 dump. Read the pre-checks at the top before running it. |

Changes from the original schema: utf8mb4 instead of latin1; the `characters.main_change` column the API uses;
character names unique per guild instead of across all guilds; admin setting names unique per guild.

## General Steps for AWS RDS Instance Setup

* Create an RDS for MySQL 8.4 instance (db.t4g.micro is enough for a guild)
    * The settings you select are completely up to you (backup style, failover, etc)
        * These selects have an impact on the price your AWS Account will be charged, please research this ahead of time
* Ensure your Security Group and VPC allow for Inbound/Outbound connections appropriately
    * Essentially, you'll need your Lambdas to connect to the RDS instance as well as potentially MySQL Workbench for anyone who wants to look at the database directly
    * Security Groups have inbound and outbound rules, make sure both are open for the RDS port (3306 by default)
* Once the database is up and running, test a connection to it from your local computer using any of your preferred methods (ssh or MySQL Workbench etc)
    * if connection fails or is rejected, review your username/password + security group setup
* Once connection is successful:
    * `CREATE DATABASE opendkp CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;`
    * Import `opendkp-db-structure.sql`
    * Add a row to `clients` for your guild (its `userPool` and `webClientId` are the Cognito user pool and app client the API validates tokens against)
    * Set `OPENDKP_DB_CONNECTION` on the Lambdas (see the api README)

## Upgrading an existing database
1. Snapshot the RDS instance.
2. Upgrade the engine to 8.4 (RDS major version upgrade; from 5.7 go through 8.0 first).
3. Run the pre-check queries at the top of `upgrade-to-mysql84.sql` and resolve any rows they return.
4. Run `upgrade-to-mysql84.sql` against the `opendkp` database.
