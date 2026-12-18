# 潮汐海斗

Windows 海克斯大乱斗统计助手。选一个英雄，就能查各轮海克斯胜率、双符文搭配、出装和技能加点。

**[国内下载 · Windows x64 ZIP](https://aramtide-1564379392.cos.ap-shanghai.myqcloud.com/tide/Tide.zip)** · [GitHub 备用 ZIP](https://github.com/zhaojiexi/tide-client/releases/latest/download/Tide.zip) · [单文件 EXE](https://github.com/zhaojiexi/tide-client/releases/latest/download/TideMayhem-win-x64.exe) · [发布记录](https://github.com/zhaojiexi/tide-client/releases) · [统计数据](https://github.com/zhaojiexi/tide-data)

国内链接无需登录。下载后完整解压，双击「潮汐海斗.exe」。压缩包和单文件版包含相同程序，压缩包另附中文说明。

[调试手册（0.1.9 和 0.1.10）](docs/debug-0.1.9.md)提供不开游戏也能做的检查、四选一支持范围和漏记排查步骤。

下图来自 0.1.9 客户端的离线自检。下载前请核对发布页版本，主分支可能包含尚未发布的功能。

![潮汐海斗主界面，示例为亚索的分轮胜率、组合、统计日期与更新入口](docs/screenshots/client.png)

## 打开和更新

请将程序放在固定的可写文件夹中，方便后续更新。需要 Windows 10/11 x64、.NET Framework 4.8 和 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。首次启动时，程序会把内置界面和统计解压到当前用户的本地缓存，无需单独下载数据包。

- **更新统计**　首页显示统计截止日、上游生成时间和本机上次成功检查的时间。点「检查数据更新」即可检查并加载新数据。关闭「启动时检查数据更新」后仍可手动检查。网络不可用时可继续使用本地统计。
- **更新客户端**　默认启动时后台检查正式版本。0.1.7 起优先从腾讯云 COS 下载，失败时回退至 [GitHub Releases](https://github.com/zhaojiexi/tide-client/releases)。发现新版后选择「更新并重启」，程序会校验项目签名、版本、文件长度和 SHA-256。新版启动失败并退出时，更新助手会尝试还原。重启会清空本局记录，建议在对局结束后操作。
- **开机启动**　从 0.1.6 起，首次打开时默认在当前用户的 Windows 启动文件夹创建快捷方式。下次登录 Windows 时会自动打开客户端。可在右上角齿轮 →「数据与设置」取消勾选「开机自动启动」。关闭或自行删除快捷方式后，同一用户配置下重启和升级都不会重新启用。移动 EXE 后可手动重开这个选项。重复打开客户端会唤回已有窗口。
- **收到托盘**　点击主窗口的 × 或按 Alt+F4，浮窗和本局记录会保留。左键点击 Windows 托盘里的潮汐海斗图标可恢复窗口，右键选择「退出潮汐海斗」可完全退出。图标可能在任务栏右侧的隐藏图标菜单里。
- **数据来源**　统计来自 [ARAMKit](https://aramkit.cn/zh-CN)。[tide-data](https://github.com/zhaojiexi/tide-data) 每 4 小时检查一次上游，统计截止日可能早于数据生成日期。客户端先读取本地数据，再检查腾讯云 COS 中的默认统计清单。镜像暂不可用时会尝试 GitHub Raw 和 jsDelivr。自定义统计仓库、离线选择和客户端升级相互独立。

## 查询和对比

1. 点「切换英雄」，输入中文名、称号、英文名或拼音首字母。可以查看综合数据，也可以切换到第 1 至 4 轮。
2. 点击符文名称查看各轮统计，点加号把三张候选放到一起比较。添加「已拿符文」后可查相关组合。搭配胜率采用上游实际收录的全阶段组合记录，缺失时保留单卡数据。
3. 「出装加点」可查看常出装备、核心三件套、鞋子和技能加点。悬停小窗最多显示 4 双至少有 1 万场记录的鞋子，按胜率降序排列，胜率相同时优先显示场次更多的鞋子。

### 命运之武器

点击「命运之武器」查看该英雄拿到符文后的首件装备胜率和场次。数据只包含 ARAMKit 收录的该英雄、该符文、该首件组合，缺少记录时显示「暂无专项记录」。首件统计覆盖所有轮次，切换轮次只改变单卡数据。不同装备的样本量有差异，胜率可结合场次参考。

选牌时，候选卡下方按胜率列出最多三件，胜率相同优先展示场次较多的装备。选中并记入「已拿符文」后，可在右上角小窗、符文推荐页和双符文搭配页继续查看，点击桌面端的「详情」或「全部」查看完整列表。

![亚索的命运之武器分轮胜率和首件统计](docs/screenshots/destiny.png)

## 局内浮窗

点击「局内浮窗」可以在游戏外预览备战席、三选一和右上角小窗。下图均为客户端模拟画面。按 Esc 可退出预览。

| 三选一与命运之武器首件推荐 | 右上角悬停小窗和本局已拿符文 |
| --- | --- |
| ![三张候选卡的独立胜率标签](docs/screenshots/cards.png) | ![亚索出装、加点、重新识别和已拿记录](docs/screenshots/panel.png) |

| 选人时尚未确认英雄 | 选中英雄后查看出装与加点 |
| --- | --- |
| ![悬停右上角的潮字，点击重新识别](docs/screenshots/lobby-waiting.png) | ![已识别亚索，换英雄后可以再次识别](docs/screenshots/lobby-selected.png) |

- 实战识别默认开启，可在「局内浮窗」关闭。推荐使用窗口或无边框模式，中文标题识别需要 Windows 简体中文 OCR。选人时标注备战席，进游戏后再次核对英雄。识别有误时可手动锁定英雄。
- 打开「实战识别」和「悬停小窗」后，前台的英雄联盟客户端和游戏窗口右上角都有入口。未确认英雄时显示「潮」，确认后显示头像。鼠标悬停展开小窗，移开约一秒后收起。普通大厅也保留入口，备战席没识别出来时仍可操作。
- 选好或交换英雄后可点「重新识别」，连续两次确认后显示资料。进游戏后还没确认英雄时，同一个按钮会重读游戏内头像。手动锁定英雄后，需切回「自动识别」才能重新检测英雄。
- 局内确认英雄后，「重新识别」用于重读三选一卡牌并核对漏记的符文。有组合统计时，候选卡旁额外显示匹配场次最多的一条搭配记录。
- 三选一和四选一会核对卡名与图标。图案相同时优先看完整名称，近似名称需要图标明确支持，图文明确冲突时留空。
- 局部刷新时按位置核对标题，保留没有换牌的已确认标签。备战席和选人卡下方直接显示英雄胜率，遇到漏读的短名称会自动补读。
- 从 0.1.10 起，如果「大腕」等名称被漏读，客户端会从原图中单独取出该格，放大到 1.25 倍重读一次。只有读出完整名称且图标能唯一确认时才补上。相同画面复用结果，点「重新识别」可刷新。
- 收起选牌面板不会直接记牌。客户端短暂核对图标变化，连续两次匹配同一张才记入。发现下一组完整候选、展开小窗或点击「重新识别」时，会对未确认的历史候选做短时复核。重开有重叠的候选组会撤销旧组的待核对记录。
- 有已关闭的完整候选组尚未确认时，把鼠标停在游戏底部的已拿符文图标上，等提示框显示完整名称。客户端每次悬停最多核对三次，图标和标题连续两次一致才补记。未读到完整候选、提示框被遮挡或版式不匹配时，可手动添加。
- 每局最多记录 6 张。可从「已拿符文 → 添加 → 上次候选」补记，也能点击已拿图标移除。本局手动移除的符文不会被自动补回。切出游戏保留记录，对局窗口关闭或点击「重置本局」后清空。
- 识别只处理前台游戏或选人窗口的局部画面，短暂保留的灰度图只用于本机核对。实战画面不会写盘或上传。程序不读游戏内存，不注入，也不替玩家选牌。缩放、遮挡、相似图标和版本差异可能导致漏记。测试使用合成画面，尚未验证实战准确率。

[Riot 开发者政策](https://developer.riotgames.com/docs/lol#game-policy) 禁止产品展示海克斯胜率。实战使用存在账号风险，建议仅使用预览。

## 本地维护

国内下载目录和同步流程见 [腾讯云 COS 部署与验证](docs/cos.md)。应用只包含公开域名和升级验证公钥。

- 双击 `scripts/build.cmd` 可在项目根目录生成并打开 `潮汐海斗.exe`。用 PowerShell 运行 `scripts/build.ps1 -Desktop` 只生成根目录 EXE。省略 `-Desktop` 时输出到 `bin`。正式发布使用 `scripts/publish.cmd`，需要原发布者的本机签名密钥。源码提交不会触发 EXE 发布。
- 主界面位于 `www`，窗口和数据更新由 `native/MainWindow.cs`、`native/Statistics.cs` 管理。浮窗识别与复核见 `native/GameOverlay.cs`、`native/HeldIconReader.cs`、`native/RecoveryHistory.cs`。
- `data` 下的清单与统计正文须成对更新。新包缺少召唤师技能或出门装时，仅在同一游戏版本使用内置补充数据，浮窗单独显示日期。用 Python 和 Pillow 运行 `scripts/assets.py`、`scripts/overlay_atlas.py` 和 `scripts/lobby_templates.py` 更新素材。
- 客户端沿用已有的 `%LOCALAPPDATA%\TideMayhemPreview` 配置。没有该目录时使用 `%LOCALAPPDATA%\TideMayhem`。运行 `--smoke-test` 使用独立的 `smoke-profile`，导出界面截图并在模拟目录验证启动开关。可运行 `tests/recovery-history.ps1`、`tests/held-recognition.ps1`、`tests/offer-icons.ps1` 和 `tests/held-tooltip.ps1` 进行离线测试。用 Windows PowerShell 运行 `tests/lobby-cards.ps1` 可验证两张和三张英雄卡的识别，运行 `tests/lobby-overlay.ps1 -ExePath <程序路径>` 可验证悬停、重试、换英雄、局部刷新和首件排序。

程序为独立第三方项目。游戏图标归 Riot Games、腾讯及原权利人所有，见 [素材说明](assets/NOTICE.txt)。浮窗交互参考 AramHex，许可见 [AramHex 许可](LICENSES/AramHex.txt)。[WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) 随程序包含 LICENSE 和 NOTICE。
