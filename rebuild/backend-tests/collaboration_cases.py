"""Exercise project-scoped document management, revision history and manual proposal editing."""


def validate_collaboration(api, project, epic, token, outsider, admin):
    def read(path, expected=200, credential=token):
        return api("GET", path, token=credential, expected=expected)

    def post(path, data=None, expected=200, credential=token):
        return api("POST", path, {} if data is None else data, credential, expected)

    folder = post("/api/document-folders", {"project_id": project, "name": "评审资料"}, 201)
    doc = post("/api/documents", {
        "project_id": project, "folder_id": folder["id"], "title": "服务验收", "content": "初始规格"
    }, 201)
    path = f"/api/documents/{doc['id']}"
    assert read(path)["current_revision_number"] == 1
    read(path, expected=404, credential=outsider)
    post(path + "/revisions", {
        "expected_revision_number": 1, "title": "增加验收规范", "content": "修改正文", "change_note": "编辑"
    }, 201)
    post(path + "/revisions", {"expected_revision_number": 1, "content": "过期内容", "change_note": "冲突"}, 409)
    same = post(path + "/revisions", {"expected_revision_number": 2, "content": "修改正文", "change_note": "无变化"})
    assert same["current_revision_number"] == 2
    post(path + "/revisions/restore", {"revision_number": 1, "expected_revision_number": 1, "change_note": "过期恢复"}, 409)
    assert read(path)["content"] == "修改正文"
    restored = post(path + "/revisions/restore", {"revision_number": 1, "expected_revision_number": 2, "change_note": "恢复初稿"})
    assert (restored["title"], restored["content"], restored["current_revision_number"]) == ("服务验收", "初始规格", 3)
    revisions = read(path + "/revisions")
    assert [v["revision_number"] for v in revisions] == [3, 2, 1]
    assert revisions[0]["restored_from_revision"] == 1
    patched = api("PATCH", path, {"content": "PATCH revision"}, token)
    assert patched["current_revision_number"] == 4
    post(path + "/revisions", {"expected_revision_number": 3, "content": "stale", "change_note": "old"}, 409)
    api("PATCH", path, {"expected_revision_number": 3, "title": "stale"}, token, 409)
    assert read(path + "/revisions/4")["content"] == read(path)["content"] == "PATCH revision"
    comment = post(path + "/comments", {"content": "验收评论"}, 201)
    assert read(path + "/comments/count")["count"] == 1
    api("PATCH", f"/api/document-comments/{comment['id']}", {"content": "已核对"}, token)
    api("DELETE", f"/api/document-comments/{comment['id']}", token=token)
    api("DELETE", f"/api/document-folders/{folder['id']}", token=token)
    assert read(path)["folder_id"] is None

    proposal = post("/api/proposals", {
        "project_id": project, "title": "整理验收计划", "content": "分组评审", "target_epic_id": epic
    }, 201)
    path = f"/api/proposals/{proposal['id']}"
    read(path, expected=404, credential=outsider)
    edited = api("PATCH", path, {"title": "分组验收", "content": "人工核对条目"}, token)
    assert edited["title"] == "分组验收" and edited["content"] == "人工核对条目"
    assert proposal["id"] in [p["id"] for p in read(f"/api/proposals?project_id={project}&q=人工核对")]
    cancelled = api("PUT", path + "/status", {"status": "cancelled"}, token)
    assert cancelled["status"] == "cancelled"
    api("DELETE", path, token=token)
    read(path, expected=404)
