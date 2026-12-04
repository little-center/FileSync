# FileSync 文件同步工具

基于 SFTP / 本地路径的双向与镜像文件同步工具，支持命令行与图形界面两种使用方式。

- 运行平台：Windows 10 及以上（x64）
- 技术栈：C# / .NET 10 / WPF，SFTP 依赖 SSH.NET
- 授权：WPF 与 .NET 均为 MIT/免费，可自由用于商业闭源软件

## 功能特性

1. **SFTP 与本地路径同步**：两端分别可以是本地文件夹或 SFTP 远程目录，任意组合。
2. **双向同步**：以双方文件的修改时间（mtime）为基准决定复制方向，较新的一侧覆盖较旧的一侧。
3. **镜像同步**：支持「① → ②」与「② → ①」两个方向，可选择是否删除目标端多余的文件与目录。
4. **文件过滤**：通过通配符、目录规则和正则表达式排除不需要同步的文件。
5. **多配置文件**：每个同步任务一个 JSON 配置文件，可通过索引表统一管理多组路径。
6. **命令行模式与界面模式**：无参数启动图形界面，带参数按命令行执行，可完成配置管理与同步。
7. **本地 ↔ 本地**：两端都是本地路径时同样适用，可用于磁盘、U 盘、网络共享之间的同步。

## 环境要求

| 项目 | 要求 |
|---|---|
| 操作系统 | Windows 10 及以上（x64） |
| 运行时 | .NET 10 Desktop Runtime（自行构建时需 .NET 10 SDK） |
| 网络 | 使用 SFTP 时需能访问目标主机的 SSH 端口 |

## 构建

```powershell
# 直接运行（调试）
dotnet build
dotnet run

# 生成可分发单文件（目标机无需安装运行时）
dotnet publish -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true
```

## 使用方式

### 图形界面

直接双击 `FileSync.exe`（不带参数），或执行 `FileSync.exe --ui`。

界面左侧为配置文件列表，右侧为功能区：

- **配置文件列表**：显示配置名称与修改时间，不显示存储路径。
- **添加配置文件…**：把一个已存在的配置文件登记到索引表。
- **从文件夹加载…**：扫描所选文件夹下所有 `*.json` 配置文件并批量登记。
- **新建配置**：在右侧生成一个未保存的草稿，填写后点击「保存配置」时弹出文件夹对话框选择保存位置。
- **移除配置**：仅从列表（索引表）中移除，磁盘上的配置文件不会被删除，之后可用「添加配置文件…」重新登记。
- **文件过滤折叠**：过滤区域上方有「▸ 文件过滤」标记，默认折叠；点击展开为「▾ 文件过滤」，①、② 各一个规则框与「过滤设置…」按钮。
- **保存配置**：位于配置名称输入框右侧；新建配置为草稿，首次保存时弹出文件夹对话框选择保存位置。
- **执行区**：位于「同步设置」下方、独立成行的「执行」框，含「功能」标签、「立即同步」按钮与「试运行（预览后执行）」勾选。直接点击「立即同步」执行一次同步，并弹出进度窗口，分三部分显示当前操作（如正在复制 / 删除 / 创建目录）、进度条与「剩余 ? / 共 ?」的计数，同步结束自动关闭。勾选「试运行」后点击「立即同步」会先弹出「同步计划」窗口：左侧为 ① 端、右侧为 ② 端，逐行列出需要复制或删除的文件，中间箭头指示复制方向（① → ② 或 ② → ①），删除项在所在侧显示并加删除线；复制时若目标端已有同名旧文件，也会在目标侧以灰色显示。窗口底部有「确认」「取消」两个按钮，点「确认」按计划执行同步，点「取消」关闭窗口且不做任何修改。
- **右侧功能区**：① 与 ② 两端的类型（本地 / SFTP）、路径与凭据，同步方向，镜像删除选项，① 与 ② 各自的过滤规则（默认折叠），以及日志窗口。
- **交换按钮**：「同步设置」中与方向下拉框并列的「⇅ 交换 ① 与 ②」，把两端的路径、SFTP 参数（主机、端口、用户名、密码、私钥）与过滤规则整体对调，便于反向同步。
- **SFTP 端点**：仅显示主机、端口与用户名，密码、私钥等控件默认折叠，点击区域最下方的「▾ 展开密码与私钥」展开、再点「▴ 收起密码与私钥」收起。展开后「未连接 / 已连接」紧跟在用户名框后，「测试连接」紧跟密码框、「浏览…」紧跟私钥文件框。密码与私钥密码以掩码显示，且仅接受数字、英文与符号；连接成功后「浏览…」可打开远程目录选择器，未连接时浏览按钮不可用。
- **双击配置项**：对该配置弹出同步计划预览（等同勾选「试运行」后点击「立即同步」）。
- **右键配置项**：菜单包含「同步」「同步（试行）」「保存」「复制」「打开①路径」「打开②路径」「属性」；「复制」会把该配置文件复制一份（名称自动追加「副本」序号，重名时递增为「副本 2」等），并插入到原配置下方；「打开①路径」「打开②路径」仅在对应端为本地路径时出现，用文件资源管理器打开该目录，路径无效时提示「路径不存在」；「属性」显示配置名、存储路径、创建时间和修改时间。
- **标题与未保存提示**：窗口标题在「FileSync 文件同步」后显示当前配置名（如「FileSync 文件同步 - 项目A」）；任何表单项（名称、路径、SFTP 信息、同步方向、过滤规则等）改动后，标题末尾追加「*」表示有未保存的修改。切换配置或关闭程序时，若有未保存的修改会弹窗询问是否保存，选「是」保存一次，选「否」放弃修改，选「取消」留在当前配置。新建配置同样适用。

程序会记住上次选中的配置，下次启动时自动定位到该配置。

### 命令行

```powershell
FileSync.exe --help          # 显示完整帮助
FileSync.exe --version       # 显示版本

FileSync.exe --data-appdata --list            # 使用 %APPDATA%\FileSync 中的数据
FileSync.exe --data-dir D:\sync\data --list   # 使用指定目录中的数据
```

配置管理：

```powershell
FileSync.exe --config-dir D:\sync\conf        # 设置新建配置文件的存放目录
FileSync.exe --list                           # 列出索引表中的所有配置
FileSync.exe --show proj                      # 输出某个配置的 JSON 内容
FileSync.exe --import D:\conf\other.json      # 把已有配置文件登记到索引表
FileSync.exe --add proj --left D:\work\proj --right sftp://me:pass@srv/home/me/proj --direction two-way --exclude "*.tmp,node_modules/"
FileSync.exe --set proj --direction l2r       # 修改已有配置
FileSync.exe --remove proj                    # 从列表移除配置（不删除配置文件）
```

执行同步：

```powershell
FileSync.exe --sync proj            # 同步指定配置
FileSync.exe --sync all             # 同步索引表中的全部配置
FileSync.exe --sync proj --dry-run  # 只显示计划，不修改文件
```

常用选项：

| 选项 | 说明 |
|---|---|
| `--direction <two-way\|l2r\|r2l>` | 同步方向，默认 `two-way`；`l2r` 为 ① → ②，`r2l` 为 ② → ① |
| `--exclude <规则1,规则2>` | 过滤规则，可重复指定，对 ① 与 ② 同时生效，支持 `*` `?` `**` 和 `regex:` |
| `--left-key` / `--right-key` | ① 端 / ② 端的 SFTP 私钥文件路径 |
| `--left-key-pass` / `--right-key-pass` | 私钥密码 |
| `--keep-extra` | 镜像时不删除目标端多余文件 |
| `--delete-extra` | 镜像时删除目标端多余文件（默认） |
| `--dry-run` | 试运行，只输出计划 |

SFTP 端点格式：`sftp://用户名:密码@主机:端口/远程路径`。若使用私钥，可写成 `sftp://用户名@主机/远程路径` 再配合 `--left-key` / `--right-key`。**密码中若包含 `@ : /` 等字符，需进行 URL 编码**，或改用界面填写。

## 同步规则说明

- **双向同步**：仅一侧存在的文件复制到另一侧；两侧都存在时比较大小与修改时间，较新的一侧写入另一侧。修改时间差在 1 秒以内且大小相同视为一致，不做处理；大小不同但修改时间相同视为冲突，此时以 ① 端为准并在日志中提示。
- **镜像同步**：始终以源端为准覆盖目标端；目标端独有的文件在开启「删除多余」时会被移除，关闭时保留。
- 复制文件后会保留源文件的修改时间（本地通过 `File.SetLastWriteTimeUtc`，SFTP 通过 `SetAttributes`，若服务器不允许则忽略）。
- 目录删除只针对空目录，不会递归删除被过滤规则保护的内容。
- 本地扫描会跳过符号链接与目录联接，避免循环。

## 文件过滤规则

| 写法 | 含义 |
|---|---|
| `*.tmp` | 不含 `/` 时只匹配文件或目录名，任意层级生效 |
| `**/bin/` | `**` 表示任意层级；末尾 `/` 表示目录及其全部内容 |
| `build/*.log` | 含 `/` 时按相对路径匹配 |
| `regex:.*\.bak$` | 以 `regex:` 开头按正则匹配完整相对路径 |

默认排除项：`**/.git/`、`**/.svn/`、`**/bin/`、`**/obj/`、`*.tmp`、`~$*`、`Thumbs.db`、`.DS_Store`。

过滤规则按端保存：界面上 ① 与 ② 各有一份规则列表，交换两端时规则随之一并交换。同步时两端的规则**合并生效**，因此被任意一端排除的文件与目录都不会写入另一端。

界面上仍以 ①、② 区分两端，配置文件 JSON 中的字段名保持为 `left`、`right`（分别对应 ①、②）。

## 数据文件与存放位置

运行期数据（索引表、应用设置与默认配置目录）的存放位置由启动参数决定：

| 启动方式 | 数据目录 |
|---|---|
| `FileSync.exe`（不带参数） | 与程序同级的目录 |
| `FileSync.exe --data-appdata` | `%APPDATA%\FileSync` |
| `FileSync.exe --data-dir <目录>`（或 `--data-dir=<目录>`） | 指定目录，不存在时自动创建 |

默认使用同级目录；若该目录不可写（例如安装在 `Program Files`），会自动回退到 `%APPDATA%\FileSync`。数据目录参数可与任何命令组合，也可单独使用以进入界面。

| 文件 / 目录 | 作用 |
|---|---|
| `configs.index.json` | 配置文件索引表，记录每个配置的名称、存储路径、创建时间、修改时间 |
| `FileSync.settings.json` | 应用设置，记录新建配置的默认目录与上次选中的配置名 |
| `configs\` | 默认的新建配置文件存放目录 |

索引表会在读取时自动校正：配置文件被外部删除则条目移除，被外部改名则同步名称，缺失的创建时间自动补全。

## 配置文件格式

每个配置文件为独立 JSON，示例：

```json
{
  "name": "proj",
  "left": {
    "type": "local",
    "root": "D:\\work\\proj",
    "port": 22,
    "excludes": ["*.tmp", "**/node_modules/"]
  },
  "right": {
    "type": "sftp",
    "root": "/home/me/proj",
    "host": "example.com",
    "port": 22,
    "username": "me",
    "password": "dpapi:AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA...",
    "privateKeyPath": null,
    "privateKeyPassphrase": null,
    "excludes": ["*.tmp", "**/node_modules/"]
  },
  "direction": "twoWay",
  "mirrorDeleteExtraneous": true
}
```

字段说明：

- `left` / `right`：① 端与 ② 端
- `type`：`local` 或 `sftp`
- `direction`：`twoWay`（双向）、`mirrorLeftToRight`（① → ② 镜像）、`mirrorRightToLeft`（② → ① 镜像）
- `mirrorDeleteExtraneous`：镜像时是否删除目标端多余的文件与目录
- `excludes`：该端生效的过滤规则列表，同步时两端合并生效

旧版配置文件把 `excludes` 写在外层（全配置共用一份），读取时会自动迁移到 `left` 与 `right`，下次保存即转为新格式。

**注意**：`password` 与 `privateKeyPassphrase` 使用 Windows DPAPI（当前用户范围）加密后以 `dpapi:` 前缀的 Base64 保存，配置文件中不会出现明文密码。密文只能由加密它的 Windows 用户在本机解密：换用户或换机器后需重新填写密码。旧版明文配置仍可读取，下次保存时会自动转为密文。

## 项目结构

```
FileSync/
├── FileSync.csproj              # 项目文件：net10.0-windows、WPF、SSH.NET 依赖
├── Program.cs                   # 入口：无参数进 UI，带参数走 CLI
├── Core/                        # 与界面无关的核心逻辑
│   ├── Models.cs                # 配置模型、同步方向枚举、JSON 序列化选项
│   ├── ConfigStore.cs           # 索引表与应用设置的读写、配置增删改查
│   ├── PathFilter.cs            # 过滤规则解析与匹配
│   ├── IFileProvider.cs         # 同步端抽象接口与工厂
│   ├── LocalFileProvider.cs     # 本地文件系统实现
│   ├── SftpFileProvider.cs      # SFTP 远程实现
│   └── SyncEngine.cs            # 对比并生成计划、执行复制与删除
├── Cli/
│   └── CliRunner.cs             # 命令行参数解析与各子功能实现
├── Ui/
│   ├── MainWindow.xaml          # 主窗口布局：左侧配置列表、右侧功能区
│   ├── MainWindow.xaml.cs       # 主窗口逻辑：列表加载、表单读写、右键菜单、同步执行
│   ├── FilterDialog.xaml        # 过滤规则编辑对话框
│   ├── FilterDialog.xaml.cs     # 过滤规则编辑对话框逻辑
│   ├── RemoteBrowseDialog.xaml      # 远程目录浏览器
│   ├── RemoteBrowseDialog.xaml.cs   # 远程目录浏览器逻辑
│   ├── SyncProgressDialog.xaml      # 同步进度窗口：操作说明、进度条、计数
│   └── SyncProgressDialog.xaml.cs   # 同步进度窗口逻辑
└── bin/ obj/                    # 构建输出（运行时在此生成 configs.index.json 等数据文件）
```

## 已知限制

- 仅支持 Windows，界面基于 WPF，不支持 Linux / macOS。
- 单向镜像以外的场景不做三方合并，同一文件两端并发修改时可能以某一端覆盖另一端。
- SFTP 端修改时间依赖服务器支持；服务器禁止设置属性时会保留原时间，可能导致下一次仍判定为差异。