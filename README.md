# 陪伴时光 (Peiban)

记录孩子在家里几台 Windows 电脑上玩 Roblox 和看 YouTube 的时间，给每台电脑设 YouTube 每日时长，并把所有电脑的记录汇总成一页中文使用记录。数据只保存在自己家的电脑和局域网里。

*A Windows tool for one family: records children's Roblox and YouTube time across the home's computers, applies an optional per-computer YouTube daily limit, and shows one combined report. Chinese user interface. Data stays on your computers and home network. [English summary](#english) below.*

## 它做什么

- **YouTube**：只计算视频正在播放、并且画面大部分看得见的时间。暂停、最小化、被挡住都不算。
- **YouTube 每日时长**：快用完时提醒，用完后暂停；家长输入密码可以当天加时。
- **Roblox**：每次启动要家长密码，记录每次游戏的起止时间。
- **多台电脑**：用一次性配对码加入，记录通过家庭局域网加密同步到一台“记录主机”。
- **使用记录**：日历、每日时间条、按电脑和应用筛选、导出 CSV。
- **诚实**：程序没在运行的时间段显示“未记录”或“记录可能不完整”，不会显示成 0。

## 它不做什么

- **不防有意绕过。** 孩子和家长共用 Windows 管理员账户时，孩子可以关掉它。家长密码只能防误点。对孩子标准账户的支持[只有设计](docs/标准账户设计.md)。
- 只支持 Windows 10/11，只记录 Edge 和 Chrome 里的 YouTube。
- 不记录手机、平板和电视。
- 不上传任何数据，没有账号、没有服务器、没有遥测。
- 不是隐蔽监控工具：托盘图标、扩展图标和密码框都是看得见的。建议事先告诉孩子。

## 安装

目前是内测状态：安装包没有代码签名，浏览器扩展要用“开发者模式”加载。[发布准备](docs/发布准备.md)列出了公开发布前还缺的东西。

1. 从 [Releases](../../releases) 页面下载 `Peiban-Setup-<版本>.exe`（内测版，未签名，Windows 会给出安全提示）。也可以自己构建：运行 `Build-Release.ps1` 得到同样的安装包，或者运行 `Publish.ps1` 得到一个可以放进共享文件夹的安装目录 `build\deploy`。
2. 在家里第一台电脑上安装，选“第一台电脑”，设置家长密码。
3. 在 Edge 和 Chrome 的扩展管理页加载扩展。
4. 其他电脑用配对码加入。

使用方法见[使用说明](docs/使用说明.md)，安装和排错见[局域网安装说明](docs/局域网安装说明.md)。

## 从源码构建

不需要安装任何工具链：C# 用 Windows 自带的 .NET Framework 4 编译器，测试用 Node.js。

```powershell
.\Build.ps1          # build\FamilySync.exe
.\Test.ps1           # 全部自动测试
.\Publish.ps1        # build\deploy：一个家庭用来安装的文件夹
.\Build-Release.ps1  # dist\Peiban-Setup-<版本>.exe
```

目录结构和设计说明见 [CLAUDE.md](CLAUDE.md)。

## 隐私

见[隐私政策](docs/隐私政策.md)。简单说：记录 YouTube 视频的标题、网址和播放时段，Roblox 的游戏时段和家长填的用户名；全部留在本机和家庭局域网。

## 与 Roblox、YouTube 的关系

本项目与 Roblox Corporation、Google LLC 没有任何关联，也未获得它们的认可。Roblox 和 YouTube 是各自所有者的商标，这里只用来说明程序记录的对象。程序不修改 Roblox 的文件，不绕过它的安全保护。

## 许可证

[MIT](LICENSE)。

<a id="english"></a>

## English

Peiban ("companionship") is for a parent who wants an honest picture of how long their children spend on Roblox and YouTube on the family's Windows computers.

- Counts YouTube time only while a video is playing and mostly visible; applies an optional daily limit per computer.
- Asks for a parent password each time Roblox starts and records each play session.
- Several computers pair with a one-time code and sync over the home network (TLS, pinned certificate) to one record host.
- Shows unknown periods as unknown, never as zero.
- Not tamper-proof: a child who shares the Windows administrator account can stop it. No cloud, no accounts, no telemetry.
- The user interface and most documentation are in Simplified Chinese.

Build with `.\Build.ps1` (uses the C# compiler that ships with Windows), test with `.\Test.ps1`. Not affiliated with Roblox Corporation or Google LLC.
