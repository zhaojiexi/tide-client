# 潮汐海斗

[下载 Windows x64 客户端](https://github.com/zhaojiexi/tide-client/releases/latest/download/TideMayhem-win-x64.exe) · [版本说明与校验值](https://github.com/zhaojiexi/tide-client/releases/latest)

潮汐海斗是 Windows 10/11 x64 上的独立海克斯大乱斗统计工具。可查看各英雄的海克斯胜率和场次、分轮次比较三张候选卡，并根据已拿的海克斯查询组合表现。选牌和补记由玩家手动操作。

本仓库 [tide-client](https://github.com/zhaojiexi/tide-client) 公开客户端源码和构建脚本。配套的 [tide-data](https://github.com/zhaojiexi/tide-data) 独立维护统计数据，每四小时检查一次上游更新。更新统计数据无需重新构建 EXE。

## 客户端升级

首次使用请把 EXE 放在自己有写入权限的文件夹中运行。0.1.1 及以前的用户需先手动下载一次新版，退出旧客户端，打开新版即可。首次发布的 EXE 没有 Windows Authenticode 证书。请使用本项目发布页核对文件名和 SHA-256。

从 0.1.2 开始，启动时会检查 GitHub Releases 的正式版本。看到「有新版本」后，可选择「稍后更新」或「更新并重启」。客户端先校验更新清单的项目 RSA 签名、程序长度、SHA-256 和版本，再在原位置替换程序。若新版启动失败并退出，更新助手会尝试还原旧版。启动检查和手动检查都在右上角「数据与设置」，可单独关闭程序检查。程序更新地址固定，修改统计仓库不会改变程序的下载地址。

收藏、筛选偏好、统计缓存和更新设置会保留。本局已拿和候选符文在重启后清空，建议打完一局再更新。版本检查失败时可继续使用当前程序，稍后重试或从发布页手动下载。

## 从源码构建

1. 在 `VERSION` 写入三段版本号，例如 `0.1.2`，保存文件。
2. 双击 `build.cmd`。编译器使用 Windows 的 .NET Framework 4.8，WebView2 SDK 已放在 `vendor` 中，编译可以离线进行。
3. 构建成功后自动打开客户端并关闭命令窗口。输入和程序都没变时，双击会直接切回已打开的窗口。需要重新构建时，脚本会先编译成功，再正常关闭同一路径的旧窗口、替换程序并重新打开。首次使用这个脚本时会重新构建一次。重启会清空本局选择，建议在对局结束后重建。

日常使用可以直接打开 `bin\潮汐海斗.exe`。本地构建无需发布密钥或 GitHub 登录。失败时窗口保留错误信息，日志位于 `bin\build.log`。运行 `bin\潮汐海斗.exe --smoke-test` 可在独立的 `smoke-profile` 目录生成启动日志和截图。正式版设置和缓存保存在 `%LOCALAPPDATA%\TideMayhem`。

## 维护者发布正式版

在原发布电脑和 Windows 账户下，提升 `VERSION`、更新 `RELEASE-NOTES.md`，提交并推送到本仓库的 `main`。安装 Python 3.10+ 和 Git，确认已登录对应的 GitHub 账号，双击 `publish.cmd`。脚本构建程序并签署更新清单，核对本地和远程提交后上传草稿。三份附件的长度和 SHA-256 全部一致才发布为正式版。如上传中断，可直接用原有构建产物运行 `python scripts/release.py --notes-file RELEASE-NOTES.md --publish` 续传。

签名公钥在 `native/update-key.xml`。私钥由 Windows 当前用户的 DPAPI 加密，仅保存在发布机的 `%LOCALAPPDATA%\TideMayhemPublisher\signing-key.dpapi`。请保留原用户配置和加密备份，不要把私钥提交到仓库。更换发布机或丢失密钥时，需要先解决签名密钥迁移问题。已发布的客户端不会信任一份全新的公钥。

## 维护入口

| 要修改的内容 | 文件 |
|---|---|
| 客户端版本 | `VERSION` |
| 页面、布局、图标、交互 | `www/index.html`、`www/style.css`、`www/mark.svg`、`www/app.js` |
| 窗口、资源加载、统计更新 | `native/Program.cs`、`native/MainWindow.cs`、`native/Statistics.cs` |
| EXE 图标和横幅 | `app.ico`、`assets/sky.png` |
| 内置数据 | `data/manifest.json` 和 `data/stats.json` |
| 重新打包 | `build.cmd`、`build.ps1` |

## 统计更新

首次打开时，客户端先显示内置统计，随后自动检查 [zhaojiexi/tide-data](https://github.com/zhaojiexi/tide-data)。已保存的仓库地址优先。右上角「数据与设置」可关闭启动检查，也可清空地址并保存，之后每次启动都会离线使用内置统计。要恢复默认更新，填入 `https://github.com/zhaojiexi/tide-data` 并保存。

针对公开 GitHub 仓库，客户端在启动检查或手动检查时并行读取 GitHub Raw 的两个分支地址和 jsDelivr 的清单，优先采用较新的批次。三个地址都指向同一仓库的 `main` 分支，缓存刷新时间可能不同。仅在发现新数据时下载统计正文，下载失败或校验不通过时再尝试其他地址。通过文件长度、SHA-256、版本和统计结构校验后才启用新包。网络不可用时可继续查看本地数据。

自建数据源也支持 GitLab 和极狐 GitLab 公开项目。请填写仓库首页，`main` 分支的 `data` 目录下应包含本项目格式的 `manifest.json` 和 `stats.json`，覆盖单符文、轮次、双符文、出装与加点统计。

要把最新统计一起打入新版 EXE，将数据项目的 `data` 文件夹中两个 JSON 一起复制到本项目的 `data`，再运行 `build.cmd`。打包会核对长度和 SHA-256。新添英雄或符文时，安装 Python 和 Pillow 后可运行 `python scripts/assets.py` 补齐缺图，再重新打包。已有图片保留，`--refresh` 可重新生成全部图标。

## 用法

切换英雄可用中文名、称号、英文名或拼音首字母搜索。选「综合」或指定轮次，点排行右侧加号比较最多三张。点「选它」记录本局符文，已指定第一至三轮时自动前进一轮。单独添加已拿符文可供中途补记。选「重置本局」会清空候选、已拿和轮次。各轮缺数据时显示综合记录，搭配数据按全阶段统计。

## 来源

对局统计、英雄名单、中文名称、海克斯稀有度与装备分类均来自 [ARAMKit](https://aramkit.cn/zh-CN)，按游戏版本整理。[使用条款](https://aramkit.cn/zh-CN/terms) 中列出了数据引用要求。游戏图标来自腾讯公开游戏素材，权利归原权利人所有，详见 `assets/NOTICE.txt`。横幅为本项目生成的原创场景。客户端代码和版本由本项目维护。

`vendor/webview2.nupkg` 来自 [Microsoft.Web.WebView2 1.0.4402.50](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50)，构建时校验 SDK 文件并随程序打入 LICENSE 和 NOTICE。缺少运行时的电脑可安装 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
