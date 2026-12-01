"""Copy a read-only AgentBoard SQLite snapshot into a new native SQLite database."""
import argparse
import json
import os
from pathlib import Path
import sqlite3
import subprocess
from tempfile import TemporaryDirectory


WORKSPACE = Path(__file__).resolve().parents[3]
RECEIPT = "rebuild_migration_receipts"
METADATA = {"alembic_version", "__EFMigrationsHistory"}
# Completing a task in the original application can persist these three
# historical learning records even when the user did not enable a worker.
# Copy them as queryable tables without activating the deferred subsystem.
HISTORICAL_TABLES = {
    "episode_embedding": """CREATE TABLE episode_embedding (
        id INTEGER PRIMARY KEY, episode_id INTEGER NOT NULL UNIQUE REFERENCES tasks(id) ON DELETE CASCADE,
        project_id INTEGER NOT NULL REFERENCES projects(id) ON DELETE CASCADE, task_type TEXT NOT NULL,
        score REAL NOT NULL, outcome TEXT NOT NULL, vector TEXT NOT NULL, summary TEXT NOT NULL,
        created_at TEXT NOT NULL, updated_at TEXT NOT NULL)""",
    "project_playbook": """CREATE TABLE project_playbook (
        id INTEGER PRIMARY KEY, project_id INTEGER NOT NULL UNIQUE REFERENCES projects(id) ON DELETE CASCADE,
        version INTEGER NOT NULL, last_compressed_at TEXT, created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
        last_appended_episode_id INTEGER REFERENCES tasks(id) ON DELETE SET NULL)""",
    "project_playbook_episode": """CREATE TABLE project_playbook_episode (
        id INTEGER PRIMARY KEY, project_id INTEGER NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
        episode_id INTEGER REFERENCES tasks(id) ON DELETE SET NULL, created_at TEXT NOT NULL,
        task_type TEXT NOT NULL, outcome TEXT NOT NULL CHECK(outcome IN ('success','failure')),
        summary TEXT NOT NULL, weight REAL NOT NULL, UNIQUE(project_id,episode_id))""",
}
# Names changed by the original .NET projection. All remaining fields match by
# normalized snake/Pascal case or have to pass the explicit losslessness checks.
ALIASES = {("api_keys", "permissions"): "scopes"}
DEFAULTS = {
    ("users", "updated_at"): '"created_at"',
    ("document_revisions", "is_restore"): "0",
    ("tasks", "needs_human_confirmation"): "0",
    ("agent_runs", "is_stale"): "0",
}


def quote(name):
    return '"' + name.replace('"', '""') + '"'


def normalized(name):
    return name.replace("_", "").casefold()


def objects(db, schema):
    return {row[0]: row[1] for row in db.execute(
        f"SELECT name,sql FROM {schema}.sqlite_schema WHERE type='table' AND substr(name,1,7)!='sqlite_' ORDER BY name"
    )}


def columns(db, schema, table):
    return {r["name"]: r for r in db.execute(f"PRAGMA {schema}.table_xinfo({quote(table)})")}


def count(db, schema, table):
    return db.execute(f"SELECT count(*) FROM {schema}.{quote(table)}").fetchone()[0]


def save_receipt(db, table, kind, details):
    db.execute(f"INSERT INTO {RECEIPT}(source_table,kind,details) VALUES(?,?,?)",
               (table, kind, json.dumps(details, ensure_ascii=False)))


def migrate_table(db, table, row_count):
    source = columns(db, "previous", table)
    target = columns(db, "main", table)
    by_name = {normalized(name): name for name in target}
    expressions = {}
    omitted = []
    for field in source:
        new_name = ALIASES.get((table, field), field)
        name = by_name.get(normalized(new_name))
        if name is None:
            populated = db.execute(f"SELECT 1 FROM previous.{quote(table)} WHERE {quote(field)} IS NOT NULL LIMIT 1").fetchone()
            if populated:
                raise ValueError(f"{table}.{field} contains an unmapped value")
            omitted.append(field)
            continue
        if name in expressions:
            raise ValueError(f"{table}.{name} has ambiguous input columns")
        expressions[name] = quote(field)
    for name, column in target.items():
        if name in expressions:
            continue
        fallback = DEFAULTS.get((table, name))
        if fallback is not None and (fallback != '"created_at"' or "created_at" in source):
            expressions[name] = fallback
        elif row_count and column["notnull"] and column["dflt_value"] is None:
            raise ValueError(f"{table}.{name} requires a value unavailable in the old schema")
    if not row_count:
        save_receipt(db, table, "empty", {"nullable_source_only": omitted})
        return
    fields = ",".join(map(quote, expressions))
    values = ",".join(expressions.values())
    previous = f"SELECT {values} FROM previous.{quote(table)}"
    actual = f"SELECT {fields} FROM main.{quote(table)}"
    db.execute(f"INSERT INTO main.{quote(table)}({fields}) {previous}")
    if count(db, "main", table) != row_count:
        raise ValueError(f"{table}: target row count mismatch")
    if db.execute(f"SELECT 1 FROM ({previous} EXCEPT {actual}) LIMIT 1").fetchone():
        raise ValueError(f"{table}: target column types changed one or more stored values")
    save_receipt(db, table, "copied", {"rows": row_count, "nullable_source_only": omitted})


def import_files(db, directory):
    missing = db.execute("""SELECT a.id,a.filename,a.size FROM attachments a
        LEFT JOIN attachment_contents c ON a.id=c.AttachmentId WHERE c.AttachmentId IS NULL""")
    for row in missing:
        if directory is None:
            raise ValueError(f"attachment {row['id']} requires the original files directory (--attachments)")
        name = row["filename"]
        if Path(name).name != name or name in ("", ".", ".."):
            raise ValueError(f"attachment {row['id']} has an invalid storage filename")
        path = (directory / name).resolve(strict=True)
        if not path.is_relative_to(directory) or not path.is_file():
            raise ValueError(f"attachment {row['id']} does not resolve inside the supplied directory")
        content = path.read_bytes()
        if len(content) != row["size"]:
            raise ValueError(f"attachment {row['id']} size differs from its metadata")
        db.execute("INSERT INTO attachment_contents(AttachmentId,Bytes) VALUES(?,?)", (row["id"], content))
    bad = db.execute("""SELECT a.id FROM attachments a LEFT JOIN attachment_contents c ON a.id=c.AttachmentId
        WHERE c.AttachmentId IS NULL OR length(c.Bytes)<>a.size LIMIT 1""").fetchone()
    if bad:
        raise ValueError(f"attachment {bad[0]} has missing or incomplete contents")


def reserve(db, table, details):
    save_receipt(db, table, "source-schema", details)


def repair_document_pointers(db, source_columns):
    if {"current_revision_number", "current_revision_id"}.issubset(source_columns):
        return
    repaired = seeded = 0
    for doc in db.execute("SELECT id,title,content,author_id,created_at FROM documents"):
        head = db.execute("""SELECT id,revision_number,title,content FROM document_revisions
                             WHERE document_id=? ORDER BY revision_number DESC LIMIT 1""", (doc["id"],)).fetchone()
        if head is None:
            created = db.execute("""INSERT INTO document_revisions(document_id,revision_number,title,content,
                                  author_id,author,change_note,created_at,is_restore) VALUES(?,1,?,?,?,
                                  COALESCE((SELECT username FROM users WHERE id=?),''),'',?,0)""",
                                 (doc["id"], doc["title"], doc["content"], doc["author_id"], doc["author_id"], doc["created_at"]))
            revision_id, number = created.lastrowid, 1
            seeded += 1
        else:
            if head["content"] != doc["content"] or head["title"] != doc["title"]:
                raise ValueError(f"document {doc['id']}: current text conflicts with the last revision")
            revision_id, number = head["id"], head["revision_number"]
        db.execute("UPDATE documents SET current_revision_id=?,current_revision_number=? WHERE id=?",
                   (revision_id, number, doc["id"]))
        repaired += 1
    save_receipt(db, "documents", "derived-current-revision", {"linked": repaired, "initial_revisions_created": seeded})


def migrate(source, target, host_dll, attachments, staging_root):
    source = source.resolve(strict=True)
    target = target.absolute()
    if not source.is_file() or target.exists() or target.is_symlink():
        raise ValueError("choose an existing source file and a brand-new target filename")
    parent = target.parent.resolve(strict=True)
    if not parent.is_dir():
        raise ValueError("target parent must be a directory")
    for suffix in ("-wal", "-shm", "-journal"):
        if os.path.lexists(str(target) + suffix):
            raise ValueError("the target already has a SQLite sidecar; choose a fresh filename")
    if attachments:
        attachments = attachments.resolve(strict=True)
    staging_root.mkdir(parents=True, exist_ok=True)
    if staging_root.stat().st_dev != parent.stat().st_dev:
        raise ValueError("staging and target must share a volume for atomic publication; choose --staging-root on the target volume")
    schema = subprocess.run(["dotnet", str(host_dll.resolve(strict=True)), "--print-storage-schema"],
                            check=True, capture_output=True, text=True, encoding="utf-8").stdout
    with TemporaryDirectory(prefix="storage-", dir=staging_root) as work:
        staged = Path(work) / "verified.db"
        db = sqlite3.connect(staged, uri=True, isolation_level=None)
        db.row_factory = sqlite3.Row
        try:
            db.executescript(schema)
            db.execute("PRAGMA foreign_keys=ON")
            db.execute("PRAGMA trusted_schema=OFF")
            db.execute("ATTACH DATABASE ? AS previous", (source.as_uri() + "?mode=ro",))
            db.execute("BEGIN")
            db.execute("PRAGMA defer_foreign_keys=ON")
            src = objects(db, "previous")
            for name, create_sql in HISTORICAL_TABLES.items():
                if name in src:
                    db.execute(create_sql)
            dst = objects(db, "main")
            if not {"users", "projects", "tasks"}.issubset(src):
                raise ValueError("source is missing the AgentBoard users/projects/tasks tables")
            if db.execute("PRAGMA previous.integrity_check").fetchone()[0] != "ok":
                raise ValueError("source integrity check failed")
            db.execute(f"""CREATE TABLE {RECEIPT}(id INTEGER PRIMARY KEY,source_table TEXT NOT NULL,
                kind TEXT NOT NULL,details TEXT NOT NULL)""")
            if RECEIPT in src:
                db.execute(f"INSERT INTO {RECEIPT} SELECT id,source_table,kind,details FROM previous.{RECEIPT}")
            for table, ddl in src.items():
                if table == RECEIPT:
                    continue
                total = count(db, "previous", table)
                if table in METADATA:
                    reserve(db, table, {"ddl": ddl, "metadata": [dict(r) for r in db.execute(f"SELECT * FROM previous.{quote(table)}")]})
                elif table in dst:
                    migrate_table(db, table, total)
                    reserve(db, table, {"ddl": ddl})
                elif total:
                    raise ValueError(f"{table}: {total} rows have no native table mapping")
                else:
                    reserve(db, table, {"ddl": ddl, "empty_unmapped_table": True})
            for name, kind, ddl in db.execute("""SELECT name,type,sql FROM previous.sqlite_schema
                    WHERE type IN ('trigger','view','index') AND sql IS NOT NULL"""):
                if kind in ("trigger", "view"):
                    raise ValueError(f"source {kind} {name} requires a reviewed native equivalent")
                reserve(db, name, {"type": kind, "ddl": ddl})
            import_files(db, attachments)
            if "documents" in src:
                repair_document_pointers(db, columns(db, "previous", "documents"))
            # Preserve retired AUTOINCREMENT ids so old URLs cannot be reassigned.
            old_sequences = db.execute("SELECT 1 FROM previous.sqlite_schema WHERE name='sqlite_sequence'").fetchone()
            if old_sequences:
                for name, seq in db.execute("SELECT name,seq FROM previous.sqlite_sequence"):
                    if name in dst:
                        existing = db.execute("SELECT seq FROM main.sqlite_sequence WHERE name=?", (name,)).fetchone()
                        if existing is None:
                            db.execute("INSERT INTO main.sqlite_sequence(name,seq) VALUES(?,?)", (name, seq))
                        elif seq > existing[0]:
                            db.execute("UPDATE main.sqlite_sequence SET seq=? WHERE name=?", (seq, name))
            violation = db.execute("PRAGMA main.foreign_key_check").fetchone()
            if violation:
                raise ValueError(f"foreign key violation in {violation[0]} at row {violation[1]}")
            db.execute("COMMIT")
            if db.execute("PRAGMA main.integrity_check").fetchone()[0] != "ok":
                raise ValueError("target integrity check failed")
        finally:
            db.close()
        if os.name != "nt":
            staged.chmod(0o600)
        # Hard linking is an atomic, no-replace operation. Two migrations racing
        # to the same filename cannot overwrite each other, even on Windows.
        os.link(staged, target)
    print(f"Migration completed. New database: {target}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--source", type=Path)
    source.add_argument("--mariadb-database", help="Read one explicitly selected MariaDB/InnoDB database")
    parser.add_argument("--mariadb-host")
    parser.add_argument("--mariadb-port", type=int, default=3306)
    parser.add_argument("--mariadb-user", help="Read-only source account, password from AGENTBOARD_MIGRATION_PASSWORD")
    parser.add_argument("--mariadb-ca", type=Path, help="CA certificate for verified TLS to MariaDB")
    parser.add_argument("--target", type=Path, required=True)
    parser.add_argument("--host-dll", type=Path, required=True)
    parser.add_argument("--attachments", type=Path, help="Original attachment storage directory")
    parser.add_argument("--staging-root", type=Path, default=WORKSPACE / "tmp" / "storage-migration")
    args = parser.parse_args()
    try:
        if args.source is not None:
            migrate(args.source, args.target, args.host_dll, args.attachments, args.staging_root)
        else:
            from mariadb_snapshot import snapshot
            if os.path.lexists(args.target):
                raise ValueError("target already exists")
            args.staging_root.mkdir(parents=True, exist_ok=True)
            with TemporaryDirectory(prefix="innodb-", dir=args.staging_root) as work:
                source_file = Path(work) / "snapshot.db"
                snapshot(args, source_file)
                migrate(source_file, args.target, args.host_dll, args.attachments, args.staging_root)
    except (ValueError, OverflowError, sqlite3.Error, OSError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"Migration stopped. {exc}\n")
