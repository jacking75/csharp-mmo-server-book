---
name: mysql-content-db
description: MySQL 게임 콘텐츠 DB 스키마/데이터 변경 워크플로우에 사용한다. 트리거 예시는 "콘텐츠 테이블 생성/변경", "마이그레이션 SQL 작성", "시드 데이터 작성", "스키마 검증", "롤백 SQL 준비", "mysql 클라이언트 실행", "game/master/log DB 변경" 등이다. DB 쓰기 작업은 반드시 이 스킬의 안전 정책과 검증 워크플로우를 따른다.
---

# MySQL Content DB

Use this skill for MySQL database work that supports online game content: schema design, table changes, seed data, content imports, validation queries, and safe CLI execution.

## Core Rule

Treat every DB write as a change-management task, not a casual query. Prefer generating reviewed SQL files first, validate them locally, then run them only against the intended environment with explicit confirmation for destructive or production-impacting operations.

## Workflow

1. Identify the target environment: local, development, staging, or production.
2. Identify every target database involved in the request before writing SQL:
   - map each table or data domain to a connection target such as `game`, `master`, `log`, or `operation`
   - confirm the physical database name for each target when the user names more than one database
   - keep SQL files separated by target database when a request touches multiple databases
3. Inspect existing project conventions before inventing new ones:
   - migration folder and naming style
   - ORM or SQL migration tool
   - table prefixes, charset, collation, engine, indexes, and naming rules
   - existing seed-data/import/export scripts
4. For schema changes, produce forward SQL and rollback SQL.
5. For data changes, make the operation idempotent when possible.
6. Validate SQL before execution with the `mysql_plan.py` script (see CLI Pattern below).
7. For reads, prefer bounded `SELECT` queries and avoid dumping large tables unless requested.
8. For writes, run against local or development first, then staging, then production only after the user confirms the exact target and SQL.

## CLI Pattern

Use `.env` or environment variables for connection settings. Prefer the skill-folder `.env` file for shared development defaults, and use project-specific `--env-file` files for real project or environment settings. Keep secrets out of source control.

**Script location:** `<game_dev_harness>/skills_claude_code/mysql-content-db/scripts/mysql_plan.py`

Resolution order:

1. explicit CLI options such as `--host` or `--database`
2. target-specific `.env` values when `--target` is supplied, such as `MYSQL_GAME_DATABASE`
3. generic `.env` values from the skill folder, or from `--env-file`, such as `MYSQL_DATABASE`
4. process environment variables, with the same target-specific then generic fallback

Create the local `.env` from the sample:

```powershell
Copy-Item <game_dev_harness>\skills_claude_code\mysql-content-db\.env.sample `
          <game_dev_harness>\skills_claude_code\mysql-content-db\.env
```

The supported keys are:

```powershell
$env:MYSQL_HOST="127.0.0.1"
$env:MYSQL_PORT="3306"
$env:MYSQL_DATABASE="game_content"
$env:MYSQL_USER="content_admin"
$env:MYSQL_PWD="..."
$env:MYSQL_BIN="C:\Program Files\MySQL\MySQL Server 8.0\bin\mysql.exe"
```

For multiple databases, define one target prefix per database. `--target game` reads `MYSQL_GAME_*`, `--target master` reads `MYSQL_MASTER_*`, and so on. Target names are normalized to uppercase with non-alphanumeric characters converted to underscores.

```powershell
$env:MYSQL_GAME_HOST="127.0.0.1"
$env:MYSQL_GAME_PORT="3306"
$env:MYSQL_GAME_DATABASE="pro_bass_ball"
$env:MYSQL_GAME_USER="content_admin"
$env:MYSQL_GAME_PWD="..."
$env:MYSQL_GAME_BIN="C:\Program Files\MySQL\MySQL Server 8.0\bin\mysql.exe"

$env:MYSQL_MASTER_HOST="127.0.0.1"
$env:MYSQL_MASTER_PORT="3306"
$env:MYSQL_MASTER_DATABASE="pro_bass_ball_master"
$env:MYSQL_MASTER_USER="content_admin"
$env:MYSQL_MASTER_PWD="..."
$env:MYSQL_MASTER_BIN="C:\Program Files\MySQL\MySQL Server 8.0\bin\mysql.exe"
```

Build or validate a command:

```powershell
python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --sql .\migrations\20260618_add_item_table.sql --print-command
```

Build or validate a command for one target database:

```powershell
python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --target game --sql .\migrations\game\20260622_create_player.sql --print-command

python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --target master --sql .\migrations\master\20260622_create_m_item.sql --print-command
```

Use a project-specific `.env` file when needed:

```powershell
python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --sql .\migrations\20260618_add_item_table.sql `
       --env-file .\.codex\mysql.env --print-command
```

Run after review:

```powershell
python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --sql .\migrations\20260618_add_item_table.sql --execute
```

For a request that touches more than one database, create a JSON plan and execute it after review:

```json
{
  "steps": [
    { "target": "game",   "sql": "game/20260622_create_player.sql" },
    { "target": "master", "sql": "master/20260622_create_m_item.sql" }
  ]
}
```

```powershell
python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --plan .\migrations\20260622_multi_db_plan.json --print-command

python <game_dev_harness>\skills_claude_code\mysql-content-db\scripts\mysql_plan.py `
       --plan .\migrations\20260622_multi_db_plan.json --execute
```

Use `--allow-dangerous` only when the user explicitly approved the risky statement and rollback/recovery is clear.

## SQL Guidelines

- Use `CREATE TABLE IF NOT EXISTS` for new content tables when compatible with the migration strategy.
- Include primary keys, stable unique keys, and indexes matching the expected lookup paths.
- Prefer `utf8mb4` and project-standard collation.
- Include `created_at` and `updated_at` only when the project already uses them for content tables.
- Avoid `SELECT *` in generated operational queries.
- Avoid irreversible writes without a rollback plan.
- Keep production data changes small, auditable, and scoped by explicit keys.

## Safety Policy

### Environment Rules

- Local/development: allow schema and data changes after SQL review.
- Staging: require user confirmation for writes, destructive statements, or migrations that may lock large tables.
- Production: require explicit user confirmation naming the production target, SQL file, and intended action.

### Dangerous Statements

Treat these as dangerous and apply the Required Before Dangerous Execution checklist:

- `DROP`
- `TRUNCATE`
- `DELETE` without `WHERE`
- `UPDATE` without `WHERE`
- `ALTER TABLE`
- `RENAME TABLE`
- `CREATE INDEX` or `DROP INDEX` on large tables
- bulk `INSERT`, `LOAD DATA`, or import jobs
- changes to auth, billing, inventory, economy, or entitlement tables

### Required Before Dangerous Execution

1. Confirm the target host, database, and environment.
2. Show the SQL file path and summarize statements.
3. Ensure a backup, rollback SQL, or recovery path exists.
4. Prefer a transaction when MySQL and the statement type support it.
5. Execute first on local/development when feasible.

### Data-Change Patterns

- Prefer idempotent upserts with stable natural keys.
- Scope updates and deletes by primary key, unique key, or content identifier.
- Preview affected rows with a matching `SELECT COUNT(*)` before writes.
- For economy or item data, include verification queries that compare before/after state.

### Secret Handling

- Never write passwords, tokens, or connection strings into generated SQL files.
- Prefer `.env`, environment variables, or project secret managers.
- Do not commit a real `.env` file that contains credentials.
- Avoid printing `MYSQL_PWD` or full DSNs in final answers.

## Output Expectations

When responding after DB work, include:

- target environment and every target/database touched
- files created or changed
- SQL statements prepared or executed
- validation performed
- rollback location or explanation
- any operations intentionally left for manual approval
