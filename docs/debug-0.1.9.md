# 潮汐海斗 0.1.10 调试手册（含 0.1.9 对照）

**先开潮汐海斗，不用开英雄联盟。** 没有游戏窗口时，桌面查询和浮窗预览可用，桌面右上角不会常驻一个游戏浮窗。首次排查先看第 1 节和第 2 节。实战显示海克斯胜率有账号风险，建议优先离线验证。

[下载 0.1.10](https://github.com/zhaojiexi/tide-client/releases/download/v0.1.10/Tide.zip) · [对照版 0.1.9](https://github.com/zhaojiexi/tide-client/releases/download/v0.1.9/Tide.zip) · [腾讯云国内下载最新版](https://aramtide-1564379392.cos.ap-shanghai.myqcloud.com/tide/Tide.zip) · [客户端源码](https://github.com/zhaojiexi/tide-client) · [统计仓库](https://github.com/zhaojiexi/tide-data)

## 1. 不开游戏先验收

1. 解压到可写目录，双击 **潮汐海斗.exe**。右键 EXE → 属性 → 详细信息，确认文件版本为 `0.1.10.0`。国内链接会随发布更新，复现旧版请下载指定版本。系统需要 Windows 10/11 x64、.NET Framework 4.8、WebView2 运行时。图文识别还需要 Windows 简体中文 OCR。
2. 选择 **亚索**，点「重置本局」，轮次选「综合」。点「局内浮窗 → 预览三选一」，查看中间的「命运之武器」和下方首件推荐。按 Esc 退出。预览使用模拟画面，能验证显示和排版，不能验证游戏窗口抓取。
3. 在「符文推荐」找到「命运之武器」并点名称。也可以从「已拿符文 → 添加」搜名称，添加后在右侧首件推荐点「详情」。检查单卡分轮胜率、首件胜率和场次。再打开「双符文搭配」和「局内浮窗 → 预览悬停小窗」，核对已拿记录。点「重置本局」应清空。
4. 换到 **厄运小姐** 验证多条记录，再换 **安妮** 验证空数据。只想测试显示时，可在「局内浮窗」关闭实战识别。开机启动在「数据与设置」单独控制。

| 内置样例 | 应看到的结果 |
| --- | --- |
| 亚索 | 破败王者之刃 62.55%（70,841 场），无穷饥渴 60.22%（47,373 场） |
| 厄运小姐 | 详情 6 件，浮窗最多 3 件。前三为无穷饥渴、破败王者之刃、风暴狂涌 |
| 安妮 | 有该符文的单卡统计，首件区显示暂无专项记录 |

样例来自 16.24 版、统计截至 2026-12-17、批次 `2026121703`。自动更新后数字可能变化。173 位英雄中 127 位有首件专项数据，共 215 条。首件数据来自 ARAMKit 对应英雄持有该符文时的首件记录，按胜率、场次降序排列，不混用普通装备胜率。切换轮次只影响单卡统计。

[三选一预览图](https://github.com/zhaojiexi/tide-client/blob/v0.1.9/docs/screenshots/cards.png) · [已拿小窗图](https://github.com/zhaojiexi/tide-client/blob/v0.1.9/docs/screenshots/panel.png) · [桌面详情图](https://github.com/zhaojiexi/tide-client/blob/v0.1.9/docs/screenshots/destiny.png)

## 2. 同时出现超过三张，分四种情况看

| 场景 | 0.1.9 和 0.1.10 的行为 |
| --- | --- |
| 一次弹出 3 或 4 张候选 | 实战支持两种布局。每个位置单独确认，标题模糊时该格可留空。「上次候选」最多保留 4 个识别出的名称。 |
| 同屏 5 张或更多候选 | 未适配。可能漏标或位置不对，不能把这种画面当成四选一。 |
| 本局已经拿了 4 至 6 个 | 支持去重记录，最多 6 个。桌面手动对比和离线选牌预览仍是 3 个位置。 |
| 候选同时能和多个已拿符文搭配 | 逐一匹配已有的双符文记录，浮窗显示匹配场次最多的一对，保留单卡胜率。没有三符文或更多符文的联合胜率，也不会把多组胜率相乘。 |

**四选一离线结果**　用「大腕、王冠之重、命运之武器、秘术冲拳」轮换四个位置，覆盖 720p、1080p、1440p。0.1.9 识别正确 44/48，漏掉的 4 个都是「大腕」。0.1.10 在同一组画面上识别正确 48/48。另用全部 235 个符文分别组成三卡、四卡画面，在同样三种分辨率下核对 1,410 个位置，正确数从 1,260 增至 1,263，仍有 147 个留空，两版均未出现错名。以上仅为合成图结果，尚无真实对局准确率。

**0.1.10 如何补读**　批量识别至少读到一个准确标题后，若其他卡位有字迹却未匹配到名称，客户端就从原图取出对应标题，居中放大到 1.25 倍，单独重读一次。每组卡牌最多等待 300 毫秒完成补读。补读出的全名和图标必须能唯一对应。重复、超时或图标不清时留空。同一画面不会连续补读。想再试一次可点击「重新识别」。

## 3. 有游戏窗口后，按场景排查

| 操作 | 正常表现 | 异常时先看 |
| --- | --- | --- |
| 打开大厅或选人界面，保持窗口在前台 | 右上角出现「潮」或头像，悬停展开 | 「局内浮窗」里的实战识别、悬停小窗是否开启。切出或最小化会隐藏 |
| 选中英雄，再交换一次 | 备战席有可识别的英雄时标出胜率，本人英雄连续两次确认后更新 | 未识别时点「重新识别」。已手动锁定时先改回「自动识别」 |
| 进入对局，弹出 3 或 4 张候选 | 各格上方标注单卡数据。有「命运之武器」时，其下方增加首件统计 | 先看右上角英雄是否正确。英雄已确认后点「重新识别」会刷新卡牌。记录具体缺的是哪一格 |
| 收起卡牌查看装备，再打开 | 仅收起不应记为已拿。重开的完整候选与旧组重叠时撤销对应待核记录 | 若误记，记录收起前后的候选和底部图标变化 |
| 确实选了一张 | 对比选牌前后的图标，连续两次确认后加入「已拿符文」 | 漏记时将鼠标停在底部对应图标上约 2 秒，等完整标题显示。仍未补记可用「添加 → 上次候选」或搜名称 |
| 切出、切回、结束对局 | 切出只隐藏浮窗，切回仍有记录。对局窗口关闭后清空本局 | 若只是切回大厅而游戏窗口仍存在，先确认窗口是否已关闭。也可手动重置 |

**悬停补记有前提。** 需要此前读到完整且稳定的候选组，选牌面板已经关闭，并且该组尚未确认。鼠标停稳后最多尝试 3 次，图标和提示框完整名称连续两次一致才记入。若四张只识别到三张，已识别卡仍可显示标签，但该组不会进入后续悬停复核。手动移除的符文本局不会自动补回。

**图标与名称并非总能唯一对应。** 候选卡先读取标题，再用图标核对。共用图案时靠完整名称区分，近似字需要唯一且明确的图标证据，明确冲突时留空。画面不变时复用结果。缺少中文 OCR、窗口被遮挡、界面布局变化或跨版本图标不匹配都可能漏识别。

## 4. 在另一台电脑继续调试

### 只有 EXE

在解压后的目录打开 PowerShell，运行下面两行。自检使用独立目录和模拟启动项，无需启动游戏。等进程退出后再看结果。

```powershell
$p = Start-Process -FilePath '.\潮汐海斗.exe' -ArgumentList '--smoke-test' -WindowStyle Hidden -Wait -PassThru
$p.ExitCode
```

返回 `0` 表示自检通过。查看 EXE 同目录的 `smoke-profile\smoke.log` 最后一轮，以及 `smoke.png`、`destiny.png`、`cards.png`、`panel-held.png`。日常运行不会生成这份自检日志，也不会自动把游戏截图保存到这里。

### 有源码

在 [客户端主分支](https://github.com/zhaojiexi/tide-client/tree/main) 下载源码或克隆到本机。进入含 `VERSION` 的目录。只调试不用发布密钥。双击 `scripts\build.cmd` 会构建并打开程序。若只想跑离线回归，在源码根目录的 PowerShell 中执行以下命令，构建结果放在 `bin`。

仅在确认源码可信后运行。下面的执行策略只对各自启动的 PowerShell 进程生效，不修改电脑的长期设置。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\lobby-overlay.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\offer-icons.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\held-tooltip.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\held-recognition.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\recovery-history.ps1
```

四卡轮换测试在 [v0.1.10 源码](https://github.com/zhaojiexi/tide-client/tree/v0.1.10) 的 `tests/offer-icons.ps1` 中。观察 `Four cards` 的识别和留空数，以及 `Short title 3018 recovered` 显示的「大腕」补回次数。不同系统可能第一遍就读对，补回次数可以是零。若显示 `OCR unavailable`，表示跳过了系统文字识别部分。

| 排查方向 | 从哪里看 |
| --- | --- |
| 桌面端手动对比、已拿、首件列表 | `www/app.js`、`www/style.css` |
| 前台窗口、选人、切换英雄、刷新和对局结束 | `native/GameOverlay.cs`、`native/LobbyReader.cs` |
| 卡牌位置、标题和图标冲突 | `native/CardReader.cs`、`native/OfferIconReader.cs` |
| 选牌前后对比、历史候选、提示框复核 | `native/HeldTracker.cs`、`native/HeldIconReader.cs`、`native/RecoveryHistory.cs`、`native/HeldTooltipReader.cs` |
| 角落小窗、候选标签和首件绘制 | `native/OverlayArt.cs`、`native/OverlayWindows.cs` |
| 统计和程序更新 | `native/Statistics.cs`、`native/ReleaseUpdater.cs`，分别检查[统计清单](https://aramtide-1564379392.cos.ap-shanghai.myqcloud.com/tide/data/manifest.json)和[客户端清单](https://aramtide-1564379392.cos.ap-shanghai.myqcloud.com/tide/releases/tide-update.json) |

**数据路径**　[ARAMKit](https://aramkit.cn/zh-CN) → [tide-data 采集器](https://github.com/zhaojiexi/tide-data/actions)（每 4 小时检查）→ [tide-client 镜像任务](https://github.com/zhaojiexi/tide-client/actions/workflows/cos.yml)（正式发布、每小时或手动触发）→ 腾讯云 COS → 客户端。国内源不可用时默认数据源会尝试 GitHub Raw 和 jsDelivr。更新数据无需重装，更新 EXE 需确认重启。原始字段为英雄的首件装备下 `augmentSpecific` 中 ID 为 `3081` 的记录，采集后存为 `heroes[英雄ID].destinyItems`，每行是装备 ID、胜率、场次。

**本机目录**　默认在 `%LOCALAPPDATA%\TideMayhem`，已有旧版目录时沿用 `%LOCALAPPDATA%\TideMayhemPreview`。其中 `data` 是统计缓存，`builds` 是解压资源。先记录主页统计日期和「数据与设置」中的来源，保留原目录，避免清缓存后丢失复现条件。

## 5. 遇到异常时复制这份记录

```text
程序版本 / 数据版本 / 统计截至日：
游戏分辨率 / 窗口或无边框 / Windows 缩放 / 游戏 HUD 缩放：
英雄 / 自动识别或锁定 / 轮次：
实际有几张候选，从左到右分别是：
浮窗标出了哪几格，哪格空白或错名：
是否收起过卡牌、刷新过候选、切出过游戏：
这局之前已拿 / 这次实际选中 / 软件最终记录：
重新识别、悬停图标后分别有什么变化：
能否复现，最短步骤：
```

如果方便，手动留三张原始分辨率截图，分别是候选全部展开、选完后底部图标、悬停后带完整标题的提示框。保留卡牌和窗口边缘供定位，分享前遮挡账号、聊天和其他个人信息。无需发送密钥、登录凭据或整个缓存目录。
