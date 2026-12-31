# GHPC 模组管理器

[![Release](https://img.shields.io/github/v/release/RoyZ-iwnl/GHPC-Mod-Manager)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/RoyZ-iwnl/GHPC-Mod-Manager/release.yml)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/actions)
[![License](https://img.shields.io/github/license/RoyZ-iwnl/GHPC-Mod-Manager)](LICENSE)
[![Downloads](https://img.shields.io/github/downloads/RoyZ-iwnl/GHPC-Mod-Manager/total)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases)

**简体中文** | [English](README.md)

专为 GHPC (Gunner, HEAT, PC!) 设计的综合性模组管理工具，内置翻译系统支持、MelonLoader 集成以及高级配置管理功能。

![GHPC 模组管理器 - 主界面](docs/img/main-interface.png)

## ✨ 功能特性

### 🎮 高级模组管理

- **一键安装**: 直接从 GitHub 发布页安装模组，支持自动依赖解析
- **多线程下载**: 使用工作窃取并发机制实现高速下载
- **版本控制**: 跟踪已安装和最新版本，实时对比
- **启用/禁用模组**: 无需卸载即可即时切换模组状态（`.dll` ↔ `.dll.disabled`）
- **智能配置**: 通过直观的界面编辑模组配置，支持多语言
- **安全警告**: 对基于脚本的模组安装显示显著警告
- **手动模组检测**: 自动检测并整合手动安装的模组到管理系统
- **Replace 模式安装**: 安全替换游戏文件，失败时自动备份和回滚

### 🌍 专业翻译系统

- **XUnity AutoTranslator 集成**: 完整支持行业标准的翻译框架
- **多语言支持**: 在不同翻译语言间无缝切换
- **插件和资源分离更新**: 分别管理插件和翻译资源的更新
- **快速切换**: 一键启用/禁用翻译

### 🔧 MelonLoader 管理

- **自动检测**: 自动检测现有的 MelonLoader 安装
- **版本管理**: 安装和管理不同版本的 MelonLoader
- **快速切换**: 无需重新安装即可启用/禁用 MelonLoader

### 🎨 现代用户体验

- **Material Design 3**: 基于材料设计原则的现代直观界面
- **多语言界面**: 完整支持英语和简体中文
- **主题支持**: 浅色、深色和终末地（工业风格）主题
- **游戏进程监控**: 实时监控防止游戏运行时进行模组操作
- **全面状态指示**: 游戏状态、模组状态和更新的视觉状态徽章
- **进度跟踪**: 实时显示下载和安装进度及速度
- **下载队列**: 内置下载管理器，支持优先级控制

### 🛡️ 安全与可靠性

- **文件操作追踪**: 完整的文件操作历史记录，支持精确卸载
- **备份系统**: 版本备份支持快速重新安装模组
- **路径安全**: 所有压缩包解压都受 ZIP-slip 保护
- **清单锁定**: 线程安全的清单操作防止数据损坏
- **完整性检查**: 使用 SHA256 校验和自动验证文件完整性

### 🔌 高级配置

- **代理支持**: 多个 GitHub 代理服务器，内置测速功能
- **DNS over HTTPS**: 注重隐私的 DNS 解析
- **GitHub API Token**: 可选的 Token 支持以获得更高的速率限制
- **更新通道**: 稳定版和测试版发布通道选择
- **启动检查**: 可配置的启动时检查（冲突、完整性、版本兼容性）

## 🚀 快速开始

### 系统要求

| 要求 | 版本 |
|------|------|
| 操作系统 | Windows 10/11 (x64) |
| .NET 运行时 | .NET 8.0（缺失时自动安装） |
| 权限 | 安装模组需要管理员权限 |
| 游戏 | GHPC (Gunner, HEAT, PC!) 的 Steam 版本 |

### 安装步骤

1. **下载**: 从 [发布页面](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases) 获取最新版本
2. **解压**: 将 `GHPC-Mod-Manager-v{版本号}.zip` 解压到您选择的位置
3. **运行**: 以管理员身份执行 `GHPC Mod Manager.exe`
4. **设置**: 跟随交互式向导进行配置：
   - 语言偏好
   - 游戏安装目录
   - MelonLoader（如果尚未安装）

### 首次设置

1. **语言选择**: 在英语和简体中文之间选择
2. **游戏目录**: 选择您的 GHPC Steam 安装文件夹
3. **网络配置**: 如需要，配置代理设置
4. **主题选择**: 选择您偏好的视觉主题

## 📋 支持的模组

访问 [GHPC-Mod-Manager-Web](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager-Web) 查看当前模组目录并申请支持额外的模组。

## 📖 使用指南

### 浏览模组

**模组浏览器**选项卡显示所有可用模组，包括：

- 版本信息（已安装 vs 最新）
- 作者和标签信息
- 游戏版本兼容性
- 依赖状态指示器
- 按已安装/未安装状态筛选

### 管理模组

| 操作 | 描述 |
|------|------|
| 安装 | 从 GitHub 发布页下载并安装模组 |
| 更新 | 升级到最新版本 |
| 重新安装 | 重新安装当前版本 |
| 卸载 | 删除模组并恢复原始文件 |
| 启用/禁用 | 无需卸载即可切换模组状态 |
| 配置 | 编辑模组特定设置 |

### 翻译管理

1. 导航到**翻译**选项卡
2. 查看安装状态和可用更新
3. 安装或更新翻译文件
4. 开启/关闭翻译插件

### 启动流程

点击**启动游戏**将自动执行：
- 检查模组冲突
- 验证文件完整性
- 验证游戏版本兼容性
- 检查模组和管理器更新
- 启动 GHPC.exe

### 设置配置

**主要设置**
- 程序语言
- 主题选择
- 启动跳过选项（冲突检查、完整性检查等）

**游戏路径**
- 查看和更改 GHPC 安装目录
- 支持 Steam 自动检测

**数据源配置**
- 自定义代理设置（HTTP/SOCKS）
- GitHub 代理服务器选择，内置测速功能
- DNS over HTTPS 开关
- GitHub API Token 管理

**MelonLoader 管理**
- 查看已安装版本
- 安装/更新/卸载 MelonLoader
- 开启/关闭切换

**维护工具**
- 模组信息转储器
- 清理临时文件
- 清理下载的模组备份
- 查看应用程序日志

## 🌐 本地化

### 支持的语言

| 语言 | 代码 | 状态 |
|------|------|------|
| English | en-US | 默认语言 |
| 简体中文 | zh-CN | 完整支持 |

### 添加新语言

本项目使用 .NET 资源文件 (.resx) 进行国际化。要添加新语言：

1. **创建资源文件**：
   ```bash
   Resources/Strings.{culture}.resx
   # 例如: Resources/Strings.es-ES.resx
   ```

2. **复制并翻译**: 使用 `Strings.resx` 作为模板

3. **生成设计器文件**：
   ```powershell
   powershell.exe -Command "& 'C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\ResGen.exe' 'Resources\Strings.es-ES.resx' /str:cs,GHPC_Mod_Manager.Resources,Strings.es-ES /publicclass"
   ```

4. **更新语言列表**: 在 `SettingsViewModel.cs` 的 `AvailableLanguages` 中添加语言环境

## 🔧 开发

### 环境要求

| 工具 | 版本 |
|------|------|
| Visual Studio | 2022 或更高版本 |
| .NET SDK | 8.0 |
| Windows SDK | 10.0.22621+ |

### 从源码构建

```bash
# 克隆仓库
git clone https://github.com/RoyZ-iwnl/GHPC-Mod-Manager.git
cd GHPC-Mod-Manager

# 还原依赖
dotnet restore "GHPC Mod Manager.csproj"

# 构建项目
dotnet build "GHPC Mod Manager.csproj" --configuration Release

# 运行应用程序
dotnet run "GHPC Mod Manager.csproj"
```

### 架构

**设计模式**: MVVM 配合 CommunityToolkit.Mvvm

**依赖注入**: Microsoft.Extensions.DependencyInjection

**核心组件**:
```
Services/
├── Game/           # 进程监控、Steam 集成
├── Mod/            # 模组安装、备份、完整性
├── Network/        # HTTP 请求、缓存、代理
├── Translation/    # XUnity 集成
├── Protocol/       # IPC、URL 协议处理
└── Update/         # 应用程序自动更新
```

### 项目结构

```
GHPC Mod Manager/
├── Services/              # 业务逻辑服务
├── ViewModels/            # MVVM 视图模型
├── Views/                 # XAML UI 组件
├── Models/                # 数据模型和 DTO
├── Resources/             # 本地化文件 (.resx)
├── Themes/                # UI 主题（浅色、深色、终末地）
├── Converters/            # XAML 值转换器
├── Helpers/               # 工具类
├── app.manifest           # 管理员权限
└── GHPC Mod Manager.csproj
```

### 关键依赖

| 包 | 版本 | 用途 |
|----|------|------|
| CommunityToolkit.Mvvm | 8.4.2 | MVVM 框架 |
| Microsoft.Extensions.DependencyInjection | 10.0.8 | DI 容器 |
| Microsoft.Extensions.Hosting | 10.0.8 | 主机基础设施 |
| Newtonsoft.Json | 13.0.4 | JSON 序列化 |
| SharpCompress | 0.48.1 | 压缩包解压 |
| Microsoft.Web.WebView2 | 1.0.3967.48 | 富文本渲染 |
| Markdig | 0.41.3 | Markdown 处理 |
| HtmlSanitizer | 9.2.1039 | HTML 清理 |
| AvalonEdit | 6.3.1.120 | 文本编辑器 |
| Tomlyn | 0.19.0 | TOML 解析 |

## 📂 数据存储

```
[程序目录]/
├── app_data/
│   ├── settings.json                      # 用户设置
│   ├── mod_install_manifest.json          # 已安装模组注册表
│   ├── translation_install_manifest.json  # 翻译注册表
│   ├── mod_i18n.json                      # Mod i18n 配置
│   ├── main.json                          # 远程配置
│   └── cache/
│       └── github_releases/               # GitHub API 缓存（7 天）
│           └── {owner}_{repo}_{YYYYMMDD}.json
│
└── [游戏根目录]/
    ├── Mods/                              # 模组安装目录
    ├── MelonLoader/                       # MelonLoader 文件
    ├── Plugins/                           # 翻译插件
    ├── Translation/                       # 翻译资源
    └── GHPCMM/
        ├── modbackup/                     # 版本备份
        │   ├── {modId}/
        │   │   └── {version}/
        │   └── disabled/
        │       └── {modId}/
        └── translation_backup/            # 翻译备份
```

## 🌟 主题系统

三种内置主题提供不同的视觉体验：

| 主题 | 描述 | 使用场景 |
|------|------|----------|
| Light | 简洁现代的浅色主题 | 通用场景 |
| Dark | 深色配色方案 | 低光环境 |
| ??? | ??? | ??? |

主题支持动态切换并自动适配 UI 元素。

## 🔒 安全考虑

- **文件操作**: 所有安装操作都会跟踪文件操作以实现干净卸载
- **证书验证**: HTTPS 连接使用系统证书存储
- **路径安全**: 所有压缩包解压都验证路径防止目录遍历
- **清单完整性**: 线程安全的清单操作防止损坏

## 📝 版本历史

详细版本历史和发布说明请查看 [CHANGELOG.md](CHANGELOG.md)。

## 🤝 贡献

欢迎贡献！请阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 了解详情。

### 如何贡献

1. Fork 本仓库
2. 创建您的特性分支 (`git checkout -b feature/AmazingFeature`)
3. 提交您的更改 (`git commit -m 'Add AmazingFeature'`)
4. 推送到分支 (`git push origin feature/AmazingFeature`)
5. 开启一个 Pull Request

## 📄 许可证

本项目采用 MIT 许可证 - 详情请查看 [LICENSE](LICENSE) 文件。

## 🙏 致谢

- [GHPC](https://gunnerheatpc.com/) - 令人惊叹的坦克模拟游戏
- [MelonLoader](https://github.com/LavaGang/MelonLoader) - 模组加载框架
- [XUnityAutoTranslator](https://github.com/bbepis/XUnityAutoTranslator) - 翻译系统
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) - MVVM 框架
- [Material Design 3](https://m3.material.io/) - 界面设计灵感

## 📞 支持

- **问题反馈**: [GitHub Issues](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/issues)
- **讨论**: [GitHub Discussions](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/discussions)
- **Discord**: 加入我们的社区服务器获取实时支持

## ⚠️ 免责声明

本工具与 GHPC 开发者无关。使用风险自负。安装模组前请务必备份游戏存档。

## 🎯 鸣谢

GHPC Mod Manager 由社区共同构建。以下为参与本项目开发的人员：

| 姓名 | 角色 | 贡献 |
|------|------|------|
| **[RoyZ-iwnl](https://github.com/RoyZ-iwnl)** | 主开发者 | 项目创建者、核心开发、架构设计 (66 次提交) |
| **[Dami1189](https://github.com/Dami1189)** | 贡献者 | Bug 修复、功能改进 (16 次提交) |

### 特别感谢

- 感谢所有 [贡献者](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/graphs/contributors) 的付出
- 感谢所有 [ Issue 提交者 ](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/issues) 的反馈
- 感谢所有 [讨论参与者](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/discussions) 的互助

<div align="center">
  <p>Made with ❤️ by <a href="https://space.bilibili.com/3493285595187364">DrakeX_ (AKA RoyZ)</a> and Claude Code</p>
</div>

---

<div align="center">
  <a href="https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/stargazers">
    <img src="https://img.shields.io/github/stars/RoyZ-iwnl/GHPC-Mod-Manager?style=flat-square&color=yellow" alt="Stars"/>
  </a>
  <a href="https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/network/members">
    <img src="https://img.shields.io/github/forks/RoyZ-iwnl/GHPC-Mod-Manager?style=flat-square&color=blue" alt="Forks"/>
  </a>
  <a href="https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/issues">
    <img src="https://img.shields.io/github/issues/RoyZ-iwnl/GHPC-Mod-Manager?style=flat-square&color=orange" alt="Issues"/>
  </a>
</div>
