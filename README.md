# 英雄联盟助手 · LOLHelper

在 Windows 桌面查看英雄联盟战绩、准备选人方案、复盘团战。助手自动连接本机已登录的英雄联盟客户端，已同步的对局可以离线查看。

**[下载 v1.1.0 单文件 EXE](https://github.com/885056928/LOLHelper/releases/download/v1.1.0/LOLHelper-v1.1.0-win-x64.exe)** · [完整 ZIP](https://github.com/885056928/LOLHelper/releases/download/v1.1.0/LOLHelper-v1.1.0-win-x64.zip) · [发布记录](https://github.com/885056928/LOLHelper/releases) · [使用指南](docs/guide.md) · [开发与打包](docs/development.md)

## 下载与启动

两种版本都适用于 **Windows 10 / 11 x64**，自带 .NET 桌面运行时，任选一种即可。

| 下载文件 | 启动方式 |
| --- | --- |
| [LOLHelper-v1.1.0-win-x64.exe](https://github.com/885056928/LOLHelper/releases/download/v1.1.0/LOLHelper-v1.1.0-win-x64.exe) | 直接双击。首次启动会将运行时、图标和识别脚本释放到用户临时目录，可能稍慢。 |
| [LOLHelper-v1.1.0-win-x64.zip](https://github.com/885056928/LOLHelper/releases/download/v1.1.0/LOLHelper-v1.1.0-win-x64.zip) | 解压到独立文件夹，双击里面的 `Main.exe`。保留同目录下的所有文件，含离线文档和截图。 |

> **首次使用请先检查左侧开关。** 自动接受对局、自动点赞、游戏内强化评级默认开启，自动开始对局默认关闭。开关会在本机保存，同一 Windows 用户下的游戏账号共用这些设置。

1. 打开助手，按需关闭自动操作，再登录本机英雄联盟客户端。已登录时助手会直接连接。
2. 在 **个人战绩** 查看同步结果。点开一场比赛可以查看双方数据，再进入贡献分析或复盘。
3. **从旧版升级** 时先退出旧程序，再运行新版 EXE 或解压新版 ZIP 到新目录。保留 `%LOCALAPPDATA%\LOLHelper`，无需手动迁移或清空战绩库。

下载后可在 PowerShell 中运行 `Get-FileHash .\LOLHelper-v1.1.0-win-x64.exe -Algorithm SHA256`，与 [SHA256SUMS.txt](https://github.com/885056928/LOLHelper/releases/download/v1.1.0/SHA256SUMS.txt) 中同名文件的值比对。校验 ZIP 时将命令中的文件名换成 ZIP 文件名。

![个人概览与侧栏快捷开关](docs/images/overview.png)

## v1.1.0 有哪些新功能

| 使用场景 | 可以做什么 |
| --- | --- |
| 查战绩 | 增量保存战绩，按英雄、分路、对手和时间组合筛选。在高级查询输入“找出我玩辅助，对面有德莱文的对局”，点 **填入条件**，核对后点 **查询**。中文解析在本机完成。 |
| 看个人表现 | 比较常用英雄、分路和不同时段的胜率，查看排位胜点走势、历史遭遇和玩家备注。 |
| 准备选人 | 查看公开玩家的英雄池、对位和阵容，比较多套出装与符文。点击 **应用到专页** 才会写入符文，首次使用需要空余页，支持备份和恢复。 |
| 玩海克斯大乱斗 | 对照当前英雄推荐、屏幕上的三张强化卡和个人搭配记录，查看不同版本的强化表现。 |
| 复盘一场比赛 | 从赛后战报进入双方贡献、经济曲线、阵亡地图、团战和资源事件，按分路查看评分依据。客户端支持时可下载并播放录像。 |
| 获取 AI 建议 | 可选接入兼容 Chat Completions 的服务，生成单局、多局或选人分析，点击引用回到对应依据。 |

<details>
<summary>查看高级查询、选人方案和复盘截图</summary>

![高级查询与历史玩家](docs/images/advanced-history.png)

![选人时比较多套出装与符文](docs/images/champion-plans.png)

![复盘时间线、阵亡地图与分位置评分](docs/images/match-review.png)

</details>

更多操作和界面示例见[使用指南](docs/guide.md)。

## 常见问题

**没有连接客户端，能看哪些内容？**

可以浏览内置图标资料、上次同步的战绩和已缓存的详情。首次同步、实时选人和获取新对局需要登录客户端。时间线、段位和录像等内容取决于客户端版本、模式及接口返回的数据。匿名玩家仅显示公开信息。

**海克斯强化评级为什么没有出现？**

该功能面向海克斯大乱斗，建议使用无边框窗口并保持游戏在前台。识别依赖 Windows PowerShell 5.1 和简体中文 OCR。可在左侧查看识别状态，悬停查看原因。识别画面只在本机内存中处理。

**数据保存在哪里？**

战绩、玩家备注和偏好保存在 `%LOCALAPPDATA%\LOLHelper\Database\LOLHelper.db`。数据库未加密，请勿公开分享。助手会联网获取图标、版本及推荐资料。AI 点评需要自行配置服务，只有手动发起时才会发送界面列出的分析依据，可能产生费用。密钥不会保存。

## 从源码构建

在 Windows 上准备支持 .NET 10 和 WPF 的 SDK，双击仓库根目录的 `Publish.cmd`，即可在 `publish` 下生成 EXE、ZIP 和校验文件。两个版本会分别执行离线自检。构建命令、演示模式、接口检查和素材来源见[开发与验证](docs/development.md)。

英雄联盟助手是独立项目，未经 Riot Games 官方背书。游戏名称、图标及相关素材归各自权利人所有。请遵守游戏及相关服务的使用规则。
