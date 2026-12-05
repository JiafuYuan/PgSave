# PgSave

[![ci](https://github.com/JiafuYuan/PgSave/actions/workflows/ci.yml/badge.svg)](https://github.com/JiafuYuan/PgSave/actions/workflows/ci.yml)

跨平台 PostgreSQL 备份 / 还原工具。Windows 与 Linux 桌面端，基于 .NET 10 + Avalonia；附带一个可放进 cron / 计划任务的命令行版本。

核心思路：**备份不是一个裸 dump 文件，而是一个自描述备份包**——数据文件旁边恒有一份 `manifest.json`，记录 SHA-256、大小、耗时、服务端版本、完整命令与状态。于是「这份备份能不能用」「是谁在什么时候用什么参数备的」都能自证，还原前还能先校验再动手。

## 功能

| 能力 | 说明 |
| --- | --- |
| 连接与勾选 | 填主机/端口/用户/密码 → 测试连接 → 列出实例上所有库，**复选框勾选**要操作的数据库，支持搜索、全选、反选 |
| 备份 | 四种格式（custom / directory / plain / tar），zstd/gzip/lz4 压缩，directory 可并行；按勾选逐库执行 |
| 还原 | 从备份仓库勾选多份备份 → 逐条映射目标库名 → 还原；支持先清理、重建库、并行 |
| 完整性校验 | 备份完成即算 SHA-256；还原前自动校验，不一致直接中止 |
| 目标服务器 | 可还原到当前连接，也可指定另一台（迁移场景） |
| 备份仓库 | 磁盘占用与按库统计；保留策略先预览再执行；勾选删除单份备份（全部二次确认） |
| 定时备份 | 应用内常驻调度（每天 / 每周 / 每 N 小时），关窗口收进托盘仍继续运行；另提供 CLI 供系统级计划任务调用 |
| 保留策略 | 每个库「最近 N 份 + 天数窗口 + 日/周/月/年快照」取并集，最新一份永远保留 |
| 并发保护 | 备份根目录级进程锁，桌面端与计划任务同时触发时会互相等待/拒绝，避免写坏同一份备份 |
| 安全闸门 | 目标库非空必须显式确认；重建数据库二次确认；密码不落盘、不进命令行 |

## 界面

**单页工作台**：连接参数、数据库勾选常驻在页面上方与左侧，备份 / 还原 / 备份仓库 / 定时任务在同一页内切换分区——不用来回跳页，连接和勾选始终在眼前。

![工作台](docs/screenshots/workspace.png)

备份仓库：磁盘占用、保留策略预览与执行、勾选删除，都在同一个分区里。

![备份仓库](docs/screenshots/repository.png)

设置单独一页：默认目录、pg 客户端位置、默认格式与托盘行为。

![设置](docs/screenshots/settings.png)

## 安装

**方式一：免安装（推荐给最终用户）**

下载对应平台的发布包，双击运行：

- Windows：`PgSave.exe`（自包含单文件，无需安装 .NET）
- Linux：`./PgSave`（自包含单文件）

程序只依赖目标机上已有的 **PostgreSQL 客户端工具**（`pg_dump` / `pg_restore` / `psql`）。没装的话：

```bash
# Debian / Ubuntu
sudo apt install postgresql-client
# RHEL / Fedora
sudo dnf install postgresql
# macOS
brew install postgresql@17
# Windows：装 PostgreSQL 时勾选 Command Line Tools，或用 winget
winget install PostgreSQL.PostgreSQL.17
```

程序会自动在 PATH 与常见安装目录（`C:\Program Files\PostgreSQL\*\bin`、`/usr/lib/postgresql/*/bin` 等）里找版本最高的客户端；找不到时在界面上指定 bin 目录即可。

**方式二：从源码运行**

```bash
dotnet build
dotnet run --project src/PgSave.Desktop        # 桌面端
dotnet run --project src/PgSave.Cli -- --help  # 命令行
```

## 使用

所有操作都在同一个工作台上完成：

1. **连接**：上方连接条填参数 → 「测试连接」。成功后左侧自动列出全部数据库。
2. **勾选**：左侧列表勾选要处理的库（支持搜索 / 全选 / 反选）；右侧四个分区共用这份勾选。
3. **备份**（分区一）：选输出目录、格式、压缩、并行度 → 「开始备份」。任务区逐库显示状态、体积与耗时。
4. **还原**（分区二）：选备份目录 → 刷新 → 勾选备份 → 确认目标库名 → 「开始还原」。目标库非空时会弹确认。
5. **备份仓库**（分区三）：看磁盘占用与按库统计 → 填保留策略 → 「预览影响」 → 「执行清理」；也可勾选单份备份直接删。
6. **定时任务**（分区四）：新建任务，选频率与数据库 → 保存。到点自动执行；关窗口会收进托盘继续跑。

右上角「设置」是独立页面：默认备份目录、pg 客户端位置、默认格式/压缩、托盘行为。

## 备份格式与版本兼容

**产物是什么？** 默认 `custom`（`pg_dump -Fc` 的二进制归档，文件名 `data.dump`），不是纯 SQL 文本。想要 SQL 就把格式切成 `plain`，产物是 `data.sql`（可选 `.gz` / `.zst`）。

| 格式 | 产物 | 适用 |
| --- | --- | --- |
| custom（默认） | `data.dump` | 体积小、可选择性还原、支持 zstd |
| directory | `data/` | 大库，可并行 |
| plain | `data.sql[.gz]` | 需要人看 / 手工执行 |
| tar | `data.tar` | 兼容老工具链 |

**跨版本怎么办？** 这是逻辑备份，不是物理文件，所以不会被版本锁死，但有两条硬规则：

1. `pg_dump` 不能连接比自己更新的服务端——备份机上装的客户端要 ≥ 源库版本。
2. `pg_restore` 不能读比自己新的归档——还原机上装的客户端要 ≥ 归档来源版本。

高版本客户端读低版本归档是允许的。所以「17 备份 → 用 17 的 pg_restore 还原到 16 服务器」通常可行，但**目标服务端版本低于来源时**可能因新语法、系统表差异报错，官方建议恢复到同版本或更高版本。

程序的闸门：

- 客户端低于备份来源 → **直接阻断**并说明原因（CLI exit 3 / 界面红色提示）。
- 目标服务端低于来源 → **警告但放行**（有时确实能成功，由你决定）。

跨大版本迁移更稳的路径是 `pg_upgrade` 或逻辑复制；dump 适合小库、跨机器拷贝与容灾。

## 定时备份

**应用内调度**：任务保存在 `%APPDATA%\PgSave\settings.json`（Linux 为 `~/.config/PgSave`）。关闭窗口会**收进系统托盘继续计时**，托盘右键菜单里可以「显示主窗口 / 立即备份当前勾选 / 退出」。托盘不可用的桌面环境下关闭窗口即退出，此时请改用下面的 CLI 方案。

**系统级计划任务**：不依赖应用开启，调用 CLI。桌面端与计划任务共用同一把目录锁，即使同时触发也不会写坏同一份备份（后到者会提示目录被占用）。

Windows（任务计划程序）：

```powershell
$action  = New-ScheduledTaskAction -Execute "C:\PgSave\pgsave.exe" `
  -Argument "backup --out D:\backups\pg --db shop,audit --host 127.0.0.1 --port 5432 --user postgres"
$trigger = New-ScheduledTaskTrigger -Daily -At 2:30am
Register-ScheduledTask -TaskName "PgSave backup" -Action $action -Trigger $trigger -RunLevel Highest
```

Linux（systemd timer）：

```ini
# /etc/systemd/system/pgsave-backup.service
[Unit]
Description=PgSave backup
[Service]
Type=oneshot
User=postgres
Environment=PGPASSWORD=***
ExecStart=/opt/pgsave/pgsave backup --out /var/backups/pg --db shop,audit --pg-bin /usr/lib/postgresql/17/bin
```

```bash
sudo systemctl enable --now pgsave-backup.timer
```

密码走 `PGPASSWORD` 环境变量或 `~/.pgpass`，不要写进任务定义。

## CLI

```bash
pgsave backup  --out DIR --db shop[,audit] [--all] [--format custom|directory|plain|tar] \
               [--compress zstd:3] [--jobs N] [--host H] [--port P] [--user U] [--pg-bin DIR]
pgsave restore --out DIR (--db shop | --backup ID) [--target-db NAME] [--clean] [--drop-db] \
               [--yes] [--skip-verify] [--host H] [--port P] [--user U]
pgsave list    --out DIR [--db shop]
pgsave verify  --out DIR (--all | --backup ID | --db shop)
pgsave prune   --out DIR [--keep-last 7] [--keep-weekly 4] [--db shop] [--yes] [--dry-run]
```

密码默认读环境变量 `PGPASSWORD`（`--password-env` 可改名），从不进入命令行参数。

退出码：`0` 成功 / `1` 一般错误 / `2` 用法错误 / `3` pg 命令失败 / `4` 安全拒绝 / `5` 校验未通过——便于监控接入。

## 备份包结构

```
backups/
└── shop/
    └── 20261205T075933Z-1e4841/
        ├── data.dump
        └── manifest.json
```

```json
{
  "schema": 1,
  "id": "20261205T075933Z-1e4841",
  "database": "shop",
  "created_at": "2026-12-05T07:59:33Z",
  "status": "ok",
  "format": "custom",
  "compression": "zstd:3",
  "data_path": "data.dump",
  "size_bytes": 163936,
  "duration_seconds": 0.4,
  "server_version": "17.7",
  "server_version_num": 170007,
  "checksum": "sha256:...",
  "checksum_scope": "file",
  "argv": ["--host", "127.0.0.1", "...", "shop"]
}
```

- `status` 依次是 `running` → `ok` / `failed`，断电或崩溃会留下 `running`，一眼可辨。
- `directory` 格式的 `checksum_scope` 为 `tree`（按相对路径排序聚合，与文件顺序无关）。
- 字段名与既有 Python 版逐字一致，两套实现可以互读同一个备份目录。

## 项目结构

```
PgSave.sln
.github/workflows/ci.yml  两平台构建 + 测试 + 单文件发布
src/
  PgSave.Core/      引擎（无 UI 依赖）：工具定位、进程封装、备份/还原、清单、保留策略、调度、并发锁
  PgSave.Desktop/   Avalonia 桌面端（MVVM，CommunityToolkit.Mvvm），Assets 下为生成的图标
  PgSave.Cli/       命令行薄壳，复用同一个 Core
tests/
  PgSave.Core.Tests/  45 项单元测试（命令构建、保留策略、调度计算、清单读写、并发锁）
scripts/
  publish-win.ps1 / publish-linux.sh   单文件发布
  e2e-temp-cluster.sh                  用临时集群跑端到端
  make-icon.py                         生成多尺寸 ICO
```

## 开发

```bash
dotnet build
dotnet test
dotnet publish src/PgSave.Desktop -c Release -r win-x64 --self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/win
```

CI（`.github/workflows/ci.yml`）在每次 push / PR 上跑：Windows 与 Linux 各构建一次并跑单测，随后分别产出 `win-x64`、`linux-x64` 的自包含单文件并上传为 artifact。

Linux 上发布建议在 Linux 机器执行（原生库按目标平台构建）。Linux 若中文显示为方块，安装字体：`sudo apt install fonts-noto-cjk`。

## 已知边界

- `--jobs` 并行只对 `directory` 格式生效（`pg_restore -j` 的限制），其它格式会提示并忽略。
- `plain` 格式不支持逐对象清理与筛选，需要干净还原请用「重建数据库」。
- 进度是按输出体积估算的（`pg_dump` 不提供百分比），显示「已写入 / 耗时」而非假精确。
- 密码不保存；需要免交互时用 `PGPASSWORD` 或 `~/.pgpass`。
- 应用内定时任务依赖进程常驻；若托盘不可用（某些精简桌面环境），关闭窗口会直接退出，此时请改用 CLI + 系统计划任务。

## License

MIT
