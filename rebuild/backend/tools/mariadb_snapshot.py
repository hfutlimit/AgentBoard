"""Read an InnoDB consistent snapshot for the native SQLite migrator."""
from datetime import date, datetime
from decimal import Decimal
import json
import os
import sqlite3


def sqlite_name(value):
    return '"' + value.replace('"', '""') + '"'


def mysql_name(value):
    return "`" + value.replace("`", "``") + "`"


def portable(value):
    if value is None or isinstance(value, (str, bytes, int, float)):
        return value
    if isinstance(value, datetime):
        return value.isoformat(sep=" ", timespec="microseconds")
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, Decimal):
        real = float(value)
        if Decimal.from_float(real) == value:
            return real
        # Keep arbitrary-precision digits. The copier checks for lossy casts.
        return format(value, "f")
    raise ValueError(f"MariaDB value of type {type(value).__name__} needs a reviewed conversion")


def snapshot(args, path):
    try:
        import pymysql
    except ImportError as exc:
        raise ValueError("the MariaDB source adapter requires PyMySQL in the migration environment") from exc
    if not args.mariadb_host or not args.mariadb_user:
        raise ValueError("--mariadb-host and --mariadb-user are required for a MariaDB source")
    destination = sqlite3.connect(path)
    connection = None
    try:
        connection = pymysql.connect(host=args.mariadb_host, port=args.mariadb_port, user=args.mariadb_user,
                                     password=os.environ.get("AGENTBOARD_MIGRATION_PASSWORD", ""),
                                     database=args.mariadb_database, charset="utf8mb4", autocommit=False,
                                     ssl={"ca": str(args.mariadb_ca), "check_hostname": True} if args.mariadb_ca else None)
        with connection.cursor() as cursor:
            cursor.execute("SET SESSION time_zone='+00:00'")
            cursor.execute("SET SESSION TRANSACTION ISOLATION LEVEL REPEATABLE READ")
            cursor.execute("START TRANSACTION WITH CONSISTENT SNAPSHOT, READ ONLY")
            cursor.execute("""SELECT TABLE_NAME,TABLE_TYPE,ENGINE,AUTO_INCREMENT FROM information_schema.TABLES
                              WHERE TABLE_SCHEMA=%s ORDER BY TABLE_NAME""", (args.mariadb_database,))
            tables = cursor.fetchall()
            cursor.execute("SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=%s", (args.mariadb_database,))
            if cursor.fetchone():
                raise ValueError("source database has triggers that require reviewed native equivalents")
            cursor.execute("SELECT ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=%s", (args.mariadb_database,))
            if cursor.fetchone():
                raise ValueError("source database has routines that require reviewed native equivalents")
            cursor.execute("SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA=%s", (args.mariadb_database,))
            if cursor.fetchone():
                raise ValueError("source database has scheduled events that require reviewed native equivalents")
            destination.execute("""CREATE TABLE rebuild_migration_receipts(id INTEGER PRIMARY KEY, source_table TEXT,
                                   kind TEXT,details TEXT)""")
            for name, kind, engine, next_id in tables:
                if kind != "BASE TABLE" or engine != "InnoDB" or name == "rebuild_migration_receipts":
                    raise ValueError(f"{name}: only ordinary InnoDB tables have a supported consistent snapshot")
                cursor.execute(f"SHOW CREATE TABLE {mysql_name(name)}")
                source_ddl = cursor.fetchone()[1]
                cursor.execute("""SELECT COLUMN_NAME,EXTRA FROM information_schema.COLUMNS
                                  WHERE TABLE_SCHEMA=%s AND TABLE_NAME=%s ORDER BY ORDINAL_POSITION""",
                               (args.mariadb_database, name))
                columns = cursor.fetchall()
                if any("GENERATED" in extra.upper() and "DEFAULT_GENERATED" not in extra.upper() for _, extra in columns):
                    raise ValueError(f"{name}: generated columns require a reviewed native equivalent")
                definitions = [sqlite_name(field) + (" INTEGER PRIMARY KEY AUTOINCREMENT" if "auto_increment" in extra else "")
                               for field, extra in columns]
                destination.execute(f"CREATE TABLE {sqlite_name(name)}({','.join(definitions)})")
                names = ",".join(mysql_name(field) for field, _ in columns)
                insert = f"INSERT INTO {sqlite_name(name)} VALUES({','.join('?' for _ in columns)})"
                with connection.cursor(pymysql.cursors.SSCursor) as stream:
                    stream.execute(f"SELECT {names} FROM {mysql_name(name)}")
                    while rows := stream.fetchmany(256):
                        destination.executemany(insert, (tuple(portable(v) for v in row) for row in rows))
                if next_id and any("auto_increment" in extra for _, extra in columns):
                    destination.execute("DELETE FROM sqlite_sequence WHERE name=?", (name,))
                    destination.execute("INSERT INTO sqlite_sequence(name,seq) VALUES(?,?)", (name, next_id - 1))
                destination.execute("""INSERT INTO rebuild_migration_receipts(source_table,kind,details)
                                       VALUES(?,?,?)""", (name, "mariadb-schema", json.dumps({"ddl": source_ddl})))
            destination.commit()
    except pymysql.MySQLError as exc:
        # A driver error may include raw SQL or credentials. Report its code only.
        raise ValueError(f"MariaDB snapshot failed (driver code {exc.args[0] if exc.args else 'unknown'})") from None
    finally:
        if connection:
            connection.close()
        destination.close()
