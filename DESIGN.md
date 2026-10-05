---
version: alpha
colors:
  background: "#2B292C"
  surface: "#1F1F1F"
  border: "#555258"
  primary: "#47A287"
  text: "#FFFFFF"
  muted: "#C2BDC5"
  success: "#90EE90"
  danger: "#FF8282"
  warning: "#E8C98F"
  matchVictory: "#36C3CF"
  matchDefeat: "#E56268"
  matchVictoryBackground: "#263634"
  matchDefeatBackground: "#38272B"
typography:
  body:
    fontFamily: "Microsoft YaHei UI"
  display:
    fontFamily: "Microsoft YaHei UI"
  numeric:
    fontFamily: "Cascadia Mono, Consolas"
rounded:
  panel: "10px"
  control: "6px"
spacing:
  small: "8px"
  medium: "16px"
  large: "24px"
components:
  MatchHistory:
    density: "个人每页10条；队伍最近15局，显式胜负与 K/D/A"
  TeamOverview:
    signature: "每位玩家展示按时间排序的十五局胜负带"
---

## Overview
为国服玩家制作独立 WPF 数据助手。按用户指定的 `H:\程序集\LOLHelper` 项目统一视觉：炭灰背景、绿色强调、白色文字、窄图标导航、圆角窗口；参考该项目 MainWindow、HomeView、RecordView 的配色与布局，沿用其 iconfont 字体。
主窗口包含个人概览、个人战绩、图标资料；对局分析使用英雄选择阶段的独立窗口。主窗口默认 1250×850，最小 1000×680；较小窗口整体缩放战绩列表与全员详情，保留全部数据，不强制较矮屏幕使用超出工作区的高度。界面使用简体中文，时间为北京时间。

## Colors
所有颜色在 `Main/Themes/Theme.xaml` 统一定义；此文档记录同一组接受的设计值。主题资源为运行时权威，修改时同步本文，并用自检核对关键资源。
胜负同时以“胜 / 负”文字与颜色呈现，不只依赖颜色。

## Typography
正文 14 DIP，辅助说明 12 DIP，玩家名 16 DIP，标题 24 DIP。数值使用等宽字体。长名称截断并提供 Tooltip。

## Layout
共享标题栏高 50 DIP，标题居中；主窗口左侧导航宽 60 DIP，按钮 50×50 DIP，未选中绿色图标、选中深灰底白色图标，均有中文提示与自动化名称。顶部保留连接状态、当前阶段、自动接受开关和刷新按钮。个人概览以居中头像与玩家名开头，下面展示段位和最近表现；其余视图使用可滚动数据表。独立分析窗口进入英雄选择自动显示、退出关闭，不切换主窗口页面；手动关闭后可在选人期间从导航重开。窗口共享原有队伍数据，选择玩家后展示完整十五局表格，无公开对手时仅展示队友面板；各组独立滚动，胜负带按可用宽度均分十五格。

## Elevation & Depth
分析视图战绩展开区的“查看全员”打开独立历史详情窗口；个人页右侧直接展示同一 MatchDetailsView。按用户提供的战绩参考图，详情采用顶部四项对局信息、红色败方/青色胜方分组标题与紧凑玩家行；行内排列英雄与名称、装备符文、KDA、金币、英雄伤害和补刀，数值用 Consolas。队伍统计只汇总实际返回字段，本人保留文字和金色边线。全员详情由 Viewbox 按可用宽高等比适配，不使用滚动条；全部玩家与配置保留，图标换行时行高自动适应，加载与错误占用固定状态位置。此配色只用于历史详情，不更改其他界面的绿色胜负色。新增四项 match 颜色由 Theme.xaml 的 MatchVictory/MatchDefeat 与对应 BackgroundBrush 统一实现。

用边界和间距区分内容，不使用大面积阴影。加载、错误、空数据说明保留固定状态位置，避免按钮随响应变化移动。

## Shapes
窗口与面板圆角 10 DIP，控件圆角 6 DIP。所有窗口由 Theme.xaml 的 Window 模板与 WindowTitleBar 统一提供标题栏；WindowChrome 保留拖动、双击最大化、系统菜单与边缘缩放，置顶/最小化/最大化还原/关闭按钮遵循原有关闭清理流程。图标字体由 Assets/Fonts/iconfont.ttf 嵌入，不新增依赖；标题栏操作属于纯视图行为。

## Components
共享主题负责按钮、导航、列表、战绩表、焦点和滚动条。原生 CheckBox 为自动接受开关。每个玩家具有独立加载、匿名、失败与空记录状态。

个人概览头像使用账号的 profileIconId，经本机客户端读取并在内存解码；保留 72 DIP 外框与 60 DIP 圆形裁剪。等待、失败和离线演示显示“头像”占位及状态提示，不以最近使用的英雄代替账号头像。

等级下方使用 280×8 DIP 绿色经验条与经验文字，经验缺失明确说明。个人战绩页采用左侧 270 DIP 战绩列表、16 DIP 间距、右侧自适应全员详情；左侧每页10条，底部固定总数、页码和上一页/下一页按钮，边界禁用，空数据不显示虚假条数。胜负保留文字与颜色，列表支持方向键与清晰选中/焦点边框。全员详情由 MatchDetailsView 共享，右侧与独立窗口使用相同表格、图标和缺失字段提示；左侧固定十个槽位并按空间等比适配，末页仍只显示实际记录；两处均无滚动条，窄窗口自动缩放全部内容。个人概览与队伍胜负带仍为最近15局，不能随个人完整记录数量扩展。

图标使用共享 GameIcon 控件，固定尺寸并提供名称、ID 和完整效果的可滚动 Tooltip，缺失 ID/文件显示占位；装备、技能、符文在选中战绩行展开。图标资料页复用导航和面板，原生 ComboBox 保留系统浅色模板并显式使用深色文字；搜索框使用深色主题。资料页按分类与名称/ID 即时过滤，每页 60 张限制图片数量，点击或键盘选中图标后在固定位置查看可滚动的完整说明；支持无结果提示和清除后返回搜索焦点。

英雄统一展示“称号·名字”，长名称保留 Tooltip；全员战绩行将英雄名称置于玩家名下，英雄图标 34 DIP、技能 14 DIP、配置图标 18 DIP，通过 Viewbox 缩放共享 GameIcon，悬停行为一致。表头与行采用相同比例列宽，详情使用 736 DIP 的基准内容宽度，窄窗口通过 Viewbox 适配；不能以隐藏滚动条替代内容适配。资料页图标列表与说明区均分剩余高度，分别滚动，以容纳英雄故事、成长属性和完整技能参数。数据与本地 GameIconCatalog 共享，不增加另一套英雄页面或主题。

## Do's and Don'ts
API、连接发现和响应解析全部属于 LCU_API；Main 只调用类型化方法。ViewModel 使用“属性、命令、方法”region。保留匿名保护，不获取隐藏身份；不要用模拟数据伪装真实客户端结果。
