# 潮汐海斗

潮汐海斗是 Windows 10/11 x64 上的独立海克斯大乱斗统计工具。可查看各英雄的海克斯胜率和场次、分轮次比较三张候选卡，并根据已拿的海克斯查询组合表现。选牌和补记由玩家手动操作。

本仓库 [tide-client](https://github.com/zhaojiexi/tide-client) 公开客户端源码和构建脚本。配套的 [tide-data](https://github.com/zhaojiexi/tide-data) 独立维护统计数据，每四小时检查一次上游更新。更新统计数据无需重新构建 EXE。

## 自己发布 EXE

1. 在 `VERSION` 写入版本号，例如 `0.1.1`，保存文件。
2. 双击 `build.cmd`。编译器使用 Windows 的 .NET Framework 4.8，WebView2 SDK 已放在 `vendor` 中，编译可以离线进行。
3. 打开 `bin` 目录，双击 `潮汐海斗.exe`。复制这一份 EXE 就能在装有 Microsoft Edge WebView2 运行时的 Windows x64 电脑上使用。

制作新版时，先关闭正在运行的同路径 EXE。运行 `bin\潮汐海斗.exe --smoke-test` 可在独立的 `smoke-profile` 目录生成启动日志和截图。正式版设置和缓存保存在 `%LOCALAPPDATA%\TideMayhem`。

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

切换英雄可用中文、昵称或拼音首字母搜索。选「综合」或指定轮次，点排行右侧加号比较最多三张。点「选它」记录本局符文，已指定第一至三轮时自动前进一轮。单独添加已拿符文可供中途补记。选「重置本局」会清空候选、已拿和轮次。各轮缺数据时显示综合记录，搭配数据按全阶段统计。

## 来源

英雄与符文统计引用 [ARAMKit](https://aramkit.cn/zh-CN)，中文资料、稀有度及装备名称整理自 [AramHex 公开数据](https://github.com/czgreat/aramhex-data)，遵循 [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/deed.zh-hans)。游戏图标权利归原权利人所有，详见 `assets/NOTICE.txt`。横幅为本项目生成的原创场景。客户端代码和版本由本项目维护。

`vendor/webview2.nupkg` 来自 [Microsoft.Web.WebView2 1.0.4402.50](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50)，构建时校验 SDK 文件并随程序打入 LICENSE 和 NOTICE。缺少运行时的电脑可安装 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
