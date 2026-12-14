# StockFloat

Windows 桌面圆形悬浮球自选股小组件（C# / .NET Framework WinForms，单文件免安装）。

## 功能特点

- **内存加速球外观**：圆形抗锯齿液态波纹悬浮球，实时展示 Windows 内存占用率；支持任意拖动、记忆位置、透明度调节、系统托盘图标与开机自启。
- **双击释放内存**：双击悬浮球调用 Windows `EmptyWorkingSet` 清理用户进程工作集并回收内存，伴随水波下降与释放量提示动画，不误弹股票窗口。
- **单击展开自选面板**：单击悬浮球展开/收起深色自选列表，点击弹窗外任意位置自动收起（右上角 `📌` 可切换固定）。
- **多维排序与快捷添加**：支持点击表头或下拉菜单按跌幅、涨幅、现价、名称、成交额、换手率、默认顺序排序；支持实时筛选及输入 6 位代码回车添加自选。
- **个股详情与走势图**：单击任意股票查看今开/最高/最低/换手/成交额/振幅/市值/市盈率、五档盘口，以及支持鼠标悬停十字光标的实时 **分时图（含均价线）** 与 **60 日 K 线（含 MA5/10/20）**。
- **编辑器自选同步 & 摸鱼模式**：支持一键同步本机 Qoder / VS Code / Antigravity 中 `leek-fund.stocks` 自选配置；支持纯灰低调摸鱼模式。

## 运行方式

1. 从 [Releases](https://github.com/xinjingeng/StockFloat/releases) 下载 `StockFloat-portable.zip` 并解压到可写目录。
2. 直接运行 `StockFloat.exe`（需 Windows 10/11，系统自带 .NET Framework 4.x，无需额外依赖）。

## 从源码构建

在 Windows PowerShell 中进入仓库根目录执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
```

脚本使用系统自带的 64 位 `.NET Framework 4.0` C# 编译器（`csc.exe`）直接编译生成 `StockFloat.exe`。
