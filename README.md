# LDD · Windows 灵动岛（Liquid Dynamic Dock）

LDD 是一款面向 Windows 10/11 的自研灵动岛桌面软件，提供常驻胶囊 / 刘海 / 液态玻璃三种形态与材质，支持通知、音量、媒体、性能、游戏、传送门、AI 进度、设备连接等灵动卡片，并兼容 XG Flow 条件共生。

## 当前版本：ui201

- 刘海模式常驻保持 3.45:1 半圆胶囊；所有展开态（Portal / Device / Notify / Volume / Perf / Game / Media / AI / Launch / Clean）1:1 复用常驻模式的几何、圆角、材质、描边、排版与动画管线。
- 15 类实拍抠图设备图标与专属动效：开盖即连、旋转耳机、手柄/打印机/音箱/手机等。
- AI 思考计时对齐、识别精度 v3、刘海/常驻/液态三材质、性能/音量/媒体/游戏/传送门卡片、XG Flow 兼容。

## 下载

请前往 [Releases](https://github.com/XweXG/LDD/releases) 下载：

- `LDD_ui201_安装包.zip` — 免安装绿色版安装包（含 `LDD.exe`、`ldd.ico`、源码包、安装说明与校验值）
- `LDD_source_ui201.zip` — 完整 C# / .NET 工程源码
- `LDD.exe` — 单文件可执行程序

## 运行

1. 解压后双击 `LDD.exe`。
2. 如遇权限问题可运行 `以管理员身份运行.bat`。
3. 详见包内 `安装说明.txt`。

## 构建

使用 Visual Studio / .NET SDK 打开 `LDD.csproj` 构建（Windows x64，自包含单文件）。

## 校验（SHA-256）

- `LDD.exe`: `FBCD7EC1EA62EEBCB1F18D0409136EBA7493EDD6FD5E07EC9B4F8DCF999C5211`
- `LDD_source_ui201.zip`: `52F95BD8852873E8A34389348370AAF5723A79B31047D73FCB1A443BD7F963B8`
- `LDD_ui201_安装包.zip`: `91A7EB0E0448E56AF6B252760F467346487CD56A5A05FC3630562B515B5EBBFB`

## License

© XweXG. All rights reserved.
