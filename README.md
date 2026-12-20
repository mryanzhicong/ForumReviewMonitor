# Discourse 论坛审核助手

**v2.0.0 · Windows x64 · 免安装**

监控多个 Discourse 论坛的待审核队列，发现新增项时发送提醒。默认站点为 openEuler 论坛。双击待审核项即可在浏览器中处理。

[快速开始](#快速开始) · [监控与提醒](#监控与提醒) · [统计与备份](#统计与备份) · [界面预览](#界面预览) · [开发指南](#开发指南) · [版本历史](#版本历史)

## 快速开始

1. 将 `ForumReviewMonitor-v2.0.0-win-x64.exe` 放到有写入权限的目录，双击运行。无需安装 .NET。
2. 打开 **设置**，填写论坛 HTTPS 地址，支持子目录。选择 Cookie 或 API Key。Cookie 请填写完整的 `名称=值`。
3. 点击 **验证认证**，成功后点击 **保存认证**。验证只检查访问权限，不保存配置或发送通知。
4. 点击 **启动监控**。如只需检查一次，点击 **立即检查**。

> **从 v1.x 升级**　先从托盘退出旧版，备份 EXE 旁的整个 `data` 目录，再把新版 EXE 放入原目录。程序会自动升级数据库并迁移旧 JSON 记录。回退前请恢复备份，旧版无法保留多论坛配置。

## 监控与提醒

| 项目 | 使用说明 |
| --- | --- |
| 多论坛 | 点击右上角 **新增**，逐站保存认证和推送设置。启动后检查所有已配置站点，跳过无凭据的站点。列表与看板显示当前站点，日志汇总所有站点。 |
| 通知渠道 | Windows 通知始终启用。可在 **设置** 中填写企业微信、钉钉或飞书机器人的 Webhook，测试后启用并保存。 |
| 检查间隔 | 默认每站 15 分钟，上轮检查结束后开始计时。检查失败时保留上次成功列表，认证失效时另发 Windows 通知。 |
| 重复提醒 | 单位为分钟，默认 0 关闭。各渠道按审核 ID 独立计时，重启后保留去重记录。 |
| 超时提醒 | 设置为 1–8760 小时，默认 0 关闭。从进入审核队列开始计算，缺失时从首次检测算起。达到阈值后，每个渠道提醒一次。 |
| 后台运行 | 点击关闭按钮默认隐藏到托盘，可改为直接退出。休眠期间暂停监控，唤醒后补查。 |

修改认证和推送前请先停止监控。**编辑现有论坛地址会清空界面中的凭据和机器人配置。** 检查间隔、提醒时间、主题和关闭行为均自动保存。

## 统计与备份

看板按首次检测的本地日期筛选，起止日均计入。导出范围与当前筛选结果一致。需要完整历史时，先点击 **全部**。

### 跨电脑合并

1. 在电脑 A 选择论坛，打开 **统计看板 → 导出统计**。跨电脑合并推荐 JSON，使用 CSV 时请保留未经表格软件重新保存的原件。
2. 在电脑 B 切换到同一论坛，点击 **导入统计**，核对目标地址、变更数量和冲突 ID。
3. 点击 **备份并合并**。若预览后本地数据已变化，请重新导入。需要补齐电脑 A 的记录时，再从 B 导出全部记录传回 A。

统计文件不含凭据、Webhook 或通知状态。迁移站点配置请使用 **设置** 页的配置导入导出，分享时选择脱敏导出。

<details>
<summary>合并规则与旧文件兼容</summary>

- 仅导入可信文件。新版校验论坛地址、端口和子目录。旧版 10 列 CSV 没有站点和时区，需手动确认来源和两台电脑的时区。
- 同站点按审核 ID 去重，保留最早检测时间并补齐缺失字段。状态冲突以较新观测为准，同一时刻优先待审。耗时优先使用服务端完成时间。两台电脑请保持系统时间准确。
- 冲突 ID 已计入新增、更新或跳过数量。同一审核流程中，非空标题和作者优先保留本地值，两端可能存在差异。
- 新版 JSON 和 CSV 保留时间精度及 UTC 偏移。单个文件最多 10 万条、33,554,432 个字符，超出时按日期分批导出。
- 取消或没有变更时不创建备份。备份失败会中止导入，写入失败会回滚。

</details>

### 补查与恢复

在 **统计看板 → 维护** 中操作，范围为当前论坛的全部记录，不受日期筛选限制。

- **重新补查完成时间**　将暂缓或达到重试上限的记录重新排队。本轮最多补查 5 条，其余随监控继续处理，不发送通知。
- **备份与恢复**　可立即备份。停止监控后，选择备份恢复本站全部统计。恢复前会自动备份当前数据，方便撤销。通知去重记录、配置和其他站点不受影响。

<details>
<summary>数据位置、备份保留与配置恢复</summary>

程序在 EXE 旁创建 `data` 目录。删除论坛仅移除配置和凭据，历史数据库仍保留。

| 文件 | 内容 |
| --- | --- |
| `settings.dat` | 认证和推送配置，使用当前 Windows 用户的 DPAPI 加密。换电脑或账号后需重新填写凭据。 |
| `monitor-*.db` | 每个论坛独立的 SQLite 数据库，保存审核统计、通知去重记录和提醒时间。 |
| `backups/` | 每站保留最近 10 份可验证的新版整库备份。旧版无标识备份不会自动清理，恢复时需确认来源。请勿重命名备份。 |
| `logs/` | 运行日志，单文件约 5 MB，保留 30 天。 |

配置读取失败时，首次保存前会把原文件复制到 `data/backups/settings-*.dat`。备份失败会阻止覆盖。恢复时请彻底退出程序，另存当前配置，再将可用的旧配置复制为 `data/settings.dat`，在原电脑和原 Windows 账号下打开。

数据库、备份和统计导出文件包含明文审核信息，日志含论坛地址。请限制访问，分享前检查内容。

</details>

## 界面预览

以下截图使用模拟数据，点击图片可查看原图。

| 待审核列表 | 统计看板 |
| --- | --- |
| [![待审核列表](docs/images/review-list.jpg)](docs/images/review-list.jpg) | [![统计看板](docs/images/statistics-maintenance.png)](docs/images/statistics-maintenance.png) |
| **设置** | **运行日志** |
| [![设置](docs/images/settings.jpg)](docs/images/settings.jpg) | [![运行日志](docs/images/logs.jpg)](docs/images/logs.jpg) |

## 开发指南

在 Windows 上安装 .NET 10 SDK，在项目根目录运行以下命令。

```powershell
.\build.cmd                # 构建、测试并发布 Windows x64 单文件
.\build.cmd -SkipPublish   # 仅构建和测试
.\build.cmd -PublishOnly   # 仅发布
```

发布目录为 `dist/win-x64/`。测试使用模拟 HTTP 响应和临时目录，不连接真实论坛或发送群消息。参见[构建脚本](scripts/build.ps1)和[验证记录](docs/VALIDATION.md)。

<details>
<summary>项目结构</summary>

```text
ForumReviewMonitor/
├── src/
│   ├── ForumReviewMonitor.App/          # WPF 桌面应用
│   │   ├── Assets/                      # 应用图标和 Logo
│   │   ├── Controllers/                 # 监控调度、配置管理和统计导入导出
│   │   ├── Infrastructure/              # 单实例、托盘、主题和应用元数据
│   │   └── Views/                       # 主窗口、页签和弹窗
│   └── ForumReviewMonitor.Core/         # 业务与数据层，不依赖 WPF
│       ├── Clients/                     # 论坛接口、响应解析和群机器人客户端
│       ├── Logging/                     # 运行日志
│       ├── Models/                      # 论坛配置、审核项和通知状态
│       ├── Services/                    # 监控、通知、统计和数据合并
│       └── Storage/                     # 配置加密、SQLite 存储和备份恢复
├── tests/
│   ├── ForumReviewMonitor.App.Tests/    # WPF 布局与交互测试
│   └── ForumReviewMonitor.Core.Tests/   # 业务逻辑、接口解析、数据迁移与调度测试
├── scripts/
│   └── build.ps1                        # 构建、测试和发布脚本
├── docs/
│   ├── images/                          # 界面截图
│   └── VALIDATION.md                    # 验证记录
├── ForumReviewMonitor.sln               # 解决方案
├── Directory.Build.props                # 共享构建配置和版本信息
├── build.cmd                            # Windows 一键构建入口
├── .gitignore
├── LICENSE
└── README.md
```

</details>

<details>
<summary>调度与补查规则</summary>

- 分页读取 `review.json?status=pending` 的全部审核类型。最多并发检查 4 个站点，同站不重叠，单站限时 3 分钟。
- 新增提醒先于历史补查。每站每轮补查最多 5 条，限时 10 秒。缺少详情或有效历史时自动尝试最多 3 次，重新入队后重置。
- 网络故障、超时、限流或服务器暂时不可用不消耗补查次数，受影响的记录至少等待 15 分钟后再自动重试。未取得服务端时间时保留本地观察时间。

</details>

**参考接口**　[Discourse 审核队列](https://github.com/discourse/discourse/blob/main/app/controllers/reviewables_controller.rb) · [飞书自定义机器人](https://open.feishu.cn/document/client-docs/bot-v3/add-custom-bot) · [钉钉自定义机器人](https://open.dingtalk.com/document/orgapp/custom-robot-access) · [企业微信群机器人](https://developer.work.weixin.qq.com/document/path/91770)

## 版本历史

| 版本 | 主要变化 |
| --- | --- |
| v2.0.0 | 多论坛监控、逐项提醒、统计合并与冲突预览、手动补查、备份恢复和配置保护。 |
| v1.7.1 | 补全服务端审核完成时间，优化耗时分布。 |
| v1.7.0 | 引入 SQLite、统计看板和 CSV 导出。 |
| v1.6 | 合并监控按钮，调整页签和设置布局。 |
| v1.5 | 增加列表分页、渠道切换和页内测试反馈。 |
| v1.2 | 增加渠道测试和认证结果提示。 |

© 2026 yanzhicong · [许可证](LICENSE)
