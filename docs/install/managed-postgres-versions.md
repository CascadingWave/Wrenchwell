# Managed PostgreSQL 18.6 in Azure and AWS (E1d record)

**For:** whoever chooses where to install Wrenchwell in a cloud. **Run 18 (roadmap E1d, a HUMAN item answered from the clouds' own documentation).** Wrenchwell needs **PostgreSQL 18.6 or later** (bootstrap-verify checks it). Every fact below is **documentation read on 2026-12-08, not verified by deployment**: the project has no cloud account and did not create a server. Check again on the day you install (section 3).

## 1. Azure Database for PostgreSQL flexible server

| Fact | Source and what it says |
|---|---|
| PostgreSQL 18 current minor | learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-supported-versions (page metadata updated 2026-12-07): "The current minor release is 18.6." and "New servers are created with this minor version." |
| Regions and compute tiers for 18 | the same page states no regional or tier limit for version 18 (its regional list concerns PostgreSQL 19 preview only); one 18 limitation: "You can't configure the server to use the new Async I/O io_method = io_uring" (Wrenchwell does not use it) |
| Minor upgrades | applied by the service in its monthly maintenance (same page and the maintenance release notes) |
| Administrator | learn.microsoft.com/en-us/azure/postgresql/security/security-manage-database-users (updated 2026-07-16): "Your server admin user is a member of the azure_pg_admin role."; attributes "NOSUPERUSER, INHERIT, CREATEDB, CREATEROLE"; not part of the azuresu (super user) role. Wrenchwell's `bootstrap-managed` is built for exactly this (docs/install/database-bootstrap.md) |

**Result:** offered. **Fallback** if your region or subscription does not offer it: `postgresMode` = `vm` in deploy/azure (PostgreSQL 18.6 in a container on a private VM; docs/install/azure.md section 8).

## 2. Amazon RDS for PostgreSQL

| Fact | Source and what it says |
|---|---|
| 18.6 and 18.7 | docs.aws.amazon.com/AmazonRDS/latest/PostgreSQLReleaseNotes/postgresql-release-calendar.html (no page date shown): 18.6, community release August 13, 2026, RDS release August 25, 2026, end of standard support September 2027 (approximate: "Dates with only a month and a year are approximate"); 18.7, RDS release November 26, 2026, end of standard support March 2028 (approximate) |
| Major version 18 | the same page: RDS release 14 November 2025; end of standard support 28 February 2031; end of RDS Extended Support 28 February 2034 |
| Regions and instance classes | the calendar states none; check with `aws rds describe-db-engine-versions --engine postgres --engine-version 18.6 --region <region>` and the instance classes offered for it |
| Administrator | docs.aws.amazon.com/AmazonRDS/latest/UserGuide/Appendix.PostgreSQL.CommonDBATasks.Roles.html: the first user "is a member of the rds_superuser group"; Roles.rds_superuser page: it "specifically disallows PostgreSQL superuser permissions" and has "permissions to create roles and databases" |

**Result:** offered (18.6 and later 18.x). **Fallback** if your region does not offer it: `postgres_mode` = `ec2` in deploy/aws (PostgreSQL 18.6 in a container on a private EC2 instance; docs/install/aws.md section 8).

## 3. Check on the day you install
- Azure: the portal's "PostgreSQL version" list when creating a flexible server, or `az postgres flexible-server list-skus --location <region>` (both need your own sign-in).
- AWS: `aws rds describe-db-engine-versions --engine postgres --engine-version 18.6 --region <region>` (needs your own sign-in).
- After the install, `bootstrap-verify` prints the server version line (PASS when 18.6 or later).
