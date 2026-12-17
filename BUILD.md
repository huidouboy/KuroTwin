# 在 Windows 上构建 KuroTwin

使用 Windows x64、Windows PowerShell 5.1 或 PowerShell 7、.NET Framework 4.8（含 WPF 和 csc.exe），以及 python.org 完整版 CPython 3.12 x64。v1.1 使用 3.12.9。无需安装 pip 依赖。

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
| `src/Window.cs` 和 `Window.xaml` | WPF 界面、命令行模式、安装和还原流程 |
| `src/Core.cs` 和 `Official.cs` | 发现启动器、签名检查、官方安装包和内嵌运行时 |
| `src/engine.py` | 识别渠道、检查目录、备份并修改启动器资源 |
| `src/waves.json` 和图标 | 渠道数据与界面资源。保留原始字节，避免校验失败 |
| `tools/package.py` | 打包解释器、标准库、Python 许可文件和配置引擎 |

## 检查本地构建

```powershell
.\build\KuroTwin.exe --check
```

检查模式不写入启动器配置。`--manage` 打开管理界面，`--restore` 执行还原。无参数运行会尝试应用配置并启动库洛游戏。测试修改前请退出游戏和启动器，另存一份原配置。
