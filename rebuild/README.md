# AgentBoard 新版

Vue 3、TypeScript 和 ASP.NET Core 10 实现的协作工作台。新版在仓库内单独维护。日常工作通过同一个 .NET 服务访问，Vue 使用同源的 `/api` 和 `/hubs`。本轮以人工协作为交付范围，管理员助手及 Worker 相关代码已搁置。

## 用 Docker 在本机运行

在仓库根目录执行。Docker 会从源码编译 Vue 和 .NET，运行镜像使用同一个服务提供页面与 API。

```powershell
docker compose -f rebuild/compose.yaml up -d --build --wait
docker compose -f rebuild/compose.yaml ps
```

访问 `http://127.0.0.1:5128`。端口默认仅绑定本机，可以通过 `AGENTBOARD_REBUILD_PORT` 更改。Compose 项目为 `agentboard-rebuild`，业务库和会话密钥位于独立命名卷 `agentboard-rebuild_data`。重建容器后，同一数据卷上的新版账号可以继续登录。空库的第一位注册用户成为管理员。原版服务使用自己的端口与数据库。

```powershell
docker compose -f rebuild/compose.yaml logs --tail 100 web
docker compose -f rebuild/compose.yaml stop
docker compose -f rebuild/compose.yaml start
```

## 在 Windows 本地启动

从仓库根目录运行以下命令。需要 Node.js 22.12 或更高的受支持版本、npm 和 .NET 10 SDK。

```powershell
.\rebuild\start.ps1
```

启动脚本按锁文件安装依赖，编译前后端并在前台运行。打开 `http://127.0.0.1:5128`。按 Ctrl+C 结束。首次在空库中注册的用户将成为管理员。也可通过环境变量在首次启动前配置初始管理员。默认业务库和会话签名密钥保存在仓库的 `tmp/agentboard-rebuild/`。可用 `-Port` 和 `-DataDirectory` 指定其他端口和独立目录。

## 原版设计分析

| 原版位置 | 对用户或维护者的影响 | 新版处理 |
| --- | --- | --- |
| `src/frontend/src/app/app.ts` 和 `app.html` | 工作台导航、任务树、表单、检索和文档共用数千行组件。修改一个页面需要理解其他页面的状态与生命周期。 | Vue Router 管理深链接和返回路径。首页、项目工作区、文档、提案、账号及监控分模块维护。 |
| `src/frontend/src/app/home-shell/home-shell.html` 与 `home-shell.ts` | 首页搜索框仅有占位文本，项目在线数通过项目 ID 取模估算。用户难以判断数字是否代表真实项目状态。 | 首页显示可见项目和任务统计。工作队列和统计状态可进入实际记录，全局搜索支持键盘选择。 |
| `src/backend-fastapi/agentboard/features/projects/service.py` 的项目中心及 `ReadOnlyRepositories.GetCenterAsync` | 两处实现都会先读出符合范围的所有项目，再在应用内排序、截取一页。两者的归档和排序细节也有差异。 | 项目中心在数据库中按成员身份筛选、聚合、排序和分页。前端收藏保存项目 ID，显示前仍经过服务端鉴权。 |
| `src/frontend/src/app/api.service.ts` 的 `flushOfflineQueue` | 发起重放后立即清空队列；失败的写入很难核对。重试创建操作还可能出现重复记录。 | 支持的人工写入按账号存入 IndexedDB，联网后顺序提交。冲突和结果未知的写入保留供核对。 |
| 原版文档页面、历史版本和 Markdown 渲染集中在主应用 | 阅读长文、找章节、比较修订，以及从详情返回原筛选都要频繁切换上下文。 | 独立阅读器、列表 URL 筛选、章节锚点、文内查找、版本按需获取和后台线程差异计算组成完整浏览路径。 |

## 工作台与文档

- **我的工作台**提供分配给我、进行中、待评审、受阻和最近文档队列。支持跨项目任务、缺陷、Epic 和故事列表。项目中心支持搜索、排序、收藏、最近访问和批量归档/恢复。
- **项目工作区**包含项目成员、Epic、故事、任务、评论、附件、依赖、缺陷、看板和迭代。列表可保存筛选、分组、批量编辑及导出。任务详情与迭代都有可直接分享的地址。
- **文档中心**支持按项目、文件夹和内容等条件检索，保留列表筛选和页码。长文可使用目录、专注阅读、字号、文内查找和阅读位置。支持 Markdown 编辑、草稿、图片、评论、审批状态、版本差异与恢复。保存修订时携带基线版本号，其他人先保存会触发冲突处理。
- **人工协作和管理**包含需求提案、澄清、工单、通知、账号设置、项目成员权限、API 密钥、管理后台和审计日志。
- **运行监控**以请求编号关联结构化日志与最近请求，展示累计请求、5xx、平均延迟和近期 P95。管理员可以使用 OpenMetrics 端点采集直方图。各项指标的窗口、持久性与采集方法见 [数据与运行观测](backend/STORAGE.md)。

## 日常操作

- **今日待办**按浏览器本地日期计算。已逾期、今天到期、可以开始和我的受阻只统计指派给自己的未完成任务。待我评审按评审人统计。各组可以重叠，数量不能相加作为任务总数。选择分组后可在首页调整状态或截止日期，点击“查看全部”进入同一范围的完整列表。
- **快捷操作**使用 Ctrl+K 或 ⌘K，可以新建任务、文档或提案，恢复本机草稿，跳转至逾期任务、待我评审和最近项目。新建任务优先使用当前项目，其他页面先选择项目。
- **草稿**保存在当前浏览器，按账号分开。新建文档和任务可暂时关闭，重新进入后恢复。选择“丢弃草稿”会清空该份本机内容。手机上可展开排期与指派，底部保留保存入口。
- **版本恢复**会检查打开历史时的文档版本。若有新版本，先核对差异，再确认恢复。调用新版 `POST /api/documents/{id}/revisions/restore` 时需同时传入目标 `revision_number`、当前 `expected_revision_number` 和 `change_note`。已有客户端应同步升级。标题和正文均未变更时，保存修订返回现有文档和 HTTP 200。

## 代码入口

| 路径 | 职责 |
| --- | --- |
| `frontend/src/router.ts`、`App.vue` | 路由、登录恢复、主题、桌面和移动导航 |
| `frontend/src/home/`、`workspace/` | 我的工作台、项目检索和项目内工作项 |
| `frontend/src/features/`、`shared/` | 文档与提案、通知与管理，以及共用的网络和渲染组件 |
| `backend/Program.cs`、`RebuildModel.cs` | .NET 服务组合、认证、领域映射、数据库初始化和静态页面 |
| `backend/EndpointOverrides.cs` | 声明旧 .NET 路由由哪些新版控制器接管，避免两个处理器同时匹配一个请求 |
| `backend/Features/Workspace/`、`Features/Collaboration/` | 项目中心查询、跨项目工作项、文档、提案与澄清 |
| `backend/Monitoring/`、`frontend/src/operations/` | 结构化请求日志、持久审计、性能采集和管理员面板 |

后端复用仓库现有 .NET 领域实体、EF 映射和部分 API 控制器。新版独立承载用户会话和业务数据库。源码构建需要本仓库中的共享项目与 Mermaid 浏览器资源；发布目录可携带编译后的依赖和 Vue 静态文件独立运行。

## 当前交付状态

新版已在 Linux Docker 容器中执行本地联调，包括桌面和手机浏览器、数据卷重建恢复、日志和 OpenMetrics，以及向本地接收器投递带签名的 Webhook。真实 COS 上传、生产负载以及全量业务等价性仍待独立验收。数据库兼容、备份和迁移边界见[存储说明](backend/STORAGE.md)。

早期构建的 NuGet 还原日志中，复用的 .NET 依赖出现了 NU1903 高危提示，涉及 Microsoft.OpenApi、SQLitePCLRaw 和加密组件。这些共享依赖的升级与回归尚待处理。

## 复跑本地浏览器回归

准备好 Vue 构建产物、Debug 版后端和 Python 的 `httpx`、`playwright` 及 Chromium 后，在仓库根目录执行。脚本以临时端口和独立 SQLite 数据库启动本地服务，关闭时停止该进程。截图及结果保存在 `tmp/workspace-ux/` 下对应的运行目录。

```powershell
npm --prefix rebuild/frontend ci
npm --prefix rebuild/frontend run build
npm --prefix rebuild/frontend test
dotnet build rebuild/backend
python -B rebuild/backend-tests/workspace_ux.py
```

## 复跑 Docker 验收

下面的命令在独立内存数据库上创建测试用户和项目，默认演示库可继续使用。`smoke.py` 使用 Python 标准库；原版对照还需要安装仓库 FastAPI 依赖和 httpx。对照程序会在本机启动临时原版 API，并保存两端的响应差异。

```powershell
docker run --rm -d --name agentboard-rebuild-check -p 127.0.0.1:5130:8080 --tmpfs /var/lib/agentboard:rw,uid=1654,gid=1654,mode=0700 agentboard-rebuild:local
# 等容器 health 变为 healthy 后执行
python -B rebuild/backend-tests/smoke.py --native-url http://127.0.0.1:5130
python -B rebuild/verification/compare.py --native-url http://127.0.0.1:5130
docker stop agentboard-rebuild-check
```

结果保存在仓库根目录的 `tmp/rebuild-compare-*/comparison.json`。发现差异时对照程序返回非零，报告会分别列出原版响应、新版响应和新版未达预期的操作。接口清单覆盖与业务结果分别统计。管理员助手与 Agent 执行流程继续搁置。
