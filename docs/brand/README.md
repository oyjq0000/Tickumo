# 刻豆 · Tickumo 品牌说明

**小小一颗，记着每一刻。**

功能副标题：**时钟 · 农历 · 日程**。

![刻豆品牌展示](brand-board.png)

## 名称与形象

「刻」对应时间，「豆」对应橙色小伙伴；角色本身也叫「刻豆」。英文辅助名称为 **Tickumo**，
其中 `Tick` 呼应时钟，其余部分为创意拼写。中文名称作为应用主名称，英文用于辅助署名。

标志保留圆润的不对称豆子轮廓、调皮的表情和黄色折角。折角呼应日历翻页，
与「刻豆」的文字名称共同表达时间、日历和日程。图标色彩固定，独立于用户设置的界面强调色。

## 配色

| 色彩 | 色值 | 用途 |
|---|---|---|
| 亮橙 | `#FF6B28` | 角色主体 |
| 深紫 | `#291D36` | 轮廓、表情、文字、深色单色标志 |
| 浅紫 | `#E1D6FF` | 应用图标底色、展示背景 |
| 奶黄 | `#FFE989` | 折角与局部点缀 |
| 米白 | `#FFF9EF` | 浅色背景、浅色单色标志 |

## 资产与使用

| 文件 | 用途 |
|---|---|
| [icon.svg](icon.svg) | 带浅紫底的应用图标，可缩放矢量稿 |
| [icon-small.svg](icon-small.svg) | 16/20px 使用的简化版本 |
| [mark.svg](mark.svg) | 透明背景的彩色角色标志 |
| [mark-dark.svg](mark-dark.svg) | 深紫单色标志，适合浅色背景 |
| [mark-light.svg](mark-light.svg) | 米白单色标志，适合深色背景 |
| [brand-board.png](brand-board.png) | 已确认的品牌方向展示，包含字标、角色与表情延展 |
| [TaskbarChinaClock.ico](../../windows/TaskbarChinaClock.ico) | Windows 可执行文件图标 |

保持原始比例，周围留出空白，不拉伸、不添加额外文字或阴影。展示板用于说明整体视觉方向；
程序与文档使用对应的独立图标资产。

托盘 16/20px 图标单独简化细节，保留橙色主体、黄色折角和表情；较大尺寸显示完整角色。
`windows/UI/AppIcon.cs` 的 `AppIcon.DrawMark` 是 Windows 图标的唯一绘制实现，运行时托盘/窗体直接使用，
`windows/tools/make-ico.ps1` 复用同一实现生成编译期 ICO，避免两份绘制逻辑发生偏差。

在 Windows 项目根目录运行：

```powershell
powershell -File windows/tools/make-ico.ps1
```

如需检查各档尺寸，可加 `-PreviewDirectory artifacts/icon-preview` 输出 16–256px PNG。
Windows 验证还会检查仓库中的 ICO 与同一渲染器输出一致；修改图形后需一并提交重新生成的 ICO。

随后按根目录 README 的命令重新编译；已部署的程序还需运行 `windows/tools/update-deploy.ps1` 更新副本。

## 升级兼容

「刻豆 / Tickumo」是应用显示品牌。仓库与可执行文件名、`ChinaClock` 数据目录、单实例标识、
开机自启注册表值、备份与同步文件格式、飞书凭据加密标识，以及 MCP 配置与协议标识沿用原值。
已有日程、设置与接入配置可以继续使用。

## 命名记录

公开同名初筛暂未发现明显同名软件；尚未完成官方商标检索或可注册性核验。
本项目使用该名称不表示商标已注册或拥有独占权利。
