"""Exercise the rebuilt server through HTTP with an isolated SQLite database."""
import argparse

from collaboration_cases import validate_collaboration
import json
import os
from pathlib import Path
import socket
import subprocess
import time
from urllib.error import HTTPError
from urllib.parse import quote, urlsplit
from urllib.request import Request, urlopen
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]


def run(dll: Path | None, remote: str | None = None):
    directory = ROOT / "tmp" / "rebuild-backend-tests" / uuid4().hex
    directory.mkdir(parents=True)
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    base = remote or f"http://127.0.0.1:{port}"
    env = {**os.environ, "Rebuild__DataDirectory": str(directory),
           "AgentBoard__Database__ConnectionString": f"Data Source={directory / 'test.db'}",
           "Rebuild__BootstrapAdmin__Username": "", "AgentBoard__AllowRegistration": "true"}
    with (directory / "server.log").open("a", encoding="utf8") as log:
        def start():
            process = subprocess.Popen(["dotnet", str(dll.resolve()), "--urls", base],
                                       cwd=ROOT, env=env, stdout=log, stderr=log)
            for _ in range(160):
                if process.poll() is not None:
                    raise RuntimeError(f"server exited; see {log.name}")
                try:
                    with urlopen(base + "/api/health", timeout=1) as response:
                        assert json.load(response)["database"] == "ok"
                        return process
                except OSError:
                    time.sleep(.15)
            process.terminate()
            process.wait()
            raise RuntimeError(f"server startup timed out; see {log.name}")

        count = 0

        def api(method, path, body=None, token=None, expected=200):
            nonlocal count
            headers = {"X-Request-Id": "test-correlation"}
            if body is not None:
                headers["Content-Type"] = "application/json"
            if token:
                headers["Authorization"] = "Bearer " + token
            request = Request(base + quote(path, safe="/?&=:%+,"), data=json.dumps(body).encode() if body is not None else None,
                              headers=headers, method=method)
            try:
                result = urlopen(request, timeout=10)
            except HTTPError as error:
                result = error
            with result:
                raw = result.read()
                assert result.headers.get("X-Request-Id") == "test-correlation", path
                assert result.status == expected, f"{method} {path}: expected {expected}, got {result.status} {raw[:300]!r}"
            count += 1
            return json.loads(raw) if raw else None

        process = None if remote else start()
        try:
            password = uuid4().hex
            admin = api("POST", "/api/auth/register", {"username": "admin", "password": password}, expected=201)
            assert admin["is_admin"]
            owner = api("POST", "/api/auth/register", {"username": "owner", "password": password}, expected=201)
            other = api("POST", "/api/auth/register", {"username": "other", "password": password}, expected=201)
            assert not owner["is_admin"]
            token = owner["token"]
            api("POST", "/api/auth/login", {"username": "owner", "password": "wrong"}, expected=401)
            assert api("GET", "/api/auth/me", token=token)["username"] == "owner"
            project = api("POST", "/api/projects", {"name": "验收项目", "key": "VERIFY"}, token, 201)["id"]
            epic = api("POST", f"/api/projects/{project}/epics", {"title": "里程碑"}, token, 201)["id"]
            default_story = api("GET", f"/api/epics/{epic}/stories", token=token)[0]["id"]
            defaults = api("GET", f"/api/stories/{default_story}/tasks", token=token)["items"]
            assert [task["type"] for task in defaults] == ["design", "dev"]
            assert defaults[0]["ready"] and not defaults[1]["ready"]
            for row in defaults:
                api("PATCH", f"/api/tasks/{row['id']}", {"assignee_id": owner["id"], "due_date": "2026-05-06"}, token)
            cards = f"/api/projects/{project}/kanban-cards?include_all=true"
            details = {t["id"]: t for t in api("GET", cards, token=token)}
            assert details[defaults[1]["id"]]["assignee"] == "owner"
            assert details[defaults[1]["id"]]["blocked_by"][0]["task_id"] == defaults[0]["id"]
            api("GET", cards, token=other["token"], expected=403)
            queues = "/api/work-items/tasks?day=2026-05-06&queue="
            assert api("GET", queues + "mine&limit=1", token=token)["total"] == 2
            assert api("GET", queues + "mine", token=other["token"])["total"] == 0
            assert api("GET", queues + "ready", token=token)["items"][0]["id"] == defaults[0]["id"]
            assert api("GET", queues + "waiting", token=token)["items"][0]["blocked_by"][0]["task_id"] == defaults[0]["id"]
            counts = api("GET", "/api/work-items/today-counts?day=2026-05-06", token=token)
            assert counts == {"due": 2, "overdue": 0, "waiting": 1, "ready": 1, "reviewer": 0}
            assert api("GET", "/api/work-items/today-counts?day=2026-05-07", token=token)["overdue"] == 2
            assert api("GET", "/api/work-items/today-counts?day=2026-05-07", token=other["token"])["overdue"] == 0
            for row in defaults:
                api("PATCH", f"/api/tasks/{row['id']}", {"assignee_id": None, "due_date": None}, token)
            story = api("POST", f"/api/epics/{epic}/stories", {"title": "验收故事", "needs_design": False}, token, 201)["id"]
            assert any(s["id"] == story for s in api("GET", f"/api/epics/{epic}/stories", token=token))
            sprint = api("POST", f"/api/projects/{project}/sprints", {"title": "第一个迭代"}, token, 201)["id"]
            assert api("GET", f"/api/projects/{project}/sprints", token=token)[0]["id"] == sprint
            task = api("POST", f"/api/stories/{story}/tasks", {"project_id": project, "title": "核对任务",
                       "description": "说明", "spec": "# 规范", "sprint_id": sprint}, token, 201)
            assert task["spec"] == "# 规范" and task["sprint_id"] == sprint
            url = f"/api/tasks/{task['id']}"
            api("PUT", url + "/status", {"status": "done", "status_reason": "completed"}, token, 400)
            api("PUT", url + "/status", {"status": "in_progress"}, token)
            api("PUT", url + "/status", {"status": "in_review"}, token)
            assert api("PUT", url + "/status", {"status": "done", "status_reason": "completed"}, token)["status"] == "done"
            assert len(api("GET", url + "/status-history", token=token)) == 3
            assert api("PATCH", url, {"spec": "修改后规范", "sprint_id": None}, token)["sprint_id"] is None
            assert api("GET", f"/api/tasks?project_id={project}", token=token)[0]["spec"] == "修改后规范"
            api("GET", url, token=other["token"], expected=403)
            assert not api("GET", "/api/tasks/search?q=核对".replace("核对", "%E6%A0%B8%E5%AF%B9"), token=other["token"])
            for kind in ("epics", "stories", "sprints", "proposals", "notifications"):
                api("GET", f"/api/search/{kind}?q=test", token=token)
            other_sprint = api("POST", f"/api/projects/{project}/sprints", {"title": "候补迭代"}, token, 201)["id"]
            api("POST", f"/api/sprints/{sprint}/activate", {}, token)
            api("POST", f"/api/sprints/{other_sprint}/activate", {}, token)
            assert api("GET", f"/api/sprints/{sprint}", token=token)["status"] == "planning"
            api("GET", f"/api/sprints/{sprint}", token=other["token"], expected=403)
            work = f"/api/tasks/{defaults[1]['id']}"
            api("PATCH", work, {"sprint_id": other_sprint, "status": "in_progress"}, token)
            api("PUT", work + "/status", {"status": "in_review"}, token)
            api("POST", f"/api/sprints/{other_sprint}/complete", {}, token)
            reset = api("GET", work, token=token)
            assert reset["status"] == "todo" and reset["sprint_id"] is None
            history = api("GET", work + "/status-history", token=token)
            assert (history[0]["from_status"], history[0]["to_status"]) == ("in_review", "todo")
            api("PATCH", work, {"sprint_id": other_sprint}, token, 422)
            api("POST", f"/api/stories/{story}/tasks", {"sprint_id": other_sprint, "title": "closed"}, token, 422)
            batch = api("POST", "/api/tasks/bulk-update",
                        {"task_ids": [defaults[1]["id"]], "sprint_id": other_sprint}, token)
            assert len(batch["errors"]) == 1 and not batch["updated"]
            members = f"/api/projects/{project}/members"
            user = api("POST", members, {"username": "other"}, token, 201)["user_id"]
            api("PATCH", work, {"assignee_id": user}, token)
            api("DELETE", f"{members}/{user}", token=token)
            assert api("GET", work, token=token)["assignee_id"] is None
            # The generated implementation already depends on the design.
            design = f"/api/tasks/{defaults[0]['id']}"
            api("POST", design + "/dependencies", {"depends_on_id": defaults[1]["id"]}, token, 409)
            api("POST", design + "/dependencies",
                {"depends_on_id": defaults[1]["id"], "dependency_type": "relates_to"}, token, 201)
            stats = api("GET", f"/api/projects/{project}/stats", token=token)
            assert sum(d["count"] for d in stats["daily_done"]) == 1
            api("PUT", url + "/status", {"status": "in_progress"}, token)
            assert api("GET", f"/api/projects/{project}/stats", token=token)["daily_done"] == stats["daily_done"]
            api("PUT", url + "/status", {"status": "in_review"}, token)
            api("PUT", url + "/status", {"status": "done", "status_reason": "completed"}, token)
            assert sum(d["count"] for d in api("GET", f"/api/projects/{project}/stats", token=token)["daily_done"]) == 2
            api("DELETE", f"/api/sprints/{other_sprint}", token=token)
            # Exercise binary upload/download under authentication without touching workstation files.
            multipart = b'--SmokeBoundary\r\nContent-Disposition: form-data; name="file"; filename="smoke.txt"\r\nContent-Type: text/plain\r\n\r\nattachment round trip\r\n--SmokeBoundary--\r\n'
            upload = Request(base + url + "/attachments", data=multipart, headers={
                "Authorization": "Bearer " + token, "Content-Type": "multipart/form-data; boundary=SmokeBoundary"})
            with urlopen(upload, timeout=5) as response:
                assert response.status == 201
                attachment = json.load(response)["id"]
            download = Request(base + f"/api/attachments/{attachment}", headers={"Authorization": "Bearer " + token})
            with urlopen(download, timeout=5) as response:
                assert response.read() == b"attachment round trip"
            api("GET", f"/api/attachments/{attachment}", token=other["token"], expected=403)
            api("DELETE", f"/api/attachments/{attachment}", token=token)
            api("GET", f"/api/attachments/{attachment}", token=token, expected=404)
            edge = api("POST", url + f"/dependencies?depends_on_id={defaults[0]['id']}", token=token, expected=201)["id"]
            assert api("GET", url + "/dependencies", token=token)["blockers"][0]["id"] == edge
            api("POST", url + f"/dependencies?depends_on_id={defaults[0]['id']}", token=token, expected=409)
            api("DELETE", f"/api/dependencies/{edge}", token=token, expected=204)
            assert api("GET", "/api/audit-logs", token=admin["token"])["total"] > 0
            api("GET", "/api/admin/telemetry", token=token, expected=403)
            metrics = api("GET", "/api/admin/telemetry", token=admin["token"])
            assert metrics["requests"] >= count and metrics["p95_ms"] >= 0
            assert metrics["errors"] == 0 and metrics["recent"]
            scrape = Request(base + "/api/admin/telemetry/metrics", headers={"Authorization":"Bearer "+admin["token"]})
            with urlopen(scrape, timeout=5) as response:
                assert response.headers.get_content_type()=="application/openmetrics-text"
                series=response.read().decode("utf-8")
                assert series.endswith("# EOF\n") and "agentboard_http_requests_total{" in series
                assert "agentboard_http_request_duration_seconds_bucket{" in series and 'le="+Inf"' in series
                assert "test-correlation" not in series
            api("GET","/api/admin/telemetry/metrics",token=token,expected=403)
            configuration=api("GET",f"/api/projects/{project}/cos/config",token=token)
            assert configuration["upload_endpoint"]==f"/api/projects/{project}/cos/upload"
            key = api("POST", "/api/api-keys", {"name": "read", "permissions": ["api:read"]}, token, 201)
            assert api("GET", "/api/auth/introspect", token=key["key"])["auth_scheme"] == "api_key"
            api("PATCH", url, {"title": "forbidden"}, key["key"], 403)
            api("DELETE", "/api/api-keys/" + str(key["id"]), token=token, expected=204)
            api("GET", "/api/auth/me", token=key["key"], expected=401)
            api("GET", "/api/does-not-exist", token=token, expected=404)
            validate_collaboration(api, project, epic, token, other["token"], admin["token"])

            if process is not None:
                process.terminate()
                process.wait(timeout=10)
                process = start()
            assert api("GET", url, token=token)["spec"] == "修改后规范"
            mode = "Docker test endpoint" if remote else "SQLite persistence after restart"
            print(f"{count} JSON HTTP checks passed ({mode}); binary attachment round trip and OpenMetrics scrape passed. Logs: {directory}")
        finally:
            if process is not None:
                process.terminate()
                process.wait(timeout=10)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("dll", type=Path, nargs="?", help="Path to AgentBoard.Rebuild.dll")
    parser.add_argument("--native-url", help="Fresh local Docker test endpoint whose first registered account is an administrator")
    args=parser.parse_args()
    if bool(args.dll) == bool(args.native_url):
        parser.error("supply a DLL path or --native-url")
    if args.native_url and urlsplit(args.native_url).hostname not in {"localhost","127.0.0.1","::1"}:
        parser.error("--native-url must be the local test container")
    run(args.dll,args.native_url)
