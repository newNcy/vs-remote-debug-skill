---
name: vs-remote-debug
description: >
  通过 VSDebugRemote 扩展远程控制 Visual Studio 调试器。
  适用于：在 VS 中打开文件、设置/移除断点、附加进程、单步执行、
  查看变量、表达式求值、查看调用栈等调试操作。
  触发关键词：调试、断点、附加进程、在VS中打开文件、单步执行、
  变量、表达式求值、调用栈、VS调试器、debug、breakpoint、attach process、
  初始化远程调试、初始化调试环境、setup remote debug、
  卸载远程调试、移除调试环境、uninstall remote debug。
---

# VS Remote Debug

通过 VSDebugRemote MCP Bridge 远程控制 Visual Studio 调试操作。

---

> **⚠️ 强制指令（MANDATORY）：当用户输入"初始化远程调试"时，必须通过对话逐步执行环境校验和安装，不得跳过！**
>
> 当用户输入 **"初始化远程调试"**（或类似表述如"初始化调试环境"、"setup remote debug"）时，
> AI **必须立即在对话中逐步执行以下环境校验和安装流程**，不得跳过任何步骤。
> **禁止调用外部脚本，所有操作直接通过终端命令和文件操作完成。**
> **在所有步骤全部通过之前，禁止处理用户的任何调试请求。**
>
> **⚡ 开始前，必须使用 `todo_write` 创建任务清单来跟踪安装进度：**
> ```
> 1. 检查 VS 插件 [in_progress]
> 2. 探测 Node.js 路径 [pending]
> 3. 部署 MCP Bridge [pending]
> 4. 配置用户级 MCP [pending]
> 5. 探测 VS 实例 [pending]
> ```
> 每完成一个步骤，立即更新对应任务状态为 `completed`，并将下一个任务标记为 `in_progress`。
>
> ### 环境校验与安装步骤（按顺序执行）：
>
> **步骤 1：检查 VS2019 是否安装了 VSDebugRemote 插件**
>
> - 在用户本地的 VS 扩展目录下搜索是否存在 `VSDebugRemote.dll`：
>   - 搜索路径：`$env:LOCALAPPDATA\Microsoft\VisualStudio` 和 `$env:APPDATA\Microsoft\VisualStudio` 的子目录
>   - 命令：`Get-ChildItem -Path "$env:LOCALAPPDATA\Microsoft\VisualStudio" -Recurse -Filter "VSDebugRemote.dll" -ErrorAction SilentlyContinue`
> - 如果未找到，说明插件未安装，执行安装：
>   1. **确保所有 VS 进程已关闭**：执行 `Get-Process devenv -ErrorAction SilentlyContinue` 检查是否有 VS 进程在运行
>      - 如果有进程在运行，**提示用户正在等待其关闭所有 Visual Studio 窗口**，然后**循环轮询**（每 3 秒检测一次）直到所有 devenv 进程退出：
>        ```powershell
>        Write-Host "检测到 Visual Studio 正在运行，请关闭所有 VS 窗口..."; while (Get-Process devenv -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 3 }; Write-Host "Visual Studio 已全部关闭，继续安装。"
>        ```
>      - **不要中断流程等待用户确认**，持续检测直到 VS 自行关闭
>      - 禁止在 VS 运行时安装插件，否则安装会失败
>   2. 查找 VSIXInstaller.exe（在 `C:\Program Files*\Microsoft Visual Studio\2019\*\Common7\IDE\` 下搜索）
>   3. 使用 VSIXInstaller 静默安装本 skill 的 `assets/vsix/VSDebugRemote.vsix`：
>      `& "<VSIXInstaller路径>" /quiet "<skill目录>/assets/vsix/VSDebugRemote.vsix"`
>   4. 如果 VSIXInstaller 未找到，提示用户手动双击 VSIX 文件安装
>
> **步骤 2：探测 Node.js 完整路径**
>
> - 按以下顺序逐一探测，找到即停止：
>   1. `where.exe node` — 如果当前 PATH 中有
>   2. 检查常见安装位置：`C:\Program Files\nodejs\node.exe`、`C:\Program Files (x86)\nodejs\node.exe`
>   3. 系统级 PATH 解析：`[System.Environment]::GetEnvironmentVariable("PATH", "Machine")` 中含 `node` 的路径拼接 `\node.exe` 检查是否存在
>   4. 用户级 PATH 解析：`[System.Environment]::GetEnvironmentVariable("PATH", "User")` 同上
>   5. 注册表查找：`Get-ItemProperty "HKLM:\SOFTWARE\Node.js" -ErrorAction SilentlyContinue` 的 `InstallPath`
>   6. nvm/fnm 安装：`$env:APPDATA\nvm\*\node.exe`、`$env:USERPROFILE\.fnm\node-versions\*\installation\node.exe`
>   7. 递归搜索：`Get-ChildItem -Path "C:\Program Files","C:\Program Files (x86)","$env:APPDATA","$env:LOCALAPPDATA" -Filter "node.exe" -Recurse -Depth 4`
> - 找到 `node.exe` 后，执行 `& "<node完整路径>" --version` 确认版本 >= 16
> - 同时确认 npm 可用：`& "<node所在目录>\npm.cmd" --version`
> - 如果完全找不到 Node.js，提示用户安装 Node.js（>=16）并**中止后续步骤**
> - **记录 node.exe 的完整路径**，后续步骤 3（npm install）和步骤 4（MCP 配置）需要使用
>
> **步骤 3：检查并部署 MCP Bridge**
>
> - 检查用户主目录下的 `.vsdebug-remote-mcp/` 目录是否存在 `index.js`
> - 如果不存在，执行部署：
>   1. 创建目录：`New-Item -ItemType Directory -Force -Path "$env:USERPROFILE\.vsdebug-remote-mcp"`
>   2. 复制文件：将本 skill 的 `assets/mcp-bridge/index.js` 和 `assets/mcp-bridge/package.json` 复制到该目录
> - 检查 `node_modules` 目录是否存在（即依赖是否已安装）：
>   - 检查路径：`$env:USERPROFILE\.vsdebug-remote-mcp\node_modules`
>   - 如果 `node_modules` 不存在，使用步骤 2 探测到的 npm 完整路径执行：`& "<node所在目录>\npm.cmd" install --production`（在该目录下）
>   - 安装完成后确认 `@modelcontextprotocol/sdk` 包存在于 `node_modules` 中
>
> **步骤 4：检查并配置用户级 MCP**
>
> - 检查用户级 MCP 配置中是否已有 `vsdebug-remote` 服务器配置
>   - 用户级 MCP 配置文件路径：`$env:USERPROFILE/.codebuddy/mcp.json`（全局生效，所有项目可用）
> - 如果未配置，**自动为用户配置 MCP**，将以下配置写入用户级 MCP 配置文件：
>   - `command` 必须使用**步骤 2 探测到的 node.exe 完整路径**（不能写 `"node"`，因为 PATH 中可能找不到）
>   - `args` 为用户主目录展开后的完整路径 + `/.vsdebug-remote-mcp/index.js`
>   ```json
>   {
>     "mcpServers": {
>       "vsdebug-remote": {
>         "command": "<步骤2探测到的node.exe完整路径>",
>         "args": ["<用户主目录完整路径>/.vsdebug-remote-mcp/index.js"]
>       }
>     }
>   }
>   ```
>   注意：如果该文件已存在其他配置，需合并而非覆盖。配置写入后 MCP 会自动重载，无需手动操作。
>
> **步骤 5：探测 VS 实例**
>
> - 直接调用 MCP 工具 `vs_discover` 探测运行中的 VS 实例
> - 将探测结果列出给用户（实例列表），初始化完成
> - **禁止自动启动或打开 Visual Studio**，仅探测已运行的实例
>
> **只有以上步骤全部通过，才可以继续处理用户的实际调试请求。**
>
> ---
>
> 💡 **提示用户**：首次使用此 skill 时，请先输入 **"初始化远程调试"** 来完成环境校验和自动安装。

---

## 前置条件

使用此 skill 前，确保环境已就绪：

1. **Visual Studio 2019** 已安装，并包含 C++ 或相关工作负载
2. **VSDebugRemote 扩展** 已安装到 VS2019 中（VSIX 位于本 skill 的 `assets/vsix/VSDebugRemote.vsix`）
3. **MCP Bridge** 已部署到用户主目录下的 `.vsdebug-remote-mcp/` 并在用户级 MCP 配置中注册
4. **Node.js**（>=16）已安装（用于运行 MCP Bridge）

## 使用流程

### 连接到 VS

1. 确保 Visual Studio 已打开并加载了解决方案
2. VSDebugRemote 扩展会在 VS 启动时自动加载
3. 使用 `vs_discover` 发现运行中的 VS 实例
4. 使用 `vs_connect` 连接（未指定时自动连接第一个实例）

### 常用操作

所有操作通过 MCP 工具完成（禁止直接调用 WebSocket）：

| 操作 | MCP 工具 | 关键参数 |
|------|----------|----------|
| 发现 VS 实例 | `vs_discover` | `timeout`（可选） |
| 连接实例 | `vs_connect` | `port` 或 `url`（可选） |
| 在 VS 中打开文件 | `vs_open_file` | `fileFullPath`, `line` |
| 添加断点 | `vs_add_breakpoint` | `fileFullPath`, `lineContent` |
| 移除断点 | `vs_remove_breakpoint` | `fileFullPath`, `line` |
| 列出断点 | `vs_list_breakpoints` | — |
| 清除所有断点 | `vs_clear_all_breakpoints` | — |
| 附加到进程 | `vs_attach_to_process` | `pid` 或 `processName` |
| 分离进程 | `vs_detach_process` | `pid`（可选） |
| 单步跳过 | `vs_step_over` | — |
| 单步进入 | `vs_step_into` | — |
| 单步跳出 | `vs_step_out` | — |
| 继续执行 | `vs_continue` | — |
| 查看变量 | `vs_get_variables` | `scope`（local/global/all） |
| 表达式求值 | `vs_evaluate` | `expression` |
| 查看调用栈 | `vs_get_call_stack` | — |
| 启动调试 | `vs_start_debugging` | `fileFullPath`, `workingDirectory` |
| 停止调试 | `vs_stop_debugging` | — |
| 获取/设置调试属性 | `vs_get_debug_properties` / `vs_set_debug_property` | 参见文档 |

### 断点最佳实践

- 使用 `lineContent`（代码文本）匹配断点位置，而非行号 — 避免代码修改后行号偏移问题
- **添加断点后的跳转规则**：
  - **单个断点**：添加成功后，调用 `vs_open_file` 跳转到该断点所在文件和行号，让用户直观看到断点位置
  - **批量添加多个断点**：先依次添加所有断点，**全部完成后**，只对最后一个断点调用 `vs_open_file` 跳转（避免反复跳转造成闪烁）
- 设置断点前，先用 `search_content` 搜索相关函数签名确认位置

### 等待断点触发

当用户设置好断点并开始调试（或附加进程）后，如果用户希望等待断点命中，AI 应**持续轮询** `vs_get_session_info` 检测调试器状态变化，而不是中断对话等待用户确认：

1. 告知用户"正在持续监测断点触发，请操作程序触发断点..."
2. **循环调用** `vs_get_session_info`（每 3 秒一次），检查返回的 `mode` / `state` 字段：
   - 如果调试器处于 **运行状态**（`Running`），继续轮询
   - 如果调试器进入 **中断模式**（`Break` / `AtBreak`），说明断点命中，停止轮询
   - 如果调试会话 **结束**（`NotDebugging` / 无会话），停止轮询并告知用户
3. 断点命中后，自动获取当前上下文（调用栈、局部变量），询问用户是否需要分析

> **注意**：此轮询不需要添加新的 MCP 工具，完全复用现有的 `vs_get_session_info`。

### 进程附加

- `processName` 支持模糊匹配（不区分大小写，可不带 `.exe` 后缀）
- 先用 `vs_list_processes` 加 `filter` 查找目标进程
- 附加后如果已有断点，调试器会在断点命中时自动进入中断模式

### 表达式求值

- 支持 C++ 原生表达式语法：`this->m_member`、`pObj->Method()`、`array[index]`
- 仅在调试器处于中断模式（暂停在断点处）时有效
- 适合调试时检查复杂数据结构

## 重要规则

1. **必须使用 MCP 工具** — 禁止直接通过 WebSocket 连接 VSDebugRemote
2. **如果 MCP 工具不可用** — 提示用户重新加载 MCP 配置，不要尝试其他方式
3. **添加断点后跳转** — 单个断点立即跳转；批量添加时全部完成后只跳转到最后一个断点位置
4. **自动连接** — 如果尚未连接，工具会自动发现并连接第一个 VS 实例

## 环境变量

| 变量 | 说明 | 示例 |
|------|------|------|
| `VS_SOLUTION_ALIASES` | 解决方案路径别名（分号分隔） | `myproj=path\to\My.sln;tools=path\to\Tools.sln` |

## 卸载

> **⚠️ 强制指令（MANDATORY）：当用户输入"卸载远程调试"（或类似表述如"uninstall remote debug"、"移除调试环境"）时，必须通过对话逐步执行以下卸载流程！**
>
> **禁止调用外部脚本，所有操作直接通过终端命令和文件操作完成。**
>
> **⚡ 开始前，必须使用 `todo_write` 创建任务清单来跟踪卸载进度：**
> ```
> 1. 卸载 VS 插件 [in_progress]
> 2. 删除 MCP Bridge 和配置 [pending]
> 3. Node.js 环境处理 [pending]
> ```
> 每完成一个步骤，立即更新对应任务状态为 `completed`，并将下一个任务标记为 `in_progress`。
>
> ### 卸载步骤（按顺序执行）：
>
> **步骤 1：卸载 VS 插件**
>
> - **确保所有 VS 进程已关闭**：执行 `Get-Process devenv -ErrorAction SilentlyContinue` 检查
>   - 如果有进程在运行，**提示用户正在等待其关闭所有 Visual Studio 窗口**，然后**循环轮询**（每 3 秒检测一次）直到所有 devenv 进程退出：
>     ```powershell
>     Write-Host "检测到 Visual Studio 正在运行，请关闭所有 VS 窗口..."; while (Get-Process devenv -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 3 }; Write-Host "Visual Studio 已全部关闭，继续卸载。"
>     ```
>   - **不要中断流程等待用户确认**，持续检测直到 VS 自行关闭
> - 查找 VSIXInstaller.exe（在 `C:\Program Files*\Microsoft Visual Studio\2019\*\Common7\IDE\` 下搜索）
> - 从插件目录的 `extension.vsixmanifest` 中读取实际的 Extension ID（Identity Id 属性）
> - 使用读取到的 ID 执行静默卸载：`& "<VSIXInstaller路径>" /quiet /uninstall:"<实际ExtensionID>"`
> - 如果卸载失败（exitCode 非 0），回退方案：直接删除插件目录
>   ```powershell
>   Get-ChildItem -Path "$env:LOCALAPPDATA\Microsoft\VisualStudio" -Recurse -Filter "VSDebugRemote.dll" -ErrorAction SilentlyContinue |
>     ForEach-Object { Remove-Item -Path $_.Directory.FullName -Recurse -Force }
>   ```
> - 最终验证：确认 `VSDebugRemote.dll` 已不存在
>
> **步骤 2：删除 MCP Bridge 和用户级 MCP 配置**
>
> - 删除用户主目录下的 `.vsdebug-remote-mcp/` 整个目录：
>   `Remove-Item -Path "$env:USERPROFILE\.vsdebug-remote-mcp" -Recurse -Force`
> - 移除用户级 MCP 配置中的 `vsdebug-remote` 条目：
>   - 编辑 `$env:USERPROFILE/.codebuddy/mcp.json`，从 `mcpServers` 中删除 `vsdebug-remote` 条目
>   - 如果删除后 `mcpServers` 为空对象，可保留空文件或删除该文件
> - 提示用户重载 MCP 使变更生效
>
> **步骤 3：Node.js 环境（必须询问用户确认）**
>
> - **必须询问用户**："是否需要卸载 Node.js？它可能被其他项目使用。"
> - **禁止未经用户明确确认就卸载 Node.js**
> - 如果用户确认要卸载，通过系统卸载程序移除 Node.js
> - 如果用户选择保留，则跳过此步骤

## 故障排查

- **无法连接**：确认 VS 已打开且 VSDebugRemote 扩展已加载（检查 VS 扩展菜单）
- **表达式求值失败**：确认调试器处于中断模式（暂停在断点处），而非运行状态
- **断点未命中**：确认进程已附加，且代码路径确实会被执行
- **扩展未加载**：输入"初始化远程调试"重新安装，或手动双击 `assets/vsix/VSDebugRemote.vsix` 文件
