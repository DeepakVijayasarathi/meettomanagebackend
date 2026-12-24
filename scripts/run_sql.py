#!/usr/bin/env python3
"""Run a migration .sql file (from excel_to_sql.py) on ONE academy database.

    python run_sql.py --list                         show each academy and its database name
    python run_sql.py "file.sql" --db mt_xxx         test run: executes everything, then undoes it
    python run_sql.py "file.sql" --db mt_xxx --commit   save the changes

Connection: --host/--port/--user, or the PGHOST / PGPORT / PGUSER environment variables.
The password is read from PGPASSWORD, otherwise you are asked for it.

Needs:  pip install "psycopg[binary]"
"""
import argparse
import getpass
import os
import re
import sys

import psycopg

TABLES = ["departments", "course_categories", "courses", "users", "teacher_profiles", "parent_profiles",
          "children", "batches", "batch_enrollments", "class_sessions", "invoices", "payment_transactions"]


def load(path):
    """The file without psql's own commands and its BEGIN/COMMIT: this script owns the transaction."""
    with open(path, encoding="utf-8-sig") as handle:
        lines = handle.read().splitlines()
    skip = re.compile(r"^(\\.*|BEGIN;|COMMIT;)\s*$", re.IGNORECASE)
    return "\n".join(line for line in lines if not skip.match(line))


def counts(cursor):
    result = {}
    for table in TABLES:
        cursor.execute(f"SELECT count(*) FROM {table}")
        result[table] = cursor.fetchone()[0]
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("file", nargs="?", help="the .sql file")
    parser.add_argument("--db", help="the academy's database name")
    parser.add_argument("--host", default=os.getenv("PGHOST", "localhost"))
    parser.add_argument("--port", default=os.getenv("PGPORT", "5432"))
    parser.add_argument("--user", default=os.getenv("PGUSER", "postgres"))
    parser.add_argument("--master-db", default="meettomanage_master")
    parser.add_argument("--list", action="store_true", help="list academies and their databases")
    parser.add_argument("--commit", action="store_true", help="save the changes (default: test only)")
    args = parser.parse_args()
    if not args.list and not (args.file and args.db):
        parser.error("give the .sql file and --db, or use --list")

    password = os.getenv("PGPASSWORD") or getpass.getpass(f"Password for {args.user}@{args.host}: ")
    connect = dict(host=args.host, port=args.port, user=args.user, password=password, connect_timeout=15)

    if args.list:
        with psycopg.connect(dbname=args.master_db, **connect) as connection:
            for code, name, database in connection.execute('SELECT "Code", "Name", "DatabaseName" FROM tenants ORDER BY "Code"'):
                print(f"{code:20} {name:30} {database}")
        return 0

    script = load(args.file)
    connection = psycopg.connect(dbname=args.db, **connect)
    try:
        with connection.cursor() as cursor:
            before = counts(cursor)
            cursor.execute(script)
            after = counts(cursor)
        print(f"\nDatabase {args.db} on {args.host}:{args.port}")
        print(f"{'table':24}{'before':>8}{'after':>8}{'added':>8}")
        for table in TABLES:
            print(f"{table:24}{before[table]:>8}{after[table]:>8}{after[table] - before[table]:>8}")
        if args.commit:
            connection.commit()
            print("\nSaved.")
        else:
            connection.rollback()
            print("\nTest run only: nothing was saved. Add --commit to save.")
        return 0
    except psycopg.Error as error:
        connection.rollback()
        print(f"\nFailed, nothing was saved:\n{error}", file=sys.stderr)
        return 1
    finally:
        connection.close()


if __name__ == "__main__":
    sys.exit(main())
