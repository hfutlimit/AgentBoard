"""Exercise both implementations on fresh local databases and compare selected observable behavior."""
from __future__ import annotations

import argparse
import contextlib
import json
import os
import re
import secrets
import socket
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import httpx

ROOT = Path(__file__).resolve().parents[2]
METHODS = {"get", "post", "put", "patch", "delete", "head", "options"}


def port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


@contextlib.contextmanager
def server(args, directory, env, name, endpoint):
    with (directory / (name + ".log")).open("wb") as log:
        process = subprocess.Popen(args, cwd=directory, env={**os.environ, **env}, stdout=log, stderr=log)
        try:
            deadline = time.monotonic() + 65
            with httpx.Client(base_url=endpoint, timeout=3, trust_env=False) as client:
                while time.monotonic() < deadline and process.poll() is None:
                    try:
                        ready = client.get("/api/health").is_success
                    except httpx.TransportError:
                        ready = False
                    if ready:
                        yield client
                        return
                    time.sleep(0.25)
            raise RuntimeError(f"{name} failed to start. See {log.name}")
        finally:
            process.terminate()
            try:
                process.wait(timeout=8)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


def inventory(client, path):
    contract = client.get(path)
    contract.raise_for_status()
    return {f"{method.upper()} {re.sub(r'{[^}]+}', '{}', route)}"
            for route, methods in contract.json()["paths"].items()
            for method in methods if method in METHODS and route.startswith("/api/")}


def run_flows(client, password, suffix):
    observed = {}
    owner_name = "contract-owner-" + suffix
    member_name = "contract-member-" + suffix
    project_key = "CHECK" + suffix.upper()

    def call(label, method, path, payload=None, project=lambda body: None):
        response = client.request(method, path, json=payload) if payload is not None else client.request(method, path)
        observed[label] = {"status": response.status_code}
        body = response.json() if response.content and "json" in response.headers.get("content-type","") else None
        if response.is_success:
            observed[label]["value"] = project(body)
        return body or {}

    def fields(*keys):
        return lambda body: {key: body.get(key) for key in keys}

    def title_list(body):
        return sorted(row["title"] for row in (body.get("items", []) if isinstance(body, dict) else body))

    def scenario(label, fn):
        try:
            fn()
        except (KeyError, TypeError, ValueError, IndexError) as exc:
            observed[label + "/interrupted"] = {"error": type(exc).__name__}

    # The owner under comparison must be a regular user on both services. The
    # isolated reference may be brand new while the Docker instance is seeded.
    bootstrap = client.post("/api/auth/register", json={"username":"anchor-"+suffix,"password":password})
    bootstrap.raise_for_status()
    login = call("注册", "POST", "/api/auth/register", {"username":owner_name, "password":password})
    client.headers["Authorization"] = "Bearer " + login["token"]
    call("登录", "POST", "/api/auth/login", {"username":owner_name,"password":password}, lambda b: bool(b["token"]))
    me = call("当前账号", "GET", "/api/auth/me", project=fields("username","is_admin"))
    project = call("建项目", "POST", "/api/projects", {"name":"合同对照","description":"同一输入","key":project_key}, fields("name","key"))
    pid = project["id"]
    group = f"/api/projects/{pid}"

    def work():
        epic = call("建 Epic", "POST", group + "/epics", {"title":"交付","description":"范围"}, fields("title","description"))["id"]
        call("自动派生 Story", "GET", f"/api/epics/{epic}/stories", project=title_list)
        story = call("建 Story", "POST", f"/api/epics/{epic}/stories", {"title":"阅读器","needs_design":False}, fields("title","needs_design"))["id"]
        call("自动派生任务", "GET", f"/api/stories/{story}/tasks", project=title_list)
        task = call("新建 Bug", "POST", f"/api/stories/{story}/tasks", {
            "project_id":pid, "title":"修订回归", "type":"bug", "priority":"high", "spec":"## 验收\n回读成功"
        }, fields("title","type","priority","spec"))["id"]
        url=f"/api/tasks/{task}"
        spec = "## 更新\n- [ ] 整理草稿\n* [x] 完成校对\n- [ ] 整理草稿"
        call("任务编辑", "PATCH", url, {"spec":spec}, fields("spec"))
        children = call("按清单生成子任务", "POST", url + "/generate-subtasks",
                        project=lambda rows: [(r["title"],r["type"],r["status"],r["source_spec_id"] == task) for r in rows])
        call("重复生成子任务", "POST", url + "/generate-subtasks", project=title_list)
        call("子任务反向链接", "GET", url, project=lambda r: all(f"子任务 #{c['id']}: {c['title']}" in r["spec"] for c in children))
        for status in ["in_progress", "in_review", "done"]:
            payload={"status":status}
            if status == "done":
                payload["status_reason"]="completed"
            call("任务状态 "+status, "PUT", url+"/status", payload)
        call("任务回读", "GET", url, project=fields("status","priority","type"))
        review_fields = fields("days","stories","tasks","rounds","reject_rate","timeout_pending","by_reviewer","review_mode","review_quorum","votes")
        call("项目评审统计", "GET", f"/api/review-stats?project_id={pid}", project=review_fields)
        call("按用户筛选评审统计", "GET", f"/api/review-stats?project_id={pid}&days=0&user_id={me['id']}", project=review_fields)
        call("写讨论", "POST", url+"/comments", {"author":owner_name,"content":"复核完成"})
        call("读讨论", "GET", url+"/comments", project=lambda b: [x["content"] for x in (b["items"] if isinstance(b,dict) else b)])
        call("任务检索", "GET", f"/api/tasks/search?q=修订回归&project_id={pid}", project=title_list)
        call("项目指标", "GET", group+"/stats", project=fields("total_tasks","done_tasks","active_tasks","backlog_tasks","completion_rate"))
        call("任务看板", "GET", group+"/kanban")
    scenario("工作项", work)

    def docs():
        d=call("建文档","POST","/api/documents",{"project_id":pid,"type":"design","title":"发布方案","content":"## 初稿"},fields("type","title","content"))["id"]
        url=f"/api/documents/{d}"
        initial=call("文档原始版本","GET",url+"/revisions",project=lambda b:[r["revision_number"] for r in b])
        current=initial[0]["revision_number"]
        save={"title":"发布方案","content":"## 第 2 版","change_note":"补齐步骤","expected_revision_number":current}
        call("文档修订","POST",url+"/revisions",save)
        call("拒绝过期修订","POST",url+"/revisions",{**save,"content":"过期内容"})
        call("文档历史","GET",url+"/revisions",project=lambda b:sorted(r["revision_number"] for r in (b["items"] if isinstance(b,dict) else b)))
        call("恢复修订","POST",url+"/revisions/restore",{"revision_number":1,"expected_revision_number":2,"change_note":"恢复初稿"})
        call("恢复后回读","GET",url,project=fields("content","title"))
        c=call("文档评论","POST",url+"/comments",{"content":"请复核发布步骤","author":owner_name})["id"]
        call("修改文档评论","PATCH",f"/api/document-comments/{c}",{"content":"已复核","author":owner_name},fields("content"))
        call("删除文档评论","DELETE",f"/api/document-comments/{c}")
    scenario("文档",docs)

    def planning():
        sprint = call("创建迭代", "POST", group + "/sprints", {"title":"迭代 A", "goal":"交付阅读器"}, fields("title","status"))["id"]
        path = f"/api/sprints/{sprint}"
        call("激活迭代", "POST", path + "/activate", project=fields("status"))
        call("迭代回读", "GET", path, project=fields("title","goal","status"))
        call("完成迭代", "POST", path + "/complete", project=fields("status"))
        call("删除完成迭代", "DELETE", path)
    scenario("迭代", planning)

    def folders():
        path = "/api/document-folders"
        folder = call("新建文档目录", "POST", path, {"project_id":pid,"name":"交付资料"}, fields("name"))["id"]
        call("新建子目录", "POST", path, {"project_id":pid,"parent_id":folder,"name":"设计文档"}, fields("name"))
        call("目录重命名", "PATCH", f"{path}/{folder}", {"name":"发布资料"}, fields("name"))
        call("删除父目录", "DELETE", f"{path}/{folder}")
        call("子目录归根", "GET", path + f"?project_id={pid}", project=lambda rows: sorted((f["name"],f["parent_id"]) for f in rows))
    scenario("目录", folders)

    def exchange():
        exported=call("项目导出","GET",group+"/export",project=lambda b:{
            "epics":title_list(b["epics"]),"stories":title_list(b["stories"]),"tasks":title_list(b["tasks"])})
        story=next(s["id"] for s in exported["stories"] if s["title"]=="阅读器")
        call("故事导出","GET",f"/api/stories/{story}/export",project=lambda b:title_list(b["tasks"]))
        call("部分导入","POST",group+"/import",{"tasks":[{"title":"人工导入"},{"title":"坏数据","status":"not-a-state"}]},
             project=lambda b:{"imported":title_list(b["imported"]),"errors":title_list(b["errors"])})
        hook=call("Webhook 配置","POST",f"/api/webhooks?project_id={pid}",{"name":"验收订阅","url":"https://example.invalid/receiver",
            "events":["never.triggered.in.this.test"]},fields("name","events","enabled"))["id"]
        call("Webhook 禁用","PATCH",f"/api/webhooks/{hook}?enabled=false",project=fields("enabled","events"))
        call("Webhook 列表","GET",f"/api/webhooks?project_id={pid}",project=lambda b:[h["name"] for h in b["items"]])
        call("Webhook 删除","DELETE",f"/api/webhooks/{hook}",project=fields("ok"))
    scenario("交换与订阅", exchange)

    def credentials():
        key=call("签发只读密钥","POST","/api/api-keys",{"name":"核对读取","permissions":["api:read"]},
                 fields("name","enabled","permissions"))
        client.headers["Authorization"]="Bearer "+key["key"]
        try:
            call("只读密钥身份","GET","/api/auth/introspect",project=fields("auth_scheme","permissions"))
            call("只读密钥读项目","GET",group,project=fields("name","key"))
            call("只读密钥禁止写入","PATCH",group,{"description":"不应写入"})
        finally:
            client.headers["Authorization"]="Bearer "+login["token"]
        call("撤销密钥","DELETE",f"/api/api-keys/{key['id']}")
        client.headers["Authorization"]="Bearer "+key["key"]
        try:
            call("撤销后拒绝访问","GET",group)
        finally:
            client.headers["Authorization"]="Bearer "+login["token"]
    scenario("受限密钥",credentials)

    def operations():
        call("项目归档","POST",group+"/archive")
        call("归档项目中心","GET","/api/projects/center?scope=archived",project=lambda b:project_key in [x["key"] for x in b["items"]])
        call("恢复项目","POST",group+"/unarchive")
        outsider=call("普通成员注册","POST","/api/auth/register",{"username":member_name,"password":password})
        client.headers["Authorization"]="Bearer "+outsider["token"]
        call("拒绝读取其他项目","GET",group+"/members")
        client.headers["Authorization"]="Bearer "+login["token"]
        call("邀请成员","POST",group+"/members",{"username":member_name,"role":"member"})
        client.headers["Authorization"]="Bearer "+outsider["token"]
        call("成员读取项目","GET",group,project=fields("name","key"))
        call("成员不可归档项目","POST",group+"/archive")
        call("邀请通知","GET","/api/notifications",project=lambda b:[n["type"] for n in b["items"]])
        call("通知未读数","GET","/api/notifications/unread-count",project=fields("count"))
        call("通知全部已读","POST","/api/notifications/read-all",project=fields("count"))
        call("我的成员项目","GET","/api/users/me/projects?role=member",project=lambda b:[p["membership_role"] for p in b["items"] if p["key"]==project_key])
        call("管理员权限","GET","/api/admin/users")
    scenario("访问边界",operations)
    return observed


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    target=parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--dll",type=Path,help="Built AgentBoard.Rebuild.dll, launched with an isolated temporary database")
    target.add_argument("--native-url",help="Existing local test container URL, where this run creates isolated test users and one project")
    args=parser.parse_args()
    if args.native_url and httpx.URL(args.native_url).host not in {"localhost","127.0.0.1","::1"}:
        parser.error("--native-url must refer to the local test container")
    (ROOT/"tmp").mkdir(exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix="rebuild-compare-",dir=ROOT/"tmp"))
    ref_url="http://127.0.0.1:"+str(port())
    env={"PYTHONPATH":str(ROOT/"src/backend-fastapi"),"PYTHONDONTWRITEBYTECODE":"1",
         "AGENTBOARD_DB_URL":"sqlite:///"+(out/"legacy.db").as_posix(),"AGENTBOARD_REQUIRE_AUTH":"1",
         "AGENTBOARD_SECRET":secrets.token_hex(32),"AGENTBOARD_MQ_ENABLED":"0"}
    with server([sys.executable,"-m","uvicorn","agentboard.api:app","--host","127.0.0.1","--port",ref_url.split(":")[-1]],out,env,"original",ref_url) as original:
        new_url=args.native_url or "http://127.0.0.1:"+str(port())
        native_context = httpx.Client(base_url=new_url,timeout=10,trust_env=False) if args.native_url else server(
            ["dotnet",str(args.dll.resolve(strict=True))],out,{"ASPNETCORE_ENVIRONMENT":"Production","ASPNETCORE_URLS":new_url,
            "Rebuild__DataDirectory":str(out/"native-data")},"native",new_url)
        with native_context as native:
            password=secrets.token_urlsafe(24)
            suffix=secrets.token_hex(4)
            before,after=run_flows(original,password,suffix),run_flows(native,password,suffix)
            legacy_routes=inventory(original,"/openapi.json")
            new_routes=inventory(native,"/openapi/v1.json")
    diff={k:{"original":before.get(k),"native":after.get(k)} for k in before.keys()|after.keys()
          if before.get(k)!=after.get(k) or k.endswith("/interrupted")}
    negative = {"拒绝读取其他项目": {403,404}, "成员不可归档项目":{403}, "管理员权限":{403}, "拒绝过期修订":{409},
                "只读密钥禁止写入":{403},"撤销后拒绝访问":{401}}
    unexpected = {label: result for label, result in after.items()
                  if not ((result.get("status") in negative[label]) if label in negative
                          else 200 <= result.get("status", 0) < 300)}
    result={"unexpected_native_results":unexpected,"compared":len(before.keys()|after.keys()),"differences":diff,"original_routes":len(legacy_routes),
            "matching_routes":len(legacy_routes&new_routes),"missing_routes":sorted(legacy_routes-new_routes),
            "new_routes":sorted(new_routes-legacy_routes),"flows":{"original":before,"native":after}}
    path=out/"comparison.json"
    path.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")
    print(f"Evidence: {path}\nCompared {result['compared']} behaviors, {len(diff)} differences. "
          f"Matched {result['matching_routes']} of {len(legacy_routes)} original HTTP operations.")
    return int(bool(diff or unexpected))


if __name__=="__main__":
    sys.exit(main())
