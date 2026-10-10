# AGENTS.md — Koukei WinUI UI Implementation Contract

> 本文件是 Koukei 项目的 UI 实现规范，供代码生成 Agent、设计 Agent 和维护者共同遵守。
>
> 规范关键词：**MUST（必须）**、**SHOULD（应当）**、**MUST NOT（禁止）**、**MAY（可以）**。

---

## 1. 适用范围与优先级

本规范适用于 Koukei 的所有 WinUI 3 界面，包括：

- 应用窗口与标题栏
- 导航与页面框架
- 媒体库、搜索、详情页和播放页
- 视频、音乐、图片、电视节目及播放列表界面
- 对话框、菜单、浮层、通知和空状态
- 自定义控件、动画、主题资源与图标

执行优先级从高到低为：

1. 用户在当前任务中的明确要求
2. 现有功能、数据绑定、无障碍与平台约束
3. 本文件
4. 项目中已有的局部实现习惯

Agent **MUST NOT** 为了符合视觉规范而破坏现有功能、路由、命令、绑定、键盘操作、自动化测试或无障碍语义。

---

## 2. 产品与品牌定义

Koukei 是一款媒体管理和播放软件。“Koukei / 光景”表达被光照亮、被观看并被记住的景象。

UI 语言名称：

> **Koukei Luminous Layers / 光景·流光层景**

核心设计公式：

> **内容是景，交互是光，组织是层。**

所有界面决策都应服务于以下目标：

1. **Content First**：媒体内容永远是视觉主体。
2. **Quiet Technology**：界面现代、安静、通透，不制造无意义的视觉噪声。
3. **Luminous Feedback**：光感用于表达焦点、播放、选中和进度。
4. **Layered Organization**：层叠用于表达集合、列表、版本和队列。
5. **Native Windows**：尊重 WinUI 3、Fluent Design、输入方式和系统主题。

---

## 3. Agent 工作协议

在创建或修改 UI 前，Agent **MUST**：

1. 检查 `Themes/Koukei.Theme.xaml` 是否存在。
2. 检查项目已有的 `ResourceDictionary`、自定义控件和页面布局。
3. 复用现有命名、命令、数据模型、绑定方式和导航方式。
4. 判断页面是否需要 Light、Dark、High Contrast 三种主题支持。
5. 判断页面是否需要鼠标、触控、键盘和手柄输入支持。
6. 判断列表是否需要虚拟化、延迟加载或缩略图解码优化。

Agent **MUST NOT**：

- 未经明确要求重写整个页面架构。
- 仅因视觉偏好替换现有 MVVM、DI、导航或媒体播放方案。
- 引入第三方 UI 框架或图标库。
- 在页面中随意写入品牌色、圆角、字号和间距常量。
- 删除现有 `AutomationProperties`、键盘快捷键或焦点逻辑。
- 将 Logo 当作普通装饰图案反复铺满界面。

当任务只涉及局部组件时，Agent **SHOULD** 做最小范围修改，而不是顺便重构无关代码。

---

## 4. 平台约束

默认技术栈：

- WinUI 3
- Windows App SDK
- XAML + C#
- Windows 原生窗口与系统输入模型

实现规则：

- **MUST** 使用 WinUI 3 API，不得混入 WPF 控件或仅适用于旧 UWP 的 API。
- **SHOULD** 优先使用原生 WinUI 控件，再考虑自定义控件。
- **MUST NOT** 为了模拟设计稿而牺牲 Windows 原生交互行为。
- **SHOULD** 使用系统支持的 Mica、Acrylic、主题、焦点视觉和动画降级机制。
- **MUST** 保证应用在不支持特定材质时仍有可读的纯色回退。

---

## 5. 视觉语法

### 5.1 景：内容优先

媒体封面、视频画面、专辑图、照片和海报应是界面中信息量和色彩最丰富的元素。

Agent **MUST**：

- 保证封面不会被大面积装饰、渐变或文字遮挡。
- 为封面上的悬浮操作提供独立遮罩，确保图标对比度。
- 在没有封面时使用品牌化默认封面，而不是空白灰块。

Agent **MUST NOT**：

- 在所有卡片后方加入强烈彩色光晕。
- 对媒体原图统一套用品牌色滤镜。
- 让背景装饰比媒体内容更抢眼。

### 5.2 光：状态反馈

品牌渐变只用于高价值状态：

- 当前播放
- 播放进度
- 焦点或选中细节
- 首次启动与空状态插图
- 当前媒体的环境光
- 品牌标识和加载动画

标准按钮、普通卡片和正文区域 **MUST NOT** 大面积使用渐变。

### 5.3 层：组织结构

层叠卡片用于表达：

- 播放列表
- 合集
- 文件夹
- 多版本媒体
- 队列
- 历史记录

建议层叠参数：

- 后层 2：偏移 `8 px`，旋转约 `+3°`
- 后层 1：偏移 `4 px`，旋转约 `+1.5°`
- 前层：旋转约 `-3°`
- 悬停时前层回正，后层轻微展开

层叠 **MUST NOT** 用于普通文本面板、设置项、表格行或对话框。

### 5.4 势：倾斜与方向

Logo 的前后倾斜可以延伸到：

- 品牌插图
- 合集封面
- 当前播放封面的背景层
- 拖拽和重新排序状态
- 页面进入时的装饰层

倾斜角度通常为 `3°–5°`。

以下元素 **MUST** 保持端正：

- 正文和标题
- 导航项
- 按钮
- 输入框
- 表格和列表文字
- 时间轴与进度条
- 对话框主体

---

## 6. 主题资源是唯一视觉事实来源

项目应将 `Themes/Koukei.Theme.xaml` 视为品牌视觉 token 的主要来源。

### 6.1 颜色资源

页面和控件 **MUST** 优先使用以下资源：

| 角色 | Resource Key |
|---|---|
| 页面背景 | `KoukeiCanvasBrush` |
| 普通表面 | `KoukeiSurfaceBrush` |
| 次级表面 | `KoukeiSurfaceSecondaryBrush` |
| 抬升表面 | `KoukeiSurfaceRaisedBrush` |
| 主要文字 | `KoukeiTextPrimaryBrush` |
| 次要文字 | `KoukeiTextSecondaryBrush` |
| 三级文字 | `KoukeiTextTertiaryBrush` |
| 普通边框 | `KoukeiStrokeBrush` |
| 强边框 | `KoukeiStrokeStrongBrush` |
| 品牌主色 | `KoukeiAccentBrush` |
| Hover 主色 | `KoukeiAccentHoverBrush` |
| Pressed 主色 | `KoukeiAccentPressedBrush` |
| 柔和品牌底色 | `KoukeiAccentSoftBrush` |
| 焦点颜色 | `KoukeiFocusBrush` |
| 成功 | `KoukeiSuccessBrush` |
| 警告 | `KoukeiWarningBrush` |
| 危险 | `KoukeiDangerBrush` |
| 品牌渐变 | `KoukeiBrandGradientBrush` |
| 地平线渐变 | `KoukeiHorizonGradientBrush` |

规则：

- 主题相关 Brush **MUST** 使用 `{ThemeResource ...}`。
- 圆角、Thickness 等静态几何 token **SHOULD** 使用 `{StaticResource ...}`。
- 页面 XAML **MUST NOT** 新增未经解释的十六进制颜色。
- 新的通用颜色 **MUST** 添加到主题字典，并同时提供 Light、Dark、HighContrast。
- 只服务于单个媒体封面的动态取色可以运行时生成，不必写入全局主题。

### 6.2 品牌色定义

品牌色板为“雾蓝”：低饱和的灰蓝、暮紫与沙色，应用与 logo 共用这一套颜色。

主色（`KoukeiAccentBrush`）：

```text
浅色 #536F95 · 深色 #91A9C9
```

标准品牌渐变：

```text
#79A7B1 → #7897BF → #9488B2
```

地平线渐变：

```text
#E5D0AD → #D6C2D1 → #9BAEC9 → #718CAF
```

使用原则：

- 品牌渐变表达“播放、焦点、流光”。
- 地平线渐变表达“光景、封面缺省图、氛围背景”。
- 普通主操作按钮使用纯色 `KoukeiAccentBrush`，不得默认使用渐变。
- Logo 使用同一色板的扁平纯色，不使用渐变、发光或阴影。

---

## 7. 材质与层级

### 7.1 窗口基础层

应用主窗口 **SHOULD** 使用 Mica 或 Mica Alt 作为长期存在的基础材质，并提供纯色回退。

### 7.2 内容表面

普通卡片和内容区域 **SHOULD** 使用：

- `KoukeiSurfaceBrush`
- `1 px` 的 `KoukeiStrokeBrush`
- 轻微或无阴影
- 清晰的内容层级

Agent **MUST NOT** 给所有卡片添加强阴影、厚边框或高透明玻璃效果。

### 7.3 短暂浮层

Acrylic 只适合：

- 右键菜单
- 音量浮层
- 字幕和音轨菜单
- 排序和筛选菜单
- 快速设置面板

大面积主页面 **MUST NOT** 全部使用 Acrylic。

---

## 8. 圆角、间距与尺寸

Koukei 使用 `4 px` 基础网格。

### 8.1 现有 token

| Token | Resource Key | Value |
|---|---|---:|
| 小圆角 | `KoukeiRadiusSmall` | `6` |
| 控件圆角 | `KoukeiRadiusControl` | `10` |
| 卡片圆角 | `KoukeiRadiusCard` | `12` |
| Hero 圆角 | `KoukeiRadiusHero` | `18` |
| 页面内边距 | `KoukeiPagePadding` | `24,16,24,24` |
| 卡片内边距 | `KoukeiCardPadding` | `12` |

### 8.2 推荐间距

- 图标与文字：`8 px`
- 同一组件内部：`12 px`
- 相关控件之间：`16 px`
- 页面小节之间：`24 px`
- 宽屏页面左右边距：`32 px`

规则：

- 新增间距 **SHOULD** 是 4 的倍数。
- 外部卡片圆角通常比内部封面圆角大 `2 px`。
- Agent **MUST NOT** 在同一个页面混用大量相近但不一致的圆角值。

---

## 9. 排版

应用字体为 **Inter（西文与数字）+ 思源黑体 Noto Sans SC（中文）**，两者均为随应用打包的 SIL OFL 可变字体，位于 `Assets/Fonts`。

- 字体统一通过主题资源 `KoukeiFontFamily` 使用；`ContentControlThemeFontFamily` 已指向它，WinUI 控件自动跟随。
- 文字样式和页面 **MUST NOT** 另写字体文件路径或字体名；需要新字体时先更新主题资源与本节。
- 图标继续使用 Segoe Fluent Icons；技术元数据、路径可局部使用等宽字体。

### 9.1 字体层级

| 角色 | Resource Key | Size | Weight |
|---|---|---:|---|
| Display | `KoukeiDisplayTextStyle` | `32` | SemiBold |
| 页面标题 | `KoukeiPageTitleTextStyle` | `24` | SemiBold |
| 小节标题 | `KoukeiSectionTitleTextStyle` | `18` | SemiBold |
| 正文 | `KoukeiBodyTextStyle` | `14` | Normal |
| 辅助文字 | `KoukeiCaptionTextStyle` | `12` | Normal |

规则：

- 标题默认左对齐。
- 页面标题 **MUST** 使用页面标题样式或同等级 token。
- 卡片标题通常单行省略；详情页标题最多两行。
- 技术元数据和路径可使用等宽字体，但必须局部使用。
- **MUST NOT** 使用全大写英文作为普通章节标题。
- **MUST NOT** 用倾斜文字表达 Logo 的动势。
- 字重优先使用 Regular 与 SemiBold，避免无必要的 Bold/Black。

---

## 10. 应用框架与导航

建议的桌面框架：

```text
┌────────────────────────────────────────────────────┐
│ Logo / Page title       Search / Commands   Caption │
├───────────┬────────────────────────────────────────┤
│           │                                        │
│ Navigation│               Page content             │
│           │                                        │
├───────────┴────────────────────────────────────────┤
│ Current media   Playback   Timeline   Volume/Queue │
└────────────────────────────────────────────────────┘
```

### 10.1 NavigationView

- 顶层导航 **SHOULD** 使用 `NavigationView`。
- `PaneDisplayMode="Auto"` 是默认选择，除非现有架构另有约束。
- 设置与关于 **SHOULD** 放在 Footer 区域。
- 导航项图标使用系统 Fluent 图标或项目已有图标。

推荐信息架构：

```text
主页
媒体库
  视频
  音乐
  图片
  电视节目
播放列表
下载
最近播放
设置
```

选中状态：

- 柔和 Accent 背景
- `3 px` 选中指示线
- 品牌色图标
- 主要文字颜色
- `8 px` 左右的圆角视觉

导航项 **MUST NOT** 通过位移或旋转表达 Hover。

---

## 11. 响应式行为

优先遵循现有项目断点。项目没有断点时，可采用：

- `>= 1200 px`：宽屏布局，可显示右侧信息/队列面板
- `800–1199 px`：标准布局，导航紧凑，详情辅助区可折叠
- `< 800 px`：窄屏布局，单列内容，次要命令进入菜单

Agent **MUST**：

- 避免固定宽度导致窗口缩小时内容被裁切。
- 使用 `VisualStateManager`、`AdaptiveTrigger` 或等效机制处理布局变化。
- 保证最小窗口宽度下主要播放控制仍可操作。
- 保证文本缩放后不会覆盖或截断关键操作。

Agent **MUST NOT** 单纯通过缩小字体来适配窄窗口。

---

## 12. 媒体卡片

### 12.1 封面比例

| 类型 | 推荐比例 |
|---|---:|
| 视频 | `16:9` |
| 音乐/专辑 | `1:1` |
| 电影/电视剧 | `2:3` |
| 图片 | 原始比例或一致的缩略图容器 |
| 播放列表/合集 | `1:1` 层叠封面 |

### 12.2 普通状态

媒体卡片应包含：

- 清晰的封面区域
- 标题
- 必要的辅助元数据
- 可访问的上下文操作

默认视觉：

- `KoukeiSurfaceBrush`
- `KoukeiStrokeBrush`
- `KoukeiRadiusCard`
- 弱阴影或无阴影

### 12.3 Hover 状态

允许：

- 卡片上移约 `2 px`
- 封面缩放到约 `1.015`
- 中央出现播放按钮
- 右上角出现更多操作
- `120–160 ms` 过渡

禁止：

- 大幅放大
- 强烈弹跳
- 整张卡片快速旋转
- 标题位置改变

### 12.4 选中状态

选中状态 **MUST** 至少使用两种信号：

- Accent 边框或背景
- 勾选图标、指示条或明确状态文本

不得只依赖颜色。

---

## 13. 按钮、输入与标签

### 13.1 主要按钮

主要按钮 **MUST** 优先使用 `KoukeiPrimaryButtonStyle`。

适用：

- 播放
- 继续播放
- 添加媒体
- 保存关键修改

同一个视觉区域通常只应有一个主要按钮。

### 13.2 次要按钮

次要按钮：

- Surface 背景
- `1 px` Stroke
- 主要文字颜色
- 控件圆角

适用：编辑信息、打开位置、管理文件等。

### 13.3 轻量按钮

工具栏、卡片操作和播放控制优先使用轻量图标按钮。Hover 时显示 `KoukeiAccentSoftBrush`。

### 13.4 搜索框

搜索框建议：

- 高度约 `40 px`
- `KoukeiRadiusControl`
- 左侧搜索图标
- 右侧清除按钮或快捷键提示
- 聚焦时使用清晰焦点视觉

### 13.5 标签

标签用于格式、清晰度和状态，例如：

```text
4K  HDR  FLAC  未观看  正在同步
```

- 技术格式使用中性色。
- 状态标签使用语义色。
- 标签 **MUST NOT** 全部使用品牌蓝。

---

## 14. 播放器

### 14.1 底部迷你播放器

推荐高度：`68–76 px`。

推荐结构：

```text
[Cover] Title / Artist | Previous Play Next | Timeline | Volume Queue
```

规则：

- 与内容区使用细分隔线。
- 中央播放按钮是最强的操作焦点。
- 播放进度可使用品牌渐变。
- 缓冲进度使用低透明度 Accent。
- 时间轴默认纤细，Hover 后适度增粗。
- 窄窗口下优先保留播放/暂停、标题、进度和音量入口。

### 14.2 视频播放页

- 视频显示区域保持真正的黑色或近黑色。
- 品牌色只用于控件状态和焦点。
- 控件层应自动隐藏，但键盘焦点存在时不得意外消失。
- 字幕、音轨、速度和画质菜单应使用短暂浮层。

### 14.3 音乐播放页

允许从封面提取低饱和环境色，但必须：

1. 降低饱和度。
2. 与深蓝/中性背景混合。
3. 保证正文对比度。
4. 在高对比度模式完全关闭动态氛围色。

### 14.4 队列面板

宽屏下队列可从右侧展开，建议宽度 `320–380 px`。

当前播放项应包含：

- Accent 指示线
- 柔和 Accent 背景
- 播放图标或动态波形
- 可读的标题与作者

---

## 15. 状态页面

### 15.1 加载

- 优先使用渐进加载和骨架屏。
- 加载动画可以使用品牌渐变，但尺寸和数量应克制。
- 长时间任务应提供状态文本或进度。

### 15.2 空状态

空状态应包含：

- 简洁的光景/层叠插图
- 明确标题
- 一句说明
- 一个主要操作
- 可选的次要帮助入口

空状态 **MUST NOT** 只显示“没有内容”。

### 15.3 错误状态

错误状态必须同时包含：

- 错误图标
- 明确文字
- 可执行的恢复操作
- 必要时提供技术详情入口

不得只依赖红色表示失败。

---

## 16. 动效

动效关键词：

> **Glide · Drift · Illuminate / 滑行·漂移·点亮**

### 16.1 推荐时长

| 类型 | 时长 |
|---|---:|
| Pressed | `80 ms` |
| Hover | `120 ms` |
| 选中切换 | `160–180 ms` |
| 面板展开 | `200–240 ms` |
| 页面切换 | `240 ms` |
| 封面/氛围切换 | `280–320 ms` |

### 16.2 动效规则

- 页面内容可从下方 `8–12 px` 淡入。
- 侧边面板水平滑入。
- 合集前层可在 Hover 时从轻微倾斜回正。
- 拖动时可以提高层级并略微倾斜。
- **MUST NOT** 使用持续呼吸光、持续漂浮或无意义循环动画。
- **MUST NOT** 使用强烈弹簧和夸张弹跳。
- 系统关闭动画时 **MUST** 退化为无动画或简单状态切换。

---

## 17. 图标与资产

- 系统操作优先使用 Segoe Fluent Icons 或项目已有 Fluent 图标。
- 常用图标尺寸：`16`、`20`、`24`、`32 px`。
- 自定义图标应使用圆角线端、统一视觉线宽和几何结构。
- 普通状态图标默认单色。
- 只有当前播放、选中和品牌场景可以使用渐变图标。
- **MUST NOT** 混用多套风格差异明显的图标库。
- **MUST NOT** 用 Emoji 替代正式功能图标。

Logo 使用规则：

- Logo 可用于标题栏、启动页、关于页和品牌空状态。
- 小尺寸使用纯图标版本，避免强行显示完整字标。
- 不得拉伸、压扁、重描边或任意更换 Logo 配色。
- 倾斜 Logo 周围必须保留足够安全空间，避免边缘被裁切。

---

## 18. 无障碍

所有新增或修改的 UI **MUST**：

- 支持键盘导航。
- 保持可见焦点。
- 为无文字按钮设置 `AutomationProperties.Name`。
- 为媒体封面提供有意义的可访问名称。
- 不只依赖颜色传达状态。
- 支持 Light、Dark、High Contrast。
- 尊重文本缩放和系统动画设置。
- 维持足够的文字和控件对比度。
- 保证主要交互区域具有合理的点击/触控尺寸。

图标按钮示例：

```xml
<Button
    AutomationProperties.Name="播放"
    ToolTipService.ToolTip="播放">
    <FontIcon Glyph="&#xE768;" />
</Button>
```

高对比度模式中：

- 取消品牌渐变。
- 取消仅装饰性的透明和模糊。
- 使用系统颜色资源。
- 保留边界、焦点和状态语义。

---

## 19. XAML 实现规则

### 19.1 资源

- 主题颜色：`{ThemeResource ...}`
- 静态几何/尺寸：`{StaticResource ...}`
- 可复用样式必须放入 ResourceDictionary。
- 页面专用资源可以放在页面资源中，但不得复制全局 token。

### 19.2 布局

- 常规布局优先使用 `Grid`、`StackPanel`、`ItemsRepeater`、`ListView` 或 `GridView`。
- `Canvas` 仅用于明确的覆盖、装饰或自由定位场景。
- 不得用大量负 Margin 模拟正常布局。
- 不得通过固定像素高度截断可能换行的本地化文字。

### 19.3 状态

- 控件状态优先使用 `VisualStateManager`。
- Hover、Pressed、Selected、Disabled 和 Focused 必须有明确状态。
- 状态变化不得造成布局跳动。

### 19.4 绑定与代码

- 保留项目当前使用的 `x:Bind` 或 `Binding` 风格。
- 不要为了视觉实现将业务逻辑塞入 code-behind。
- 可复用交互应封装为控件、Behavior、Command 或 ViewModel 状态。
- 事件订阅必须避免内存泄漏。

### 19.5 本地化

- 用户可见文字 **MUST NOT** 新增为散落的硬编码字符串，除非项目尚未建立资源体系且任务明确允许。
- 保证中英文长度变化后布局仍可用。
- 不依赖固定字符数量决定控件宽度。

---

## 20. 性能规则

媒体应用通常包含大量图片和列表，Agent **MUST** 考虑性能。

- 大型列表必须使用支持虚拟化的控件或实现。
- 缩略图按展示尺寸解码，不要默认加载原始分辨率。
- 页面离开或请求变化时取消无效的异步加载。
- 图片加载失败必须有占位图和恢复状态。
- 不要为列表中的每个项目创建昂贵的模糊、阴影或实时渐变动画。
- 环境色提取应缓存，并在后台执行。
- 滚动期间避免触发大量布局重算。
- 播放器进度更新不应导致整个页面重新绑定或重绘。

---

## 21. 禁止模式

以下实现视为不符合 Koukei UI 语言：

- 全页面蓝紫渐变背景。
- 所有按钮都使用渐变。
- 每张卡片都有明显霓虹光晕。
- 大面积毛玻璃导致文字可读性下降。
- 标题、按钮和表格随 Logo 一起倾斜。
- 不同页面使用互不一致的圆角与间距。
- 页面 XAML 中充斥硬编码颜色。
- 只为鼠标设计，忽略键盘和焦点。
- 只提供 Light/Dark，不提供 High Contrast 回退。
- 用颜色作为唯一的选中、警告或错误标志。
- 为视觉效果禁用列表虚拟化。
- 在没有需求时引入第三方设计系统。
- 为“看起来更高级”添加持续动画。

---

## 22. 组件创建决策

Agent 在新增 UI 时应按以下顺序判断：

1. 是否可直接使用原生 WinUI 控件？
2. 是否已有项目样式可以复用？
3. 是否只需要添加一个通用 Style？
4. 是否需要创建可复用 UserControl/CustomControl？
5. 是否确实需要新的视觉 token？

当相同结构出现两次以上，或预计将在多个页面使用时，**SHOULD** 抽取为可复用组件。

不要因为单个静态页面片段立即建立过度复杂的控件体系。

---

## 23. 推荐页面结构

一个标准内容页建议包含：

```xml
<Grid Background="{ThemeResource KoukeiCanvasBrush}">
    <Grid.RowDefinitions>
        <RowDefinition Height="Auto" />
        <RowDefinition Height="*" />
    </Grid.RowDefinitions>

    <Grid Padding="{StaticResource KoukeiPagePadding}">
        <TextBlock
            Text="媒体库"
            Style="{StaticResource KoukeiPageTitleTextStyle}" />
    </Grid>

    <ScrollViewer Grid.Row="1">
        <Grid Padding="{StaticResource KoukeiPagePadding}">
            <!-- Page content -->
        </Grid>
    </ScrollViewer>
</Grid>
```

一个标准卡片建议从现有样式开始：

```xml
<Border Style="{StaticResource KoukeiCardStyle}">
    <StackPanel Spacing="8">
        <Image
            Stretch="UniformToFill"
            AutomationProperties.Name="媒体封面" />

        <TextBlock
            Text="媒体标题"
            Style="{StaticResource KoukeiBodyTextStyle}"
            FontWeight="SemiBold"
            TextTrimming="CharacterEllipsis" />

        <TextBlock
            Text="年份 · 时长 · 格式"
            Style="{StaticResource KoukeiCaptionTextStyle}" />
    </StackPanel>
</Border>
```

示例只定义视觉方向。Agent **MUST** 适配项目已有控件、绑定和架构，不得机械复制并覆盖现有实现。

---

## 24. UI 任务完成标准

完成 UI 任务前，Agent **MUST** 检查：

- [ ] 使用了现有 Koukei 主题资源，而不是散落硬编码值
- [ ] Light 主题可读
- [ ] Dark 主题可读
- [ ] High Contrast 有合理回退
- [ ] 键盘可完整操作
- [ ] 焦点视觉清晰
- [ ] 图标按钮具有可访问名称和 Tooltip
- [ ] 选中、错误和警告状态不只依赖颜色
- [ ] 窄窗口不会裁切主要操作
- [ ] 文本增大后不会覆盖关键内容
- [ ] 大型媒体列表仍然虚拟化
- [ ] 图片按合理尺寸加载
- [ ] 动画可在系统关闭动画时降级
- [ ] 没有无意义的渐变、毛玻璃、阴影或持续动画
- [ ] 未破坏现有绑定、命令、导航和测试

---

## 25. Agent 交付格式

完成 UI 修改后，Agent 的结果说明 **SHOULD** 包含：

1. 修改或新增的文件。
2. 使用或新增的主题 token。
3. 页面在宽屏、标准和窄屏下的行为。
4. Light、Dark、High Contrast 的处理。
5. 键盘、焦点和自动化名称的处理。
6. 尚未验证的风险或依赖。

Agent 不应只写“已美化界面”，而应明确说明实际实现了哪些可验证变化。

---

## 26. 最终设计判断

当多个方案都可行时，选择更符合以下描述的方案：

> 中性而通透的内容界面，局部流光表达状态，轻微倾斜的层叠封面表达媒体组织；媒体本身始终比 UI 更醒目。

当某个视觉效果与内容可读性、性能、无障碍或 Windows 原生行为冲突时，优先保证：

1. 可用性
2. 可访问性
3. 性能
4. 一致性
5. 品牌装饰
