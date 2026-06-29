#!/usr/bin/env python3
"""Validate and optionally execute a MySQL SQL file with conservative safeguards."""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path


DANGEROUS_PATTERNS = [
    (re.compile(r"\bDROP\b", re.IGNORECASE), "DROP statement"),
    (re.compile(r"\bTRUNCATE\b", re.IGNORECASE), "TRUNCATE statement"),
    (re.compile(r"\bALTER\s+TABLE\b", re.IGNORECASE), "ALTER TABLE statement"),
    (re.compile(r"\bRENAME\s+TABLE\b", re.IGNORECASE), "RENAME TABLE statement"),
    (re.compile(r"^\s*DELETE\s+FROM\b(?![^;]*\bWHERE\b)", re.IGNORECASE | re.DOTALL), "DELETE without WHERE"),
    (re.compile(r"^\s*UPDATE\b(?![^;]*\bWHERE\b)", re.IGNORECASE | re.DOTALL), "UPDATE without WHERE"),
]


def default_env_path() -> Path:
    return Path(__file__).resolve().parents[1] / ".env"


def parse_env_file(path: Path) -> dict[str, str]:
    values: dict[str, str] = {}
    if not path.is_file():
        return values

    for line_number, raw_line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
        line = raw_line.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("export "):
            line = line[len("export ") :].strip()
        if "=" not in line:
            raise SystemExit(f"invalid .env line {line_number}: missing '='")
        key, value = line.split("=", 1)
        key = key.strip()
        value = value.strip()
        if not re.match(r"^[A-Za-z_][A-Za-z0-9_]*$", key):
            raise SystemExit(f"invalid .env line {line_number}: invalid key '{key}'")
        if len(value) >= 2 and value[0] == value[-1] and value[0] in ("'", '"'):
            value = value[1:-1]
        values[key] = value
    return values


def target_suffix(target: str | None) -> str | None:
    if not target:
        return None
    suffix = re.sub(r"[^A-Za-z0-9]+", "_", target.strip()).strip("_").upper()
    if not suffix:
        raise SystemExit("invalid --target: target name has no usable characters")
    return suffix


def target_env_key(env_key: str, target: str | None) -> str | None:
    suffix = target_suffix(target)
    if not suffix:
        return None
    if not env_key.startswith("MYSQL_"):
        raise ValueError(f"unsupported MySQL env key: {env_key}")
    return "MYSQL_" + suffix + "_" + env_key[len("MYSQL_") :]


def setting(
    args: argparse.Namespace,
    attr: str,
    env_key: str,
    dotenv: dict[str, str],
    default: str | None = None,
    target: str | None = None,
) -> str | None:
    explicit = getattr(args, attr)
    if explicit:
        return explicit
    scoped_key = target_env_key(env_key, target)
    if scoped_key and scoped_key in dotenv and dotenv[scoped_key] != "":
        return dotenv[scoped_key]
    if env_key in dotenv and dotenv[env_key] != "":
        return dotenv[env_key]
    if scoped_key:
        scoped_value = os.getenv(scoped_key)
        if scoped_value:
            return scoped_value
    return os.getenv(env_key, default)


def strip_sql_comments(sql: str) -> str:
    sql = re.sub(r"/\*.*?\*/", "", sql, flags=re.DOTALL)
    sql = re.sub(r"^\s*--.*$", "", sql, flags=re.MULTILINE)
    sql = re.sub(r"^\s*#.*$", "", sql, flags=re.MULTILINE)
    return sql


def split_statements(sql: str) -> list[str]:
    statements: list[str] = []
    current: list[str] = []
    quote: str | None = None
    escaped = False

    for char in sql:
        current.append(char)
        if escaped:
            escaped = False
            continue
        if char == "\\":
            escaped = True
            continue
        if quote:
            if char == quote:
                quote = None
            continue
        if char in ("'", '"', "`"):
            quote = char
            continue
        if char == ";":
            statement = "".join(current).strip()
            if statement:
                statements.append(statement)
            current = []

    tail = "".join(current).strip()
    if tail:
        statements.append(tail)
    return statements


def detect_dangerous(statements: list[str]) -> list[str]:
    findings: list[str] = []
    for index, statement in enumerate(statements, start=1):
        for pattern, label in DANGEROUS_PATTERNS:
            if pattern.search(statement):
                findings.append(f"statement {index}: {label}")
    return findings


def mysql_bin_setting(args: argparse.Namespace, dotenv: dict[str, str]) -> str:
    return setting(
        args,
        "mysql_bin",
        "MYSQL_BIN",
        dotenv,
        "mysql",
        target=getattr(args, "target", None),
    ) or "mysql"


def build_mysql_command(args: argparse.Namespace, require_client: bool, dotenv: dict[str, str]) -> list[str]:
    mysql_bin = mysql_bin_setting(args, dotenv)
    mysql = shutil.which(mysql_bin)
    if not mysql:
        if require_client:
            raise SystemExit(f"mysql client not found: {mysql_bin}")
        mysql = mysql_bin

    target = getattr(args, "target", None)
    host = setting(args, "host", "MYSQL_HOST", dotenv, target=target)
    port = setting(args, "port", "MYSQL_PORT", dotenv, "3306", target=target)
    database = setting(args, "database", "MYSQL_DATABASE", dotenv, target=target)
    user = setting(args, "user", "MYSQL_USER", dotenv, target=target)

    scoped_database_key = target_env_key("MYSQL_DATABASE", target)
    scoped_host_key = target_env_key("MYSQL_HOST", target)
    scoped_user_key = target_env_key("MYSQL_USER", target)

    missing = [
        name
        for name, value in {
            f"{scoped_host_key or 'MYSQL_HOST'}/--host": host,
            f"{scoped_database_key or 'MYSQL_DATABASE'}/--database": database,
            f"{scoped_user_key or 'MYSQL_USER'}/--user": user,
        }.items()
        if not value
    ]
    if missing:
        raise SystemExit("missing connection settings: " + ", ".join(missing))

    return [
        mysql,
        "--host",
        str(host),
        "--port",
        str(port),
        "--user",
        str(user),
        "--database",
        str(database),
        "--show-warnings",
        "--binary-mode",
    ]


def build_child_env(args: argparse.Namespace, dotenv: dict[str, str]) -> dict[str, str]:
    child_env = os.environ.copy()
    child_env.update(dotenv)
    password = setting(args, "password", "MYSQL_PWD", dotenv, target=getattr(args, "target", None))
    if password:
        child_env["MYSQL_PWD"] = password
    return child_env


def redact_command(command: list[str]) -> str:
    return " ".join(f'"{part}"' if " " in part else part for part in command) + " < SQL_FILE"


def validate_sql_file(sql_path: Path, allow_dangerous: bool) -> tuple[list[str], list[str]]:
    if not sql_path.is_file():
        raise SystemExit(f"SQL file does not exist: {sql_path}")

    sql = sql_path.read_text(encoding="utf-8")
    statements = split_statements(strip_sql_comments(sql))
    if not statements:
        raise SystemExit(f"SQL file has no executable statements: {sql_path}")

    findings = detect_dangerous(statements)
    print(f"SQL file: {sql_path}")
    print(f"Statements: {len(statements)}")
    if findings:
        print("Dangerous findings:")
        for finding in findings:
            print(f"- {finding}")
        if not allow_dangerous:
            print("Refusing execution. Re-run with --allow-dangerous only after explicit approval.")
            raise SystemExit(2)
    return statements, findings


def execute_sql_file(args: argparse.Namespace, dotenv: dict[str, str], sql_path: Path) -> int:
    command = build_mysql_command(args, require_client=args.execute, dotenv=dotenv)
    if getattr(args, "target", None):
        print(f"Target: {args.target}")
    mysql_bin = mysql_bin_setting(args, dotenv)
    if not shutil.which(mysql_bin) and not args.execute:
        print(f"Warning: mysql client not found in PATH: {mysql_bin}")
    if args.print_command or not args.execute:
        print("Command:")
        print(redact_command(command).replace("SQL_FILE", str(sql_path)))

    if not args.execute:
        return 0

    child_env = build_child_env(args, dotenv)
    with sql_path.open("rb") as handle:
        completed = subprocess.run(command, stdin=handle, env=child_env, check=False)
    return completed.returncode


def plan_steps(plan_path: Path) -> list[dict[str, str]]:
    if not plan_path.is_file():
        raise SystemExit(f"Plan file does not exist: {plan_path}")
    try:
        plan = json.loads(plan_path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as exc:
        raise SystemExit(f"invalid JSON plan: {exc}") from exc

    steps = plan.get("steps")
    if not isinstance(steps, list) or not steps:
        raise SystemExit("plan must contain a non-empty 'steps' array")

    normalized: list[dict[str, str]] = []
    for index, step in enumerate(steps, start=1):
        if not isinstance(step, dict):
            raise SystemExit(f"plan step {index} must be an object")
        sql = step.get("sql")
        target = step.get("target")
        if not isinstance(sql, str) or not sql.strip():
            raise SystemExit(f"plan step {index} is missing sql")
        if target is not None and (not isinstance(target, str) or not target.strip()):
            raise SystemExit(f"plan step {index} has invalid target")
        normalized.append({"sql": sql, "target": target or ""})
    return normalized


def main() -> int:
    parser = argparse.ArgumentParser(description="Validate and optionally execute a MySQL SQL file.")
    parser.add_argument("--sql", help="SQL file to validate or execute")
    parser.add_argument("--plan", help="JSON plan file with multiple target/sql steps")
    parser.add_argument("--execute", action="store_true", help="Run the SQL file with mysql")
    parser.add_argument("--print-command", action="store_true", help="Print the mysql command without executing")
    parser.add_argument("--allow-dangerous", action="store_true", help="Allow dangerous statements after explicit approval")
    parser.add_argument("--mysql-bin", help="mysql client executable name or path. Overrides MYSQL_BIN in .env")
    parser.add_argument("--env-file", help="Optional .env path. Defaults to the skill folder .env when present")
    parser.add_argument("--target", help="Connection target/profile name, e.g. game or master")
    parser.add_argument("--host")
    parser.add_argument("--port")
    parser.add_argument("--database")
    parser.add_argument("--user")
    parser.add_argument("--password", help=argparse.SUPPRESS)
    args = parser.parse_args()

    if bool(args.sql) == bool(args.plan):
        raise SystemExit("specify exactly one of --sql or --plan")
    if args.plan and any([args.host, args.port, args.database, args.user, args.password, args.target]):
        raise SystemExit("--plan cannot be combined with --target or explicit connection options")

    env_path = Path(args.env_file).resolve() if args.env_file else default_env_path()
    dotenv = parse_env_file(env_path)

    if dotenv:
        print(f"Env file: {env_path}")

    if args.plan:
        plan_path = Path(args.plan).resolve()
        print(f"Plan file: {plan_path}")
        base_dir = plan_path.parent
        for index, step in enumerate(plan_steps(plan_path), start=1):
            step_args = argparse.Namespace(**vars(args))
            step_args.target = step["target"] or None
            sql_path = (base_dir / step["sql"]).resolve()
            print(f"Step {index}:")
            validate_sql_file(sql_path, args.allow_dangerous)
            result = execute_sql_file(step_args, dotenv, sql_path)
            if result != 0:
                return result
        return 0

    sql_path = Path(args.sql).resolve()
    validate_sql_file(sql_path, args.allow_dangerous)
    return execute_sql_file(args, dotenv, sql_path)


if __name__ == "__main__":
    sys.exit(main())
