# GHPC Mod Manager

[![Release](https://img.shields.io/github/v/release/RoyZ-iwnl/GHPC-Mod-Manager)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/RoyZ-iwnl/GHPC-Mod-Manager/release.yml)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/actions)
[![License](https://img.shields.io/github/license/RoyZ-iwnl/GHPC-Mod-Manager)](LICENSE)
[![Downloads](https://img.shields.io/github/downloads/RoyZ-iwnl/GHPC-Mod-Manager/total)](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases)

[中文文档](README.zh-CN.md) | **English**

A comprehensive mod management tool for GHPC (Gunner, HEAT, PC!) with built-in translation system support, MelonLoader integration, and advanced configuration management.

![GHPC Mod Manager - Main Interface](docs/img/main-interface.png)

## ✨ Features

### 🎮 Advanced Mod Management

- **One-Click Installation**: Install mods directly from GitHub releases with automatic dependency resolution
- **Multi-Threaded Downloads**: High-speed downloads with work-stealing concurrency support
- **Version Control**: Track installed and latest versions with real-time comparison
- **Enable/Disable Mods**: Toggle mods instantly without uninstalling (`.dll` ↔ `.dll.disabled`)
- **Smart Configuration**: Intuitive UI for editing mod configurations with multi-language support
- **Security Warnings**: Prominent warnings for script-based mod installations
- **Manual Mod Detection**: Auto-detect and integrate manually installed mods into the management system
- **Replace Mode Installation**: Safely replace game files with automatic backup and rollback on failure

### 🌍 Professional Translation System

- **XUnity AutoTranslator Integration**: Full support for the industry-standard translation framework
- **Multi-Language Support**: Switch between different translation languages seamlessly
- **Plugin & Resource Updates**: Separate update management for plugin and translation resources
- **Quick Toggle**: Enable/disable translation with a single click

### 🔧 MelonLoader Management

- **Auto-Detection**: Automatically detect existing MelonLoader installations
- **Version Management**: Install and manage different MelonLoader versions
- **Quick Toggle**: Enable/disable MelonLoader without reinstallation

### 🎨 Modern User Experience

- **Material Design 3**: Modern, intuitive interface with material design principles
- **Multi-Language Interface**: Full support for English and Simplified Chinese
- **Theme Support**: Light, Dark, and Endfield (industrial-style) themes
- **Game Process Monitor**: Real-time monitoring prevents mod operations during gameplay
- **Comprehensive Status Indicators**: Visual status badges for game state, mod status, and updates
- **Progress Tracking**: Real-time download and installation progress with speed display
- **Download Queue**: Built-in download manager with priority control

### 🛡️ Safety & Reliability

- **File Operation Tracking**: Complete file operation history for precise uninstallation
- **Backup System**: Version backup for rapid mod reinstallation
- **Path Security**: ZIP-slip protection for all archive extractions
- **Manifest Locking**: Thread-safe manifest operations prevent data corruption
- **Integrity Checking**: Automatic file integrity verification with SHA256 checksums

### 🔌 Advanced Configuration

- **Proxy Support**: Multiple GitHub proxy servers with built-in speed testing
- **DNS over HTTPS**: Privacy-focused DNS resolution
- **GitHub API Token**: Optional token support for higher rate limits
- **Update Channels**: Stable and Beta release channel selection
- **Launch Checks**: Configurable launch-time checks (conflicts, integrity, version compatibility)

## 🚀 Quick Start

### System Requirements

| Requirement | Version |
|-------------|---------|
| OS | Windows 10/11 (x64) |
| .NET Runtime | .NET 8.0 (automatically installed if missing) |
| Permissions | Administrator privileges required for mod installation |
| Game | Steam version of GHPC (Gunner, HEAT, PC!) |

### Installation

1. **Download**: Get the latest release from [Releases](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/releases)
2. **Extract**: Unpack `GHPC-Mod-Manager-v{version}.zip` to your preferred location
3. **Run**: Execute `GHPC Mod Manager.exe` as Administrator
4. **Setup**: Follow the interactive wizard to configure:
   - Language preference
   - Game installation directory
   - MelonLoader (if not already installed)

### First-Time Setup

1. **Language Selection**: Choose between English and Simplified Chinese
2. **Game Directory**: Select your GHPC Steam installation folder
3. **Network Configuration**: Configure proxy settings if needed
4. **Theme Selection**: Choose your preferred visual theme

## 📋 Supported Mods

Visit [GHPC-Mod-Manager-Web](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager-Web) to view the current mod catalog and request support for additional mods.

## 📖 Usage Guide

### Browsing Mods

The **Mod Browser** tab displays all available mods with:

- Version information (installed vs. latest)
- Author and tag information
- Game version compatibility
- Dependency status indicators
- Filter by installed/uninstalled status

### Managing Mods

| Action | Description |
|--------|-------------|
| Install | Download and install a mod from GitHub releases |
| Update | Upgrade to the latest version |
| Reinstall | Reinstall the current version |
| Uninstall | Remove the mod and restore original files |
| Enable/Disable | Toggle mod without uninstallation |
| Configure | Edit mod-specific settings |

### Translation Management

1. Navigate to the **Translation** tab
2. View installation status and available updates
3. Install or update translation files
4. Toggle the translation plugin on/off

### Launch Process

Click **Start Game** to automatically:
- Check for mod conflicts
- Verify file integrity
- Validate game version compatibility
- Check for mod and manager updates
- Launch GHPC.exe

### Settings Configuration

**Main Settings**
- Program language
- Theme selection
- Launch skip options (conflict check, integrity check, etc.)

**Game Path**
- View and change GHPC installation directory
- Steam detection support

**Data Source Configuration**
- Custom proxy settings (HTTP/SOCKS)
- GitHub proxy server selection with speed testing
- DNS over HTTPS toggle
- GitHub API token management

**MelonLoader Management**
- View installed version
- Install/Update/Uninstall MelonLoader
- Enable/Disable toggle

**Maintenance Tools**
- Mod info dumper
- Clean temporary files
- Cleanup downloaded mod backups
- View application logs

## 🌐 Localization

### Supported Languages

| Language | Code | Status |
|----------|------|--------|
| English | en-US | Default |
| 简体中文 | zh-CN | Full support |

### Adding New Languages

The project uses .NET resource files (.resx) for internationalization. To add a new language:

1. **Create Resource Files**:
   ```bash
   Resources/Strings.{culture}.resx
   # Example: Resources/Strings.es-ES.resx
   ```

2. **Copy and Translate**: Use `Strings.resx` as template

3. **Generate Designer Files**:
   ```powershell
   powershell.exe -Command "& 'C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\ResGen.exe' 'Resources\Strings.es-ES.resx' /str:cs,GHPC_Mod_Manager.Resources,Strings.es-ES /publicclass"
   ```

4. **Update Language List**: Add culture to `AvailableLanguages` in `SettingsViewModel.cs`

## 🔧 Development

### Prerequisites

| Tool | Version |
|------|---------|
| Visual Studio | 2022 or later |
| .NET SDK | 8.0 |
| Windows SDK | 10.0.22621+ |

### Building from Source

```bash
# Clone the repository
git clone https://github.com/RoyZ-iwnl/GHPC-Mod-Manager.git
cd GHPC-Mod-Manager

# Restore dependencies
dotnet restore "GHPC Mod Manager.csproj"

# Build the project
dotnet build "GHPC Mod Manager.csproj" --configuration Release

# Run the application
dotnet run "GHPC Mod Manager.csproj"
```

### Architecture

**Design Pattern**: MVVM with CommunityToolkit.Mvvm

**Dependency Injection**: Microsoft.Extensions.DependencyInjection

**Key Components**:
```
Services/
├── Game/           # Process monitoring, Steam integration
├── Mod/            # Mod installation, backup, integrity
├── Network/        # HTTP requests, caching, proxy
├── Translation/    # XUnity integration
├── Protocol/       # IPC, URL protocol handling
└── Update/         # Application auto-update
```

### Project Structure

```
GHPC Mod Manager/
├── Services/              # Business logic services
├── ViewModels/            # MVVM ViewModels
├── Views/                 # XAML UI components
├── Models/                # Data models and DTOs
├── Resources/             # Localization files (.resx)
├── Themes/                # UI themes (Light, Dark, Endfield)
├── Converters/            # XAML value converters
├── Helpers/               # Utility classes
├── app.manifest           # Administrator privileges
└── GHPC Mod Manager.csproj
```

### Key Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| CommunityToolkit.Mvvm | 8.4.2 | MVVM framework |
| Microsoft.Extensions.DependencyInjection | 10.0.8 | DI container |
| Microsoft.Extensions.Hosting | 10.0.8 | Hosting infrastructure |
| Newtonsoft.Json | 13.0.4 | JSON serialization |
| SharpCompress | 0.48.1 | Archive extraction |
| Microsoft.Web.WebView2 | 1.0.3967.48 | Rich text rendering |
| Markdig | 0.41.3 | Markdown processing |
| HtmlSanitizer | 9.2.1039 | HTML sanitization |
| AvalonEdit | 6.3.1.120 | Text editor |
| Tomlyn | 0.19.0 | TOML parsing |

## 📂 Data Storage

```
[program_directory]/
├── app_data/
│   ├── settings.json                      # User settings
│   ├── mod_install_manifest.json          # Installed mods registry
│   ├── translation_install_manifest.json  # Translation registry
│   ├── mod_i18n.json                      # Mod i18n configuration
│   ├── main.json                          # Remote configuration
│   └── cache/
│       └── github_releases/               # GitHub API cache (7 days)
│           └── {owner}_{repo}_{YYYYMMDD}.json
│
└── [GameRoot]/
    ├── Mods/                              # Mod installation directory
    ├── MelonLoader/                       # MelonLoader files
    ├── Plugins/                           # Translation plugin
    ├── Translation/                       # Translation resources
    └── GHPCMM/
        ├── modbackup/                     # Version backups
        │   ├── {modId}/
        │   │   └── {version}/
        │   └── disabled/
        │       └── {modId}/
        └── translation_backup/            # Translation backups
```

## 🌟 Theme System

Three built-in themes provide different visual experiences:

| Theme | Description | Use Case |
|-------|-------------|----------|
| Light | Clean, modern light theme | General use |
| Dark | Dark color scheme | Low-light environments |
| Endfield | Industrial, no-rounded style | Inspired by GHPC's Endfield map |

Themes support dynamic switching and automatically adapt UI elements.

## 🔒 Security Considerations

- **File Operations**: All installations track file operations for clean uninstallation
- **Certificate Validation**: HTTPS connections use system certificate store
- **Path Security**: All archive extractions validate paths prevent directory traversal
- **Manifest Integrity**: Thread-safe manifest operations prevent corruption

## 📝 Version History

See [CHANGELOG.md](CHANGELOG.md) for detailed version history and release notes.

## 🤝 Contributing

Contributions are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) for details.

### How to Contribute

1. Fork the repository
2. Create your feature branch (`git checkout -b feature/AmazingFeature`)
3. Commit your changes (`git commit -m 'Add AmazingFeature'`)
4. Push to the branch (`git push origin feature/AmazingFeature`)
5. Open a Pull Request

## 📄 License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

## 🙏 Acknowledgments

- [GHPC](https://gunnerheatpc.com/) - The amazing tank simulation game
- [MelonLoader](https://github.com/LavaGang/MelonLoader) - Mod loading framework
- [XUnityAutoTranslator](https://github.com/bbepis/XUnityAutoTranslator) - Translation system
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) - MVVM framework
- [Material Design 3](https://m3.material.io/) - UI design inspiration

## 📞 Support

- **Issues**: [GitHub Issues](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/issues)
- **Discussions**: [GitHub Discussions](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/discussions)
- **Discord**: Join our community server for real-time support

## ⚠️ Disclaimer

This tool is not affiliated with the GHPC developers. Use at your own risk. Always backup your game saves before installing mods.

## 🎯 Credits

GHPC Mod Manager is built by the community. Here are the people who have contributed to this project:

| Name | Role | Contribution |
|------|------|--------------|
| **[RoyZ-iwnl](https://github.com/RoyZ-iwnl)** | Main Developer | Project creator, main development, architecture design |
| **[Dami1189](https://github.com/Dami1189)** | Contributor | Bug fixes, improvements |

### Special Thanks

- All [ contributors ](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/graphs/contributors) for their contributions
- Every [ issue reporter ](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/issues) for feedback
- All [ discussion participants ](https://github.com/RoyZ-iwnl/GHPC-Mod-Manager/discussions) for helping each other

<div align="center">
  <p>Made with ❤️ by <a href="https://space.bilibili.com/3493285595187364">DrakeX_ (AKA RoyZ)</a></p>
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
