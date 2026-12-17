<p align="center">
  <img src="assets/app-icon.png" width="80" alt="">
</p>

<h1 align="center">拾简</h1>

<p align="center">连按两次 <kbd>Alt</kbd>，打几个字，按 <kbd>Enter</kbd> 打开。</p>

<p align="center">
  <a href="https://github.com/WangHaoBo123/shijian-launcher/releases/download/v2.0.0/Shijian-2.0.0-win-x64.zip"><strong>下载 Windows x64 版</strong></a>　·
  <a href="https://github.com/WangHaoBo123/shijian-launcher/releases/tag/v2.0.0">2.0 更新说明</a>　·
  <a href="desktop/README.md">从源码构建</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/panel-dark.png">
    <img src="assets/panel-light.png" width="680" alt="拾简的固定菜单，第一排放了文件资源管理器、浏览器、终端、记事本、计算器和设置">
  </picture>
  <br>
  <sub>示例布局。右键搜索结果就能固定，按住图标可以拖动排序。</sub>
</p>

拾简是一个 Windows 11 启动器。平时用它打开应用、文件夹和系统工具。偶尔想找一个记不清放在哪儿的文件，按一下 <kbd>Tab</kbd>，就能把刚才输入的关键词交给 Everything。

## 第一次用

1. 准备一台运行 Windows 11 22H2 或更高版本的 x64 电脑，安装 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
2. 把下载的 ZIP 完整解压到打算长期存放的目录，双击 **`Shijian.exe`**。
3. 试着输入「回收站」。按回车打开，或者右键选「固定到菜单」。下次连按两次 <kbd>Alt</kbd>，它就在手边了。

左上角的三个圆点从左到右分别是**收起、设置、切换深浅色**。拾简没有托盘图标。想改快捷键、开启开机自启，或者彻底退出，点中间的黄色圆点。

## 便携软件放得比较深，怎么搜？

拾简默认搜开始菜单、桌面、Windows 应用和常用目录。「此电脑」「控制面板」也能直接搜。知道完整路径的话，粘贴进来就行，两头带引号也没关系。

假设你的工具都放在 `D:\tools`，拾简默认会看这个目录。换了位置，就到设置里的「常用目录」添加自己的文件夹。

| 文件放在哪儿 | 输什么能找到 |
| --- | --- |
| `D:\tools\KeePassXC.exe` | 输入 `keepass`，能找到第一层的程序 |
| `D:\tools\绘图\` | 输入「绘图」，能打开这个文件夹 |
| `D:\tools\绘图\Krita.lnk` | 输入 `krita`，快捷方式放在子目录里也能找到 |

拾简只收录第一层的文件夹和 `.exe`，会往下找各层的快捷方式。这样搜一个软件时，它目录里的更新程序和卸载工具就不容易挤进结果里。刚加的快捷方式没出现，可以在设置里点「刷新应用列表」。

## 偶尔才需要搜全盘

只用本地搜索的话，可以跳过这一步。

装好 [Everything 和命令行工具 ES](https://www.voidtools.com/downloads/)，把 `es.exe` 放到默认安装目录 `C:\Program Files\Everything`，或将它所在的目录加入 `PATH`。也可以用环境变量 `EVERYTHING_ES_PATH` 指向 `es.exe` 的完整路径。

按 <kbd>Tab</kbd> 切到全盘搜索，再按一次回到本地。下次唤起时，搜索框会清空，默认还是搜本地。

## 收起来以后

有时刚打开一个程序，又想接着开另一个。所以面板收起后会保留 **30 秒**。过了这段时间，面板进程会退出，只留一个小程序等快捷键。下次打开会多等一小会儿。

在一台 Windows 11 电脑上，用[运行检查脚本](desktop/tools/check-runtime.ps1)连续唤起 25 次，热唤起耗时的第 95 百分位是 **16 毫秒**。面板退出后，常驻进程的独占工作集为 **1.23 MiB**，重新唤起用了 **670 毫秒**。这组数字只算拾简自身，实际耗时会随电脑和系统状态变化。

## 再记几个按键

| 按键 | 操作 |
| --- | --- |
| <kbd>↑</kbd> <kbd>↓</kbd> | 选择搜索结果 |
| <kbd>Home</kbd> / <kbd>End</kbd> | 跳到第一条或最后一条 |
| <kbd>Page Up</kbd> / <kbd>Page Down</kbd> | 翻页 |
| <kbd>Esc</kbd> | 有输入时清空，空着时收起 |

升级前先在设置里点「退出拾简」，再解压新版。设置和固定项保存在 `%APPDATA%\拾简\settings.json`，换版本时不用重新固定。

[开发与测试](desktop/README.md) · [第三方组件](THIRD-PARTY-NOTICES.txt) · [反馈问题](https://github.com/WangHaoBo123/shijian-launcher/issues)
