"""Run the public assignment/review contract against the smoke suite's isolated database."""
from concurrent.futures import ThreadPoolExecutor
import sqlite3


def verify(api, token, project, story, other, directory):
    def task(title, **fields):
        return api("POST", f"/api/stories/{story}/tasks",
                   {"project_id": project, "title": title, **fields}, token, 201)["id"]

    def post(tid, action, body=None, credential=token, status=200):
        return api("POST", f"/api/tasks/{tid}/{action}", body, credential, status)

    # Only local Worker presence is a fixture. Identity, registration, claiming,
    # selection, votes, state transitions and authorization use the HTTP contracts.
    db = sqlite3.connect(directory / "test.db")
    try:
        keys = {}
        registry = {}
        for name in ("author-cli", "review-cli"):
            registry[name] = api("POST", "/api/agents/register",
                {"agent_id": name, "name": name, "roles": "[]", "capabilities": ["build"]}, token, 201)["id"]
            api("POST", "/api/agents/" + name + "/heartbeat", {"probe_ok": True}, token)
            keys[name] = api("POST", "/api/api-keys",
                {"name": name, "agent_ref": name, "permissions": ["api:read","api:write"]}, token, 201)["key"]
        with db:
            db.execute("INSERT INTO workers (worker_id,hostname,status,created_at,updated_at,last_heartbeat) VALUES ('local-review','localhost','active',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)")
            for name in keys:
                db.execute("INSERT INTO agent_instances (worker_id,agent_id,executor_type,enabled,online,created_at,updated_at,last_heartbeat) VALUES ('local-review',?,'codex',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)",(name,))
        tid=task("Concurrent claim")
        def compete(_):
            # The smoke client validates the expected status internally. Concurrent
            # attempts cannot decide which request wins before the server responds.
            try:
                post(tid,"claim",{"agent":"author-cli"},keys["author-cli"])
                return "winner"
            except AssertionError as e:
                assert "409" in str(e), str(e)
                return "conflict"
        with ThreadPoolExecutor(max_workers=2) as pool:
            assert sorted(pool.map(compete, range(2)))==["conflict","winner"]
        assert db.execute("SELECT count(*) FROM task_assignments WHERE task_id=? AND active_slot='active'",(tid,)).fetchone()==(1,)
        post(tid,"submit-review",credential=keys["author-cli"])
        review=post(tid,"assign-reviewer")
        assert review["reviewer_agent_id"]==registry["review-cli"]
        post(tid,"review",{"verdict":"reject","comment":"Add a regression case."},keys["review-cli"])
        post(tid,"submit-review",credential=keys["author-cli"])
        result=post(tid,"review",{"verdict":"approve","comment":"Regression verified."},keys["review-cli"])
        assert result["status"]=="done" and result["status_reason"]=="completed" and result["review_round"]==1
        assert db.execute("SELECT active_slot,status FROM task_assignments WHERE task_id=?",(tid,)).fetchone()==(None,"completed")
        assert len(api("GET",f"/api/tasks/{tid}/comments",token=token))==2
        assert db.execute("SELECT count(*) FROM workflow_outbox WHERE entity_id=? AND event='task.reviewed'",(tid,)).fetchone()==(1,)
        aid=task("Arbitrated work",assignment_mode="arbitrated",needed_capabilities=["build"])
        post(aid,"apply",status=422)
        first=post(aid,"apply",credential=keys["author-cli"])
        assert post(aid,"apply",credential=keys["author-cli"])["id"]==first["id"]
        post(aid,"apply",credential=keys["review-cli"])
        result=post(aid,"arbitrate")
        assert result["assignment"]["source"]=="arbitration" and result["task"]["status"]=="in_progress"
        gid=task("Explicit human gate",type="design")
        with db: db.execute("UPDATE tasks SET needs_human_confirmation=1 WHERE id=?",(gid,))
        post(gid,"user_confirm",status=409)
        post(gid,"claim",{"agent":"author-cli"})
        post(gid,"submit-review")
        assert post(gid,"user_reject",{"comment":"Please clarify."})["status"]=="in_progress"
        post(gid,"submit-review")
        assert post(gid,"user_confirm",{"comment":"Accepted."})["status"]=="done"
        xid=task("Transfer permission")
        post(xid,"transfer",{"new_owner_user_id":other["id"]},status=422)
        api("POST",f"/api/projects/{project}/members",{"user_id":other["id"],"role":"member"},token,201)
        row=post(xid,"transfer",{"new_owner_user_id":other["id"]})
        assert row["owner_user_id"]==other["id"] and row["created_by_user_id"]==row["previous_owner_user_id"]
        post(xid,"claim",credential=token,status=403)
        post(xid,"claim",credential=other["token"])
        api("POST",f"/api/stories/{story}/assign-reviewer",token=token,expected=422)
        api("POST",f"/api/stories/{story}/review",{"verdict":"approve","comment":"historical route"},token,422)
    finally:
        db.close()
