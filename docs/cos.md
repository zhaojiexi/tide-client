# 腾讯云 COS 部署与验证

本项目把国内下载放在单个存储桶的 `tide/` 目录。用户拿到固定的 `/tide/Tide.zip` 地址后，解压并双击「潮汐海斗.exe」即可。第一次发布前该地址可能尚无文件。

## 首次配置

1. 在 [COS 控制台](https://console.cloud.tencent.com/cos/bucket) 创建私有读写的标准存储桶。只需单 AZ，不要求自定义域名或 CDN。把默认域名写入根目录 `cos-domain.txt`，仅保留主机名。客户端构建和同步程序共用该配置。更换桶后要重新发布客户端。
2. 在存储桶的「权限管理」→「Policy 权限设置」→「图形设置」点击「添加策略」。选择「所有用户（可匿名访问）」→「指定目录」→「只读对象（不含列出对象列表）」。下一步选择允许，确认目录为 `tide/*`，操作只需 `GetObject`，条件留空。保持桶级私有读写。也可以在仓库根目录运行 `python scripts/cos_publish.py --policies bin/cos` 生成策略文件。使用 JSON 时，`bucket-read.json` 中的规则用于桶策略，请保留已有的其他规则。不要给匿名用户授权上传、删除或列举文件。详见[腾讯云图形化配置](https://cloud.tencent.com/document/product/436/18031)。
3. 在 [CAM 策略](https://console.cloud.tencent.com/cam/policy) 新建 `TideCosPublish`，只关联到仅编程访问的发布子用户。使用 `cam-publish-multipart.json` 可在 `tide/*` 下读写对象并管理分块上传任务。程序包按 1 MiB 分块并行传输，失败时尝试中止未完成的任务。基础策略 `cam-publish.json` 只允许读写对象，缺少分块权限时会退回普通上传，慢速网络下可能超时。两份 CAM 策略任选其一，都不能作为匿名下载规则。不要使用主账号密钥。
4. 在 [客户端仓库的 Actions Secrets](https://github.com/zhaojiexi/tide-client/settings/secrets/actions) 添加 `TIDE_COS_SECRET_ID` 和 `TIDE_COS_SECRET_KEY`，分别保存该子用户的 SecretId、SecretKey。不得将值写入工作流、配置文件、日志或聊天。数据仓库无须二次配置。
5. 在 [Sync Tencent COS](https://github.com/zhaojiexi/tide-client/actions/workflows/cos.yml) 选择 main，点击 Run workflow。首次执行不勾选 repair。缺少任一密钥时任务只会显示跳过提示，请查看日志内的 Verified 记录。

## 统计采集与同步

在 [Sync Tide statistics](https://github.com/zhaojiexi/tide-client/actions/workflows/statistics.yml) 选择 `main`，点击 **Run workflow** 可立即检查统计。定时计划为北京时间每天 00:17、04:17、08:17、12:17、16:17 和 20:17，实际开始时间取决于 GitHub 调度。

1. 采集任务从 `tide-data/main` 读取脚本，运行离线测试并采集统计。它只把两个公开的 JSON 文件交给下一步。
2. 写入任务在独立环境核对文件大小、内容和 SHA-256。只有数据仓库的提交未变化时才允许提交这两个文件。若中途有人更新了数据仓库，重新运行整个任务即可。
3. 写入成功后随即调用 `cos.yml` 的仅统计模式。即使 GitHub 没有新提交，也会核对腾讯云并补传缺少的批次。这个模式跳过客户端发布文件。单独的每小时同步仍会检查两个渠道。

写入任务使用独立的 SSH 部署密钥。把公钥添加到 [tide-data 部署密钥](https://github.com/zhaojiexi/tide-data/settings/keys) 并允许写入，私钥保存在 [tide-client Actions Secrets](https://github.com/zhaojiexi/tide-client/settings/secrets/actions) 的 `TIDE_DATA_DEPLOY_KEY`。这把密钥能写整个数据仓库，工作流只提交 `data/manifest.json` 和 `data/stats.json`。轮换时先添加新公钥和更新 Secret，验证写入任务成功后再移除旧公钥。采集任务不使用部署密钥，腾讯云密钥只交给镜像任务。

## 更新顺序

- 工作流在正式 Release 发布时和每小时第 47 分钟触发，也可以手动运行。GitHub 定时任务可能延后。仅推送源码不会打包、签名或发布 EXE。手动云端发布需要仓库所有者在受保护环境 `tide-release` 审批。正式发布完成后直接调用镜像任务，试运行不调用。原发布电脑仍可本地签名。
- 统计来自 `tide-data` 主分支，并与客户端内置统计按版本、日期和批次择新。提交前验证文件长度、SHA-256 和数据结构。正文压缩后存为 `tide/data/<sha256>.json`，服务端标注 gzip。先验证匿名下载，再更新 `tide/data/manifest.json`。同批次内容改变须递增采集修订号。
- 客户端只镜像 0.1.7 起已签名的正式发布。工作流校验公开清单签名、版本、EXE 长度与 SHA-256，按顺序上传版本目录内的程序、固定 ZIP、`tide/releases/tide-update.json`。旧版或未发布的本地构建不会被自动分发。
- 同批次不会重复上传。若正文被误删而清单仍在，勾选 repair 手动重发。无需向发布用户授予删除或列举存储桶权限。

## 验收与费用

用无痕窗口下载 ZIP，核实其中的程序版本和哈希与正式发布一致。检查数据清单日期，确认首页能读取新统计，关闭后重开仍可用。镜像尚未同步时，客户端可能显示上一次同步的批次。

公网下载和请求会产生费用。建议设置流量告警和账单预算，并查看 [腾讯云定价](https://buy.cloud.tencent.com/price/cos)。告警不会自动停止计费。公开目录内只能放可公开分发的文件。
