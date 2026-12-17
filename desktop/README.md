# 拾简开发说明

后台使用 Win32 原生程序，仅在唤起时加载 WPF 面板。运行需要 Windows 11 22H2 或更高版本（x64）和 .NET 10 桌面运行时。请保留整个发布目录，使用 Shijian.exe 启动。

## 构建与运行

在 desktop 目录执行。需要 .NET 10 SDK、Visual Studio 的 MSVC x64 C++ 工具和带 C++/WinRT、rc、fxc 的 Windows SDK。构建会自动调用 `src/Shijian.Host/build.cmd`，生成常驻程序、Shell 辅助库和嵌入式着色器。

```powershell
dotnet test tests/Shijian.Tests/Shijian.Tests.csproj -c Release
dotnet publish src/Shijian.App/Shijian.App.csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish/2.0
.\publish\2.0\Shijian.exe --hidden
```

打包时在 `desktop` 目录运行 `pwsh -File tools/package.ps1`。脚本用独立的临时目录构建，检查文件清单，再把 Windows x64 压缩包和 SHA-256 校验文件写入 `publish`。已有同名文件时，用 `-OutputDirectory` 指定新目录。

## 操作

- 双击 Alt 显示或收起面板。其他组合键、开机自启、保持打开、玻璃效果和常用目录可以在设置里调整。
- 每次唤起清空输入并回到本地模式。按 Tab 在本地和全盘搜索之间切换。Esc 先清空输入，再收起面板。
- 常用目录初始为 `D:\tools`，索引一级文件夹、一级 exe 和各层的 lnk、url、appref-ms。递归时跳过重解析点。完整路径支持双引号，直接检查文件系统。
- Enter 运行，右键可固定、以管理员身份运行或打开所在目录。固定磁贴可拖动排序。
- 不显示托盘图标。点击「退出拾简」同时结束常驻程序和面板。

## 生命周期与资源

- 原生程序复用原有单实例事件和互斥量。双击 Alt 通过 Raw Input 接收事件，其他组合键用 RegisterHotKey。空闲时仅等待消息、激活事件和面板进程退出。
- 唤起时建立本地命名管道并启动 Shijian.UI.exe，通过继承的读句柄传递显示和切换命令。面板向消息窗口确认命令、更新热键和申请空闲退出。退出过程中收到的新请求会在旧面板结束后重放。
- 收起时立即停玻璃并取消查询。5 秒后缩减工作集，30 秒后退出面板。开机静默启动不加载 WPF 或扫描目录。
- 默认使用 Windows.UI.Composition 的 CreateHostBackdropBrush。不可激活的底层窗口紧跟 WPF 前景窗口，系统负责动态模糊。初始化失败时回退到 WGC 和 D3D11。兼容路径使用预编译的两遍高斯滤镜，只绘制裁剪区域及滤镜所需边缘，回读 1/8 宽高的窗口背景，抓屏时排除自身。
- 面板先加载磁盘索引，缓存超过 5 分钟或目录变更时再扫描。手动刷新可强制重建。图标按 DPI 和视口加载，预取下一页。内存 LRU 最多 96 项，启动项图标磁盘缓存最多 1024 个槽位，按修改时间和 3 天有效期验证。
- 用户设置仍在 `%APPDATA%\拾简\settings.json`，新增 `searchFolders` 数组。省略时使用默认目录，空数组禁用自定义目录。索引和图标缓存在 `%LOCALAPPDATA%\Shijian` 下。
- 全盘模式按需调用 es.exe。复用已打开的 Everything，或自行启动客户端。只关闭拾简自己启动且未被用户打开的客户端。Windows 服务由 Everything 管理。
- 普通快捷方式通过 Explorer 桌面对象执行，失败时回退至 ShellExecute。管理员启动仍使用 runas。

## 验证

```powershell
pwsh -File tools/check-runtime.ps1 -Cycles 100
pwsh -File tools/measure.ps1 -ProcessName Shijian -Seconds 6 -SkipGpu
pwsh -File tools/measure.ps1 -ProcessName Shijian.UI -Seconds 6 -SkipGpu
```

运行检查使用隔离的配置和独立单实例事件，测试窗口会反复显示和收起。它验证隐藏启动、设置页按键、本地快捷方式命中、重复启动、清空输入、热唤起、30 秒后面板退出及冷重启。热键通过测试窗口消息模拟。首次启动和收起后重新创建面板的耗时分别记为 `ColdVisibleMs` 和 `AfterRetirementMs`，均计至窗口可见。

`PrivateWorkingSetMB` 为进程独占的物理内存，`WorkingSetMB` 包含共享页，`PrivateMB` 为私有提交量，单位均为 MiB。按 PID 分开测量常驻程序、面板和 Everything，任务管理器分组合计可能还包含已启动的软件。用 `-SkipGpu` 跳过较慢的 GPU 计数器查询。

## 诊断开关

在启动常驻程序前设置。默认不记录诊断采样。

| 环境变量 | 作用 |
|---|---|
| `SHIJIAN_NO_AUTOHIDE=1` | 失去焦点后保持显示 |
| `SHIJIAN_COMPOSITION=0` | 强制使用 WGC/D3D11 玻璃 |
| `SHIJIAN_GLASS_DUMP=<path.bmp>` | 使用兼容玻璃并输出背景位图 |
| `SHIJIAN_NO_GLASS=1` | 纯色背景 |
| `SHIJIAN_SOFTWARE=1` | 对照 WPF 软件渲染开销 |
| `SHIJIAN_QUERY=<text>` | 新面板创建时预填输入 |
| `SHIJIAN_OPEN_SETTINGS=1` | 新面板创建时进入设置 |
| `SHIJIAN_DIAG=1` | 记录托管堆、工作集、私有提交和兼容玻璃帧数 |


