# 开发、打包与验证

[返回首页](../README.md) · [使用指南](guide.md)

## 环境要求

| 用途 | 要求 |
| --- | --- |
| 构建 | Windows、.NET 10 SDK，或具备相应 .NET/WPF 工具链的 Visual Studio |
| 运行框架依赖版 | Windows、.NET 10 Windows Desktop Runtime |
| 实时数据 | 本机英雄联盟客户端已打开并登录 |
| 可选图标更新 | Python 3 与 Pillow |
| 可选接口脚本 | PowerShell 7 |

两个 C# 项目均使用 `net10.0-windows`。`LCU_API` 通过 NuGet 引用 `Microsoft.Data.Sqlite` 10.0.12，发布目录自带 SQLite 运行库，无需安装数据库服务。正常读取本机 LCU 不需要 Riot 开发者密钥。

## 获取、构建与运行

```powershell
git clone https://github.com/885056928/LOLHelper.git
cd LOLHelper

dotnet build './英雄联盟助手.sln' -c Release
./Main/bin/Release/net10.0-windows/Main.exe
```

保持英雄联盟客户端登录，助手会自动连接。左侧快捷开关依次控制自动接受、游戏内强化评级、自动点赞和自动开始；自动点赞默认开启，可随时取消；自动开始默认关闭，需要自行勾选。左侧依次为个人概览、个人战绩、对局分析和图标资料。对局分析入口在英雄选择、加载及游戏中可用。

分发目录版时请保留构建输出目录的全部文件，包括 `Assets/Icons`。不要只复制 `Main.exe`。

```powershell
# 框架依赖发布；目标机器仍需安装 .NET 10 Windows Desktop Runtime
dotnet publish Main/Main.csproj -c Release -o ./publish

# 仅生成 Windows x64 自包含目录，目标机器无需安装 .NET
dotnet publish Main/Main.csproj -p:PublishProfile=Windows-x64 -o ./publish/win-x64
```

### 一键生成 Windows x64 发布包

在仓库根目录双击 `Publish.cmd`，或在 Windows PowerShell 中运行 `.\Publish.ps1`。脚本从 `Main/Main.csproj` 读取版本，使用当前工作目录的源码构建，包含未提交的修改。正式发版前请核对工作区。

每次构建使用独立的 `publish/LOLHelper-v<版本>-win-x64-<时间戳>/` 目录。只有目录版和单文件版分别通过离线自检，脚本才会生成 ZIP 和 SHA-256 清单。

| 输出 | 用途 |
| --- | --- |
| `LOLHelper-v<版本>-win-x64.exe` | 单文件启动，包含运行时、图标、SQLite 和 OCR 脚本 |
| `LOLHelper-v<版本>-win-x64.zip` | 完整目录和文档，解压后运行根目录的 `Main.exe` |
| `SHA256SUMS.txt` | 两份发布文件的 SHA-256 校验值 |
| `check-directory/`、`check-single/` | 分别保存自检报告和截图，供开发者检查，不随包分发 |

程序按文件路径读取图标并启动 OCR 脚本，所以单文件版启用了 `IncludeAllContentForSelfExtract`。使用 .NET 11 SDK 时可能看到 `NETSDK1244` 兼容模式提示。首次启动会释放文件，请确保当前用户的临时目录可写。

## 项目结构

解决方案始终只包含两个项目：

```text
LOLHelper/
├─ 英雄联盟助手.sln
├─ Main/                         # WPF 入口与 MVVM 界面
│  ├─ ViewModels/                # 页面状态、命令及任务生命周期
│  ├─ Views/                     # 分析、历史详情、图标资料等视图
│  ├─ Themes/Theme.xaml          # 共享主题和窗口模板
│  ├─ Assets/                    # 本地图标、目录说明、图标字体
│  └─ Diagnostics/               # 离线自检与只读探测
├─ LCU_API/                      # 客户端接口、数据来源及模型
│  ├─ LcuConnectionDiscovery.cs  # 发现客户端连接参数
│  ├─ LcuClient.cs               # 类型化 API 调用
│  ├─ LcuJson.cs                 # 响应解析与参与者归属
│  └─ Models.cs
├─ tools/                        # 图标下载与说明检查
├─ Test-RiotApis.ps1             # 可选 PowerShell 只读接口检查
├─ Test-RiotApis.Tests.ps1
├─ DESIGN.md                     # 视觉约定
└─ UX-CONTRACT.md                # 界面行为约定
```

本地客户端接口集中在 `LCU_API`，可选的 AI 点评由 `Main` 中的 `ReviewAiClient` 请求用户配置的服务。ViewModel 按“属性、命令、方法”组织，纯视图行为保留在 code-behind。

应用图标采用原创炭灰圆角底板、翡翠绿峡谷盾形和金色数据折线，与界面配色一致。PNG 源图位于 `Main/Assets/AppIcon/app-icon.png`；`app.ico` 包含 16、20、24、32、40、48、64、128、256 像素版本，嵌入 EXE 与 WPF 共享窗口样式，用于程序文件、任务栏与窗口切换。图案由内置 imagegen 生成，设计提示为“英雄联盟数据助手，原创绿色峡谷盾形搭配金色统计折线，炭灰圆角底板，无文字，透明外围，小尺寸清晰”。

## 验证与离线演示

```powershell
# 离线行为自检，不发送真实接受、返回房间或开始匹配请求
dotnet Main/bin/Release/net10.0-windows/Main.dll --self-test self-test-result.txt

# 双方卡片布局离线演示，不连接客户端
dotnet Main/bin/Release/net10.0-windows/Main.dll --demo --analysis-full

# 演示主窗口，不连接客户端
dotnet Main/bin/Release/net10.0-windows/Main.dll --demo --page 0

# 导出最小窗口演示图，--page 1 为个人战绩，--page 3 为图标资料
dotnet Main/bin/Release/net10.0-windows/Main.dll --snapshot overview.png --page 0 --width 1000 --height 680

# 演示独立选人分析窗口
dotnet Main/bin/Release/net10.0-windows/Main.dll --demo --analysis

# 真实客户端只读探测。MatchDiagnostics 记录最近一局的录像配置和元数据状态、
# 时间线来源及帧、事件、分路数量。可选接口失败时单独记录错误类型。
# 不下载或播放录像，不请求 AI，不输出登录凭据、账号或对局标识。
dotnet Main/bin/Release/net10.0-windows/Main.dll --probe live-probe.json

# 仅检查并更新用户资料库，不打开窗口、不发送游戏操作；需客户端登录
dotnet Main/bin/Release/net10.0-windows/Main.dll --update-icons icon-update-result.json

# 图标说明离线检查
python tools/test_icon_descriptions.py

# PowerShell 接口脚本离线测试
pwsh -File ./Test-RiotApis.Tests.ps1
```

WPF 自检使用临时库和模拟响应检查选人对位视角、样本门槛、分路与禁用过滤、版本校验、符文专页写入及备份恢复、本局强化记录、组合门槛、英雄与补丁匹配、过期降级、单卡刷新、重连与换局、自动标签与规则开关、旧版设置兼容、高级查询的日期和数值边界、同名及改名玩家、同队与对阵统计、个人分析的样本覆盖、滚动胜率、排位队列隔离、分路归属、跨日和跨周分组、图表定位、战绩补全、迟到的强化及胜点、只读探测、设置持久化、备注检索、备份冲突和跨账号拒绝，覆盖历史遭遇去重、备注保存和删除、切号隔离、疑似组队阈值、贡献图表和缺失统计、最小窗口下的概览和快捷开关、胜负格跨页定位、最近对局详情、离线分类入口、资料说明滚动复位，以及资料库首次/同版本跳过/新版本重建、目录不同步、缺图回退、图片损坏修复、失败/取消保留旧版本、跨实例热刷新、路径边界和公网凭据隔离，以及游戏版本接口、简短版本/完整悬停、刷新/错误/取消/连接替换/断连清空/演示与最小窗口绑定，以及自动点赞默认开启/演示关闭与双向绑定、好友优先与随机队友范围、票数/手动点赞扣减、目标过滤、缺失/旧版票单、组队名单延迟、写入前开关/阶段复核、未知响应重连去重、三十秒预算与新局复位、主监控先提交票单再返回的串行顺序，以及经验解析、缺失/零经验/升级边界、个人页列表与详情绑定、左右本人数据一致、连续选择/停止、当前及隐藏页刷新保留场次、重试和清空选择，以及账号头像与战绩英雄独立、头像 ID 为 0、头像变更、账号切换、缺失/读取失败/损坏图片、取消与旧响应保护，以及战绩归属、排序与模式、胜负、补刀、匿名保护、队伍归属、自动接受开关与去重、自动开始默认关闭/十秒计时/未就绪等待/房主与账号复核/开关与生命周期取消/房间变更/明确拒绝后的条件恢复/未知结果重连去重、历史全员详情、窗口进入/退出/断连/重开、双排卡片布局/六局分页/统计边界/默认六局无滚动/最小窗口排列、标题栏置顶与最大化还原、图标说明和搜索分页。只读探测额外记录头像是否成功解码及尺寸。

离线自检与截图不能替代真实客户端联调。客户端版本、当前游戏阶段、匿名策略及接口返回字段可能影响实际显示内容；真实自动接受、结算后自动点赞、自动返回房间和开始匹配，以及完整选人流程仍需在相应场景验证。自动开始接口名称与房间字段已通过当前客户端 `/help?format=Full` 只读核对；未通过诊断发送真实匹配请求。自动点赞按[客户端导出的接口定义](https://lcu.kebs.dev/)及 [LeagueAkari 的现代点赞调用实现](https://github.com/LeagueAkari/LeagueAkari/blob/main/src/shared/http-api-axios-helper/league-client/honor.ts)核对选择/整单提交流程；已在真实客户端点赞页只读核对本局阶段、票单、名额和结算组队字段；未发送真实点赞，自动提交流程仍需实机验证。

## 图标与说明

英雄资料已按腾讯 101 的 **16.19** 目录覆盖全部 **173 位英雄**。名称统一显示为“称号·名字”（例如“黑暗之女·安妮”），用于资料库、个人战绩、全员详情和选人名单；未知英雄保留客户端名称，未选择英雄保留状态提示。资料库可按称号、名字或 ID 搜索，点击英雄可滚动阅读故事、定位、基础与成长属性、被动和 Q/W/E/R 的效果、冷却、消耗与射程。长名称提供悬停提示。

刷新数据不再请求客户端的英雄名称目录，顶部提示区不再显示“英雄名称暂不可用”错误；各页面继续按英雄 ID 使用本地完整名称。客户端及本地均未提供名称时，显示“英雄 ID”占位。

英雄属性和技能来自腾讯英雄详情；空缺的故事简介由 [Riot 官方 Data Dragon](https://developer.riotgames.com/docs/lol#data-dragon_champions) 同补丁中文资料（16.19.1）补充，各英雄保留来源与版本。英雄故事和技能仍是本地资料快照；本次自动更新范围为装备、普通符文和海克斯强化，不包含英雄资料、版本胜率、出装或符文推荐。同槽位多个技能条目保留各条说明，不擅自选取其中一条。

安蓓萨、阿萝拉、纳亚菲利的被动图标在腾讯地址返回 404；对应被动文字已完整收录在各自英雄说明中，未以其他图片替代。

仓库包含 **2,755 张本地 PNG 图标**，图片及目录说明约 69 MiB。主要包括英雄、英雄技能、装备、符文、召唤师技能、海克斯强化、守卫，以及经典模式资源。海克斯强化仅保留大图。

海克斯大乱斗战绩中的强化同样属于“符文/配置”展示，但按 `augments` 分类及原始强化 ID 独立映射。已从腾讯101的 `kiwi_augments.json` 核对并更新当前237项强化，新增43张图标，包含截图所在最近三场中缺失的20个3000段ID；同时保留旧目录中的历史强化，不与普通符文、装备的相同编号混用。支持 `--augments-only` 定向更新，图片完整通过后才替换清单，失败保留原清单，避免影响其他图标。

主要图标和效果说明取自[腾讯 101 数据站](https://101.qq.com/#/rankings/rift)公开目录。`Main/Assets/Icons/manifest.json` 记录类别、ID、名称、说明、来源、尺寸及 SHA-256。资源更新工具校验图片并保留有效本地文件；不可用地址会记录到本地下载报告，不使用其他资源冒充。

战绩缺图补充：对照 [OP.GG 装备页面](https://op.gg/zh-cn/lol/champions/ahri/items/mid)的按 ID 资源，补入装备 2530 歌之权冠、3040 炽天使之拥、3042 魔切、3121 末日寒冬、220013 魄罗佳肴；图片来自 OP.GG CDN，中文名称及说明按本机16.21游戏资料核对。补入10个具有独立图标的历史符文（含8138眼球收集器、8124掠食者等），图片来自 Riot Data Dragon，说明标明历史用途。每项保留来源和 SHA-256，运行时继续读取本地 PNG，不上传账号或战绩至 OP.GG；更新资料时保留已移出当前目录的装备/符文 ID，不覆盖当前同 ID 资料。未知 ID 仍显示缺图提示，空槽和2052隐藏规则保持原有行为。已核对当前账号最近200局及3场全员详情中的装备ID，除按要求隐藏的2052外，本次发现的缺失装备均已覆盖；不保证覆盖所有历史版本的全部ID。

```powershell
# 读取站点目录并下载/校验图标，会访问腾讯数据源
python tools/download_assets.py

# 仅刷新已有英雄和技能文字资料，不下载或改写图片；可直接使用仓库自带 manifest
python tools/download_assets.py --heroes-only

# 补齐腾讯101当前海克斯大乱斗强化图标和说明，保留旧版强化及其他分类
python tools/download_assets.py --augments-only

# 以下操作需要上一次下载生成的 reports/icon-download-report.json
python tools/download_assets.py --metadata-only
python tools/download_assets.py --retry-failed
```

当前图标已经随代码提供，构建时无需重新下载。可选更新工具依赖 Pillow；网络或资源失败会记录原因并返回非零退出码。`reports/` 为本地生成目录，不纳入版本控制。

英雄更新按目录中的真实 ID 逐一读取，校验详情版本、英雄 ID 与五个技能槽位；读取失败时保留旧清单。缺少的技能图片会单独报告，不影响所属英雄的完整文字资料；缺少英雄图片时停止更新。离线说明测试覆盖完整名称、故事/成长属性/技能参数、多条技能、版本或 ID 不匹配，以及失败不覆盖旧资料、保留其他分类。

账号头像通过已认证的本机 LCU 连接读取，仅驻留内存；不使用英雄图标或外部图片地址回退。离线演示未读取真实账号头像，因此显示占位。

说明中的网页标记已移除；站点未展开的动态数值、未提供的字段，以及缺失图片均明确提示。经典分类保留对应旧版本内容，不能视作当前正式服数值。

## 可选接口检查

离线验证一张强化卡片截图（需先有排行榜缓存；仅输出匹配名称、ID、评级和位置，不连接客户端或启动自动操作）：

```powershell
dotnet Main/bin/Release/net10.0-windows/Main.dll --ocr-image 'C:/图片/强化选择.png' --ocr-report reports/ocr-report.json
# 用已确认三卡的首帧验证后续悬停/刷新画面，报告中PendingCardCount为待识别标签数
dotnet Main/bin/Release/net10.0-windows/Main.dll --ocr-image 'C:/图片/悬停.png' --ocr-baseline 'C:/图片/三卡.png' --ocr-report reports/ocr-hover-report.json
```

2026-11-01已验证：用户单卡截图识别“玻璃大炮”ID1325、16.21全局榜T4，标记中心(211,480)处于指定红框；合成三卡图经Windows真实OCR分别识别三项。离线自检覆盖分词、名称包含、缺失或错误布局整组隐藏、未知评级、原生点击穿透、开关绑定与快速重开、取消退出及脚本随包发布。真实游戏捕获和刷新闭环仍需实测。

只读检查海克斯排行榜（需登录客户端，不启动自动接受、自动点赞或匹配）：

```powershell
dotnet Main/bin/Release/net10.0-windows/Main.dll --probe-mayhem reports/live-mayhem-rankings.json
# 用真实排行榜单独预览窗口，不启动主窗口监控；--augments 切到强化页
dotnet Main/bin/Release/net10.0-windows/Main.dll --mayhem-rankings
# 按英雄ID预览置顶和推荐（例：103阿狸）；未启动客户端时使用已记录安装版本
# 省略 --augments 可查看当前英雄置顶
dotnet Main/bin/Release/net10.0-windows/Main.dll --mayhem-rankings --champion 103 --augments
# 只读导出该英雄推荐与全局榜
dotnet Main/bin/Release/net10.0-windows/Main.dll --probe-mayhem-hero 103 --hero-report reports/hero-recommendations.json
```

2026-11-01 真实只读检查取得16.21榜单：173名英雄、307条强化统计；客户端当时处于房间，未验证真实2400选人闭环。离线自检覆盖队列/本人位置/未选英雄、读取延迟与取消、每日缓存和版本变化、失败保留旧榜、网页结构缺失、分页与搜索、窗口边界、独立窗口手动关闭与下轮恢复、锚点最小化/恢复。不同DPI的多显示器仍需实际使用验证。

```powershell
# 仅 GET，生成本地 JSON/Markdown 摘要报告
pwsh -File ./Test-RiotApis.ps1
```

脚本检查 LCU、Live Client Data、Game Client、Replay 与 Data Dragon。2999 端口通常需要进入实际对局，Replay 需要相应回放环境；服务不可用不等于接口不存在。脚本不会自动启动游戏或修改客户端。

如需验证国际服 Riot 云端 API，请自行通过 `RIOT_API_KEY` 环境变量提供密钥，并显式指定受支持的平台和 Riot ID：

```powershell
pwsh -File ./Test-RiotApis.ps1 -RiotId '你的国际服名字#标签' -Platform 'kr'
```

云端验证是可选功能，与本机助手运行独立。不把国服本地标识自动提交到国际服云端服务，不把密钥写入源码、日志或报告。

## 历史验证记录

2026-11-02：已从当前客户端版本16.21对应的OP.GG页面分别验证提莫ID17与阿狸ID103，各有10项推荐且集合不同；验证了英雄置顶、推荐/其他分组、换英雄撤旧、错英雄/版本响应拒绝、失败状态结束、24小时缓存和旧目录升级。真实选人阶段的英雄切换、混合DPI多屏仍需实测。

2026-11-02 强化评级闪烁修复：回归覆盖额外/同名悬停标题、临近卡槽的大字号提示、同槽不同名称歧义、单槽刷新与新评级替换、微小字号/坐标抖动、标签容器复用、旧前台事件、切屏清理和分辨率变化。首次识别优先同排等距、同高一致性；已有卡槽按原位置匹配，同槽无法区分时显示“…”而不猜测。完整自检与合成悬停画面的系统OCR已验证，真实游戏刷新及鼠标悬停仍需实测。
