# 英雄联盟助手

基于 WPF 与本机 League Client API（LCU）的英雄联盟数据助手。提供个人资料、全部模式个人战绩分页、历史对局全员详情、英雄选择期间的队友分析，以及可关闭的自动接受对局。

界面采用炭灰背景、绿色强调色、圆角标题栏和窄图标导航，参考 LOLHelper 原项目风格。三个窗口共用主题与标题栏，支持置顶、最小化、最大化和还原。

## 界面预览

以下截图均为明确标注的离线演示数据，不代表真实玩家或接口运行结果。

![个人概览](docs/images/overview.png)

![个人战绩左右分栏](docs/images/personal-history.png)

<details>
<summary>英雄选择分析与历史对局详情</summary>

![英雄选择分析](docs/images/champion-select.png)

![历史对局全员详情](docs/images/match-details.png)

![全英雄离线资料](docs/images/hero-library.png)

</details>

## 功能

战绩列表及全员详情按队列 ID 显示中文模式：0 训练模式、420 单双排位、430 匹配模式、440 灵活排位、450 极地大乱斗、900 无限乱斗、1020 克隆大作战、1100 单人排位、1160 双人排位、1400 魔典大作战、1700 斗魂竞技场、1900 无限火力、2400 海克斯大乱斗。2400 即使返回 `KIWI` 也显示“海克斯大乱斗”；保留已有征召匹配、快速模式和冠军杯赛映射，未知模式只显示编号。离线演示使用同一套映射。

- **个人概览**：账号的召唤师头像、玩家 Riot ID、等级、经验进度条、单双排与灵活排位段位，以及最近 15 局胜率和 KDA 摘要。经验显示本级已获得/升级所需经验及百分比，随客户端资料更新；未提供时明确提示。头像按客户端 `profileIconId` 读取，独立于最近使用的英雄和战绩；更换头像或切换账号时自动更新。读取失败时显示“头像”占位及悬停提示，可点击“刷新数据”重试。
- **个人战绩**：左右分栏。保留查询范围内全部返回记录，按时间排序、去重，左侧每页显示 10 条，提供上一页、下一页、总局数和页码；末页不足 10 条显示实际数量。点击或用方向键选择一局，右侧展示该局全员详情；翻页选择新页第一局，刷新按 GameId 保留选择并定位到所属页，场次已移除时回到第一页。概览胜率、摘要与选人分析仍统计最近 15 局。快速切换会取消旧详情请求，账号切换和退出等待释放。
- **本局配置**：选中战绩后查看该局装备、召唤师技能、符文，以及接口返回的经典天赋或海克斯强化；悬停图标可阅读效果说明。
- **历史对局全员详情**：个人战绩页在右侧直接显示；对局分析中的“查看全员”仍可打开独立窗口。两处复用同一详情视图，展示双方玩家、英雄、本人标记、KDA、装备、技能、符文、英雄伤害和金币。缺失字段明确标注“未提供”。
- **英雄选择分析**：进入 `ChampSelect` 自动打开独立窗口，展示可见队友的最近 15 局战绩；退出选人、进入加载、返回大厅或断连时关闭。主窗口页面保持不变，选人期间可手动关闭并从导航重开。
- **匿名保护**：匿名或可见性不明的玩家保留占位，只显示已公开信息，不根据隐藏标识查询身份或战绩。
- **自动接受对局**：默认开启，可随时关闭。仅在 `ReadyCheck` 且本人未响应时执行；同一轮次不重复提交，不确定响应后的重连也保留去重状态。
- **图标资料**：离线浏览英雄、装备、符文、技能、天赋等图标及说明，支持分类、名称/ID 搜索、键盘选择和分页，每页 60 张。
- **连接与生命周期**：自动发现登录客户端，断连后检查重连；账号或阶段变化时取消并等待旧请求，退出时释放连接和任务。分析窗口共享主窗口监控。

## 环境要求

| 用途 | 要求 |
| --- | --- |
| 构建 | Windows、.NET 10 SDK，或具备相应 .NET/WPF 工具链的 Visual Studio |
| 运行 | Windows、.NET 10 Windows Desktop Runtime |
| 实时数据 | 本机英雄联盟客户端已打开并登录 |
| 可选图标更新 | Python 3 与 Pillow |
| 可选接口脚本 | PowerShell 7 |

两个 C# 项目均使用 `net10.0-windows`，没有第三方 NuGet 包。正常读取本机 LCU 不需要 Riot 开发者密钥。

## 获取、构建与运行

```powershell
git clone https://github.com/885056928/LOLHelper.git
cd LOLHelper

dotnet build './英雄联盟助手.sln' -c Release
./Main/bin/Release/net10.0-windows/Main.exe
```

保持英雄联盟客户端登录，助手会自动连接。顶部开关控制自动接受；左侧依次为个人概览、个人战绩、对局分析和图标资料。对局分析入口在英雄选择期间可用。

分发时请保留构建输出目录的全部文件，包括 `Assets/Icons`。不要只复制 `Main.exe`。

```powershell
# 发布到独立目录；目标机器仍需安装 .NET 10 Windows Desktop Runtime
dotnet publish Main/Main.csproj -c Release -o ./publish
```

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
├─ LCU_API/                      # 所有运行时 HTTP 接口及模型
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

`Main` 不直接发送真实 API 请求，接口代码统一放在 `LCU_API`。ViewModel 按“属性、命令、方法”组织；纯窗口视图行为保留在 code-behind。

## 验证与离线演示

个人战绩使用已实测可用的本机接口 `GET /lol-match-history/v1/products/lol/{puuid}/matches?begIndex=0&endIndex=199`，读取当前已验证的 200 条请求范围，保留全部实际返回记录供每页 10 条分页，不再截断为 15 局。本次只读测试返回 200 条，但客户端保留范围或账号不同可能返回更少；不承诺能取得全部历史或超过此范围。队友战绩保留原查询范围和最近 15 局限制，双方全员详情继续按所选 GameId 读取。

```powershell
# 离线行为自检，不发送真实接受请求
dotnet Main/bin/Release/net10.0-windows/Main.dll --self-test self-test-result.txt

# 演示主窗口，不连接客户端
dotnet Main/bin/Release/net10.0-windows/Main.dll --demo

# 演示独立选人分析窗口
dotnet Main/bin/Release/net10.0-windows/Main.dll --demo --analysis

# 真实客户端只读探测：报告仅保留阶段、数量和状态
dotnet Main/bin/Release/net10.0-windows/Main.dll --probe live-probe.json

# 图标说明离线检查
python tools/test_icon_descriptions.py

# PowerShell 接口脚本离线测试
pwsh -File ./Test-RiotApis.Tests.ps1
```

WPF 自检覆盖经验解析、缺失/零经验/升级边界、个人页列表与详情绑定、左右本人数据一致、连续选择/停止、当前及隐藏页刷新保留场次、重试和清空选择，以及账号头像与战绩英雄独立、头像 ID 为 0、头像变更、账号切换、缺失/读取失败/损坏图片、取消与旧响应保护，以及战绩归属、排序与模式、胜负、补刀、匿名保护、队伍归属、自动接受开关与去重、历史全员详情、窗口进入/退出/断连/重开、标题栏置顶与最大化还原、图标说明和搜索分页。只读探测额外记录头像是否成功解码及尺寸。

离线自检与截图不能替代真实客户端联调。客户端版本、当前游戏阶段、匿名策略及接口返回字段可能影响实际显示内容；真实自动接受和完整选人流程仍需在相应场景验证。

## 图标与说明

英雄资料已按腾讯 101 的 **16.19** 目录覆盖全部 **173 位英雄**。名称统一显示为“称号·名字”（例如“黑暗之女·安妮”），用于资料库、个人战绩、全员详情和选人名单；未知英雄保留客户端名称，未选择英雄保留状态提示。资料库可按称号、名字或 ID 搜索，点击英雄可滚动阅读故事、定位、基础与成长属性、被动和 Q/W/E/R 的效果、冷却、消耗与射程。长名称提供悬停提示。

刷新数据不再请求客户端的英雄名称目录，顶部提示区不再显示“英雄名称暂不可用”错误；各页面继续按英雄 ID 使用本地完整名称。客户端及本地均未提供名称时，显示“英雄 ID”占位。

属性和技能来自腾讯英雄详情；空缺的故事简介由 [Riot 官方 Data Dragon](https://developer.riotgames.com/docs/lol#data-dragon_champions) 同补丁中文资料（16.19.1）补充，各英雄保留来源与版本。它们是本地资料快照，不会跟随客户端自动更新；不包含版本胜率、出装或符文推荐。同槽位多个技能条目保留各条说明，不擅自选取其中一条。

安蓓萨、阿萝拉、纳亚菲利的被动图标在腾讯地址返回 404；对应被动文字已完整收录在各自英雄说明中，未以其他图片替代。

仓库包含 **2,755 张本地 PNG 图标**，图片及目录说明约 69 MiB。主要包括英雄、英雄技能、装备、符文、召唤师技能、海克斯强化、守卫，以及经典模式资源。海克斯强化仅保留大图。

图标和效果说明取自[腾讯 101 数据站](https://101.qq.com/#/rankings/rift)公开目录。`Main/Assets/Icons/manifest.json` 记录类别、ID、名称、说明、来源、尺寸及 SHA-256。资源更新工具校验图片并保留有效本地文件；不可用地址会记录到本地下载报告，不使用其他资源冒充。

```powershell
# 读取站点目录并下载/校验图标，会访问腾讯数据源
python tools/download_assets.py

# 仅刷新已有英雄和技能文字资料，不下载或改写图片；可直接使用仓库自带 manifest
python tools/download_assets.py --heroes-only

# 以下操作需要上一次下载生成的 reports/icon-download-report.json
python tools/download_assets.py --metadata-only
python tools/download_assets.py --retry-failed
```

当前图标已经随代码提供，构建时无需重新下载。可选更新工具依赖 Pillow；网络或资源失败会记录原因并返回非零退出码。`reports/` 为本地生成目录，不纳入版本控制。

英雄更新按目录中的真实 ID 逐一读取，校验详情版本、英雄 ID 与五个技能槽位；读取失败时保留旧清单。缺少的技能图片会单独报告，不影响所属英雄的完整文字资料；缺少英雄图片时停止更新。离线说明测试覆盖完整名称、故事/成长属性/技能参数、多条技能、版本或 ID 不匹配，以及失败不覆盖旧资料、保留其他分类。

账号头像通过已认证的本机 LCU 连接读取，仅驻留内存；不使用英雄图标或外部图片地址回退。离线演示未读取真实账号头像，因此显示占位。

说明中的网页标记已移除；站点未展开的动态数值、未提供的字段，以及缺失图片均明确提示。经典分类保留对应旧版本内容，不能视作当前正式服数值。

## 可选接口检查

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

## 数据与使用说明

- 客户端令牌仅保留在内存中；程序不持久化玩家身份或战绩。诊断报告仅保存状态和数量摘要。
- 本机自签名证书例外仅用于预期回环端口，禁止本地请求重定向和代理转发；云端保留正常证书验证。
- LCU 接口不受官方稳定性保证，部分模式可能没有符文或完整统计；程序显示接口实际返回的内容。
- 游戏图标和名称属于其各自权利人；图标字体参考 LOLHelper 原项目资源。仓库未另行赋予这些素材使用许可。
- 英雄联盟助手并非 Riot Games 官方产品，不代表 Riot Games 的观点。

参考：[Riot 英雄联盟文档](https://developer.riotgames.com/docs/lol)、[League Client API](https://developer.riotgames.com/docs/lol#league-client-api)、[游戏完整性要求](https://developer.riotgames.com/docs/lol#game-integrity)。
