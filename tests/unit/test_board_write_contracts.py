"""Persistence regressions using independent requests on an Alembic-created DB."""
from contextlib import contextmanager
from datetime import timedelta
from pathlib import Path

import pytest
from alembic import command
from alembic.config import Config
from sqlalchemy import create_engine, text
from sqlalchemy.orm import sessionmaker

from agentboard import service
from agentboard.core.common.models import utc_now
from agentboard.core.infrastructure import database
from agentboard.features.projects.models import Project, Sprint
from agentboard.features.work_items.models import Task, TaskStatusHistory
from agentboard.features.work_items.router import BulkTaskUpdate, bulk_update_tasks


@pytest.fixture(scope="module")
def store(tmp_path_factory):
    db = tmp_path_factory.mktemp("board-writes") / "migration.db"
    engine = create_engine(f"sqlite:///{db.as_posix()}")
    root = Path(__file__).resolve().parents[2] / "src/backend-fastapi"
    cfg = Config(str(root / "alembic.ini"))
    cfg.set_main_option("script_location", str(root / "migrations"))
    with engine.connect() as connection:
        cfg.attributes["connection"] = connection
        command.upgrade(cfg, "0f0e0d0c0b0a")
        connection.execute(text("""
            INSERT INTO projects (id,name,key,description,is_private,is_archived,created_at)
            VALUES (1,'Board','REG','',0,0,CURRENT_TIMESTAMP)
        """))
        connection.execute(text("""
            INSERT INTO documents (id,project_id,title,content,type,status,created_at,updated_at)
            VALUES (1,1,'doc','new','plan','draft',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP),
                   (2,1,'legacy','old','plan','draft',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
        """))
        connection.execute(text("""
            INSERT INTO document_revisions (id,document_id,revision_number,title,content)
            VALUES (10,1,2,'doc','new'),(11,1,1,'doc','old')
        """))
        connection.commit()
        command.upgrade(cfg, "head")
    yield sessionmaker(bind=engine, autoflush=False)
    engine.dispose()


@pytest.fixture
def request_session(store, monkeypatch):
    monkeypatch.setattr(database, "SessionLocal", store)
    return contextmanager(database.get_session)


def test_migration_and_document_across_requests(request_session):
    with request_session() as s:
        migrated = service.get_document(s, 1)
        assert (migrated.current_revision_id, migrated.current_revision_number) == (10, 2)
        assert service.get_document(s, 2).current_revision_number == 0
        doc_id = service.create_document(s, project_id=1, title="A", content="one").id
    with request_session() as s:
        doc = service.save_document_with_revision(s, id=doc_id, title="B", expected_revision_number=1, change_note="rename")
        assert doc.current_revision_number == 2 and doc.content == "one"
    with request_session() as s:
        assert service.update_document(s, doc_id, content="two").current_revision_number == 3
    with pytest.raises(service.RevisionConflict), request_session() as s:
        service.save_document_with_revision(s, id=doc_id, content="stale", expected_revision_number=2, change_note="stale")
    with request_session() as s:
        doc = service.restore_revision(s, id=doc_id, revision_number=1, change_note="restore")
        assert (doc.title, doc.content, doc.current_revision_number) == ("A", "one", 4)
        assert [r.content for r in service.list_revisions(s, doc_id)] == ["one", "two", "one", "one"]


def test_mixed_bulk_rolls_back_failed_item_only(request_session):
    with request_session() as s:
        other = Project(name="Other", key="OTHER", description="")
        s.add(other)
        s.flush()
        sprint = Sprint(project_id=1, title="Test")
        items = [Task(project_id=pid, title="T", status=status)
                 for pid, status in [(1, "todo"), (other.id, "todo"), (1, "todo")]]
        s.add_all([sprint, *items])
        s.flush()
        ids, sid = [t.id for t in items], sprint.id
    with request_session() as s:
        result = bulk_update_tasks(BulkTaskUpdate(task_ids=ids, status="in_progress", sprint_id=sid, priority="high"),
                                   authorization=None, s=s)
        assert [e["task_id"] for e in result["errors"]] == [ids[1]]
        assert [e["task_id"] for e in result["updated"]] == [ids[0], ids[2]]
    with request_session() as s:
        failed = s.get(Task, ids[1])
        assert (failed.status, failed.priority, failed.sprint_id) == ("todo", "medium", None)
        assert s.query(TaskStatusHistory).filter_by(task_id=failed.id).count() == 0
        service.complete_sprint(s, sid)
    with request_session() as s:
        for tid in (ids[0], ids[2]):
            t = s.get(Task, tid)
            assert t.status == "todo" and t.sprint_id is None
            assert [h.to_status for h in s.query(TaskStatusHistory).filter_by(task_id=tid).order_by(TaskStatusHistory.id)] == ["in_progress", "todo"]


def test_completion_dates_use_events_including_reopen(request_session):
    with request_session() as s:
        t = Task(project_id=1, title="edited today", status="done")
        s.add(t)
        s.flush()
        for days, before, after in [(4, "in_review", "done"), (3, "done", "in_progress"),
                                    (2, "in_progress", "in_review"), (1, "in_review", "done")]:
            s.add(TaskStatusHistory(task_id=t.id, from_status=before, to_status=after,
                                    created_at=utc_now() - timedelta(days=days)))
    with request_session() as s:
        assert service.get_project_stats(s, 1)["daily_done"] == [
            {"day": (utc_now() - timedelta(days=n)).date().isoformat(), "count": 1} for n in (4, 1)]
