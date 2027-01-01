# 在 Windows 上构建 KuroTwin v1.4

使用 Windows x64、Windows PowerShell 5.1 或 PowerShell 7、.NET Framework 4.8（含 WPF 和 csc.exe），以及 python.org 完整版 CPython 3.12 x64（v1.4 使用 3.12.9）。无需安装 pip 依赖。

在仓库根目录运行：

```powershell
.\tools\build.ps1
```

如果默认 Python 版本不对，指定解释器路径：

```powershell
.\tools\build.ps1 -Python 'D:\Python312\python.exe'
```

输出在 `build\KuroTwin.exe`。正式版发布时把该文件复制为 `dist\KuroTwin-v1.4-win-x64.exe` 并生成 `SHA256SUMS.txt`。编译器时间戳、运行库和 ZIP 元数据都会影响最终哈希，请勿用发布包哈希判断本地构建是否成功。

> `v1.4 国际服切换未完成版` 只是另行打包的预览产物，源码不在本仓库主分支中：它只验证国际服独立客户端的检测 / 路径固定 / 直接启动，没有实现与国服 / B 服共用包体的国际服切换。本仓库主分支源码对应 **v1.4 正式版**，不包含国际服页面。

## 源码结构

| 文件 | 用途 |
| --- | --- |
| `src/Window.cs`、`src/Window.xaml` | WPF 界面与交互：入口设置、额外客户端、默认游戏路径、自适应配置、安装 / 检查 / 还原 / 结果页；命令行模式与多启动器识别 |
| `src/app.manifest` | 高 DPI 感知（system DPI aware）与 asInvoker 权限声明，编译时嵌入 exe |
| `src/Core.cs`、`src/Official.cs` | 启动器与 B 服独立启动器 / 客户端发现、签名检查、官方安装包下载与内嵌运行时调度；`Engine.Run` 请求封装 |
| `src/Channel.cs` | 共享包体：渠道清单对比、组件仓库、硬链接切换、CDN 差异下载、`features.json` / `paths.json` / `extras.json` 持久化、自适应计划处理、多守护安装与还原 |
| `src/Guard.cs` | 后台切服守护（`--guard` 模式）：监听启动器当前选中入口并自动切换登录组件；按 `config.json` 路径区分互斥量，支持多个 B 服单游戏启动器并存 |
| `src/engine.py` | 配置引擎：官方模式按开关修改启动器配置 / 界面资源 / 缓存并生成 `plan.json`；自适应模式修改单游戏 B 服启动器并追加合成官服入口 |
| `src/baseline.json` | 已知渠道差异路径（仅在官服 / B 服版本暂时不一致时作为兜底） |
| `src/waves.json`、`src/aki_bilibili.ico`、`src/launcher.ico` | 鸣潮 B 服参数、界面图标等资源；保留原始字节以保证校验通过 |
| `tools/package.py` | 打包 CPython 解释器、标准库、许可文件和 `engine.py` 等 payload |
| `tools/build.ps1` | 调用 `package.py` 并用 csc 编译 `KuroTwin.exe` |

## 数据文件

`KuroTwin.exe` 同时兼任切服守护：助手应用配置后会把自身复制为 `<启动器根>\KuroBiliBackup\KuroTwinGuard.exe`，注册到当前用户的 `HKCU\...\Run`，并以 `--guard` 启动。运行时数据位于 `<启动器根>\KuroBiliBackup`：

- `features.json`（`schema: 2`）：入口草稿设置，`wwBili / pgrBili` 控制是否添加 B 服入口（默认关闭）；`wwOfficial / pgrOfficial` 控制启用 B 服时是否同时显示对应官服入口（缺失时默认 `true`；未启用 B 服时强制 `true`）。旧版 v1.3 的 `schema: 2` 计划存在且无此文件时，首次读取沿用旧版已启用的 B 服状态。v1.4.1 Beta 会立即保存草稿，但不因此直接写入启动器。
- `features.applied.json`（v1.4.1 Beta 新增）：上次成功应用时的入口设置快照，用于区分“上次应用”和“待应用草稿”。
- `paths.json`：每个游戏的默认（第一份）游戏包体路径设置 `wwPinned / wwDir / pgrPinned / pgrDir`。`pinned=true` 且目录非空时，`Engine.Run` 把目录作为 `overrides.ww` / `overrides.pgr` 传给 `engine.py`，由 `resolve_game_dir` 强制选中并校验目录包含 `Wuthering Waves.exe` / `PGR.exe` 与 `launcherDownloadConfig.json`；`pinned=false` 时沿用自动检测。路径设置即改即存，只有应用配置 / 打开启动器时才写入启动器。
- `extras.json`：额外客户端列表（独立目录、渠道、合成身份与资源编号）。只含官服入口的额外客户端不需要组件仓库或守护。
- `channels\plan.json`（`schema: 3`）：本次配置生成的共享目录、`biliEnabled` / `baseChannel` 开关、`adaptive` 标记、额外客户端与渠道清单地址。
- `channels\config.json`：守护使用的状态（差异路径、各渠道组件版本、当前生效渠道）。
- `channels\official\`、`channels\bilibili\`：各游戏的渠道差异登录组件，与游戏目录内文件互为硬链接；额外客户端仓库按自身目录卷存放。
- `channels\guard.log`：守护运行日志；`<版本号>\dual\` 保存启动器原版备份、`versions.json` 哈希记录、`ui-last.json` 等。

关闭某个 B 服入口或全部关闭时，助手会把对应游戏目录切回目标渠道（官方模式默认官服；自适应 B 服启动器关闭官服切换时切回 B 服），再清理不再需要的组件仓库；全部关闭时还会还原启动器界面 / 缓存、停止并移除对应守护，但保留 `dual` 备份和 `extras.json` / `paths.json`。

## 官方模式实现要点

- `engine.py` 的 `process()` 以官方统一启动器 `KRApp.conf` 原版为基准：
  - 仅在对应 `*Bili` 开启时调用 `AkiBili` / `HaruBili` 模板并追加 B 服条目；读取/写入渠道图标、改写 `krfeapp.dat` 中添加 B 角标、路径映射和 `feappMD5`。
  - 支持隐藏官方入口：启用 B 服且 `wwOfficial=false` / `pgrOfficial=false` 时从新配置 `games` 移除对应官方条目，但继续使用原版配置作为 B 服 / 额外客户端模板；校验逻辑允许官方条目被移除。`layout()` 只保留可见入口，当前选中入口被隐藏时优先回退到同一游戏仍可见的入口。`update_cache()` 只为可见入口写入 `10003 / 10004 / 10011 / 10012` 资源映射，`restore` 时重建官方默认缓存。
  - `extra_entries()` 负责额外客户端条目，使用 `20001+` 资源编号与合成身份（`AkiExtra*` / `HaruExtra*` / `AkiBiliExtra*` / `HaruBiliExtra*`）。
- `Engine.Run(Inventory, root, mode, manual, features, wwDir, pgrDir, adaptiveGame, adaptiveOfficial)` 把请求序列化并通过 stdin 发送给内嵌 Python：
  - 官方模式请求 `features`（含 `wwBili / pgrBili / wwOfficial / pgrOfficial`）与 `overrides`（固定默认路径）。
  - 自适应模式请求 `adaptive: { game, addOfficial, gameDir }`，调用 `process_adaptive()`。
- `ChannelSetup.Apply` 只处理计划中实际启用 B 服的默认游戏和额外客户端组；关闭的默认游戏按 `PlanGame.baseChannel` 切回目标渠道；没有入口需要守护时清理该根目录的守护 / 自启动值 / 组件仓库。

## 自适应 B 服单游戏启动器（官方启动器不存在时）

`Inventory.Scan` 在扫描国服统一启动器之外，还会扫描已知目录、卸载注册表和快捷方式：

- 识别 B 服单游戏启动器（`KRApp.conf` 中 `appId=10004` 或 `10011`）及其子目录里的游戏客户端，记录 `launcherRoot / launcherPath`；同时识别独立客户端目录（含 `Wuthering Waves.exe` / `PGR.exe` 与 `launcherDownloadConfig.json`，按 `appId` 区分 `10003/10004/10011/10012`）。
- **只有 `platforms.Count == 0` 且检测到已安装的 B 服客户端时**才进入「自适应配置」；只要存在官方统一启动器，就直接进入官方模式，不显示任何自适应卡片或提示。
- 自适应页只为检测到的游戏生成卡片；卡片开关保存在各自 B 服启动器根目录的 `KuroBiliBackup\features.json` 中；没有 B 服启动器、只有客户端目录的卡片仅提供「直接启动」。
- `process_adaptive()` 在对应 B 服启动器配置中保留原 B 服条目（改名为「XX（B服）」，共享当前目录名），并按 `addOfficial` 追加合成官服条目：
  - 鸣潮：`AkiOfficial / G152O / resId 10003`；
  - 战双：`HaruOfficial / G148O / resId 10012`；
  - 官方条目使用官方统一启动器的公开 `appKey`（`oLNgHF1CESo51DGHN2odtp40e3oI1HfZ`）、官方 CDN 地址与字段；界面包为原 B 服入口加「B」角标、新增官服入口加「官」角标。
- `plan.json` 设置 `adaptive: true`、`baseChannel: "bilibili"`，身份映射中 B 服为原身份（`Aki` / `Haru`），官服为合成身份（`AkiOfficial` / `HaruOfficial`）；`Guard` 直接读取对应 B 服启动器的 `platform_ui_state.bin`，选中入口即切换组件。
- 多启动器并存：自适应根目录的自启动值按根目录哈希命名（`KuroTwinGuard_<hash>`），守护互斥量按 `config.json` 路径哈希区分；`StopGuardFor(guardExePath)` 只结束指定启动器目录的守护。官方根目录继续使用 `KuroTwinGuard`。
- `addOfficial=false` 或 `restore` 会把 B 服启动器还原为原版配置、界面、侧栏与缓存（移除新增官服条目，保留原 B 服缓存），并切回 B 服登录组件后清理仓库。

## 界面与交互

- `Window.xaml` 为运行时通过 `XamlReader.Load` 加载的资源，不经过 XAML 编译器；控件事件在 `Window.cs` 中动态绑定。
- 左侧导航：入口设置、额外客户端、默认游戏路径（官方模式）；自适应模式隐藏导航页面。窗口固定 1000×720 DIU，构造时按 `SystemParameters.WorkArea` 收窄以适配小屏幕 / 高缩放；`app.manifest` 声明 system DPI aware。
- 首页两张游戏卡片：`添加 B 服入口` 开关；开启后展开 `同时显示官服入口` 子开关。底部固定操作栏显示最终启动器入口列表与隐藏提示，提供「仅检查配置」「应用并打开启动器」。
- 「默认游戏路径」页：两个游戏各一张卡片，固定路径 / 自动检测开关、目录选择、路径有效性提示；选择目录支持自动向下识别常见游戏子目录；`目录选择后自动固定`，自动检测到的国际服页面逻辑不在此处（正式版无国际服页）。
- 自适应模式：根据 `Inventory.clients` 构建 `AdaptiveCard` 列表；卡片开关更新内存状态；点击「应用配置」后逐卡保存 `features.json`，调用 `Engine.Run(..., adaptiveGame, adaptiveOfficial)` 与 `ChannelSetup.Apply`，全部结果合并显示，完成后给出已启用启动器的「打开 XX B 服启动器」按钮。
- 关闭窗口：`locked` / `installing` 时阻止关闭并取消下载 token；`install` 流程展开到官方安装程序，安装完成后重新扫描并进入设置页。

## 命令行模式

```powershell
.\build\KuroTwin.exe --check "E:\Wuthering Waves"
```

- `--check`：只读检查官方模式当前保存的入口设置与固定路径，不写入启动器、不下载组件。
- `--manage` 或不带参数：打开设置界面，不写入任何文件；存在官方启动器进入官方模式，没有官方启动器但检测到 B 服客户端 / 启动器时进入自适应配置。
- `--restore`：执行官方启动器原版还原（切回官服组件、清理组件仓库、保留 `extras.json` / `paths.json`）。
- `--apply`：供 UAC 提权重试使用，按保存的设置直接应用。
- `--guard`：切服守护模式（由复制到 `KuroBiliBackup\KuroTwinGuard.exe` 的自身以 `--guard` 启动；可用 `--config <path>` 指定配置文件）。

测试修改前请退出游戏和启动器，另存一份原配置。

## 检查本地构建

- 启动 `build\KuroTwin.exe` 确认首页标签为「v1.4 正式版」，无自适应提示条（当检测到官方启动器时），侧栏有「入口设置 / 额外客户端 / 默认游戏路径」。
- 用「仅检查配置」确认默认不改文件；检查 `features.json` 中 `wwOfficial / pgrOfficial` 在旧文件缺失时是否按 `true` 读取。
- 用 `paths.json` 写入固定目录后点「仅检查配置」，确认结果中的游戏目录为固定目录；关闭固定开关恢复自动检测。
- 隔离模拟环境可用合成启动器 fixture 测试引擎各组合；注意不要在真实启动器目录上直接测试写入流程。
