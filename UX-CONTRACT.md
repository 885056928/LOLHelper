# 界面行为约定

视觉主题见 [DESIGN.md](DESIGN.md)。本程序是中文原生 WPF 工具，不包含浏览器、CRUD、下拉菜单或日期输入。

| 能力 | 统一实现 | 行为与验证 |
| --- | --- | --- |
| 导航 | MainViewModel.NavigateCommand | 个人概览、战绩、图标资料保持主窗口页面；“对局分析”在选人期间打开或激活独立窗口 |
| 窗口外观 | Theme.xaml / WindowTitleBar / WindowChrome | 全部窗口复用炭灰绿色主题与圆角标题栏；置顶、最小化、最大化/还原、关闭有中文工具提示与自动化名称，关闭经过宿主既有清理；图标导航保留 Tab 与按钮键盘语义 |
| 选人分析窗口 | IsInChampionSelect / MainWindow / AnalysisWindow | 进入 ChampSelect 自动打开且同一阶段只有一份；退出或断连关闭，主窗口退出一并关闭；手动关闭后可重开，共享既有监控，不另发轮询 |
| 战绩选择 | PersonalMatchList / SelectedPersonalMatch；Views/MatchHistoryView | 个人页左侧原生 ListBox 展示最多十五局，默认最新；点击/方向键选择后右侧直接读取全员，当前及隐藏页刷新按 GameId 保留选择，已移除场次回退首局；分析视图仍使用原生只读 DataGrid |
| 队伍选择 | SelectPlayerCommand | 选择玩家改变右侧明细，不修改客户端；选择框高亮 |
| 历史全员详情 | MatchDetailsViewModel / MatchDetailsView / MatchDetailsWindow | 个人页右侧与分析页独立窗口共享视图；读取所选 GameId，按参与者编号归属身份与配置；个人页立即撤下旧内容并取消、等待旧请求，失败可重新读取，账号切换/退出等待释放；独立窗口保留关闭/Esc 生命周期 |
| 开关 | 原生 CheckBox | 自动接受默认开启，始终可关闭；仅 ReadyCheck 的本人未响应状态允许发送接受 |
| 图标 | Views/GameIcon + Assets/GameIconCatalog | 仅加载已下载的本地 PNG，按类别与 ID 映射，Tooltip 显示名称及效果说明；空槽和缺图保留占位及提示 |
| 账号头像 | MainViewModel.ProfileIcon / LcuClient.GetProfileIconAsync | 依照当前账号 profileIconId 从已认证的本机客户端读取，独立于战绩英雄；更换头像/账号自动更新，断连清空旧图；缺失、失败和演示显示占位及提示，刷新可重试；受控任务取消或身份变更后旧响应不得覆盖当前头像 |
| 等级经验 | PlayerProfile / MainViewModel.ProfileExperiencePercent | 本级已获得经验除以客户端升级阈值，只有百分比时直接显示百分比；零经验有效，缺失/非法计数不伪造为零；跟随个人资料更新，进度为只读绑定 |
| 图标资料 | IconLibraryViewModel | 原生分类下拉与本地即时搜索，支持名称/部分 ID；每页 60 张，点击或方向键选择后显示完整说明，空结果清除旧说明，清除后搜索框恢复焦点 |
| 滚动条 | Themes/Theme.xaml | 应用全局 ScrollBar 样式，保持可见与键盘可操作；各表格/队伍列表独立拥有滚动区域 |
| 状态反馈 | MainViewModel.Notice / 每行 HistoryState | 固定顶部状态与局部错误；断连保留个人最后读取内容并说明连接状态，清除过期对局队伍 |
| 异步 | RunAsync / LoadContentAsync | 单一阶段监控与受控数据任务；阶段/账号变化时取消并等待旧任务；退出等待全部任务释放 |

最近十五局包含全部游戏模式，不足十五局展示实际数量；胜率只统计已知胜负，未知结果单独显示。客户端返回错误和真实空记录分开呈现。

选择战绩行显示本局装备、召唤师技能和符文；所有字段取自已匹配的查询玩家。装备空槽保留位置，接口没有提供装备或符文时显示说明，不能拿演示配置填充真实记录。图标目录缺失时资料页显示部署提示，程序不通过远程图片 URL 回退。

说明离线读取对应类别与 ID 的站点文本，移除网页标记但保留效果和属性；站点未提供内容或未展开动态数值/关键词时明确提示，不推测缺失数值。选择详情区域和悬停提示均可滚动阅读长文本。

匿名玩家保留位置和已公开英雄，但清除内部玩家标识，不调用身份或战绩查询。选人阶段仅本人或明确 VISIBLE 的身份允许查询；未知可见性的占位名称不作为公开依据。加载阶段使用游戏会话公开的双方信息；PUUID 缺失时使用本人召唤师 ID 确定队伍，无法确定时显示蓝方/红方。运行中会话不足时可读取本机 Live Client 的公开 Riot ID。

敏感数据：令牌仅存在连接对象内存中；不持久化战绩或玩家身份。诊断探测只保存数量、阶段和状态。演示模式明确标注且不连接客户端。

键盘：按钮、开关与 DataGrid 使用 WPF 原生语义；Tab 可到达操作，Enter/Space 执行按钮/开关。所有状态含文字，不仅靠颜色。布局支持 1000×680 及以上窗口；长表格保留横向滚动。
