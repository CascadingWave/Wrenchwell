# Database bootstrap on managed PostgreSQL (no superuser)

**For:** whoever installs Wrenchwell on Azure Database for PostgreSQL flexible server, Amazon RDS for PostgreSQL, or any PostgreSQL where the administrator is not a superuser. **Run 18 (E1a, FX18-8 to FX18-12).** The compose installation (docs/install/README.md) keeps its superuser `bootstrap`; nothing about it changed.

## 1. What the bootstrap makes, and the security result

| Object | Made by | Attributes |
|---|---|---|
| `ww_owner` | bootstrap / bootstrap-managed | LOGIN, NOSUPERUSER, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOBYPASSRLS; owns the database and every schema object (migrate runs as ww_owner) |
| `ww_app` | same | same attributes; the API and the Worker connect as ww_app; every organization-owned table has row level security ENABLED and FORCED |
| `ww_operator` | same | same attributes; the operator console |
| `ww_reporting` | same | NOLOGIN and the same NO attributes; BI login roles are made members of it (docs/runbooks/bi-readonly.md) |

The product needs **no PostgreSQL extension** (the migrations use built-in PostgreSQL 18 functions such as `uuidv7()`; structural tests forbid `CREATE EXTENSION`). It needs **PostgreSQL 18.6 or later**.

`bootstrap-verify` proves the result on any installation and prints one PASS or FAIL line per check:
- per role: exists, login as expected, not SUPERUSER, not BYPASSRLS, not CREATEROLE, not CREATEDB, not REPLICATION, not a member of a role that is;
- per table class: every organization-owned table has row level security enabled and forced; the audit partitions too;
- the database: owned by ww_owner, PUBLIC cannot connect; the server version is 18.6 or later; every required extension is present (none).
It exits 0 when every line passes and 1 otherwise.

## 2. The steps and the privilege each needs

| Step | Command (Wrenchwell.Tools) | Connects as | Needs |
|---|---|---|---|
| 1 | `bootstrap-managed --create-database` | the managed administrator (WW_Db__AdminUser, password file WW_Db__AdminPasswordFile) | CREATEROLE and CREATEDB; connect to the `postgres` maintenance database |
| 2 | `migrate` | ww_owner | owner of the database (step 1) |
| 3 | `bootstrap-verify` | ww_owner | read access to the catalogs (any role that can connect) |
| 4 | `bootstrap-admin` (scripts/ops) | ww_app | as in the compose installation |

What `bootstrap-managed` does, in order: creates (or alters, keeping the same attributes and setting the password from the files) the four roles; grants the administrator membership in ww_owner WITH SET TRUE, INHERIT FALSE (PostgreSQL 16 and later require it to make a database owned by ww_owner); creates the database owned by ww_owner when asked; changes the owner, revokes PUBLIC, grants CONNECT to ww_app and ww_operator and sets their search paths; revokes PUBLIC from the public schema as ww_owner; then **revokes the administrator's ww_owner membership** again. It never asks for SUPERUSER, BYPASSRLS or REPLICATION (managed services refuse them, and the product does not need them). It refuses with a clear message when a role already exists that the administrator cannot alter (a role made by another administrator).

## 3. Azure and AWS differences
Everything in this section is documentation read on 2026-12-08, not verified by deployment.

| | Azure Database for PostgreSQL flexible server | Amazon RDS for PostgreSQL |
|---|---|---|
| The administrator | "Your server admin user is a member of the azure_pg_admin role" with "NOSUPERUSER, INHERIT, CREATEDB, CREATEROLE"; it is not part of the azuresu role (learn.microsoft.com/en-us/azure/postgresql/security/security-manage-database-users, updated 2026-07-16) | the first user "is a member of the rds_superuser group"; it "specifically disallows PostgreSQL superuser permissions" and has "permissions to create roles and databases" (docs.aws.amazon.com/AmazonRDS/latest/UserGuide/Appendix.PostgreSQL.CommonDBATasks.Roles.html and Roles.rds_superuser.html) |
| Extensions | allow-listed with the server parameter azure.extensions ("add them to the allow list", learn.microsoft.com/en-us/azure/postgresql/extensions/how-to-allow-extensions, updated 2026-07-13) | limited with the parameter rds.allowed_extensions ("Only these extensions can then be installed", docs.aws.amazon.com/AmazonRDS/latest/UserGuide/PostgreSQL.Concepts.General.FeatureSupport.Extensions.html); default '*' |
| What Wrenchwell needs | no extension: leave azure.extensions empty | no extension: you may set rds.allowed_extensions to an empty list |
| TLS | required by the server; the kit sets WW_Db__SslMode=VerifyFull (the platform trust store verifies the server) | rds.force_ssl=1 in the kit's parameter group; VerifyFull with WW_Db__RootCertificateFile = the region's RDS bundle (put into a secret by the install script) |
| Who runs bootstrap-managed | the tools job as the server administrator (WW_Db__AdminUser) | the tools task as the RDS master user, password from the RDS-managed secret |

## 4. What does not work without a superuser
- `recreate-database` (local development only).
- `tenant-import` (it needs session_replication_role, a superuser setting): use the PostgreSQL container fallback for an import, or import before moving to the managed service (F1972).
- The product backup's pg_dump reads every row past row level security only as a superuser or the table owner with BYPASSRLS; on a managed service use the service's own point-in-time backups as the primary database backup (docs/install/storage.md, F1966).

## 5. Settings
| Setting | Meaning |
|---|---|
| WW_Db__AdminUser, WW_Db__AdminPasswordFile | the managed administrator (empty: WW_Db__SuperUser and its file) |
| WW_Db__SslMode | Disable, Allow, Prefer, Require, VerifyCA or VerifyFull; empty = the driver default (the compose installation) |
| WW_Db__RootCertificateFile | PEM root certificate used by VerifyCA and VerifyFull |
