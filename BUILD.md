# 在 Windows 上构建 KuroTwin

使用 Windows x64、Windows PowerShell 5.1 或 PowerShell 7、.NET Framework 4.8（含 WPF 和 csc.exe），以及 python.org 完整版 CPython 3.12 x64。v1.3 使用 3.12.9。无需安装 pip 依赖。

在仓库根目录运行以下命令。脚本仅在本地打包和编译，不会运行助手。

```powershell
.\tools\build.ps1
```

如果默认 Python 版本不对，指定解释器路径。

```powershell
.\tools\build.ps1 -Python 'D:\Python312\python.exe'
```

输出在 `build\KuroTwin.exe`。编译器时间戳、运行库和 ZIP 元数据都会影响最终哈希，请勿用发布包哈希判断本地构建是否成功。

| 文件 | 用途 |
| --- | --- |
| `src/Window.cs` 和 `Window.xaml` | WPF 界面、命令行模式、安装和还原流程、多启动器主显示选择、添加/移除额外客户端 |
| `src/Core.cs` 和 `Official.cs` | 发现启动器、签名检查、官方安装包和内嵌运行时 |
| `src/Channel.cs` | 共享包体：渠道清单对比、组件仓库、硬链接切换、CDN 差异下载、额外客户端管理（`extras.json`）、守护安装与还原 |
| `src/Guard.cs` | 后台切服守护（`--guard` 模式），监听启动器当前入口并自动切换登录组件 |
| `src/engine.py` | 修改启动器配置、界面资源和缓存映射，生成共享包体计划 `plan.json` |
| `src/baseline.json` | 已知渠道差异路径（仅在官服/B服版本暂时不一致时作为兜底） |
| `src/waves.json` 和图标 | 渠道数据与界面资源。保留原始字节，避免校验失败 |
| `tools/package.py` | 打包解释器、标准库、Python 许可文件和配置引擎 |

`KuroTwin.exe` 同时兼任切服守护：助手应用配置后会把自身复制为 `<启动器目录>\KuroBiliBackup\KuroTwinGuard.exe`，注册到当前用户的 `HKCU\...\Run`，并以 `--guard` 参数启动。运行时数据位于 `<启动器目录>\KuroBiliBackup\channels`：

- `..\extras.json`（与 `channels` 同级）：管理页面添加的额外客户端列表（独立目录与固定渠道）
- `plan.json`：本次配置生成的共享目录、额外客户端与渠道清单地址
- `config.json`：守护使用的状态（差异路径、各渠道组件版本、当前生效渠道）
- `official\`、`bilibili\`：各游戏的渠道差异登录组件；与游戏目录内文件互为硬链接
- `guard.log`：守护运行日志

## 检查本地构建

```powershell
.\build\KuroTwin.exe --check "E:\Wuthering Waves"
```

检查模式不写入启动器配置，也不会下载组件。`--manage` 打开管理界面（可添加/移除额外客户端），`--restore` 还原原版（同时切回官服组件并清理组件仓库，保留 `extras.json`）。无参数运行会尝试应用配置并启动库洛游戏。测试修改前请退出游戏和启动器，另存一份原配置。
