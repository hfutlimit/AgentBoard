"""Run against a local Debug build and Vue dist with Playwright Chromium and httpx.

Creates only disposable projects in a fresh SQLite database under the repo tmp directory.
"""

import json
import os
import socket
import subprocess
import time
import traceback
import uuid
from datetime import date, timedelta
from pathlib import Path

import httpx
from playwright.sync_api import sync_playwright

work = Path(__file__).resolve().parents[2]
root = work / "tmp" / "workspace-ux"
root.mkdir(parents=True, exist_ok=True)
run = root / uuid.uuid4().hex[:7]
run.mkdir()
os.environ["TMP"] = os.environ["TEMP"] = str(run)
print(run, flush=True)
with socket.socket() as sk:
    sk.bind(("127.0.0.1", 0))
    base = f"http://127.0.0.1:{sk.getsockname()[1]}"
env = {
    **os.environ,
    "Rebuild__WebRoot": str(work / "rebuild/frontend/dist"),
    "Rebuild__DataDirectory": str(run),
    "AgentBoard__Database__ConnectionString": f"Data Source={run / 'test.db'}",
    "Rebuild__BootstrapAdmin__Username": "",
    "AgentBoard__AllowRegistration": "true",
}
server = subprocess.Popen(
    ["dotnet", str(work / "rebuild/backend/bin/Debug/net10.0/AgentBoard.Rebuild.dll"), "--urls", base],
    cwd=work,
    env=env,
    stdout=(run / "server.log").open("wb"),
    stderr=subprocess.STDOUT,
)
client = httpx.Client(base_url=base, trust_env=False)


def api(path, body=None, method=None):
    res = client.request(method or ("POST" if body else "GET"), "/api/" + path, json=body)
    if res.is_error:
        print(res.status_code, path, res.text[:150])
    return res.raise_for_status().json()


results = {}


def log(name, *data):
    results[name] = data
    (run / "results.json").write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf8")
    print(name, *data, flush=True)


try:
    for _ in range(100):
        try:
            if client.get("/api/health").is_success:
                break
        except httpx.HTTPError:
            pass
        time.sleep(0.15)
    pwd = uuid.uuid4().hex
    user = api("auth/register", {"username": "tester", "password": pwd})
    client.headers["Authorization"] = "Bearer " + user["token"]
    pid = api("projects", {"name": "协作体验检查", "key": "UITEST"})["id"]
    eid = api(f"projects/{pid}/epics", {"title": "发布计划"})["id"]
    sid = api(f"epics/{eid}/stories")[0]["id"]
    for i in range(29):
        api(
            f"stories/{sid}/tasks",
            {
                "project_id": pid,
                "title": "核对交付清单 " + str(i + 1),
                "assignee_id": user["id"] if i < 10 else None,
            },
        )
    did = api("documents", {"project_id": pid, "title": "交付计划", "content": "初始需求"})["id"]
    doc = f"documents/{did}"
    tasks = api(f"stories/{sid}/tasks?limit=100")["items"]
    design, implementation, first = tasks[:3]
    assert [design["id"], implementation["id"], first["id"]] == [1, 2, 3], "expected clean fixture"
    api(
        "tasks/2",
        {"assignee_id": user["id"], "due_date": (date.today() - timedelta(days=1)).isoformat()},
        "PATCH",
    )
    api("tasks/3", {"due_date": date.today().isoformat()}, "PATCH")
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx = browser.new_context(viewport={"width": 1360, "height": 870}, locale="zh-CN")
        p = ctx.new_page()
        p.set_default_timeout(4700)

        def button(name):
            return p.get_by_role("button", name=name, exact=True)

        def shot(name):
            p.screenshot(path=run / (name + ".png"))

        from playwright.sync_api import expect

        failures = []
        p.on("pageerror", lambda e: failures.append(str(e)))

        def check(name, fn):
            try:
                fn()
                log(name, "PASS")
            except Exception:
                failures.append(name)
                print(traceback.format_exc()[-720:], flush=True)
                shot("fail-" + name)
            finally:
                ctx.set_offline(False)

        p.goto(base + "/login")
        p.locator("[name=username]").fill("tester")
        p.locator("[name=password]").fill(pwd)
        button("登录").click()
        p.wait_for_url(base + "/")

        def overview():
            expect(p.locator(".queue li")).to_have_count(8)
            expect(p.locator(".queue .text-btn")).to_contain_text("11 项")
            expect(p.locator(".today strong")).to_have_text(["1", "1", "0", "10", "1"])
            shot("home")
            p.locator(".today button").first.click()
            expect(p.locator(".queue li")).to_have_count(1)
            expect(p.locator(".queue li")).to_contain_text("等待 #1")
            p.locator(".queue li button").first.click()
            p.locator(".queue input[type=date]").fill(date.today().isoformat())
            p.locator(".queue form select").first.select_option("in_progress")
            button("保存").click()
            expect(p.locator(".today strong").first).to_have_text("0")
            assert api("tasks/2")["status"] == "in_progress"
            assert api("tasks/2")["due_date"][:10] == date.today().isoformat()
            button("分配给我").click()
            expect(p.locator(".queue .text-btn")).to_contain_text("11 项")
            p.locator(".queue .text-btn").click()
            expect(p.locator(".index-rows li")).to_have_count(11)
            expect(p.get_by_label("工作队列", exact=True)).to_have_value("mine")

        check("today-queue", overview)

        def listing():
            p.goto(base + "/tasks")
            search = p.get_by_label("搜索标题或项目")
            status = p.get_by_label("筛选工作项状态")
            search.fill("核对交付清单")
            status.select_option("todo")
            expect(p.locator(".index-rows li")).to_have_count(25)
            button("下一页").click()
            expect(p.locator(".index-rows li")).to_have_count(4)
            item = p.locator(".index-rows a").nth(2)
            item.click()
            button("编辑").first.wait_for()
            p.go_back()
            expect(p.locator(".index-rows li")).to_have_count(4)
            expect(search).to_have_value("核对交付清单")
            expect(status).to_have_value("todo")
            expect(item).to_be_focused()
            shot("returned")
            item.click()
            p.get_by_text("返回来源列表").first.click()
            expect(p.locator(".index-rows li")).to_have_count(4)
            expect(item).to_be_focused()

        check("list", listing)

        def creation():
            p.goto(base + f"/project/{pid}/documents")
            button("新建文档").click()
            form = p.locator("form.formbox")
            form.locator("input").first.fill("未完成的方案")
            form.locator("textarea").fill("待整理内容")
            p.reload()
            button("新建文档").click()
            expect(form.locator("input").first).to_have_value("未完成的方案")
            expect(form.locator("textarea")).to_have_value("待整理内容")
            shot("draft")
            button("创建文档").click()
            p.get_by_role("heading", name="未完成的方案").first.wait_for()
            p.go_back()
            button("新建文档").click()
            expect(form.locator("input").first).to_have_value("")

        check("creation", creation)

        def note():
            p.goto(base + "/" + doc)
            button("编辑文档").click()
            p.get_by_label("修改说明").fill("仅修改说明")
            expect(button("保存新版本")).to_be_disabled()
            button("将说明转为评论").click()
            expect(p.get_by_label("添加评论")).to_have_value("仅修改说明")
            assert len(api(doc + "/revisions")) == 1

        check("note", note)

        def restore():
            api(
                doc + "/revisions",
                {"expected_revision_number": 1, "content": "第二版", "change_note": "更新"},
            )
            p.goto(base + "/" + doc)
            button("版本历史").click()
            button("恢复此版本").click()
            p.locator(".restore input").fill("取回初稿")
            api(
                doc + "/revisions",
                {"expected_revision_number": 2, "content": "同事补充的需求", "change_note": "补充"},
            )
            button("确认恢复").click()
            p.get_by_role("dialog", name="版本对比").wait_for()
            expect(p.locator("dialog")).to_contain_text("同事补充的需求")
            shot("conflict")
            p.locator("dialog").get_by_text("关闭", exact=True).click()
            assert api(doc)["current_revision_number"] == 3
            expect(p.locator(".restore input")).to_have_value("取回初稿")
            button("已核对第 3 版").click()
            button("确认恢复").click()
            expect(p.locator(".feature-header")).to_contain_text("第 4 版")
            assert api(doc)["content"] == "初始需求"

        check("restore", restore)

        def offline():
            p.goto(base + "/" + doc)
            button("评论").click()
            reply = p.get_by_label("添加评论")
            reply.fill("请确认验收进度")
            expect(p.get_by_text("暂无评论。")).to_be_visible()
            ctx.set_offline(True)
            button("发表评论").click()
            expect(reply).to_have_value("")
            reply.fill("下一条评论")
            ctx.set_offline(False)
            expect(p.locator("article.entry")).to_contain_text("请确认验收进度")
            expect(reply).to_have_value("下一条评论")
            assert len(api(doc + "/comments")) == 1
            shot("synced")

        check("offline", offline)

        def drafts():
            p.goto(base + "/" + doc)
            button("编辑文档").click()
            p.get_by_label("正文", exact=True).fill("上次编辑的交付安排")
            expect(p.get_by_text("草稿已保存在本机", exact=False)).to_be_visible()

            def delay(r):
                time.sleep(0.75)
                r.continue_()

            p.route("**/api/auth/me", delay)
            p.reload()
            expect(button("继续上次编辑")).to_be_visible()
            p.unroute("**/api/auth/me")
            p.goto(base + "/")
            p.locator(".queue").wait_for()
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="继续上次草稿").click()
            expect(p.get_by_label("正文", exact=True)).to_have_value("上次编辑的交付安排")
            p.get_by_label("修改说明").fill("核对")
            button("保存新版本").click()
            expect(p.get_by_text("已保存第 5 版")).to_be_visible()

        check("resume", drafts)

        def commands():
            p.goto(base + f"/project/{pid}/overview")
            p.locator(".ws").wait_for()
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="新建任务").wait_for()
            shot("commands")
            p.get_by_role("option", name="新建任务").click()
            p.locator('dialog input[maxlength="300"]').fill("新任务")
            p.keyboard.press("Escape")
            button("新建任务").click()
            expect(p.locator('dialog input[maxlength="300"]')).to_have_value("新任务")
            p.keyboard.press("Escape")
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="新建文档").click()
            expect(p.locator("form.formbox")).to_be_visible()
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="新建需求提案").click()
            expect(button("创建提案")).to_be_visible()
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="我的逾期任务").click()
            expect(p.get_by_label("工作队列", exact=True)).to_have_value("overdue")
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="最近项目").first.click()
            p.wait_for_url(base + f"/project/{pid}/overview")

        check("commands", commands)

        def kanban():
            p.goto(base + f"/project/{pid}/backlog")
            p.locator(".wrow").first.wait_for()
            p.get_by_placeholder("搜索标题、编号或内容").fill("实现：")
            p.locator(".waiting-links a").first.wait_for()
            button("切换看板").click()
            card = p.locator("article").filter(has_text="实现：发布计划").first
            expect(card).to_contain_text("tester")
            expect(card).to_contain_text("等待 #1")
            shot("kanban")
            card.locator(".prerequisite").click()
            p.wait_for_url(base + f"/project/{pid}/tasks/1")

        check("kanban", kanban)

        def project_cards():
            p.goto(base + f"/project/{pid}/kanban")
            p.get_by_label("包含未加入看板的 Story").check()
            p.locator(".kanban summary").first.click()
            card = p.locator(".subtask").filter(has_text="实现：发布计划")
            expect(card).to_contain_text("tester")
            expect(card).to_contain_text(date.today().isoformat())
            expect(card).to_contain_text("等待 #1")
            card.scroll_into_view_if_needed()
            shot("project-cards")

        check("project-cards", project_cards)

        def from_home():
            p.goto(base + "/")
            p.locator(".queue").wait_for()
            p.keyboard.press("Control+k")
            p.get_by_role("option", name="新建任务").click()
            p.get_by_role("option", name="协作体验检查").click()
            expect(p.locator('dialog input[maxlength="300"]')).to_have_value("新任务")
            p.keyboard.press("Escape")

        check("choose-project", from_home)

        def mobile():
            p.set_viewport_size({"width": 390, "height": 844})
            p.goto(base + "/")
            p.locator(".queue li a").first.wait_for()
            shot("mobile-home")
            p.goto(base + f"/project/{pid}/backlog")
            button("新建任务").click()
            dialog = p.locator("dialog")
            expect(dialog.locator('input[maxlength="300"]')).to_have_value("新任务")
            expect(dialog.locator("textarea").first).not_to_be_visible()
            button("展开描述、排期与指派").click()
            dialog.locator('[aria-label="所属 Story"]').select_option(str(sid))
            expect(button("保存")).to_be_in_viewport()
            shot("mobile-editor")
            button("保存").click()
            expect(dialog).not_to_be_visible()
            p.goto(base + f"/project/{pid}/backlog")
            button("新建任务").click()
            expect(dialog.locator('input[maxlength="300"]')).to_have_value("")
            shot("quick")

        check("mobile", mobile)
        log("failures", failures)
        browser.close()
        assert not failures
finally:
    client.close()
    server.terminate()
    server.wait(timeout=10)
