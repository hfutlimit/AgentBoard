# 数据与运行观测

新版 ASP.NET Core 服务使用 EF Core 和 SQLite。项目、成员、任务、文档、附件内容、通知、API 密钥和审计记录保存在同一个业务库。仓库内启动时，默认业务库位于 `tmp/agentboard-rebuild/agentboard.db`。独立发布时，默认数据目录为内容根目录的 `data`。长期保留的数据应指定独立持久化目录，并将该目录的写入权限授予服务账户。

| 环境变量 | 用途 |
| --- | --- |
| `Rebuild__DataDirectory` | 放置 SQLite 数据文件与本机签名密钥的目录。推荐使用绝对路径。 |
| `AgentBoard__Database__ConnectionString` | 覆盖业务库文件和 SQLite 连接参数。未指定时，服务使用数据目录中的 `agentboard.db`。 |
| `AgentBoard__Jwt__Secret` | 显式指定会话签名密钥，最少 32 个字符。未配置时，服务在数据目录中原子创建 `session.key` 并跨重启复用。 |
| `Rebuild__BootstrapAdmin__Username` 和 `Rebuild__BootstrapAdmin__Password` | 在空用户库中初始化管理员，两项配套使用。未设置时首位注册用户成为管理员。 |
| `AgentBoard__AllowRegistration` | 控制已有用户后的开放注册。 |
| `Rebuild__StatisticsCacheSeconds` | 项目统计缓存有效秒数，默认 60。业务写请求成功后使缓存失效。 |

首次启动会按当前 EF 模型建表，启用外键与 WAL。成员邀请、所有权转交、任务层级创建等跨表操作使用事务。项目导入接收 JSON 的 `tasks` 列表，返回成功项与逐项错误。项目与 Story 导出面向工作项交换。账户、所有权限、文档、附件和审计的完整备份需要备份数据库。

单机部署应将数据库与 `-wal`、`-shm` 文件放在同一台主机的持久化磁盘上。在线备份可使用 SQLite 的 `.backup` 命令创建一致性快照，同时保存 `session.key`，或在密钥管理系统中保留配置的会话签名密钥。恢复时停止服务，将快照恢复到目标连接串指定的位置并恢复对应密钥。备份与持久化数据库都含有敏感业务数据。

服务首次启动用当前 EF 模型建表，并在同一事务写入 SQLite 的 `application_id` 和 `user_version`。有本应用标记的 v1 数据卷会在一个事务内升级至 v2，保留修订作者、历史记录 ID 及索引，并支持原版没有作者信息的历史修订。升级失败时事务回滚。没有标记的旧库、旧开发库及其他版本需要先离线迁移。服务遇到未识别的标记会退出，保留原文件。

## 从旧库切换

离线入口 `tools/migrate_sqlite.py` 支持原版 SQLite、早期重建版 SQLite 和 MariaDB/InnoDB 只读连接。使用待切换版本发布出来的 `AgentBoard.Rebuild.dll`，迁移器通过 `--print-storage-schema` 获取该版本实际的建表 SQL。这个开关不会启动 HTTP 服务、后台投递、注册账户或创建常规运行目录。

下面的路径为示例，请指定实际的源库、目标文件、原附件目录和已构建 DLL。目标目录要预先存在，目标文件须为新文件。运行后如需回退，停止新服务，将连接串切回保留的旧服务及旧库。切换之后两个系统产生的数据应先人工核对。

```powershell
python -B rebuild/backend/tools/migrate_sqlite.py --source E:/data/legacy/agentboard.db --attachments E:/data/legacy/uploads --target E:/data/native/agentboard-v2.db --host-dll E:/deploy/agentboard/AgentBoard.Rebuild.dll
```

此前默认开发库的安全升级也使用同一入口。以上例的参数格式，将 `--source` 设为仓库的 `tmp/agentboard-rebuild/agentboard.db`，目标选择同目录尚不存在的 `agentboard-v2.db`。已迁入 SQLite 的附件会随业务库复制。成功后显式指定 `AgentBoard__Database__ConnectionString=Data Source=E:/Projects/AgentBoard/tmp/agentboard-rebuild/agentboard-v2.db`，并保留原 `Rebuild__DataDirectory` 或签名密钥使新版既有会话可继续使用。

MariaDB 模式需要迁移环境安装 `PyMySQL`。显式指定库、主机和只读账号，通过环境变量 `AGENTBOARD_MIGRATION_PASSWORD` 提供密码，通过 `--mariadb-ca` 提供 TLS CA 文件。工具开启只读、可重复读的一致快照，按批读取普通 InnoDB 表，在暂存目录生成 SQLite 快照，再走相同的逐表转换。迁移期间应保持源结构与磁盘附件稳定。正式切换前应暂停旧系统写入，避免快照时点之后的修改遗漏。账号需要能查看源库的表结构、视图、触发器、例程与事件元数据。

```powershell
python -B rebuild/backend/tools/migrate_sqlite.py --mariadb-database agentboard --mariadb-host db.example.internal --mariadb-user agentboard_reader --mariadb-ca E:/data/ca.pem --attachments E:/data/legacy/uploads --target E:/data/native/agentboard-v2.db --host-dll E:/deploy/agentboard/AgentBoard.Rebuild.dll
```

迁移会保留实体主键、已有密码哈希与 API 密钥摘要，逐表核对行数及已映射值。原版完成任务时生成的 episode_embedding、project_playbook、project_playbook_episode 记录会逐行迁入同名表并核对。原版附件需从源文件按文件名和长度补入。发现非空未映射表、未映射非空字段、必填值缺失、类型转换损失、重复键、外键或完整性错误、无法映射的视图和触发器时会终止。空的旧表、全空的旧字段、旧索引与 Alembic 元数据记入目标库的 `rebuild_migration_receipts`，便于追溯。生产中有定制扩展的数据可能需要先添加专门的映射。

暂存默认位于仓库根目录下的 `tmp/storage-migration`，退出时清理。只有全部检查完成后才通过文件系统硬链接原子发布新库，已有文件始终保留。暂存与目标需位于同一支持硬链接的文件系统，迁移部署到其他卷时可传 `--staging-root` 指定该卷上的临时目录。迁移工具负责业务库与原本存放在磁盘的任务附件。COS 对象、第三方系统以及已在其他执行节点上的工作文件需保留其原存储。

## 项目集成

Webhook 由项目负责人配置。全局 Webhook 由站点管理员配置，覆盖所有项目。事件数组为空时订阅所有受支持事件，非空数组按事件名精确匹配。Story 的创建、确认、完成和评论，以及已实现的任务评审操作，在业务成功后登记投递。后台用 HTTP POST 发送 JSON，独立记录每个接收端、最多尝试五次，保留近期投递记录七天。接收端可使用 `X-AgentBoard-Delivery` 为重试去重。配置了 secret 时，`X-AgentBoard-Signature` 是对原始 HTTP 请求体计算的 HMAC-SHA256 十六进制值，`X-AgentBoard-Timestamp` 与请求体共用同一个 UNIX 秒时间戳。

项目图片直传使用 `COS_SECRET_ID`、`COS_SECRET_KEY`、`COS_BUCKET` 和 `COS_REGION`。配置接口返回可用状态，凭证仅由服务端使用。当前上传支持 10 MiB 以内的 PNG、JPEG、GIF 和 WebP。项目成员可用持久图片引用重新获取 24 小时的签名读取地址。HTTP 签名计算使用 COS V5 的请求路径、主机名和时间区间。[腾讯云 COS 请求签名](https://cloud.tencent.com/document/product/436/7778)

## 指标与日志

服务把结构化 HTTP 日志写入标准输出，记录方法、路由模板、状态码、耗时及请求 ID。客户端可传 `X-Request-Id` 关联响应和后端日志。管理员面板读取 `GET /api/admin/telemetry`，提供进程累计请求数、服务端错误数、运行时长、平均耗时及最近最多 256 次请求的 P95。最近请求明细最多返回 50 条。

Prometheus 可通过 `GET /api/admin/telemetry/metrics` 抓取 OpenMetrics 1.0 文本。使用管理员账户签发的 `api:read` 密钥，凭据放在抓取器的 secret 文件中。示例适用于抓取器与 API 位于同一台机器的情况。

运行监控还展示审计队列中等待落库的条数、进程累计入库条数和入库重试次数。队列达到容量后会对生产者施加背压。OpenMetrics 中的 `agentboard_audit_queued`、`agentboard_audit_persisted_total` 和 `agentboard_audit_retries_total` 可用于观测审计积压。

```yaml
scrape_configs:
  - job_name: agentboard
    metrics_path: /api/admin/telemetry/metrics
    authorization:
      type: Bearer
      credentials_file: /run/secrets/agentboard_metrics
    static_configs:
      - targets: ["127.0.0.1:5128"]
```

`agentboard_http_requests_total` 和 `agentboard_http_request_duration_seconds` 采用 HTTP 方法、路由模板和状态码标签。计数器与直方图随单个服务进程重新启动而重置。项目 ID、用户、请求 ID 和业务文本均不会成为指标标签。
